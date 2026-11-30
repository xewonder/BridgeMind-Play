//  The DDS position contract, DERIVED from the pinned upstream source and defined here ONCE.
//
//  Upstream: dds-bridge/dds @ 8d75755c8df81999557758c9757514edb94017bc (tag v2.9.0).
//  Every rule below is quoted from that tree; nothing here is remembered or guessed. Line numbers are
//  from the files fetched at that exact SHA.
//
//  1. WHOSE TRICKS SolveBoard RETURNS  (this is the rule the lead table previously inverted)
//     doc/dll-description.md, SolveBoard section:
//        "the target is the number of tricks to be won (at least) by the side to play"
//        target -1, solutions 1 -> "Find the maximum number of tricks for the side to play."
//     src/SolverIF.cpp:154-158 (SolveBoardInternal)
//        thrp->iniDepth   = cardCount - 4;            // cardCount = cards in remainCards
//        handRelFirst     = (48 - iniDepth) % 4;      // == (52 - cardCount) % 4
//        handToPlay       = handId(dl.first, handRelFirst);
//     src/dds.h:44
//        #define handId(hand, relative) (hand + relative) & 3
//     src/SolverIF.cpp:1135-1196 (LastTrickWinner) accumulates leadSideWins for the side of
//     handToPlay, and :198 assigns it straight to futp->score[0].
//     => the score belongs to the pair containing (first + handRelFirst) & 3, NOT to `first`.
//        With an empty trick handRelFirst is 0 and the two coincide, which is why the full-board
//        table (CalcTables.cpp CalcSingleCommon, first = k, empty trick) reads as declarer k's pair.
//        With one card already played they are OPPOSITE pairs.
//
//  2. HOW MANY TRICKS THE POSITION CONTAINS
//     src/SolverIF.cpp:1038-1056 (BoardValueChecks)
//        cardCount   = iniDepth + 4                       // cards in remainCards
//        totalTricks = cardCount % 4 ? ((cardCount-4)>>2)+2 : ((cardCount-4)>>2)+1
//     which is exactly ceil(cardCount / 4). 52 -> 13, 51 -> 13, 20 -> 5, 15 -> 4.
//
//  3. WHAT remainCards MUST CONTAIN AFTER A FORCED PLAY
//     src/SolverIF.cpp:1063-1092 (BoardValueChecks)
//        a hand that already played to the current trick is counted with ONE EXTRA card, and all four
//        counts must be equal, else RETURN_CARD_COUNT (-9);
//        a card that is on the current trick must NOT also be in remainCards, else
//        RETURN_PLAYED_CARD (-15).
//     => the forced card is removed from the leader's holding and appears ONLY in currentTrick*.
//
//  4. THREADS AND MEMORY  (the cause of the intermittent "Memory::GetPtr: 0 vs. 0")
//     src/Init.cpp SetResources(): memMaxMB = min(1.3*maxMemoryMB, 0.70*kilobytesFree/1024, cap)
//     and, when thrMax * THREADMEM_SMALL_MAX_MB > memMaxMB,
//        noOfThreads = (int)(memMaxMB / THREADMEM_SMALL_MAX_MB)
//     src/dds.h: THREADMEM_SMALL_MAX_MB 30, THREADMEM_LARGE_MAX_MB 160
//     => noOfThreads == 0 whenever the probed memory is below 30 MB.
//     src/Init.cpp: sysdep.RegisterParams(noOfThreads, memMaxMB) returns RETURN_THREAD_INDEX for
//     nThreads < 1 and does NOT change System::numThreads, which keeps its constructor default of 1
//     (src/System.cpp System::Reset). memory.Resize is then never called, so Memory::nThreads stays 0.
//     src/SolverIF.cpp:76-83 SolveBoard() gates on sysdep.ThreadOK(thrId) (true, numThreads is 1) and
//     then calls memory.GetPtr(thrId), which for thrId >= nThreads prints
//     "Memory::GetPtr: <thrId> vs. <nThreads>" and calls exit(1) (src/Memory.cpp GetPtr).
//     src/System.cpp GetHardware() on Linux reads
//        popen("free -k | tail -n+3 | head -n1 | awk '{print $NF}'")
//     so on an image whose third `free -k` line is a Swap line with 0 free, the probe yields 0.
//     doc/dll-description.md, SetMaxThreads: "If this doesn't work for some reason, it defaults to
//     1 thread which is allowed to use the maximum memory size per thread." The pinned commit does
//     NOT implement that documented fallback - that gap is the defect.

import { SEAT_NAMES } from "./dds-common.mjs";

