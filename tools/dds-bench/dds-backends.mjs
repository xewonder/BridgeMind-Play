//  Two interchangeable solver backends behind ONE interface, so the same position checks can run
//  against the native DDS driver on CI and against an independent exact oracle locally.
//
//    nativeBackend({driver})   shells out to tools/dds-bench/dds_driver.cpp (T / B / C commands)
//    jsOracleBackend({...})    the vendored exact JS minimax in tools/dd-bench/vendor, whose own
//                              header says it exists for "cross-validation of small positions" and
//                              that it "is NOT DDS and must never be labeled as such".
//
//  THE PRIMITIVE AND ITS PERSPECTIVE
//  solvePosition(deal, strain, first, trickCards) is exactly one DDS SolveBoard call with
//  target = -1, solutions = 1. Per doc/dll-description.md that returns "the maximum number of tricks
//  for THE SIDE TO PLAY", and per src/SolverIF.cpp:157-158 the side to play is the pair containing
//  handId(dl.first, handRelFirst) = (first + handRelFirst) & 3 - NOT the pair of `first` whenever a
//  card is already on the trick. dds-semantics.mjs carries the citations. The returned `pair` is
//  therefore computed here from the position, and `driverPairLabel` carries whatever the driver
//  itself printed so a check can prove the two agree.
//
//  Everything that needs a per-card value goes through actorChoices(), which converts each answer to
//  the ACTOR's own side before comparing cards. Comparing raw answers across cards is what silently
//  inverted the first lead table: after a lead the side to play is the leader's OPPONENT, so a bigger
//  raw number is a WORSE lead.

import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { SEAT_NAMES, PBN_GROUPS, RANKS, pbnCards, callDriver } from "./dds-common.mjs";
import {
  assertPositionLegal, handRelFirst, handToPlay, sideOf, otherSide, totalTricks, cardsInRemain,
} from "./dds-semantics.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
export const STRAINS = ["S", "H", "D", "C", "NT"];
const trumpIndex = (strain) => (strain === "NT" ? 4 : PBN_GROUPS.indexOf(strain));

//  cards `actor` may legally play given the cards already on the trick
export function legalCards(hands, actor, trickCards = []) {
  const held = hands[SEAT_NAMES[actor]];
  if (!trickCards.length) return [...held];
  const ledSuit = trickCards[0][1];
  const follow = held.filter((c) => c[1] === ledSuit);
  return follow.length ? follow : [...held];
}

//  the encoding rule 3 of dds-semantics.mjs demands: the played card leaves the hand and appears only
//  on the trick. Leaving it in both is RETURN_PLAYED_CARD (-15) upstream, and it was the reason the
//  first lead table reported a spread of exactly 0.00 across 896 positions.
export function afterPlaying(hands, actor, card) {
  const seat = SEAT_NAMES[actor];
  if (!hands[seat].includes(card)) throw new Error(`${seat} does not hold ${card}`);
  return { ...hands, [seat]: hands[seat].filter((c) => c !== card) };
}

