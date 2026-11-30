//  Validation gate for the native DDS driver. NO double-dummy number may be quoted until this is
//  green.
//
//  It deliberately does not assume the one thing that silently destroyed the previous tooling: whose
//  tricks a reported number counts. That mapping is DERIVED here from two layouts whose true trick
//  totals are known from the card placement alone, and written to perspective.json, which
//  dds-bench.mjs refuses to run without. The first CI run showed exactly why: a row of 0,13,0,0 for a
//  deal where one pair holds a solid thirteen-card suit is only interpretable once you know which
//  pair the columns describe, and guessing it is how a wrong solver looks confident.
//
//  usage: node dds-validate.mjs --driver <path> [--out validation.txt] [--perspective perspective.json]

import { writeFileSync, existsSync, readFileSync } from "node:fs";
import path from "node:path";
import {
  SEAT_NAMES, CODES, RANKS, PBN_GROUPS, pbnCards, assertLegalDeal, callDriver, seatIndex, readDeck,
} from "./dds-common.mjs";

const args = process.argv.slice(2);
const flag = (n) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : null; };
const driver = flag("--driver");
const outFile = flag("--out");
const perspFile = flag("--perspective");
if (!driver || !existsSync(driver)) { console.error(`--driver must be the built native driver, got "${driver}"`); process.exit(2); }

const results = [];
const log = [];
const skips = [];
function check(label, ok, detail) {
  results.push({ label, ok: !!ok });
  log.push(`${ok ? "PASS" : "FAIL"}  ${label}${detail ? "  ::  " + detail : ""}`);
  console.log(`  ${ok ? "PASS" : "FAIL"}  ${label}${detail ? "   " + detail : ""}`);
  return !!ok;
}
//  A skipped arm is printed and counted separately. It is never a pass, and the coverage line at the
//  end states how many arms actually ran, so a gate that quietly stopped checking something is
//  visible in the artifact rather than hiding behind a green total.
function skipArm(label, reason) {
  skips.push({ label, reason });
  log.push(`SKIP  ${label}  ::  ${reason}`);
  console.log(`  SKIP  ${label}   ${reason}`);
}

//  N and S given explicitly, E and W filled with everything left over, in deterministic order, so a
//  mistyped control can never quietly benchmark a different board
function build(north, south, label) {
  if (north.length !== 13 || south.length !== 13)
    throw new Error(`${label}: north=${north.length} south=${south.length}, both must be 13`);
  const used = new Set([...north, ...south]);
  if (used.size !== 26) throw new Error(`${label}: north and south overlap`);
  const rest = [];
  for (const s of PBN_GROUPS) for (const r of RANKS) if (!used.has(r + s)) rest.push(r + s);
  if (rest.length !== 26) throw new Error(`${label}: ${rest.length} cards left for the defenders`);
  return assertLegalDeal({ North: north, East: rest.slice(0, 13), South: south, West: rest.slice(13) }, label);
}

function table(hands) {
  const lines = callDriver(driver, ["T", pbnCards(hands)]);
  const errs = lines.filter((l) => l.startsWith("ERR"));
  if (errs.length) throw new Error(errs.join(" | "));
  const t = {};
  for (const l of lines) if (l.startsWith("TABLE")) { const f = l.split(/\s+/); t[+f[1]] = [+f[2], +f[3], +f[4], +f[5]]; }
  return t;
}

function rotate(hands, k) {
  const out = {};
  for (let i = 0; i < 4; i++) out[SEAT_NAMES[i]] = hands[SEAT_NAMES[((i - k) % 4 + 4) % 4]];
  return out;
}

//  --------------------------------------------------------------------------
//  control 1: North holds a solid thirteen-card spade suit, South only the lowest
//  side cards. In notrump the declaring pair must take all thirteen tricks.
//  --------------------------------------------------------------------------
console.log("[forced controls - used to derive the column meaning]");

const solid = build(
  [...RANKS].reverse().map((r) => r + "S"),
  ["2H", "3H", "4H", "5H", "6H", "7H", "2D", "3D", "4D", "5D", "6D", "7D", "2C"],
  "solid spades");

const aces = build(
  ["AS", "2S", "3S", "4S", "2H", "3H", "4H", "2D", "3D", "4D", "2C", "3C", "4C"],
  ["AH", "AD", "AC", "5S", "6S", "7S", "5H", "6H", "5D", "6D", "5C", "6C", "7C"],
  "aces only");

const tSolid = table(solid);
const tAces = table(aces);
console.log(`  solid-spades NT row: ${tSolid[4].join(",")}`);
console.log(`  aces-only     NT row: ${tAces[4].join(",")}`);

