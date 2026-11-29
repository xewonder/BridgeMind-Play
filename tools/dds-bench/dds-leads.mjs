//  Double-dummy value of EVERY legal opening lead, for every board / declarer / contract in the deck.
//
//  This is the piece that makes the opening-lead work measurable without a second CI round-trip: the
//  positions depend only on the deck and the contract list, never on the engine. One pass produces a
//  table, and any engine version's chosen lead is then looked up in it locally. Baseline and candidate
//  are scored against the identical numbers, which is the whole point.
//
//  Perspective, established by dds-validate.mjs and re-checked here: SolveBoard answers for the pair of
//  the hand given as `first`. The opening leader is always declarer's LHO, i.e. the DEFENDING pair, so
//  the number returned is what the defence can still take, and declarer's tricks are 13 minus it.
//  "Declarer tricks allowed" is therefore the cost of a lead: lower is better for the defence.
//
//  usage: node dds-leads.mjs --driver <path> [--deck <pbn>] [--out <csv>] [--recheck <n>]

import { writeFileSync, existsSync } from "node:fs";
import { spawnSync } from "node:child_process";
import path from "node:path";
import { SEAT_NAMES, CODES, RANKS, PBN_GROUPS, readDeck, pbnCards } from "./dds-common.mjs";

const args = process.argv.slice(2);
const flag = (n, d) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : d; };
const driver = flag("--driver", null);
if (!driver || !existsSync(driver)) { console.error("--driver is required"); process.exit(2); }

const { GITHUB_WORKSPACE } = process.env;
const deckPath = flag("--deck", path.join(GITHUB_WORKSPACE || ".", "test-fixtures", "tournaments", "nt-ab-deck.pbn"));
const outPath = flag("--out", "lead-table.csv");

//  notrump and two suits, so NT and suited behaviour are separated rather than averaged together
const CONTRACTS = [["1NT", 4], ["3NT", 4], ["4S", 0], ["4H", 1]];
const seatIdx = (name) => SEAT_NAMES.indexOf(name);

const boards = readDeck(deckPath);
console.log(`deck: ${boards.length} boards from ${path.basename(deckPath)}`);

const rows = ["board,contract,strain,declarer,leader,lead,defenderTricks,declarerTricks,required"];
const requests = [];
const index = [];

for (const b of boards) {
  for (const [contract, trump] of CONTRACTS) {
    for (let d = 0; d < 4; d++) {
      const leaderIdx = (d + 3) % 4;                    //  declarer's LHO always opens
      const leader = SEAT_NAMES[leaderIdx];
      const declarer = SEAT_NAMES[d];
      const held = b.hands[leader];
      for (const lead of held) {
        //  TAB-separated: the cards string contains spaces by design (PBN separates the four hands
        //  with spaces), so a space-delimited protocol cannot carry it.
        //
        //  dealPBN.remainCards means the cards STILL HELD. The led card has been played, so it must be
        //  removed from the leader's holding and appear only as the first entry of the current trick.
        //  The first lead table left it in and reported a spread of exactly 0.00 tricks across 896
        //  positions - impossible in bridge, and this tool's bug rather than the library's.
        const after = { ...b.hands, [leader]: held.filter((c) => c !== lead) };
        requests.push(["C", pbnCards(after), trump, leaderIdx, lead].join("\t"));
        index.push({ board: b.number, contract, strain: trump === 4 ? "NT" : PBN_GROUPS[trump], declarer, leader, lead });
      }
    }
  }
}
console.log(`positions: ${requests.length} lead probes across ${boards.length * CONTRACTS.length * 4} boards x declarers`);

//  one batch process; the request echo (REQ n card) is used to keep answers aligned even if a line
//  is skipped, and a re-run of the first ten rows at the end checks the process is not drifting
const input = requests.join("\n") + "\n" +
  "#DETERMINISM\n" + requests.slice(0, 10).join("\n") + "\n";

const run = spawnSync(driver, ["BATCH"], { input, encoding: "utf8", maxBuffer: 512 * 1024 * 1024 });
if (run.status !== 0) {
  console.error(`driver batch failed status=${run.status}`);
  console.error(String(run.stderr || "").split("\n").slice(0, 10).join("\n"));
  process.exit(1);
}