//  ---------------------------------------------------------------------------
//  native DDS driver
//  ---------------------------------------------------------------------------
export function nativeBackend({ driver }) {
  //  The meaning of the four declarer columns is DERIVED from a control whose answer is known from
  //  the card placement alone, exactly as dds-validate.mjs does, so this backend never assumes it.
  let columnPair = null;

  function parseTable(lines) {
    const errs = lines.filter((l) => l.startsWith("ERR"));
    if (errs.length) throw new Error(errs.join(" | "));
    const raw = {};
    for (const l of lines) if (l.startsWith("TABLE")) {
      const f = l.split(/\s+/);
      raw[+f[1]] = [+f[2], +f[3], +f[4], +f[5]];
    }
    if ([0, 1, 2, 3, 4].some((s) => !Array.isArray(raw[s]))) throw new Error("driver returned no complete table");
    return raw;
  }

  function calibrate() {
    if (columnPair) return columnPair;
    //  a pair holding nothing but the four aces makes exactly four tricks in notrump
    const north = ["AS", "2S", "3S", "4S", "2H", "3H", "4H", "2D", "3D", "4D", "2C", "3C", "4C"];
    const south = ["AH", "AD", "AC", "5S", "6S", "7S", "5H", "6H", "5D", "6D", "5C", "6C", "7C"];
    const used = new Set([...north, ...south]);
    const rest = [];
    for (const s of PBN_GROUPS) for (const r of RANKS) if (!used.has(r + s)) rest.push(r + s);
    const deal = { North: north, East: rest.slice(0, 13), South: south, West: rest.slice(13) };
    const nt = parseTable(callDriver(driver, ["T", pbnCards(deal)]))[4];
    const mapping = nt.map((v, i) => ((i === 0 || i === 2) ? (v === 4 ? "NS" : "?") : (v === 9 ? "EW" : "?")));
    if (mapping.includes("?")) throw new Error(`could not derive the declarer columns from NT row ${nt.join(",")}`);
    columnPair = mapping;
    return mapping;
  }

  function parseSolve(lines, what) {
    const errs = lines.filter((l) => l.startsWith("ERR"));
    if (errs.length) throw new Error(`${what}: ${errs.join(" | ")}`);
    const scoreLine = lines.find((l) => l.startsWith("BEST ")) || lines.find((l) => l.startsWith("FORSIDE "));
    if (!scoreLine) throw new Error(`${what}: no score line in ${lines.join(" | ").slice(0, 200)}`);
    const f = scoreLine.split(/\s+/);
    const pairLine = lines.find((l) => l.startsWith("SIDE ")) || lines.find((l) => l.startsWith("NEXTPAIR "));
    return {
      score: Number(f[1]),
      bestCard: f[0] === "BEST" ? f[2] : null,
      driverPairLabel: pairLine ? pairLine.split(/\s+/)[1] : null,
      raw: lines,
    };
  }

  return {
    name: "native-dds",
    capabilities: { fullBoard: true, reducedHands: true, perCardCommand: true, batch: true },
    calibrate,
    columnPair: () => calibrate(),

    table(deal) {
      const raw = parseTable(callDriver(driver, ["T", pbnCards(deal)]));
      const pair = calibrate();
      //  SCALE. src/CalcTables.cpp:209-210 at the pinned commit is
      //      tablep->resTable[strain][ rho[first] ] = 13 - solved.solvedBoard[index].score[first];
      //  That 13 is a LITERAL, not the position's trick count, while score is out of totalTricks. So
      //  on a reduced position CalcDDtable answers on a 13-trick scale. Measured natively on the
      //  12-card control (totalTricks 3) in run 46355103057: all 20 cells came back exactly
      //  13 - 3 = 10 above the hand-verified oracle value (S 10,13,10,13 vs 0,3,0,3; H 12,11,12,10
      //  vs 2,1,2,0; D 12,11,12,11 vs 2,1,2,1; C 10,13,10,13 vs 0,3,0,3; NT 10,12,10,12 vs
      //  0,2,0,2). Normalise here, once, at the backend boundary, so the native and the JS oracle
      //  backends report the same scale and C4/C6/C12 are genuinely comparable. On a full board
      //  totalTricks is 13 and the offset is 0, so this is a no-op there - which is why C12 and C13
      //  passed on board 1 and board 2 while C4 and C6 reddened on the 12-card control.
      const tt = totalTricks(deal);
      const scaleOffset = 13 - tt;
      const out = {};
      for (const strain of STRAINS) {
        const idx = strain === "NT" ? 4 : PBN_GROUPS.indexOf(strain);
        const ownScale = raw[idx].map((v) => v - scaleOffset);
        //  raw[strain][d] counts the tricks of the pair column d belongs to; the declarer at index d
        //  is on that pair's side only when columnPair[d] is d's own side
        out[strain] = ownScale.map((v, d) => (pair[d] === sideOf(d) ? v : tt - v));
      }
      return { declarerTricks: out, raw, totalTricks: tt, rawScaleOffset: scaleOffset };
    },

    solvePosition(deal, strain, first, trickCards = [], label = "position") {
      const info = assertPositionLegal(deal, first, trickCards, label);
      const r = parseSolve(
        callDriver(driver, ["B", pbnCards(deal), String(trumpIndex(strain)), String(first), ...trickCards]),
        `${label} B`);
      return {
        ...info, ...r,
        sideToPlay: SEAT_NAMES[info.handToPlay],
        pair: sideOf(info.handToPlay),
        strain, first, trickCards: [...trickCards],
      };
    },

    //  the driver's dedicated C command: a SEPARATE code path from B that must agree with it
    forcedCard(deal, strain, first, card, label = "forced") {
      const next = afterPlaying(deal, first, card);
      const info = assertPositionLegal(next, first, [card], `${label} ${card}`);
      const r = parseSolve(
        callDriver(driver, ["C", pbnCards(next), String(trumpIndex(strain)), String(first), card]),
        `${label} C ${card}`);
      return {
        ...info, ...r, card,
        sideToPlay: SEAT_NAMES[info.handToPlay],
        pair: sideOf(info.handToPlay),
        strain, first, trickCards: [card],
      };
    },
  };
}