check("five strains returned", [0, 1, 2, 3, 4].every((s) => Array.isArray(tSolid[s]) && tSolid[s].length === 4), "");
check("every entry is a legal trick count",
  [...tSolid[4], ...tAces[4]].every((v) => Number.isInteger(v) && v >= 0 && v <= 13), "");

//  WORKSPACE, not a relative guess: on CI the script runs from the repository root, while locally it
//  runs from tools/dds-bench, and the first CI run proved a relative "..",".." resolves outside the
//  checkout entirely (it looked for /home/runner/work/TestBots/...).
function findRepoRoot() {
  const candidates = [
    process.env.GITHUB_WORKSPACE,
    process.cwd(),
    path.resolve(process.cwd(), "..", ".."),
    path.resolve(process.cwd(), ".."),
  ].filter(Boolean);
  for (const c of candidates) {
    if (existsSync(path.join(c, "test-fixtures", "tournaments", "nt-ab-deck.pbn"))) return c;
  }
  throw new Error(`could not locate the repository root from ${candidates.join(" | ")}`);
}
const repo = findRepoRoot();

//  DERIVE the meaning of every declarer column from the aces-only control alone. That deal has no
//  voids and returns a clean [4,9,4,9]: the only reading consistent with it is that a column counts
//  the tricks of the pair belonging to THAT declarer. Using the void-heavy suit control to derive this
//  was a mistake - its NT row cannot be attributed to either pair at all, which is reported below as
//  a real finding rather than papered over.
const mapping = [];
let derivable = true;
for (let i = 0; i < 4; i++) {
  const v = tAces[4][i];
  const declarerIsNS = i === 0 || i === 2;
  if (declarerIsNS && v === 4) mapping[i] = "NS";
  else if (!declarerIsNS && v === 9) mapping[i] = "EW";
  else { mapping[i] = `unknown(${v})`; derivable = false; }
}
check("every declarer column is attributable to a pair", derivable,
  `aces-only NT row ${tAces[4].join(",")} -> columns ${mapping.join(",")}`);

//  the void-heavy suit control is kept as a FINDING, not a gate. Its premise was wrong: thirteen
//  cards in one suit are only thirteen tricks if the hand that holds them can keep the lead, and in
//  notrump the declarer's side must follow suit, so the long hand's winners are spent as discards.
//  The solver reported exactly that. A "forced" layout that a real solver contradicts is a bad
//  control, so it is recorded rather than used.
console.log(`  FINDING the solid-spades NT row is ${tSolid[4].join(",")}: a thirteen-card suit held by`);
console.log(`          one hand is NOT thirteen tricks without entries. This validates that the library`);
console.log(`          models communication rather than counting cards, which is what the planner needs.`);

if (perspFile && derivable) {
  writeFileSync(perspFile, JSON.stringify({
    derivedAt: "dds-validate.mjs",
    driver,
    declarerOrder: SEAT_NAMES,
    strainOrder: ["S", "H", "D", "C", "NT"],
    //  mapping[i] says which PAIR the value at resTable[strain][i] counts
    columnPair: mapping,
    evidence: { solidSpadesNT: tSolid[4], acesOnlyNT: tAces[4] },
  }, null, 2) + "\n");
  console.log(`  wrote ${perspFile}`);
}

//  --------------------------------------------------------------------------
console.log("[recorded fixtures]");
function fixtureSeats(file) {
  const src = readFileSync(path.join(repo, "TestBots", "Bridge", file), "utf8");
  const o = {};
  for (const name of SEAT_NAMES) {
    const m = new RegExp(`"${name}",\\s*new\\[\\]\\s*\\{([^}]*)\\}`).exec(src);
    if (!m) throw new Error(`${file}: ${name} missing`);
    o[name] = [...m[1].matchAll(/"([2-9TJQKA])([CDHS])"/g)].map((x) => `${x[1]}${x[2]}`);
  }
  return assertLegalDeal(o, file);
}
const nsAt = (row, declarerIdx) => mapping[declarerIdx] === "NS" ? row[declarerIdx] : 13 - row[declarerIdx];
const board220 = fixtureSeats("Board220.cs");

