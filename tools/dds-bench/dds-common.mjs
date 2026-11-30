//  Shared helpers for the DDS benchmark scripts.
//
//  The seat and suit mapping lives here ONCE, because the previous tooling got its numbers wrong by
//  disagreeing with itself about them in three places. The card numbering mirrors dds_driver.cpp and is
//  asserted by dds-validate.mjs rather than trusted.

import { readFileSync } from "node:fs";
import { execFileSync } from "node:child_process";

export const SEAT_NAMES = ["North", "East", "South", "West"];
export const CODES = { North: "N", East: "E", South: "S", West: "W" };
export const RANKS = "23456789TJQKA";

//  DDS order for PBN groups is S.H.D.C and its suit index order is S,H,D,C - the same order the
//  C# replay harness uses. If these ever drift, the validation gate reddens.
export const PBN_GROUPS = ["S", "H", "D", "C"];

export function seatIndex(name) {
  const i = SEAT_NAMES.indexOf(name);
  if (i < 0) throw new Error(`unknown seat ${name}`);
  return i;
}
export function seatAt(i) { return SEAT_NAMES[((i % 4) + 4) % 4]; }

export function cardNumber(token) {
  const rank = RANKS.indexOf(token[0]);
  const suit = PBN_GROUPS.indexOf(token[1]);
  if (rank < 0 || suit < 0) throw new Error(`bad card ${token}`);
  return 1 + suit * 13 + rank;                 //  DDS: 1..52, spades first
}

export function numberToToken(number) {
  if (number < 1 || number > 52) return null;
  const suit = Math.floor((number - 1) / 13);
  const rank = (number - 1) % 13;
  return RANKS[rank] + PBN_GROUPS[suit];
}

//  "N:AK3.Q2.5.KQJ43" plus three unprefixed hands -> { North: [...], ... } rank+suit tokens
//
//  The FIRST token may carry a seat prefix, and when that prefix is not "N:" the four hands are
//  listed clockwise FROM that seat - not from North. PBN's own convention, and confirmed here by two
//  fixtures in TestBots/Bridge/SAYC/1NT Basic.pbn whose auction only makes sense under the rotating
//  reading: "[Deal "S:A87... K53... QT964... J2..."]" with [Auction "S"] "Pass Pass 1NT ..." puts
//  the 15-count 1NT opener in North, and "[Deal "W:Q654... AK... J832... T97..."]" with
//  [Auction "W"] "Pass 1NT Pass 3NT" does the same. Reading those hands as N,E,S,W instead leaves
//  North empty and gives South two hands, which is what this function used to do.
export function parseDeal(text, label = "deal") {
  const hands = { North: [], East: [], South: [], West: [] };
  const tokens = text.trim().split(/\s+/);
  if (tokens.length !== 4) throw new Error(`${label}: a deal line has four hands, got ${tokens.length}`);
  const prefixOf = (t) => (t.length > 1 && t[1] === ":" ? "NESW".indexOf(t[0].toUpperCase()) : -1);
  const start = prefixOf(tokens[0]) >= 0 ? prefixOf(tokens[0]) : 0;
  const assigned = new Array(4).fill(null);
  tokens.forEach((token, i) => {
    let seat = (start + i) & 3;
    const p = prefixOf(token);
    if (p >= 0) { seat = p; token = token.slice(2); }
    if (assigned[i] !== null) throw new Error(`${label}: hand ${i} was assigned twice`);
    assigned[i] = seat;
    const groups = token.split(".");
    if (groups.length !== 4) throw new Error(`${label}: a hand is S.H.D.C, got "${token}"`);
    groups.forEach((ranks, s) => {
      if (ranks === "-" || ranks === "") return;
      for (const r of ranks) {
        if (!RANKS.includes(r)) throw new Error(`${label}: bad rank ${r}`);
        hands[SEAT_NAMES[seat]].push(`${r}${PBN_GROUPS[s]}`);
      }
    });
  });
  //  a duplicated seat means two hands were given the same prefix, which silently drops a hand
  if (new Set(assigned).size !== 4)
    throw new Error(`${label}: the seat prefixes do not name four distinct hands (${assigned.map((s) => SEAT_NAMES[s]).join(",")})`);
  return hands;
}