//  ---------------------------------------------------------------------------
//  independent exact oracle (vendored JS minimax). Small positions only: it exhausts a 2 GB V8 heap
//  on a single 13-card board (measured 2026-11-30, exit 134 at 5.93 GB resident, nodeBudget 5e7).
//  ---------------------------------------------------------------------------
export async function jsOracleBackend({ nodeBudget = 400000, timeoutMs = 20000, modulePath } = {}) {
  const mod = modulePath ?? path.resolve(here, "..", "dd-bench", "vendor", "bridgeSolverMinimax.js");
  const m = await import(pathToFileURL(mod).href);

  //  declarerTricks for `declarer` from a position where `actor` plays next. analyzePosition already
  //  maximises for the declaring side and minimises for the defence, so bestValue is that side's
  //  optimum - the same quantity DDS returns for target -1 / solutions 1 when declarer is the side
  //  to play.
  const askFor = (deal, strain, declarer, actor, first, trickCards) => {
    const currentTrick = trickCards.map((card, k) => ({ seat: SEAT_NAMES[(first + k) & 3], card }));
    const r = m.analyzePosition(deal, declarer, strain, actor, currentTrick, { nodeBudget, timeoutMs });
    if (r.solverStatus !== "available") throw new Error(`oracle ${r.solverStatus}: ${r.reason}`);
    return r.bestValue;
  };

  const solvePosition = (deal, strain, first, trickCards = [], label = "position") => {
    const info = assertPositionLegal(deal, first, trickCards, label);
    const toPlay = SEAT_NAMES[info.handToPlay];
    const score = askFor(deal, strain, toPlay, toPlay, first, trickCards);
    return {
      ...info, score, bestCard: null, driverPairLabel: null,
      sideToPlay: SEAT_NAMES[info.handToPlay],
      pair: sideOf(info.handToPlay),
      strain, first, trickCards: [...trickCards],
    };
  };

  return {
    name: `js-oracle:${m.SOLVER_NAME}@${m.SOLVER_VERSION}`,
    capabilities: { fullBoard: false, reducedHands: true, perCardCommand: false, batch: false },
    calibrate: () => ["NS", "EW", "NS", "EW"],
    columnPair: () => ["NS", "EW", "NS", "EW"],

    table(deal) {
      const declarerTricks = {};
      for (const strain of STRAINS) {
        declarerTricks[strain] = SEAT_NAMES.map((declarer, d) => {
          //  the opening lead comes from declarer's LHO. Upstream agrees: CalcTables.cpp stores the
          //  solve made with `first = k` at declarer rho[k] = (k + 3) & 3, i.e. declarer = rho[leader]
          //  and therefore leader = lho[declarer] = (d + 1) & 3. Using (d + 3) & 3 here silently
          //  values the wrong defender's lead, and the C6 table-vs-solve arm caught it.
          const leader = (d + 1) & 3;
          return askFor(deal, strain, declarer, SEAT_NAMES[leader], leader, []);
        });
      }
      return { declarerTricks, raw: declarerTricks };
    },

    solvePosition,

    forcedCard(deal, strain, first, card, label = "forced") {
      //  the oracle has no separate per-card entry point, so a forced card is just the position after
      //  that card moved onto the trick - which is what the native C command must also be equivalent to
      const next = afterPlaying(deal, first, card);
      return { ...solvePosition(next, strain, first, [card], label), card };
    },
  };
}