{
  const d220 = board220;
  const t = table(d220);
  const nsNorth = nsAt(t[0], 0);
  //  The committed Board220Oracle root records E/W = 8, but it was taken with NORTH PLAYING FIRST
  //  from a node list, whereas CalcDDtable assumes the opening lead comes from the declarer's LHO.
  //  Those are different positions and can legitimately differ by a trick, so this is reported and
  //  not gated on; the gate below is the part that must hold under either framing.
  console.log(`  NOTE  board 220 spades raw row ${t[0].join(",")} -> N/S ${nsNorth}; ` +
    `Board220Oracle root recorded E/W 8 under a different opening-lead framing`);
  //  The committed Board220Oracle root is "Trick 1, North to play, Best = 8" for E/W. That is a
  //  SOLVE-BOARD position, not a CalcDDtable one: the table assumes the opening lead comes from
  //  declarer's LHO, whereas the oracle node has North on lead. Asking SolveBoard the same question
  //  the oracle asked - North leads, spades are trump - gives N/S 13-8 = 5. That is the comparison
  //  that actually tests the same position, and it is the strongest check here because the number was
  //  recorded months ago from an independent solver.
  const northLeads = callDriver(driver, ["B", pbnCards(d220), "0", "0"]);
  const northBest = northLeads.find((l) => l.startsWith("BEST "));
  const northPair = northLeads.find((l) => l.startsWith("SIDE "));
  const nsFromNorthLead = northBest ? Number(northBest.split(/\s+/)[1]) : null;
  check("board 220, North leading spades: N/S match the oracle's 13-8",
    northPair?.split(/\s+/)[1] === "NS" && nsFromNorthLead === 5,
    `pair ${northPair}, N/S ${nsFromNorthLead}; Board220Oracle root Best=8 for E/W`);
  //  REPLACED ARM. This used to assert t[0][0] === t[0][2] && t[0][1] === t[0][3] ("North and South
  //  declaring should give the same pair value"). That is NOT a theorem: resTable[strain][d] is
  //  solved with the opening lead from lho[d], so declarer North faces an East lead while declarer
  //  South faces a West lead. Measured on the real native table from run 46299071478 (672 rows):
  //  11 of 168 board/strain groups have North != South, so the old arm could redden on a perfectly
  //  correct solve. The valid relation, taken from src/CalcTables.cpp CalcSingleCommon/CalcDDtable
  //  (resTable[strain][rho[k]] = 13 - score(first = k), rho[k] = (k + 3) & 3), is the one asserted
  //  here: the table must agree with a direct SolveBoard made with the lead from lho[d].
  {
    const bad = [];
    for (let d = 0; d < 4; d++) {
      const leader = (d + 1) & 3;
      const lines = callDriver(driver, ["B", pbnCards(d220), "0", String(leader)]);
      const best = lines.find((l) => l.startsWith("BEST "));
      if (!best) { bad.push(`${SEAT_NAMES[d]}: no answer (${lines.join(" | ").slice(0, 80)})`); continue; }
      const defence = Number(best.split(/\s+/)[1]);
      if (t[0][d] !== 13 - defence)
        bad.push(`${SEAT_NAMES[d]}: table ${t[0][d]} vs 13 - solve(first=${SEAT_NAMES[leader]}) ${defence}`);
    }
    check("board 220 spades: every declarer column equals 13 - the solve made with its own opening leader",
      bad.length === 0, bad.length ? bad.join("; ") : "all four declarers agree with the direct solve");
  }

  //  the per-card enumeration the earlier draft expected does not exist in this API: SolveBoard
  //  returns at most three solutions. The node checks below use the documented single-best form.
}

{
  const d556 = fixtureSeats("Board556.cs");
  const t = table(d556);
  const bestNs = Math.max(nsAt(t[0], 0), nsAt(t[0], 2));
  check("board 556, spades: DD is not below the 9 tricks the replay actually produced", bestNs >= 9,
    `raw row ${t[0].join(",")} -> best N/S ${bestNs}`);
}

//  board 4 comes straight from the committed deck file, so the layout cannot drift from the one the
//  engine actually played
{
  const deckPath = path.join(repo, "test-fixtures", "tournaments", "nt-ab-deck.pbn");
  const boards = readDeck(deckPath);
  const b4 = boards.find((b) => b.number === 4);
  check("board 4 is present in the committed deck", !!b4, `deck has ${boards.length} boards`);
  if (b4) {
    const t = table(b4.hands);
    const nsN = nsAt(t[4], 0), nsS = nsAt(t[4], 2);
    check("board 4 notrump is not below the 9 tricks the engine actually took",
      Math.max(nsN, nsS) >= 9,
      `raw NT row ${t[4].join(",")} -> N/S ${nsN}/${nsS}; the old wrapper answered 4 here`);
  }
}

//  --------------------------------------------------------------------------
console.log("[four-seat rotation invariance]");
{
  const base = nsAt(table(solid)[4], 0);
  for (let k = 1; k <= 3; k++) {
    const r = table(rotate(solid, k))[4];
    //  rotating by k seats moves the spades to a different pair when k is odd and keeps them within
    //  the same pair when k is even, so the N/S value must survive an even turn exactly
    const ns = nsAt(r, 0);
    check(`rotation by ${k} stays inside 0..13 and is coherent`, Number.isInteger(ns) && ns >= 0 && ns <= 13,
      `row ${r.join(",")}`);
    if (k === 2) check("rotating by two seats preserves the N/S result", ns === base, `${base} vs ${ns}`);
  }
}