export function assertLegalDeal(hands, label) {
  const all = Object.values(hands).flat();
  const unique = new Set(all);
  if (unique.size !== 52 || all.length !== 52)
    throw new Error(`${label}: not 52 distinct cards (${all.length} / ${unique.size})`);
  for (const [seat, cards] of Object.entries(hands))
    if (cards.length !== 13) throw new Error(`${label}: ${seat} holds ${cards.length} cards`);
  return hands;
}

//  PBN hand text for one seat, S.H.D.C order, "-" for a void
export function pbnHand(seat, hands) {
  const groups = PBN_GROUPS.map((s) => {
    const ranks = hands[seat]
      .filter((c) => c[1] === s)
      .sort((a, b) => RANKS.indexOf(b[0]) - RANKS.indexOf(a[0]))
      .map((c) => c[0])
      .join("");
    return ranks || "-";
  });
  return `${CODES[seat]}:${groups.join(".")}`;
}

//  one PBN string holding all four hands, exactly as ddTableDealPBN.cards and
//  dealPBN.remainCards want it: "N:... E:... S:... W:...", void written as an empty group,
//  S.H.D.C order, and it must stay inside the library's own 80-character field
export function pbnCards(hands) {
  const parts = SEAT_NAMES.map((seat) => {
    const groups = PBN_GROUPS.map((g) => {
      const ranks = hands[seat]
        .filter((c) => c[1] === g)
        .sort((a, b) => RANKS.indexOf(b[0]) - RANKS.indexOf(a[0]))
        .map((c) => c[0])
        .join("");
      return ranks;                       //  an empty group is written as nothing, not "-"
    });
    return `${CODES[seat]}:${groups.join(".")}`;
  });
  const joined = parts.join(" ");
  if (joined.length >= 80)
    throw new Error(`PBN cards string is ${joined.length} chars, but the DDS fields are char[80]`);
  return joined;
}

//  The deck is read the same way the C# harness reads it: blank-line-terminated records, first copy
//  of a deal wins, identity is the ordinal of that first copy. A different rule here would silently
//  join one board's engine row to another board's double-dummy value.
export function readDeck(path) {
  const blocks = readFileSync(path, "utf8").replace(/\r\n/g, "\n").split(/\n\s*\n/);
  const seen = new Set();
  const boards = [];
  for (const block of blocks) {
    const m = /^\[Deal "([^"]+)"\]/m.exec(block);
    if (!m) continue;
    const norm = m[1].replace(/\s+/g, "");
    if (seen.has(norm)) continue;
    seen.add(norm);
    const hands = assertLegalDeal(parseDeal(m[1], `board ${boards.length + 1}`), `board ${boards.length + 1}`);
    const dealer = /^\[Dealer "([NESW])"\]/m.exec(block);
    boards.push({
      number: boards.length + 1,
      deal: m[1],
      hands,
      dealer: dealer ? SEAT_NAMES["NESW".indexOf(dealer[1].toUpperCase())] : "North",
    });
  }
  if (boards.length < 4) throw new Error(`${path}: only ${boards.length} boards parsed`);
  return boards;
}

//  one driver invocation. Errors are RETURNED, not thrown: a native crash must show up as a reported
//  validation failure with the driver's own stderr attached, not as an opaque node stack trace from
//  execFileSync that hides the real cause. Set DDS_STRICT=1 to restore throwing.
export function callDriver(driver, args) {
  try {
    const out = execFileSync(driver, args, { encoding: "utf8", maxBuffer: 64 * 1024 * 1024, stdio: ["ignore", "pipe", "pipe"] });
    return out.split(/\r?\n/).filter((l) => l.length);
  } catch (e) {
    if (process.env.DDS_STRICT === "1") throw e;
    const errLines = String(e.stderr || e.message || "").split(/\r?\n/).filter((l) => l.trim());
    return [
      "ERR driver-exit status=" + (e.status ?? "signal") ,
      ...errLines.slice(0, 8).map((l) => "ERR stderr: " + l.trim()),
      ...String(e.stdout || "").split(/\r?\n/).filter((l) => l.length).slice(0, 8).map((l) => "ERR stdout: " + l),
    ];
  }
}
