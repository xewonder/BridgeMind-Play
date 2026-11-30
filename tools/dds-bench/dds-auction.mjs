//  Auction-aware opening-lead positions.
//
//  WHY THIS EXISTS. The benchmark deck test-fixtures/tournaments/nt-ab-deck.pbn carries only
//  [Dealer] - it has NO auction, so a contract chosen from it is an assumption, not evidence. The
//  SAYC / Bridgit teaching fixtures under TestBots/ DO carry real authored [Auction] lines together
//  with complete four-hand deals, so for those boards the contract, the declarer and the opening
//  leader are all given by the auction rather than invented here.
//
//  LABELLING RULE, enforced by the parser: every position it emits carries
//      auctionProvenance: "authored"   - a [Auction] block was present and parsed
//      auctionProvenance: "synthetic"  - no auction exists in the source, the contract was assumed
//  Nothing in this module invents an auction. A synthetic position is always an assumed contract on
//  a real deal, and is labelled as such all the way into the CSV.
//
//  DECLARER RULE. The declaring side is the side that first bid the denomination of the final
//  contract; the declarer is the player of that side who bid it FIRST. The opening leader is the
//  declarer's LHO. This is not an assumption of mine: four fixtures in
//  TestBots/Bridge/SAYC/Defensive Opening Leads.pbn record both an [Auction] and the expected
//  [Play "<leader>"], and selfTest() below asserts the rule reproduces all four.

import { readFileSync } from "node:fs";
import path from "node:path";
import { SEAT_NAMES } from "./dds-common.mjs";

const SEAT_OF = { N: 0, E: 1, S: 2, W: 3 };
const PARTNER = [2, 3, 0, 1];
const SUIT_OF_BID = { C: "C", D: "D", H: "H", S: "S", N: "NT" };

//  one bid token -> {level, strain} or null for a pass
export function parseBid(token) {
  if (!token) return null;
  const t = token.trim();
  if (/^(pass|p|-)$/i.test(t)) return { pass: true };
  const m = /^([1-7])([CDHSN])(T|NT)?(X{1,2})?$/i.exec(t);
  if (!m) return { unknown: t };
  const strain = SUIT_OF_BID[m[2].toUpperCase()];
  return { level: Number(m[1]), strain, doubled: m[4] ? m[4].length : 0 };
}

//  A PBN block -> {contract, strain, level, declarer, leader, auctionProvenance, auctionText}
//  `dealer` is the seat index that bids first, from [Auction "X"].
export function resolveAuction(dealer, bidText) {
  const tokens = String(bidText || "").split(/\s+/).map((t) => t.trim()).filter((t) => t && t !== "-");
  const bids = [];
  for (let i = 0; i < tokens.length; i++) {
    const b = parseBid(tokens[i]);
    if (!b) return { error: `unparsable bid "${tokens[i]}"` };
    if (b.unknown) return { error: `unparsable bid "${b.unknown}"` };
    bids.push({ seat: (dealer + i) & 3, ...b });
  }
  //  walk back from the end to the last real bid; it must be followed by three passes (or end the
  //  auction), otherwise the fixture is truncated and must not be treated as a final contract
  let last = -1;
  for (let i = bids.length - 1; i >= 0; i--) if (!bids[i].pass) { last = i; break; }
  if (last < 0) return { passedOut: true };
  const trailing = bids.length - 1 - last;
  if (trailing < 3) return { error: `the auction ends ${trailing} bid(s) after the last real bid - truncated, not a contract` };

  const final = bids[last];
  const side = final.seat & 1;                                  //  0 = N/S, 1 = E/W
  let declarer = -1;
  for (const b of bids) {
    if (b.pass || b.strain !== final.strain) continue;
    if ((b.seat & 1) !== side) continue;
    declarer = b.seat;
    break;
  }
  if (declarer < 0) return { error: `no player on the declaring side ever bid ${final.strain}` };
  return {
    contract: `${final.level}${final.strain}${"X".repeat(final.doubled || 0)}`,
    level: final.level,
    strain: final.strain,
    doubled: final.doubled || 0,
    declarer,
    declarerName: SEAT_NAMES[declarer],
    leader: (declarer + 1) & 3,
    leaderName: SEAT_NAMES[(declarer + 1) & 3],
    required: final.level + 6,
    auctionProvenance: "authored",
    auctionText: tokens.join(" "),
  };
}

//  split a PBN file into blocks, keeping the raw text of each
export function readPbnBlocks(file) {
  const text = readFileSync(file, "utf8").replace(/\r\n/g, "\n");
  return text.split(/\n\s*\n/).map((b) => b.trim()).filter((b) => b.length);
}

const tag = (block, name) => {
  const m = new RegExp(`^\\[${name} "([^"]*)"\\]`, "m").exec(block);
  return m ? m[1] : null;
};