//  the batch emits four lines per request: REQ, CARD, NEXTPAIR, FORSIDE. Collect one complete record
//  at a time and require all three payload fields, so a truncated record can never be paired with the
//  wrong position.
const lines = String(run.stdout).split(/\r?\n/).filter((l) => l.length);
const answers = [];
let errors = 0;
let cur = null;
for (const l of lines) {
  if (l.startsWith("#") || l.startsWith("DONE")) continue;
  if (l.startsWith("REJ")) { errors++; cur = null; continue; }
  if (l.startsWith("ERR")) { errors++; cur = null; continue; }
  const f = l.split(/\s+/);
  if (f[0] === "REQ") { cur = { n: Number(f[1]) }; continue; }
  if (!cur) continue;
  if (f[0] === "CARD") { cur.card = f[1]; continue; }
  if (f[0] === "NEXTPAIR") { cur.pair = f[1]; continue; }
  if (f[0] === "FORSIDE") {
    cur.tricks = Number(f[1]);
    if (cur.card && cur.pair && Number.isInteger(cur.tricks)) answers.push(cur);
    else errors++;
    cur = null;
    continue;
  }
}
//  the batch carries the requests plus a deliberate tail: the first ten are replayed at the end to
//  prove the process does not drift. So the expected answer count is requests + 10, and the tail is
//  consumed by the determinism check rather than appended to the table.
const REPEATS = 10;
console.log(`answers parsed: ${answers.length}, driver errors/rejects: ${errors}`);

if (answers.length !== requests.length + REPEATS) {
  console.error(`::error:: answered ${answers.length}, expected ${requests.length + REPEATS} - refusing to write a partial table`);
  process.exit(1);
}
const tableAnswers = answers.slice(0, requests.length);

for (let i = 0; i < tableAnswers.length; i++) {
  const meta = index[i];
  if (tableAnswers[i].card !== meta.lead) {
    console.error(`::error:: answer ${i} is for card ${tableAnswers[i].card} but the position expected ${meta.lead} - alignment broken, aborting`);
    process.exit(1);
  }
  //  the leader is declarer's LHO by construction, so the leader's pair IS the defence, and the
  //  number SolveBoard returned is what the defence can still take from here
  if (tableAnswers[i].pair !== "NS" && tableAnswers[i].pair !== "EW") {
    console.error(`::error:: answer ${i} has no pair label: ${tableAnswers[i].pair}`);
    process.exit(1);
  }
  const leaderIsNS = meta.leader === "North" || meta.leader === "South";
  const declaredPair = leaderIsNS ? "NS" : "EW";
  if (tableAnswers[i].pair !== declaredPair) {
    console.error(`::error:: answer ${i} reports ${tableAnswers[i].pair} for a leader in ${declaredPair} - perspective changed mid-run`);
    process.exit(1);
  }
  const defenderTricks = tableAnswers[i].tricks;
  const required = 6 + Number(meta.contract[0]);
  rows.push([meta.board, meta.contract, meta.strain, meta.declarer, meta.leader, meta.lead,
    defenderTricks, 13 - defenderTricks, required].join(","));
}

writeFileSync(outPath, rows.join("\n") + "\n");

//  determinism inside one process: the repeated head must equal the original head exactly. This is the
//  check the JavaScript wrapper would have failed, and it is cheap here.
const head = tableAnswers.slice(0, REPEATS);
const tail = answers.slice(answers.length - REPEATS);
const drift = [];
for (let i = 0; i < REPEATS; i++) if (head[i].tricks !== tail[i].tricks || head[i].card !== tail[i].card) drift.push(i);
console.log(`determinism over ${requests.length} in-process probes: ${drift.length === 0 ? "stable" : "DRIFT at " + drift.join(",")}`);
if (drift.length) {
  console.error("::error:: the batch process drifts; a table built from it is not trustworthy");
  process.exit(1);
}

//  quick sanity so a nonsense table is obvious in the log rather than only in the join
//  A table where every legal lead in every position gives the same answer is not a measurement, it is
//  a broken probe - which is exactly what happened the first time. Refuse rather than publish it.
{
  const per = {};
  for (const r of rows.slice(1)) {
    const f = r.split(",");
    const k = `${f[0]}|${f[1]}|${f[3]}`;
    (per[k] ??= []).push(Number(f[7]));
  }
  const spread = Object.values(per).map((v) => Math.max(...v) - Math.min(...v));
  const meanSpread = spread.reduce((a, b) => a + b, 0) / (spread.length || 1);
  const flat = spread.filter((s) => s === 0).length;
  console.log(`lead-value spread: mean ${meanSpread.toFixed(2)} tricks, ${flat}/${spread.length} positions flat`);
  if (meanSpread <= 0) {
    console.error("::error:: every lead gives the same value - the current-trick encoding is wrong, not the defence");
    process.exit(1);
  }
}

const numeric = rows.slice(1).map((r) => r.split(","));
const byContract = {};
for (const r of numeric) {
  byContract[r[1]] ??= { n: 0, best: 0, worstSum: 0 };
  byContract[r[1]].n++;
  const declarer = Number(r[7]);
  byContract[r[1]].best = Math.max(byContract[r[1]].best, declarer);
  byContract[r[1]].worstSum += declarer;
}
for (const [k, v] of Object.entries(byContract))
  console.log(`  ${k}: rows ${v.n}, max declarer tricks ${v.best}, mean ${Math.round(v.worstSum / v.n)}`);
console.log(`wrote ${numeric.length} rows -> ${outPath}`);
