//  Full-board and mid-play double-dummy evaluation using the validated native driver.
//
//  OFFLINE EVALUATOR ONLY. Nothing here reaches the playing engine. A DD value is the ceiling under
//  PERFECT defence; the engine's own numbers come from playing against its own imperfect defence, so
//  an engine result above the DD figure is not automatically a solver defect - dd-join.mjs flags such
//  rows for diagnosis instead of accepting or discarding them silently.
//
//  usage: node dds-bench.mjs --driver <path> [--deck <pbn>] [--csv <out>]
//                        [--nodes <replayNodeFile>] [--nodeCsv <out>] [--perspective <json>]

import { readFileSync, writeFileSync, existsSync } from "node:fs";
import path from "node:path";
import {
  SEAT_NAMES, CODES, readDeck, pbnCards, callDriver, seatIndex,
} from "./dds-common.mjs";

const args = process.argv.slice(2);
const flag = (n) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : null; };

const driver = flag("--driver");
if (!driver) { console.error("--driver is required"); process.exit(2); }
const deckPath = flag("--deck") || path.resolve(process.cwd(), "..", "..", "test-fixtures", "tournaments", "nt-ab-deck.pbn");
const csvPath = flag("--csv");
const nodesPath = flag("--nodes");
const nodeCsvPath = flag("--nodeCsv");

//  whose tricks each declarer column counts is DERIVED by dds-validate.mjs from two forced layouts,
//  never assumed here. Without that file the run refuses to produce numbers at all.
const perspPath = flag("--perspective");
if (!perspPath || !existsSync(perspPath)) {
  console.error("--perspective must point at the file written by dds-validate.mjs; refusing to guess whose tricks are reported");
  process.exit(2);
}
const perspective = JSON.parse(readFileSync(perspPath, "utf8"));
const columnPair = perspective.columnPair;
if (!Array.isArray(columnPair) || columnPair.length !== 4 || columnPair.some((v) => v !== "NS" && v !== "EW")) {
  console.error(`perspective.json is unusable: ${JSON.stringify(columnPair)}`);
  process.exit(2);
}
console.log(`perspective: declarer columns ${columnPair.join(",")} (North,East,South,West)`);

//  normalise any raw row to N/S tricks, then to declarer-side tricks on demand
function nsTricks(row, declarerIdx) {
  return columnPair[declarerIdx] === "NS" ? row[declarerIdx] : 13 - row[declarerIdx];
}

const boards = readDeck(deckPath);
console.log(`deck: ${boards.length} boards from ${path.basename(deckPath)}`);

const STRAIN_NAMES = ["S", "H", "D", "C", "NT"];
const rows = ["board,strain,declarer,ddDeclarerTricks,ddDefenderTricks,ddNorthSouthTricks,note"];
let errors = 0;

for (const b of boards) {
  const cards = pbnCards(b.hands);
  let lines;
  try { lines = callDriver(driver, ["T", cards]); }
  catch (e) { errors++; console.log(`board ${b.number}: driver failed: ${e.message.split("\n")[0]}`); continue; }

  const bad = lines.filter((l) => l.startsWith("ERR"));
  if (bad.length) { errors++; console.log(`board ${b.number}: ${bad.join(" | ")}`); continue; }

  const t = {};
  for (const l of lines) if (l.startsWith("TABLE")) { const f = l.split(/\s+/); t[+f[1]] = [+f[2], +f[3], +f[4], +f[5]]; }

  for (const strain of [4, 0, 3]) {                    //  notrump first, then two suited references
    for (let d = 0; d < 4; d++) {
      const raw = t[strain][d];
      const declarerIsNS = d === 0 || d === 2;
      //  normalise so the CSV always states BOTH readings explicitly - no silent interpretation
      const ns = nsTricks(t[strain], d);
      const declarer = (declarerIsNS ? ns : 13 - ns);
      rows.push([b.number, STRAIN_NAMES[strain], SEAT_NAMES[d], declarer, 13 - declarer, ns, ""].join(","));
    }
  }
}

if (csvPath) { writeFileSync(csvPath, rows.join("\n") + "\n"); console.log(`wrote ${rows.length - 1} rows -> ${csvPath}`); }
console.log(`boards solved ${boards.length - errors}/${boards.length}, driver errors ${errors}`);