export const DDS_CITATIONS = {
  upstream: "dds-bridge/dds@8d75755c8df81999557758c9757514edb94017bc (v2.9.0)",
  scorePerspective: [
    "doc/dll-description.md SolveBoard: target is tricks to be won by THE SIDE TO PLAY",
    "src/SolverIF.cpp:157 handRelFirst = (48 - iniDepth) % 4",
    "src/SolverIF.cpp:158 handToPlay = handId(dl.first, handRelFirst)",
    "src/dds.h:44 #define handId(hand, relative) (hand + relative) & 3",
    "src/SolverIF.cpp:1196 leadSideWins is accumulated for handToPlay's side",
  ],
  totalTricks: ["src/SolverIF.cpp:1052-1056 totalTricks == ceil(cardsInRemain / 4)"],
  remainCards: [
    "src/SolverIF.cpp:1063-1078 equal counts after adding one card per hand already played",
    "src/SolverIF.cpp:1082-1092 RETURN_PLAYED_CARD if a trick card is still in remainCards",
  ],
  threads: [
    "src/Init.cpp SetResources: noOfThreads = memMaxMB / THREADMEM_SMALL_MAX_MB when memory is short",
    "src/dds.h THREADMEM_SMALL_MAX_MB 30, THREADMEM_LARGE_MAX_MB 160",
    "src/Init.cpp RegisterParams(0,..) returns RETURN_THREAD_INDEX and leaves System::numThreads at 1",
    "src/Memory.cpp GetPtr prints 'Memory::GetPtr: t vs. n' and exit(1) when t >= n",
    "src/System.cpp GetHardware reads `free -k | tail -n+3 | head -n1 | awk '{print $NF}'`",
    "doc/dll-description.md SetMaxThreads: a failed probe should default to 1 thread (not implemented)",
  ],
};

//  cards that go into dealPBN.remainCards / ddTableDealPBN.cards
export function cardsInRemain(hands) {
  return SEAT_NAMES.reduce((n, s) => n + hands[s].length, 0);
}

//  how many cards are already on the current trick, implied by the remainCards size alone
export function handRelFirst(hands) {
  return (52 - cardsInRemain(hands)) % 4;
}

//  the hand whose turn it is: (first + handRelFirst) & 3
export function handToPlay(first, hands) {
  return (first + handRelFirst(hands)) & 3;
}

export function sideOf(seatIdx) {
  return seatIdx === 0 || seatIdx === 2 ? "NS" : "EW";
}
export function otherSide(pair) {
  return pair === "NS" ? "EW" : "NS";
}

//  ceil(cardsInRemain / 4), the number of tricks this position is worth in total
export function totalTricks(hands) {
  return Math.ceil(cardsInRemain(hands) / 4);
}

//  The seat order of the cards already on the trick is fixed by `first`: card k was played by
//  handId(first, k). A caller that hands them over in any other order is asking a different question.
export function trickSeats(first, playedCount) {
  return Array.from({ length: playedCount }, (_, k) => (first + k) & 3);
}

//  Reject a position BEFORE it reaches the library, so a harness bug is named by this module rather
//  than surfacing as an opaque RETURN_CARD_COUNT / RETURN_PLAYED_CARD from the solver.
export function assertPositionLegal(hands, first, trickCards, label = "position") {
  const problems = [];
  if (first < 0 || first > 3) problems.push(`first=${first} is not 0..3`);
  const counts = SEAT_NAMES.map((s) => hands[s].length);
  const played = trickCards.length;
  if (played > 3) problems.push(`${played} cards on the trick; a trick holds at most 3 before a solve`);

  //  DDS derives handRelFirst from the SIZE of remainCards ((52 - cardCount) % 4, SolverIF.cpp:157),
  //  so a caller that puts a different number of cards on the trick is silently asking about a
  //  different position. This is the single most dangerous way to misuse the mid-play API.
  const implied = (52 - cardsInRemain(hands)) % 4;
  if (implied !== played)
    problems.push(`remainCards holds ${cardsInRemain(hands)} cards, which DDS reads as ${implied} played, ` +
      `but ${played} cards were given on the trick`);

  //  rule 3: the hands that already played hold one card fewer than the rest
  const seats = trickSeats(first, played);
  const expected = counts.map((c, i) => c + (seats.includes(i) ? 1 : 0));
  if (new Set(expected).size !== 1)
    problems.push(`hand counts ${counts.join(",")} are inconsistent with ${played} played cards ` +
      `(expected all equal to ${Math.max(...expected)} after adding the played cards back)`);

  //  rule 3: a played card must not also be in remainCards
  const held = new Set(SEAT_NAMES.flatMap((s) => hands[s]));
  for (let k = 0; k < played; k++) {
    const card = trickCards[k];
    if (held.has(card)) problems.push(`${card} is on the trick and still in remainCards (RETURN_PLAYED_CARD)`);
    if (!/^[2-9TJQKA][SHDC]$/.test(card)) problems.push(`${card} is not a RANK-then-SUIT token`);
  }
  //  every card must be somewhere exactly once
  const all = [...held, ...trickCards];
  if (new Set(all).size !== all.length) problems.push("a card appears twice in the position");

  if (problems.length) throw new Error(`${label}: ${problems.join("; ")}`);
  return { cardsInRemain: cardsInRemain(hands), handRelFirst: played, handToPlay: handToPlay(first, hands), totalTricks: totalTricks(hands) };
}