//  ---------------------------------------------------------------------------
//  Backend-independent per-card evaluation. Every value is normalised to the ACTOR's own side, so
//  "bigger is better for the actor" holds for all of them and regret is a plain difference.
//  ---------------------------------------------------------------------------
export function actorChoices(backend, deal, strain, actor, trickCards = [], label = "choices") {
  const info = assertPositionLegal(deal, actor, trickCards, label);
  if (info.handToPlay !== actor)
    throw new Error(`${label}: it is ${SEAT_NAMES[info.handToPlay]}'s turn, not ${SEAT_NAMES[actor]}'s`);
  const actorSide = sideOf(actor);
  const out = [];
  for (const card of legalCards(deal, actor, trickCards)) {
    const next = afterPlaying(deal, actor, card);
    //  forcedCard goes through the driver's C command when there is one, else through B; both answer
    //  for the side to play AFTER the card, which is the actor's opponent on an odd-length trick
    const r = backend.capabilities.perCardCommand
      ? backend.forcedCard(deal, strain, actor, card, `${label} ${card}`)
      : backend.solvePosition(next, strain, actor, [...trickCards, card], `${label} ${card}`);
    if (r.pair !== actorSide) {
      //  raw answer counts the other side's tricks
      out.push({ card, rawScore: r.score, rawPair: r.pair, actorTricks: info.totalTricks - r.score, driverPairLabel: r.driverPairLabel });
    } else {
      out.push({ card, rawScore: r.score, rawPair: r.pair, actorTricks: r.score, driverPairLabel: r.driverPairLabel });
    }
  }
  const best = out.length ? Math.max(...out.map((o) => o.actorTricks)) : null;
  return {
    ...info, actor, actorSide, strain, trickCards: [...trickCards],
    choices: out.map((o) => ({ ...o, regret: best === null ? null : best - o.actorTricks })),
    bestActorTricks: best,
    bestCards: out.filter((o) => o.actorTricks === best).map((o) => o.card),
    worstActorTricks: out.length ? Math.min(...out.map((o) => o.actorTricks)) : null,
    spread: out.length ? best - Math.min(...out.map((o) => o.actorTricks)) : 0,
    meanRegret: out.length ? out.reduce((s, o) => s + (best - o.actorTricks), 0) / out.length : null,
  };
}

//  A deliberately BROKEN backend, used only by dds-checks-selftest.mjs to prove the checks can fail.
//  `defect` names the single rule it violates; every other answer comes from the wrapped backend.
export function brokenBackend(inner, defect) {
  const patch = (r, fn) => ({ ...r, score: fn(r.score) });
  const wrap = { ...inner, name: `broken:${defect}`, capabilities: { ...inner.capabilities } };

  if (defect === "flat") {
    //  every legal card reports the same value: exactly the defect the first lead table had
    let pinned = null;
    wrap.solvePosition = (d, s, f, t, l) => {
      const r = inner.solvePosition(d, s, f, t, l);
      if (pinned === null) pinned = r.score;
      return { ...r, score: pinned };
    };
    wrap.forcedCard = (d, s, f, c, l) => patch(inner.forcedCard(d, s, f, c, l), () => pinned ?? 0);
  }
  if (defect === "inverted-perspective") {
    //  reports the score as belonging to the pair of `first` instead of to the side to play
    const flip = (r) => ({ ...r, pair: otherSide(r.pair), driverPairLabel: otherSide(r.pair) });
    wrap.solvePosition = (d, s, f, t, l) => flip(inner.solvePosition(d, s, f, t, l));
    wrap.forcedCard = (d, s, f, c, l) => flip(inner.forcedCard(d, s, f, c, l));
  }
  if (defect === "stale-remainCards") {
    //  the pre-ef8518b bug: the forced card is left in remainCards, so every lead answers as if it
    //  had not been played at all
    wrap.forcedCard = (d, s, f, c, l) => {
      const r = inner.solvePosition(d, s, f, [], l);
      return { ...r, card: c, trickCards: [c], handToPlay: (f + 1) & 3, pair: sideOf((f + 1) & 3) };
    };
  }
  if (defect === "nondeterministic") {
    let n = 0;
    wrap.solvePosition = (d, s, f, t, l) => {
      const r = inner.solvePosition(d, s, f, t, l);
      return (n++ % 2) ? { ...r, score: Math.max(0, r.score - 1) } : r;
    };
  }
  if (defect === "wrong-total-tricks") {
    wrap.solvePosition = (d, s, f, t, l) => ({ ...inner.solvePosition(d, s, f, t, l), totalTricks: 13 });
  }
  return wrap;
}

export { handRelFirst, handToPlay, sideOf, otherSide, totalTricks, cardsInRemain };
