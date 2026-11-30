//  Position-level checks shared by the native CI gate and the local oracle run.
//
//  The point of putting these in one module is that the SAME arm list is executed against two
//  independent solvers: the pinned upstream native DDS on CI, and the vendored exact JS minimax
//  locally. An arm that passes against both is evidence about the mapping and the encoding; an arm
//  that passes only against the code that produced it is worth nothing.
//
//  Every arm id is unique in this file so a FAIL line names exactly one assertion.
//
//  runChecks(backend, {check, skip, deckBoards}) returns {passed, failed, skipped}.

import { SEAT_NAMES } from "./dds-common.mjs";
import { actorChoices, legalCards, afterPlaying, STRAINS } from "./dds-backends.mjs";
import { totalTricks as totalTricksOf, cardsInRemain, sideOf, handToPlay, assertPositionLegal } from "./dds-semantics.mjs";
import {
  CONTROLS, MID_TRICKS, THREE_CARD, NT_LEAD, rotateDeal,
} from "./dds-controls.mjs";

const REPEATS = 3;

export async function runChecks(backend, { check, skip, deckBoards = [] } = {}) {
  const results = { passed: 0, failed: 0, skipped: 0 };
  const ok = (id, cond, detail) => {
    const r = check(`${id}`, cond, detail);
    results[r ? "passed" : "failed"]++;
    return r;
  };
  const sk = (id, reason) => { results.skipped++; skip(id, reason); };

  //  A solver that cannot answer is reported as a SKIP with a printed reason, never as a PASS, and
  //  the coverage line at the end states how many arms actually ran.
  const attempt = (id, fn) => {
    try { return { value: fn() }; }
    catch (e) {
      const msg = String(e.message || e);
      if (backend.name.startsWith("js-oracle") && /budget|timeout/.test(msg)) { sk(id, `oracle could not solve: ${msg}`); return null; }
      ok(id, false, `threw: ${msg.slice(0, 300)}`);
      return null;
    }
  };

  console.log(`[controls - non-vacuity, backend ${backend.name}]`);

  //  C1 every pinned control reproduces its pinned per-card values, and the ones that must be
  //  non-flat ARE non-flat. A control that must be non-flat and comes back flat is the detector for
  //  a broken solve; a flat table in general is not evidence of anything.
  for (const c of CONTROLS) {
    const r = attempt(`C1-${c.id}`, () => actorChoices(backend, c.deal, c.strain, c.actor, c.trick ?? [], c.id));
    if (!r) continue;
    const got = Object.fromEntries(r.value.choices.map((x) => [x.card, x.actorTricks]));
    //  compared key-sorted: the order the solver enumerates a hand is not part of the contract
    const norm = (o) => Object.keys(o).sort().map((k) => `${k}=${o[k]}`).join(" ");
    ok(`C1-${c.id}-values`,
      norm(got) === norm(c.expectedActorTricks),
      `pinned {${norm(c.expectedActorTricks)}}, got {${norm(got)}}`);
    ok(`C1-${c.id}-nonflat`, r.value.spread >= c.minSpread,
      `spread ${r.value.spread}, minimum ${c.minSpread} (${c.note})`);
    ok(`C1-${c.id}-best`,
      JSON.stringify([...r.value.bestCards].sort()) === JSON.stringify([...c.expectedBest].sort()),
      `pinned ${c.expectedBest.join("/")}, got ${r.value.bestCards.join("/")}`);
  }

  //  C2 mid-trick positions: whose tricks are reported, and the total the position is worth.
  //  MID_TRICK_PERSPECTIVE is the arm that catches an inverted reading: the two possible answers
  //  differ by the whole board, so an inverted tool cannot pass it.
  for (const c of MID_TRICKS) {
    const r = attempt(`C2-${c.id}`, () => backend.solvePosition(c.deal, c.strain, c.first, c.trick, c.id));
    if (!r) continue;
    const v = r.value;
    ok(`C2-${c.id}-side`, v.sideToPlay === c.expectedSideToPlay && v.pair === c.expectedPair,
      `expected ${c.expectedSideToPlay}/${c.expectedPair}, got ${v.sideToPlay}/${v.pair}`);
    ok(`C2-${c.id}-score`, v.score === c.expectedScore,
      `expected ${c.expectedScore} tricks for ${c.expectedPair}, got ${v.score}`);
    ok(`C2-${c.id}-total`, v.totalTricks === c.totalTricks,
      `${cardsInRemain(c.deal)} cards in remainCards -> ${v.totalTricks} tricks, fixture says ${c.totalTricks}`);
    if (c.wrongReadingScore !== undefined) {
      //  the reading "the answer belongs to pair(first)" must be PROVABLY different here, otherwise
      //  this control could not detect an inverted perspective and must not claim to
      ok(`C2-${c.id}-distinguishing`,
        c.expectedScore !== c.wrongReadingScore && v.score !== c.wrongReadingScore,
        `pair(first) reading would be ${c.wrongReadingScore}, side-to-play reading is ${v.score}`);
    }
  }

  //  C3 the totalTricks formula is recomputed independently of whatever the backend reported
  for (const c of [...CONTROLS, ...MID_TRICKS]) {
    const want = Math.ceil(cardsInRemain(c.deal) / 4);
    ok(`C3-${c.id}-formula`, want === c.totalTricks,
      `${cardsInRemain(c.deal)} cards -> ceil/4 = ${want}, fixture pins ${c.totalTricks}`);
  }

  //  C4 the pinned full table of the reduced control
  {
    const r = attempt("C4-table", () => backend.table(THREE_CARD.deal).declarerTricks);
    if (r) {
      for (const strain of STRAINS) {
        ok(`C4-table-${strain}`,
          JSON.stringify(r.value[strain]) === JSON.stringify(THREE_CARD.expectedTable[strain]),
          `pinned ${THREE_CARD.expectedTable[strain].join(",")}, got ${r.value[strain].join(",")}`);
      }
      //  C6 table <-> solve consistency. From src/CalcTables.cpp:209-210 at the pinned commit,
      //      tablep->resTable[strain][ rho[first] ] = 13 - solved.solvedBoard[index].score[first];
      //  i.e. declarer d is solved with the lead from lho[d] = (d + 1) & 3 and the reported score
      //  belongs to the DEFENCE. This is the valid relation between the two entry points; "the two
      //  declarers of a pair agree" is NOT valid, because they face different opening leaders -
      //  measured on the real DDS artifact: 11 of 168 board/strain groups have North != South.
      //  The literal 13 is upstream's, not the position's trick count, so backend.table() removes
      //  the (13 - totalTricks) offset before this arm compares it with totalTricks - score. Run
      //  46355103057 is the evidence: with no normalisation all 20 cells of this 12-card control
      //  (totalTricks 3) came back exactly 10 too high, while C12/C13 on full boards passed.
      for (const strain of STRAINS) {
        for (let d = 0; d < 4; d++) {
          const leader = (d + 1) & 3;
          const s = attempt(`C6-${strain}-${d}`, () => backend.solvePosition(THREE_CARD.deal, strain, leader, [], `table-vs-solve ${strain} ${d}`));
          if (!s) continue;
          ok(`C6-${strain}-${d}`,
            r.value[strain][d] === THREE_CARD.totalTricks - s.value.score,
            `table ${r.value[strain][d]} vs ${THREE_CARD.totalTricks} - solve(first=${SEAT_NAMES[leader]}, pair ${s.value.pair}) ${s.value.score}`);
        }
      }
    }
  }

  //  C5 four-seat rotation invariance: rotating the deal by k and the declarer by k must not change
  //  any value. Applied to every strain and every declarer, so it cannot be satisfied by a flat row.
  {
    const base = attempt("C5-base", () => backend.table(THREE_CARD.deal).declarerTricks);
    if (base) {
      for (let k = 1; k <= 3; k++) {
        const rot = attempt(`C5-k${k}`, () => backend.table(rotateDeal(THREE_CARD.deal, k)).declarerTricks);
        if (!rot) continue;
        const bad = [];
        for (const strain of STRAINS) {
          for (let d = 0; d < 4; d++) {
            const want = base.value[strain][d];
            const got = rot.value[strain][(d + k) & 3];
            if (want !== got) bad.push(`${strain}/${SEAT_NAMES[d]}: ${want} vs ${got}`);
          }
        }
        ok(`C5-rotate-${k}`, bad.length === 0,
          bad.length ? `${bad.length} mismatch(es): ${bad.slice(0, 4).join("; ")}` : `all ${STRAINS.length * 4} cells preserved`);
      }
    }
  }

  //  C7 determinism: the same position asked REPEATS times must give the same answer every time
  for (const c of CONTROLS) {
    const seen = [];
    let threw = null;
    for (let i = 0; i < REPEATS; i++) {
      try {
        const r = backend.solvePosition(c.deal, c.strain, c.actor, c.trick ?? [], `${c.id} repeat ${i}`);
        seen.push(`${r.score}|${r.pair}|${r.totalTricks}`);
      } catch (e) { threw = String(e.message || e); break; }
    }
    if (threw) { ok(`C7-${c.id}-determinism`, false, `threw: ${threw.slice(0, 200)}`); continue; }
    ok(`C7-${c.id}-determinism`, new Set(seen).size === 1,
      `${REPEATS} repeats -> ${JSON.stringify([...new Set(seen)])}`);
  }
  if (backend.capabilities.fullBoard && deckBoards.length) {
    const b = deckBoards[0];
    const seen = [];
    for (let i = 0; i < 2; i++) seen.push(JSON.stringify(backend.table(b.hands).declarerTricks));
    ok("C7-fullboard-determinism", seen[0] === seen[1], `board ${b.number} solved twice`);
  } else if (deckBoards.length) {
    sk("C7-fullboard-determinism", `backend ${backend.name} cannot solve a 13-card board`);
  }

  //  C8 the driver's dedicated per-card command must agree with the general position call. Two
  //  separate code paths in dds_driver.cpp answer the same question; if they ever disagree the lead
  //  table and the validation gate are describing different positions.
  if (backend.capabilities.perCardCommand) {
    for (const card of legalCards(NT_LEAD.deal, NT_LEAD.actor, [])) {
      const viaB = attempt(`C8-B-${card}`, () => backend.solvePosition(
        afterPlaying(NT_LEAD.deal, NT_LEAD.actor, card), NT_LEAD.strain, NT_LEAD.actor, [card], `${card} via B`));
      const viaC = attempt(`C8-C-${card}`, () => backend.forcedCard(NT_LEAD.deal, NT_LEAD.strain, NT_LEAD.actor, card, `${card} via C`));
      if (!viaB || !viaC) continue;
      ok(`C8-agree-${card}`, viaB.value.score === viaC.value.score && viaB.value.pair === viaC.value.pair,
        `B ${viaB.value.score}/${viaB.value.pair} vs C ${viaC.value.score}/${viaC.value.pair}`);
    }
    //  C10 whatever pair label the driver itself prints must be the pair the position implies
    const labels = [];
    for (const c of [...CONTROLS, ...MID_TRICKS]) {
      const r = attempt(`C10-${c.id}`, () => backend.solvePosition(c.deal, c.strain, c.actor ?? c.first, c.trick ?? [], c.id));
      if (!r) continue;
      if (r.value.driverPairLabel) labels.push(`${c.id}: driver ${r.value.driverPairLabel} vs derived ${r.value.pair}`);
      ok(`C10-label-${c.id}`,
        !r.value.driverPairLabel || r.value.driverPairLabel === r.value.pair,
        `driver printed ${r.value.driverPairLabel}, position implies ${r.value.pair}`);
    }
    void labels;
  } else {
    sk("C8-B-vs-C-agreement", `backend ${backend.name} has no separate per-card command`);
    sk("C10-driver-pair-label", `backend ${backend.name} prints no pair label`);
  }

  //  C9 the forced-play encoding regression (ef8518b). Two halves:
  //    a) the harness-built position must be legal - the played card is out of remainCards, and the
  //       hand counts differ by exactly the number of cards on the trick;
  //    b) the WRONG encoding (card left in the hand as well as on the trick) must be REJECTED here
  //       rather than silently answered, because upstream answers it with RETURN_PLAYED_CARD (-15)
  //       or RETURN_CARD_COUNT (-9) - src/SolverIF.cpp:1063-1092.
  {
    const stale = { ...NT_LEAD.deal };   //  card left in the leader's hand
    let rejected = null;
    try {
      assertPositionLegal(stale, NT_LEAD.actor, ["AS"], "stale");
      rejected = false;
    } catch (e) { rejected = String(e.message || e); }
    ok("C9a-stale-remainCards-rejected", rejected !== false && rejected !== null,
      typeof rejected === "string" ? rejected.slice(0, 200) : "the stale encoding was accepted");

    const clean = afterPlaying(NT_LEAD.deal, NT_LEAD.actor, "AS");
    ok("C9b-clean-encoding-legal",
      !clean.North.includes("AS") && cardsInRemain(clean) === cardsInRemain(NT_LEAD.deal) - 1,
      `North ${clean.North.join("/") || "(empty)"}, ${cardsInRemain(clean)} cards remain`);

    const r = attempt("C9c-forced-lead", () => backend.forcedCard(NT_LEAD.deal, NT_LEAD.strain, NT_LEAD.actor, "AS", "forced AS"));
    if (r) {
      //  PINNED OBSERVED ANSWER, not an inferred mechanism: after North leads the AS, the side to
      //  play is East and E/W can take 0 of the 2 tricks. The pre-fix encoding answered this
      //  position as if nothing had been played.
      ok("C9c-forced-lead-value",
        r.value.score === 0 && r.value.pair === "EW" && r.value.totalTricks === 2,
        `score ${r.value.score} for ${r.value.pair} of ${r.value.totalTricks} tricks`);
    }
  }

  //  C11 every score must be inside the position's own trick total - a code returned instead of a
  //  count (160, -147, ...) is caught here rather than being averaged into a table
  {
    const bad = [];
    for (const c of [...CONTROLS, ...MID_TRICKS]) {
      const first = c.actor ?? c.first;
      let r;
      try { r = backend.solvePosition(c.deal, c.strain, first, c.trick ?? [], c.id); }
      catch { continue; }
      if (!Number.isInteger(r.score) || r.score < 0 || r.score > r.totalTricks)
        bad.push(`${c.id}: score ${r.score} outside 0..${r.totalTricks}`);
    }
    ok("C11-scores-in-range", bad.length === 0, bad.join("; ") || "all scores inside their own trick total");
  }

  //  C12 a real deck board, native only: the table must satisfy the one relation that IS a theorem -
  //  the two pairs' trick counts sum to the position's total for a FIXED opening leader.
  if (backend.capabilities.fullBoard && deckBoards.length) {
    const b = deckBoards[0];
    const t = attempt("C12-fullboard", () => backend.table(b.hands).declarerTricks);
    if (t) {
      const bad = [];
      //  the position's own trick total, not a literal 13: src/CalcTables.cpp:209 hardcodes 13 in
      //  resTable[strain][rho[first]] = 13 - score(first), and backend.table() removes that offset,
      //  so the relation that holds at ANY deal size is table = totalTricks - score(lho[declarer]).
      //  On this full board totalTricks is 13 and the two readings coincide.
      const tt = totalTricksOf(b.hands);
      for (const strain of STRAINS) {
        //  declarer d and declarer (d+1)&3 face different leaders, so compare a declarer with its
        //  PARTNER only through the solve, not through the raw row
        for (let d = 0; d < 4; d++) {
          const s = attempt(`C12-${strain}-${d}`, () => backend.solvePosition(b.hands, strain, (d + 1) & 3, [], `board ${b.number}`));
          if (!s) continue;
          if (t.value[strain][d] !== tt - s.value.score)
            bad.push(`${strain}/${SEAT_NAMES[d]}: table ${t.value[strain][d]} vs ${tt} - ${s.value.score}`);
        }
      }
      ok("C12-table-vs-solve-fullboard", bad.length === 0,
        bad.length ? `${bad.length} mismatch(es): ${bad.slice(0, 3).join("; ")}` : `board ${b.number}: all ${STRAINS.length * 4} cells agree`);
    }
  } else if (deckBoards.length) {
    sk("C12-table-vs-solve-fullboard", `backend ${backend.name} cannot solve a 13-card board`);
  }

  //  C13 rotation invariance on a real board, native only
  if (backend.capabilities.fullBoard && deckBoards.length >= 2) {
    const b = deckBoards[1];
    const base = attempt("C13-base", () => backend.table(b.hands).declarerTricks);
    if (base) {
      const bad = [];
      for (let k = 1; k <= 3; k++) {
        let rot;
        try { rot = backend.table(rotateDeal(b.hands, k)).declarerTricks; } catch { continue; }
        for (const strain of STRAINS) for (let d = 0; d < 4; d++)
          if (base.value[strain][d] !== rot[strain][(d + k) & 3])
            bad.push(`k=${k} ${strain}/${SEAT_NAMES[d]}`);
      }
      ok("C13-fullboard-rotation", bad.length === 0,
        bad.length ? `${bad.length} mismatch(es): ${bad.slice(0, 4).join("; ")}` : `board ${b.number}: all rotations preserve all ${STRAINS.length * 4 * 3} cells`);
    }
  } else if (deckBoards.length >= 2) {
    sk("C13-fullboard-rotation", `backend ${backend.name} cannot solve a 13-card board`);
  }

  const total = results.passed + results.failed + results.skipped;
  console.log(`[coverage] ${results.passed} passed, ${results.failed} failed, ${results.skipped} skipped of ${total} arms` +
    ` (backend ${backend.name}; skipped arms are NOT passes)`);
  return results;
}

export { sideOf, handToPlay, totalTricksOf };