//  everything after the [Auction "..."] line up to the next tag or the [Play] line
function auctionBody(block) {
  const lines = block.split("\n");
  const start = lines.findIndex((l) => /^\[Auction /.test(l));
  if (start < 0) return null;
  const out = [];
  for (let i = start + 1; i < lines.length; i++) {
    const l = lines[i].trim();
    if (!l) continue;
    if (l.startsWith("[")) break;
    out.push(l);
  }
  return out.join(" ");
}

//  Parse a fixture file into lead positions. Only FOUR-HAND deals are usable for a double-dummy
//  solve; the teaching fixtures that give one hand only are reported as `partial` and skipped rather
//  than silently padded, because padding a partial deal invents 39 cards.
export function readAuctionPositions(file) {
  const blocks = readPbnBlocks(file);
  const positions = [];
  for (const block of blocks) {
    const event = tag(block, "Event") || "(untitled)";
    const dealText = tag(block, "Deal");
    if (!dealText) continue;
    const hands = dealText.split(/\s+/).map((h) => h.trim());
    const given = hands.filter((h) => h && h !== "-" && h !== "").length;
    const contractTag = tag(block, "Contract");
    const playTag = tag(block, "Play");
    const auctionDealerTag = tag(block, "Auction");
    const body = auctionBody(block);

    const rec = { file: path.basename(file), event, dealText, fourHand: given === 4, playTag };
    if (given !== 4) { positions.push({ ...rec, skipped: `only ${given} of 4 hands are given` }); continue; }

    if (auctionDealerTag && body) {
      const dealer = SEAT_OF[auctionDealerTag.toUpperCase()];
      if (dealer === undefined) { positions.push({ ...rec, skipped: `bad [Auction "${auctionDealerTag}"]` }); continue; }
      const r = resolveAuction(dealer, body);
      if (r.error) { positions.push({ ...rec, skipped: r.error }); continue; }
      if (r.passedOut) { positions.push({ ...rec, skipped: "the auction is passed out - there is no contract" }); continue; }
      positions.push({
        ...rec, ...r,
        contractFromTag: contractTag,
        agreesWithTag: contractTag ? contractTag.toUpperCase() === r.contract.toUpperCase() : null,
        leaderAgreesWithPlayTag: playTag ? SEAT_OF[playTag.toUpperCase()] === r.leader : null,
      });
      continue;
    }

    //  no auction: a contract tag alone does not say who declared it, so it is reported, not guessed
    positions.push({
      ...rec,
      skipped: contractTag
        ? `contract ${contractTag} is given without an auction, so the declarer is not determined`
        : "no auction and no contract",
      auctionProvenance: "synthetic",
    });
  }
  return positions;
}

//  The four fixtures that record BOTH an auction and the expected opening leader. This is the
//  parser's own acceptance test: if the declarer rule is wrong, at least one of these reddens.
export const LEADER_FIXTURES = [
  { event: "Opening Lead in Declarer's 2nd Bid Suit", dealer: "W", bids: "1H Pass 1N Pass 2S Pass Pass Pass", expectContract: "2S", expectDeclarer: "West", expectLeader: "North" },
  { event: "Opening Lead in Suit with 4th Best of Partner's Suit", dealer: "W", bids: "Pass 1H 2D 2S 4D 4S Pass Pass Pass", expectContract: "4S", expectDeclarer: "South", expectLeader: "West" },
  { event: "Opening Lead in Suit ignore Partner's Suit if 1D", dealer: "E", bids: "1D 4S Pass Pass Pass", expectContract: "4S", expectDeclarer: "South", expectLeader: "West" },
  { event: "Opening Lead in Suit without Partner's Suit", dealer: "E", bids: "Pass 1H 2D 2S Pass 4S Pass Pass Pass", expectContract: "4S", expectDeclarer: "North", expectLeader: "East" },
];

export function selfTest(check) {
  let bad = 0;
  LEADER_FIXTURES.forEach((f, i) => {
    const r = resolveAuction(SEAT_OF[f.dealer], f.bids);
    const ok = r.contract === f.expectContract && r.declarerName === f.expectDeclarer && r.leaderName === f.expectLeader;
    if (!ok) bad++;
    check(`auction-fixture-${i + 1}-${f.expectContract}-${f.expectDeclarer[0]}-${f.expectLeader[0]}`, ok,
      ok ? `"${f.event}": ${r.contract} by ${r.declarerName}, ${r.leaderName} leads` :
        `"${f.event}": expected ${f.expectContract} by ${f.expectDeclarer}, ${f.expectLeader} leads; got ${JSON.stringify(r).slice(0, 160)}`);
  });
  //  a truncated auction must be refused rather than read as a contract
  const trunc = resolveAuction(0, "1NT Pass");
  check("auction-truncated-refused", !!trunc.error, trunc.error || JSON.stringify(trunc).slice(0, 120));
  //  an all-pass auction is passed out, not a contract
  const passed = resolveAuction(0, "Pass Pass Pass Pass");
  check("auction-passed-out", !!passed.passedOut, JSON.stringify(passed).slice(0, 120));
  //  the declaring side is the side that first bid the strain, even when the opponents bid it later
  const steal = resolveAuction(0, "1H 1S 2H 4S Pass Pass Pass");
  check("auction-first-of-side-declares",
    steal.contract === "4S" && steal.declarerName === "East" && steal.leaderName === "South",
    `${steal.contract} by ${steal.declarerName}, ${steal.leaderName} leads`);
  void PARTNER;
  return bad;
}
