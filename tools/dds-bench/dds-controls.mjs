//  Control positions for the DDS position checks, with their expected answers PINNED.
//
//  Every control is small (2..5 cards per hand) so that TWO independent solvers can be run on it:
//  the native DDS driver on CI, and the vendored exact JS minimax locally. The pinned numbers below
//  were produced by the JS minimax on 2026-11-30 with nodeBudget 400000 / timeoutMs 20000 and are
//  hand-verified in the comments. If native DDS disagrees with a pinned number, one of the two
//  solvers is wrong - which is the point of pinning rather than re-deriving at run time.
//
//  Run `node dds-controls.mjs --derive` to re-derive every pinned value with the oracle and print any
//  drift. That mode never edits this file; a human decides whether a drift is a fixture bug or a
//  solver bug.
//
//  WHY NON-FLAT CONTROLS. A flat result table (every legal card worth the same) is NOT evidence of a
//  broken solve by itself - plenty of real positions are flat. What proves a solve is broken is a
//  control that MUST be non-flat coming back flat. Each control here therefore carries
//  `minSpread`, the smallest difference between its best and worst legal card that the fixture is
//  known to have, and the checks fail if the spread is below it.

import { SEAT_NAMES } from "./dds-common.mjs";

//  North holds AS and QS; West holds KS. Leading the ace drops nothing but beats the king, so it
//  takes both tricks; leading the queen loses to the king and then the ace is discarded on the
//  second trick. Hand-verified: AS -> N/S 2, QS -> N/S 0.
export const NT_LEAD = {
  id: "nt-lead-aq-over-k",
  deal: { North: ["AS", "QS"], East: ["2D", "3D"], South: ["2H", "3H"], West: ["KS", "2C"] },
  strain: "NT",
  actor: 0,
  trick: [],
  totalTricks: 2,
  minSpread: 2,
  //  actorTricks = tricks for the ACTOR's own side (North/South here)
  expectedActorTricks: { AS: 2, QS: 0 },
  expectedBest: ["AS"],
  note: "AQ over a guarded K: cashing the ace is worth two tricks, leading the queen is worth none",
};

//  The same layout one card later. North has led the AS, so East is the side to play and the answer
//  belongs to E/W. Hand-verified: E/W can take 0 tricks from here (N/S take both). A tool that reads
//  the answer as belonging to `first`'s pair would report 2 - the two readings differ by the whole
//  board, which is what makes this the perspective control.
export const MID_TRICK_PERSPECTIVE = {
  id: "mid-trick-perspective",
  deal: { North: ["QS"], East: ["2D", "3D"], South: ["2H", "3H"], West: ["KS", "2C"] },
  strain: "NT",
  first: 0,
  trick: ["AS"],
  totalTricks: 2,
  expectedSideToPlay: "East",
  expectedPair: "EW",
  //  score is for the side to play (E/W). The wrong reading, pair(first) = N/S, would be 2.
  expectedScore: 0,
  wrongReadingScore: 2,
  note: "one card on the trick moves the answer to the OPPOSING pair",
};

//  Two cards on the trick, so the side to play is first's PARTNER. Hand-verified: N/S take both
//  tricks, so the score for the side to play (South, i.e. N/S) is 2 of 2.
export const MID_TRICK_TWO = {
  id: "mid-trick-two-cards-partner",
  deal: { North: ["2S"], East: ["3D"], South: ["3H", "4H"], West: ["KC", "QC"] },
  strain: "NT",
  first: 0,
  trick: ["AS", "2D"],
  totalTricks: 2,
  expectedSideToPlay: "South",
  expectedPair: "NS",
  expectedScore: 2,
  note: "two cards on the trick put the answer back on first's own side",
};

//  Three cards on the trick: West is to play and must follow spades, which it cannot, so the answer
//  belongs to E/W. Hand-verified E/W 0 of 2.
export const MID_TRICK_THREE = {
  id: "mid-trick-three-cards-opponent",
  deal: { North: ["2S"], East: ["3D"], South: ["4H"], West: ["KC", "QC"] },
  strain: "NT",
  first: 0,
  trick: ["AS", "2D", "3H"],
  totalTricks: 2,
  expectedSideToPlay: "West",
  expectedPair: "EW",
  expectedScore: 0,
  note: "three cards on the trick move the answer to the opposing pair again",
};

//  Trump control found by an exhaustive-spread search over 2-card positions (seed 20261130). North
//  leads the KH and both opponents follow low, so N/S take two tricks; leading the 2H lets East's 8H
//  win and E/W then take both. Hand-verified: KH -> N/S 2, 2H -> N/S 0.
export const TRUMP_LEAD = {
  id: "trump-lead-kh-tenace",
  deal: { North: ["2H", "KH"], East: ["9C", "8H"], South: ["5D", "7H"], West: ["TD", "KC"] },
  strain: "S",
  actor: 0,
  trick: [],
  totalTricks: 2,
  minSpread: 2,
  expectedActorTricks: { KH: 2, "2H": 0 },
  expectedBest: ["KH"],
  note: "spades are trump; leading away from K-x into E's 8-x costs both tricks",
};