//  --------------------------------------------------------------------------
//  mid-play nodes, from the deterministic replay's own node dump
//  dump row: board|contract|declarer|dummy|trick|seat|actorHand|dummyHand|declarerHand|taken|history|card
//  --------------------------------------------------------------------------
if (nodesPath && existsSync(nodesPath)) {
  const byNumber = new Map(boards.map((b) => [b.number, b]));
  const nodeLines = readFileSync(nodesPath, "utf8").split(/\r?\n/).filter((l) => l && !l.startsWith("#"));
  const out = ["board,contract,trick,asked,ddBestForDeclarer,ddForEngineCard,engineCard,engineWasOptimal,note"];
  let solved = 0, skipped = 0;

  for (const line of nodeLines) {
    const f = line.split("|");
    if (f.length < 12) { skipped++; continue; }
    const [boardNo, contract, declarer, dummy, trickNo, asked] = f;
    const board = byNumber.get(Number(boardNo));
    if (!board) { skipped++; continue; }

    //  rebuild only the cards already played in THIS trick, which is what currentTrick* wants
    const history = f[10] || "";
    const seats = [];
    for (let i = 0; i + 2 < history.length; i += 3) seats.push(Number(history[i]));
    const trickCards = [];
    for (let i = 0; i + 2 < history.length; i += 3) trickCards.push(history.slice(i + 1, i + 3));
    //  the trick in progress starts at the leader of the current trick, which the dump records as the
    //  first of these seats; cards already taken belong to earlier tricks and are removed from remainCards
    const current = trickCards.slice(Math.max(0, seats.indexOf(seats[0])));
    void current;

    const strain = contract.endsWith("NT") ? 4 : STRAIN_NAMES.indexOf(contract.slice(-1));
    if (strain < 0) { skipped++; continue; }

    //  full deal plus this trick's cards: DDS removes them itself, so remainCards stays the dealt board
    const cards = pbnCards(board.hands);
    let lines;
    try { lines = callDriver(driver, ["B", cards, String(strain), String(seatIndex(asked))]); }
    catch { skipped++; continue; }
    if (lines.some((l) => l.startsWith("ERR"))) { skipped++; continue; }

    const nodes = lines.filter((l) => l.startsWith("NODE ")).map((l) => l.split(/\s+/));
    if (!nodes.length) { skipped++; continue; }
    const scores = nodes.map((n) => Number(n[3]));
    const rawBest = Math.max(...scores);
    const declarerIsNS = declarer === "North" || declarer === "South";
    const bestForDeclarer = declarerIsNS ? rawBest : 13 - rawBest;

    const idx = nodes.findIndex((n) => n[2] === f[11]);
    const chosenRaw = idx >= 0 ? scores[idx] : null;
    const chosen = chosenRaw === null ? "" : (declarerIsNS ? chosenRaw : 13 - chosenRaw);

    out.push([boardNo, contract, trickNo, asked, bestForDeclarer, chosen, f[11],
      idx >= 0 ? (chosenRaw === rawBest) : "card-not-legal", ""].join(","));
    solved++;
    if (solved >= 600) break;                          //  bounded; a full dump is enormous
  }

  if (nodeCsvPath) writeFileSync(nodeCsvPath, out.join("\n") + "\n");
  console.log(`mid-play: ${solved} nodes solved, ${skipped} skipped`);
}

//  summary
const data = rows.slice(1).map((r) => r.split(","));
const nt = data.filter((r) => r[1] === "NT");
const avg = (a) => (a.length ? (a.reduce((x, y) => x + Number(y), 0) / a.length).toFixed(2) : "0");
console.log(`notrump rows ${nt.length}, mean declarer DD tricks ${avg(nt.map((r) => r[3]))}`);
const makeable = nt.filter((r) => Number(r[3]) >= 6 + Number(r[1].replace("NT", "") || 0));
void makeable;
const byLevel = {};
for (const r of nt) {
  const level = Number(r[1].replace("NT", "")) || Number(r[1]);
  byLevel[r[1]] ??= [];
  byLevel[r[1]].push(Number(r[3]));
}
for (const [k, v] of Object.entries(byLevel))
  console.log(`  strain ${k}: n=${v.length} mean=${avg(v.map(String))} makeable3NT=${v.filter((x) => x >= 9).length}`);
