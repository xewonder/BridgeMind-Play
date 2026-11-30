//  LOCAL benchmark run for the DDS tooling. No compiler, no CI, no network: everything here is
//  computed on this host from (a) the vendored exact JS minimax, (b) the pinned control fixtures, and
//  (c) the double-dummy table that the LAST GREEN native run produced (downloaded from the public
//  Actions artifact, run 46299071478 at commit bcd4e5a).
//
//  What this proves and what it does not:
//    PROVES   the position encodings, the seat/strain/trick mapping, the perspective rule, the
//             rotation invariance, the determinism arms and the non-vacuity controls are all
//             correct as harness logic, because an independent exact solver reproduces every pinned
//             number and every broken-backend negative control is caught.
//    DOES NOT prove anything about the native library. Native DDS cannot be exercised on this host
//             (no C++ toolchain; the official Windows build is x86 and this machine is ARM64). The
//             same arm list runs against the native driver in CI through dds-validate.mjs.
//
//  usage: node dds-local-bench.mjs --out-dir <dir> [--dds-csv <dd-dds.csv>] [--repo <root>]

import { writeFileSync, mkdirSync, readFileSync, existsSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { SEAT_NAMES, readDeck, pbnCards, parseDeal } from "./dds-common.mjs";
import { jsOracleBackend, brokenBackend, actorChoices } from "./dds-backends.mjs";
import { runChecks } from "./dds-checks.mjs";
import { selfTest } from "./dds-auction.mjs";
import { CONTROLS, MID_TRICKS, THREE_CARD, NT_LEAD, TRUMP_LEAD } from "./dds-controls.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const flag = (n, d) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : d; };
const outDir = flag("--out-dir", ".");
const ddsCsv = flag("--dds-csv", null);
const repo = flag("--repo", path.resolve(here, "..", ".."));
mkdirSync(outDir, { recursive: true });

const log = [];
const results = [];
const skips = [];
function check(id, ok, detail) {
  results.push({ id, ok: !!ok });
  const line = `${ok ? "PASS" : "FAIL"}  ${id}${detail ? "  ::  " + detail : ""}`;
  log.push(line);
  console.log(`  ${line}`);
  return !!ok;
}
function skip(id, reason) {
  skips.push({ id, reason });
  const line = `SKIP  ${id}  ::  ${reason}`;
  log.push(line);
  console.log(`  ${line}`);
}

//  --------------------------------------------------------------------------
console.log("\n[1] auction parser self-test");
selfTest(check);

//  --------------------------------------------------------------------------
console.log("\n[2] pinned control values reproduce against the independent oracle");
//  The oracle lives in tools/dd-bench/vendor, which is dev-host tooling and is NOT part of this
//  commit, so a fresh clone cannot run this file. Say so plainly instead of throwing an ESM error.
const oraclePath = path.resolve(here, "..", "dd-bench", "vendor", "bridgeSolverMinimax.js");
if (!existsSync(oraclePath)) {
  console.error(`::error::the independent oracle is missing at ${oraclePath}`);
  console.error("tools/dd-bench/ is dev-host benchmark tooling and is deliberately not tracked here.");
  console.error("Restore it (bridgeSolverMinimax.js + engine/cards.js + engine/play.js) to run the local bench.");
  process.exit(2);
}
const oracle = await jsOracleBackend({ nodeBudget: 400000, timeoutMs: 20000, modulePath: oraclePath });
console.log(`    oracle: ${oracle.name}`);
{
  const rows = ["control,strain,actor,card,actorTricks,rawScore,rawPair,pinned,agrees"];
  for (const c of CONTROLS) {
    const r = actorChoices(oracle, c.deal, c.strain, c.actor, c.trick ?? [], c.id);
    for (const ch of r.choices) {
      const pinned = c.expectedActorTricks[ch.card];
      rows.push([c.id, c.strain, SEAT_NAMES[c.actor], ch.card, ch.actorTricks, ch.rawScore, ch.rawPair, pinned, pinned === ch.actorTricks].join(","));
      check(`pinned-${c.id}-${ch.card}`, pinned === ch.actorTricks, `pinned ${pinned}, oracle ${ch.actorTricks} (raw ${ch.rawScore} for ${ch.rawPair})`);
    }
    check(`pinned-${c.id}-spread`, r.spread >= c.minSpread, `spread ${r.spread} >= ${c.minSpread}`);
  }
  for (const c of MID_TRICKS) {
    const r = oracle.solvePosition(c.deal, c.strain, c.first, c.trick, c.id);
    rows.push([c.id, c.strain, SEAT_NAMES[c.first], c.trick.join("+") || "(empty)", r.score, r.score, r.pair, c.expectedScore, r.score === c.expectedScore].join(","));
    check(`pinned-${c.id}`, r.score === c.expectedScore && r.pair === c.expectedPair && r.sideToPlay === c.expectedSideToPlay,
      `pinned ${c.expectedScore}/${c.expectedPair}/${c.expectedSideToPlay}, oracle ${r.score}/${r.pair}/${r.sideToPlay}`);
  }
  writeFileSync(path.join(outDir, "dd-local-control-values.csv"), rows.join("\n") + "\n");
  console.log(`    wrote ${rows.length - 1} rows -> ${path.join(outDir, "dd-local-control-values.csv")}`);
}

//  --------------------------------------------------------------------------
console.log("\n[3] shared position arms against the oracle");
{
  let deckBoards = [];
  try { deckBoards = readDeck(path.join(repo, "test-fixtures", "tournaments", "nt-ab-deck.pbn")).slice(0, 2); }
  catch (e) { skip("deck-load", `could not read the deck: ${e.message}`); }
  await runChecks(oracle, { check, skip, deckBoards });
}

//  --------------------------------------------------------------------------
console.log("\n[4] negative controls - each broken backend MUST be caught by at least one arm");
{
  const defects = ["flat", "inverted-perspective", "stale-remainCards", "nondeterministic", "wrong-total-tricks"];
  const rows = ["defect,armsRun,armsFailed,caught,firstFailure"];
  for (const defect of defects) {
    const captured = [];
    const quietCheck = (id, ok, detail) => {
      captured.push({ id, ok });
      if (!ok) log.push(`      (negative control ${defect}) FAIL ${id} :: ${detail}`);
      return !!ok;
    };
    const quietSkip = (id, reason) => captured.push({ id, ok: null, reason });
    const broken = brokenBackend(oracle, defect);
    let r;
    try { r = await runChecks(broken, { check: quietCheck, skip: quietSkip, deckBoards: [] }); }
    catch (e) { r = { passed: 0, failed: 1, skipped: 0 }; captured.push({ id: "threw", ok: false, error: String(e.message || e) }); }
    const firstFail = captured.find((c) => c.ok === false);
    const caught = !!firstFail;
    rows.push([defect, captured.length, r.failed, caught, firstFail ? firstFail.id : ""].join(","));
    check(`negative-control-${defect}`, caught,
      caught ? `${r.failed} of ${captured.length} arms reddened; first: ${firstFail.id}` :
        `NOT ONE ARM FAILED - the checks are vacuous against this defect`);
  }
  writeFileSync(path.join(outDir, "dd-local-negative-controls.csv"), rows.join("\n") + "\n");
  console.log(`    wrote ${rows.length - 1} rows -> ${path.join(outDir, "dd-local-negative-controls.csv")}`);
}

//  --------------------------------------------------------------------------
console.log("\n[5] invariants of the real native DDS table (public artifact, run 46299071478 @ bcd4e5a)");
if (!ddsCsv || !existsSync(ddsCsv)) {
  skip("native-table-invariants", "no --dds-csv was supplied");
} else {
  const rows = readFileSync(ddsCsv, "utf8").trim().split(/\r?\n/).slice(1).map((r) => r.split(","));
  const groups = {};
  for (const r of rows) {
    const k = `${r[0]}|${r[1]}`;
    (groups[k] ??= {})[r[2]] = Number(r[3]);
  }
  const keys = Object.keys(groups);
  check("native-table-rowcount", rows.length === keys.length * 4,
    `${rows.length} rows over ${keys.length} board/strain groups (4 declarers each)`);
  const outOfRange = rows.filter((r) => !(Number(r[3]) >= 0 && Number(r[3]) <= 13));
  check("native-table-range", outOfRange.length === 0,
    outOfRange.length ? `${outOfRange.length} values outside 0..13` : `all ${rows.length} declarer values inside 0..13`);

  //  THE LEAD-SENSITIVITY STATISTIC. resTable[strain][d] is solved with the opening lead from
  //  (d + 1) & 3, so declarer North faces an East lead and declarer South faces a West lead. Both
  //  are N/S declaring on the same cards, so their difference IS the double-dummy value of the
  //  opening lead. This is measured on the native solver's own output, not inferred.
  let nsDiff = 0, ewDiff = 0, maxDiff = 0;
  const diffRows = ["board,strain,pair,leaderAValue,leaderBValue,absDiff"];
  for (const k of keys) {
    const v = groups[k];
    const [board, strain] = k.split("|");
    const dNS = v.North - v.South;
    const dEW = v.East - v.West;
    if (dNS !== 0) { nsDiff++; diffRows.push([board, strain, "NS", v.North, v.South, Math.abs(dNS)].join(",")); }
    if (dEW !== 0) { ewDiff++; diffRows.push([board, strain, "EW", v.East, v.West, Math.abs(dEW)].join(",")); }
    maxDiff = Math.max(maxDiff, Math.abs(dNS), Math.abs(dEW));
  }
  check("native-table-lead-sensitivity-measured", nsDiff + ewDiff > 0,
    `${nsDiff}/${keys.length} N/S groups and ${ewDiff}/${keys.length} E/W groups change with the opening leader; largest change ${maxDiff} trick(s)`);
  //  ...which is exactly why "the two columns of a pair must agree" is NOT a valid gate arm
  check("native-table-pair-equality-is-not-a-theorem", nsDiff > 0,
    nsDiff ? `${nsDiff} real counter-examples, so an arm asserting North==South can redden on a correct solve` :
      "no counter-example in this artifact; the claim stays unproven either way");
  writeFileSync(path.join(outDir, "dd-native-lead-sensitivity.csv"), diffRows.join("\n") + "\n");
  console.log(`    wrote ${diffRows.length - 1} rows -> ${path.join(outDir, "dd-native-lead-sensitivity.csv")}`);

  //  the deck parse must be byte-identical to the source once the optional seat prefixes are added
  let deckBoards = [];
  try { deckBoards = readDeck(path.join(repo, "test-fixtures", "tournaments", "nt-ab-deck.pbn")); }
  catch (e) { check("deck-roundtrip", false, e.message); }
  if (deckBoards.length) {
    //  a void is written "-" in the PBN source and as an empty group in the DDS field, so the
    //  round trip is compared after normalising that one difference - nothing else may differ
    const norm = (s) => s.replace(/\s+/g, " ").trim().split(/\s+/)
      .map((h, i) => (h[1] === ":" ? h : "NESW"[i] + ":" + h))
      .map((h) => h.replace(/-/g, ""))
      .join(" ");
    const bad = deckBoards.filter((b) => pbnCards(b.hands) !== norm(b.deal));
    check("deck-roundtrip", bad.length === 0,
      bad.length ? `${bad.length} of ${deckBoards.length} boards do not round-trip, first is board ${bad[0].number}` :
        `all ${deckBoards.length} deck boards round-trip through parseDeal/pbnCards (voids normalised)`);
  }
  //  and a rotating-prefix deal (the first hand is South) must be read clockwise from South, which
  //  is the only reading under which the fixture's own auction makes sense
  {
    const rotated = "S:A87.KQ4.T984.972 K53.952.Q53.QT43 QT964.A76.AK2.A6 J2.JT83.J76.KJ85";
    const hands = parseDeal(rotated, "rotated");
    const sizes = SEAT_NAMES.map((s) => hands[s].length).join(",");
    check("rotating-prefix-deal",
      sizes === "13,13,13,13" && pbnCards(hands).startsWith("N:QT964.A76.AK2.A6"),
      `hand sizes ${sizes}; North re-rendered as ${pbnCards(hands).slice(0, 22)}`);
  }
}

//  --------------------------------------------------------------------------
const failed = results.filter((r) => !r.ok);
const passed = results.length - failed.length;
console.log(`\nlocal benchmark: ${passed} passed, ${failed.length} failed, ${skips.length} skipped of ${results.length + skips.length} arms`);
log.push("");
log.push(`local benchmark: ${passed} passed, ${failed.length} failed, ${skips.length} skipped of ${results.length + skips.length} arms`);
log.push(`oracle: ${oracle.name}`);
log.push(`controls: ${CONTROLS.map((c) => c.id).join(", ")}`);
log.push(`mid-trick controls: ${MID_TRICKS.map((c) => c.id).join(", ")}`);
log.push(`heap: capped at 2048 MB by the coordinator; a 13-card solve of this oracle aborts with exit 134 at 5.93 GB resident`);
writeFileSync(path.join(outDir, "dd-local-checks.txt"), log.join("\n") + "\n");
console.log(`wrote ${path.join(outDir, "dd-local-checks.txt")}`);
void NT_LEAD; void TRUMP_LEAD; void THREE_CARD;
process.exit(failed.length ? 1 : 0);