//  --------------------------------------------------------------------------
console.log("[reduced-hand and mid-trick positions]");
{
  const cards = pbnCards(board220);
  //  tokens are RANK-then-SUIT, which is what the driver's parser wants; the first CI run sent "S2"
  //  and the driver correctly rejected it

  //  the upstream documentation fixes two things the earlier drafts got wrong: solutions must not
  //  exceed 3, and target -1 with solutions 1 means "maximum tricks for the SIDE TO PLAY" - the pair
  //  containing `first`, not the declarer of the contract. Every check below uses that definition.
  const ask = (first, extra = []) => callDriver(driver, ["B", cards, "0", String(first), ...extra]);
  const bestFor = (lines) => {
    const b = lines.find((l) => l.startsWith("BEST "));
    const p = lines.find((l) => l.startsWith("SIDE "));
    return b ? { tricks: Number(b.split(/\s+/)[1]), card: b.split(/\s+/)[2], pair: p?.split(/\s+/)[1] } : null;
  };

  const northOpens = bestFor(ask(0));
  const southOpens = bestFor(ask(2));
  check("SolveBoard answers for the side to play", northOpens?.pair === "NS" && southOpens?.pair === "NS",
    `North-first pair ${northOpens?.pair}, South-first pair ${southOpens?.pair}`);
  check("a card is named with the answer", !!northOpens?.card && /^[2-9TJQKA][SHDC]$/.test(northOpens.card),
    `opening best card ${northOpens?.card}`);
  check("the same position solved twice is identical",
    JSON.stringify(ask(0)) === JSON.stringify(ask(0)), "");

  //  a card played must move the answer: after North leads, the side to play is East, so the label
  //  the driver prints must be E/W. This arm used to assert only that an answer came back, which let
  //  it pass while the driver still labelled the position with pair(first) - i.e. while every
  //  mid-trick number in the table carried the wrong side's name.
  const led = northOpens.card;
  const afterLead = bestFor(ask(0, [led]));
  check("after one card the reply is reported for the opposing side",
    afterLead?.pair === "EW",
    `after leading ${led}: ${JSON.stringify(afterLead)} - North's successor is East, so the answer is E/W's`);

  //  the same position with East on lead must be answered for E/W, and the two figures must be
  //  consistent: whoever leads, the maximum for the leading pair plus the maximum for the other pair
  //  cannot exceed thirteen tricks between them on one board
  const eastOpens = bestFor(ask(1));
  check("an opposing lead is reported for the opposing pair",
    eastOpens?.pair === "EW", `East-first pair ${eastOpens?.pair}`);
  check("a named card, not just a number, comes back for each perspective",
    !!northOpens?.card && !!eastOpens?.card,
    `North-first ${northOpens?.card}, East-first ${eastOpens?.card}`);

  const noErrors = [ask(0), ask(2), ask(0, [led])].flat().filter((l) => l.startsWith("ERR"));
  check("no driver error on any mid-play request", noErrors.length === 0, noErrors.join(" | ").slice(0, 200));

  //  the full-board table and a fresh solve of the same position must not disagree
  const t220 = table(board220);
  check("repeated full-board calls are identical",
    JSON.stringify(t220) === JSON.stringify(table(board220)), "");
}

//  --------------------------------------------------------------------------
//  Shared position arms. The SAME list runs locally against an independent exact oracle
//  (node dds-local-bench.mjs), so an arm that passes here has already been shown to be capable of
//  failing: dds-local-bench.mjs runs every one of them against five deliberately broken backends and
//  requires each defect to be caught.
console.log("[shared position arms - controls, rotation, determinism, encoding]");
{
  const { nativeBackend } = await import("./dds-backends.mjs");
  const { runChecks } = await import("./dds-checks.mjs");
  const deckForChecks = readDeck(path.join(repo, "test-fixtures", "tournaments", "nt-ab-deck.pbn")).slice(0, 2);
  await runChecks(nativeBackend({ driver }), { check, skip: skipArm, deckBoards: deckForChecks });
}

const failed = results.filter((r) => !r.ok);
const summary = `validation: ${results.length - failed.length} passed, ${failed.length} failed, ` +
  `${skips.length} skipped of ${results.length + skips.length} arms (a skipped arm is not a pass)`;
log.push("");
log.push(summary);
if (outFile) writeFileSync(outFile, log.join("\n") + "\n");
console.log(`\n${summary}`);
if (failed.length) {
  console.log("DD output is NOT usable until these are resolved:");
  failed.forEach((f) => console.log(`  - ${f.label}`));
  process.exit(1);
}
if (!derivable) { console.log("perspective could not be derived; refusing to bless any number"); process.exit(1); }
console.log("the native driver is validated; DD numbers may now be quoted, with the column meaning recorded");