//  A three-card-per-hand position: cheap enough for BOTH solvers, and chosen by search (seed
//  20261130) because it is simultaneously
//    * non-flat for the opening lead  (North: 9H is worth 1 trick, KD and 6D are worth 0),
//    * asymmetric in the table         (H is 2,0,2,1 - East and West declaring genuinely differ,
//                                       because they face different opening leaders),
//    * and spread over all four suits  (so a strain-mapping error cannot hide).
//  Hand-verified for the NT lead line: leading the 9H wins the trick because neither opponent holds
//  a heart, and N/S then lose the remaining two tricks to E's AD and KS; leading the KD straight
//  into E's AD gives N/S nothing at all. 12 cards -> 3 tricks.
export const THREE_CARD = {
  id: "three-card-rotation",
  deal: {
    North: ["6D", "9H", "KD"],
    East: ["8C", "KS", "AD"],
    South: ["8H", "9C", "7S"],
    West: ["3C", "9S", "JC"],
  },
  strain: "NT",
  actor: 0,
  trick: [],
  totalTricks: 3,
  minSpread: 1,
  expectedActorTricks: { "9H": 1, "6D": 0, KD: 0 },
  expectedBest: ["9H"],
  //  declarerTricks per strain, seat order N,E,S,W. NOTE the hearts row: East and West declaring are
  //  NOT required to agree, because declarer E faces a South lead and declarer W faces a North lead.
  //  Hearts are hand-verified all four ways: with South leading, South's 7S lets North ruff East's
  //  KS and South ruff North's KD under East's AD, holding declarer East to one trick; with North
  //  leading, South ruffs East's AD at trick one and N/S take all three, so declarer West makes none.
  expectedTable: {
    S: [0, 3, 0, 3],
    H: [2, 1, 2, 0],
    D: [2, 1, 2, 1],
    C: [0, 3, 0, 3],
    NT: [0, 2, 0, 2],
  },
  note: "12-card position used for rotation invariance, the totalTricks formula and table-vs-solve consistency",
};

//  A full 13-card board from the committed deck, used on CI for the arms the local oracle cannot
//  reach (a 13-card solve exhausts a 2 GB V8 heap: measured exit 134 at 5.93 GB resident).
export const FULL_BOARD = { id: "full-board-deck-4", boardNumber: 4, strain: "NT" };

export const CONTROLS = [NT_LEAD, TRUMP_LEAD, THREE_CARD];
export const MID_TRICKS = [MID_TRICK_PERSPECTIVE, MID_TRICK_TWO, MID_TRICK_THREE];

export function rotateDeal(deal, k) {
  const out = {};
  for (let i = 0; i < 4; i++) out[SEAT_NAMES[i]] = [...deal[SEAT_NAMES[((i - k) % 4 + 4) % 4]]];
  return out;
}

//  re-derive every pinned value with the oracle and report drift; never writes to this file
if (process.argv.includes("--derive")) {
  const { jsOracleBackend, actorChoices } = await import("./dds-backends.mjs");
  const backend = await jsOracleBackend({ nodeBudget: 400000, timeoutMs: 20000 });
  let drift = 0;
  for (const c of CONTROLS) {
    const r = actorChoices(backend, c.deal, c.strain, c.actor, c.trick ?? [], c.id);
    for (const ch of r.choices) {
      const want = c.expectedActorTricks[ch.card];
      const ok = want === ch.actorTricks;
      if (!ok) drift++;
      console.log(`${ok ? "OK  " : "DRIFT"} ${c.id} ${ch.card}: pinned ${want}, oracle ${ch.actorTricks} (raw ${ch.rawScore} for ${ch.rawPair})`);
    }
    const bestOk = JSON.stringify(r.bestCards.slice().sort()) === JSON.stringify([...c.expectedBest].sort());
    if (!bestOk) drift++;
    console.log(`${bestOk ? "OK  " : "DRIFT"} ${c.id} best: pinned ${c.expectedBest.join("/")}, oracle ${r.bestCards.join("/")} spread ${r.spread}`);
  }
  for (const c of MID_TRICKS) {
    const r = backend.solvePosition(c.deal, c.strain, c.first, c.trick, c.id);
    const ok = r.score === c.expectedScore && r.pair === c.expectedPair && r.sideToPlay === c.expectedSideToPlay;
    if (!ok) drift++;
    console.log(`${ok ? "OK  " : "DRIFT"} ${c.id}: pinned ${c.expectedScore} for ${c.expectedPair}/${c.expectedSideToPlay}, ` +
      `oracle ${r.score} for ${r.pair}/${r.sideToPlay}, totalTricks ${r.totalTricks} (pinned ${c.totalTricks})`);
  }
  {
    const r = actorChoices(backend, THREE_CARD.deal, THREE_CARD.strain, THREE_CARD.actor, [], THREE_CARD.id);
    console.log(`INFO ${THREE_CARD.id}: totalTricks ${r.totalTricks}, best ${r.bestActorTricks}, spread ${r.spread}, ` +
      `choices ${r.choices.map((c) => `${c.card}=${c.actorTricks}`).join(" ")}`);
    const t = backend.table(THREE_CARD.deal).declarerTricks;
    for (const strain of ["S", "H", "D", "C", "NT"]) {
      const want = THREE_CARD.expectedTable[strain];
      const got = t[strain];
      const ok = JSON.stringify(want) === JSON.stringify(got);
      if (!ok) drift++;
      console.log(`${ok ? "OK  " : "DRIFT"} ${THREE_CARD.id} table ${strain}: pinned ${want.join(",")}, oracle ${got.join(",")}`);
    }
  }
  console.log(drift ? `\n${drift} pinned value(s) drifted` : "\nall pinned control values reproduce");
  process.exit(drift ? 1 : 0);
}
