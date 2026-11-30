//  Opening-lead regret for positions whose contract comes from a REAL authored auction.
//
//  This is the Priority-C measurement. Three quantities that are routinely confused are kept
//  strictly apart, and this file produces only the first:
//
//    1. DD MINIMAX REGRET   what this file computes. For a position, the best legal lead is worth
//                           B defence tricks under perfect follow-up by both sides; a lead worth
//                           v has regret B - v. No engine is involved, so the number is a property
//                           of the position alone and is comparable across engine versions.
//    2. FIXED-ENGINE CONTINUATION REGRET
//                           the same lead, but the rest of the hand played by a frozen engine.
//                           Produced by TestBots/Bridge/TestBridgeLeadBenchmark.cs, not here.
//    3. ACTUAL SELF-PLAY OUTCOME
//                           both sides played by the current engine. Not a ceiling, and it may
//                           legitimately exceed a DD figure - see tools/dds-bench/README.md.
//
//  Averaging any two of these is meaningless and dd-join.mjs refuses to.
//
//  Provenance: a position carries auctionProvenance "authored" when the source PBN has an [Auction]
//  block, and "synthetic" when the contract was assumed because the source has none. The deck
//  test-fixtures/tournaments/nt-ab-deck.pbn has NO auctions at all, so every position taken from it
//  is synthetic and is labelled that way in the CSV.
//
//  usage:
//    node dds-auction-leads.mjs --backend native --driver <path> --out <csv> [--repo <root>]
//    node dds-auction-leads.mjs --backend oracle --out <csv> [--repo <root>]
//    node dds-auction-leads.mjs --inventory-only --out <csv> [--repo <root>]

import { writeFileSync, existsSync, readdirSync, statSync } from "node:fs";
import path from "node:path";
import { SEAT_NAMES, parseDeal, assertLegalDeal, pbnCards } from "./dds-common.mjs";
import { actorChoices, nativeBackend, jsOracleBackend } from "./dds-backends.mjs";
import { readAuctionPositions, selfTest } from "./dds-auction.mjs";

const args = process.argv.slice(2);
const flag = (n, d) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : d; };
const has = (n) => args.includes(n);

const repo = flag("--repo", process.env.GITHUB_WORKSPACE || path.resolve(import.meta.dirname ?? ".", "..", ".."));
const outPath = flag("--out", "dd-auction-lead-regret.csv");
const which = flag("--backend", has("--inventory-only") ? "none" : "oracle");

//  the parser is asserted before it is used to pick a single position
{
  const results = [];
  const bad = selfTest((id, ok, detail) => {
    results.push({ id, ok });
    console.log(`  ${ok ? "PASS" : "FAIL"}  ${id}${detail ? "   " + detail : ""}`);
    return ok;
  });
  const failed = results.filter((r) => !r.ok);
  console.log(`auction parser: ${results.length - failed.length}/${results.length} passed, ${bad} rule violation(s)`);
  if (failed.length) { console.error("::error::the auction parser does not reproduce the fixtures' own recorded opening leaders"); process.exit(1); }
}

function walk(dir, out = []) {
  for (const e of readdirSync(dir)) {
    if (["node_modules", ".git", "bin", "obj", "dist"].includes(e)) continue;
    const p = path.join(dir, e);
    if (statSync(p).isDirectory()) walk(p, out);
    else if (e.toLowerCase().endsWith(".pbn")) out.push(p);
  }
  return out;
}

const files = walk(path.join(repo, "TestBots")).map((f) => f.replace(/\\/g, "/"));
const all = [];
for (const f of files) all.push(...readAuctionPositions(f));

const usable = all.filter((p) => p.fourHand && p.contract && p.leader !== undefined);
const skipped = all.filter((p) => p.skipped);
console.log(`fixtures: ${files.length} PBN files under TestBots/, ${all.length} blocks, ` +
  `${usable.length} four-hand positions with an authored auction, ${skipped.length} skipped`);

//  a contract tag that disagrees with the auction, or a leader that disagrees with the fixture's own
//  [Play] tag, means the parser is wrong - those fixtures are the ground truth
const disagreements = usable.filter((p) => p.agreesWithTag === false || p.leaderAgreesWithPlayTag === false);
for (const d of disagreements)
  console.log(`  MISMATCH ${d.file} "${d.event}": parsed ${d.contract} by ${d.declarerName}, ` +
    `tag contract ${d.contractFromTag}, tag play ${d.playTag}`);
if (disagreements.length) {
  console.error(`::error::${disagreements.length} position(s) contradict their own fixture tags - refusing to publish regret`);
  process.exit(1);
}

const rows = ["file,event,strain,level,contract,declarer,leader,auctionProvenance,lead,defenceTricks,declarerTricks,regret,bestLead,legalLeads,spread,note"];
const inventory = [];

let backend = null;
if (which === "native") backend = nativeBackend({ driver: flag("--driver", "") });
else if (which === "oracle") backend = await jsOracleBackend({ nodeBudget: Number(flag("--node-budget", "400000")), timeoutMs: Number(flag("--timeout-ms", "20000")) });

let solved = 0, unsolvable = 0;
for (const p of usable) {
  let hands;
  try { hands = assertLegalDeal(parseDeal(p.dealText, p.event), p.event); }
  catch (e) { console.log(`  SKIP ${p.event}: ${e.message}`); unsolvable++; continue; }

  //  the fixture's own [Play] tag, when present, is the authority on who leads
  const leaderIdx = p.playTag ? SEAT_NAMES.indexOf({ N: "North", E: "East", S: "South", W: "West" }[p.playTag.toUpperCase()]) : p.leader;
  inventory.push({
    file: p.file, event: p.event, contract: p.contract, strain: p.strain, level: p.level,
    declarer: p.declarerName, leader: SEAT_NAMES[leaderIdx], provenance: p.auctionProvenance,
    cards: pbnCards(hands).length,
  });

  if (!backend) continue;
  let r;
  try {
    r = actorChoices(backend, hands, p.strain, leaderIdx, [], `${p.file} ${p.event}`);
  } catch (e) {
    const msg = String(e.message || e);
    unsolvable++;
    console.log(`  UNSOLVED ${p.file} "${p.event}" ${p.contract}: ${msg.slice(0, 140)}`);
    continue;
  }
  solved++;
  const best = r.bestCards[0];
  for (const c of r.choices) {
    //  the leader is the defence, so the actor's own tricks ARE the defence's tricks
    rows.push([
      p.file, JSON.stringify(p.event), p.strain, p.level, p.contract, p.declarerName,
      SEAT_NAMES[leaderIdx], p.auctionProvenance, c.card,
      c.actorTricks, 13 - c.actorTricks, c.regret, best, r.choices.length, r.spread, "",
    ].join(","));
  }
  console.log(`  ${p.contract} by ${p.declarerName}, ${SEAT_NAMES[leaderIdx]} leads: best ${r.bestActorTricks} ` +
    `for the defence via ${r.bestCards.join("/")}, spread ${r.spread}, mean regret ${r.meanRegret.toFixed(2)}`);
}

if (has("--inventory-only") || !backend) {
  const inv = ["file,event,contract,strain,level,declarer,leader,auctionProvenance,cardsStringChars"];
  for (const i of inventory) inv.push([i.file, JSON.stringify(i.event), i.contract, i.strain, i.level, i.declarer, i.leader, i.provenance, i.cards].join(","));
  writeFileSync(outPath, inv.join("\n") + "\n");
  console.log(`wrote ${inventory.length} inventory rows -> ${outPath} (no solver was run)`);
  process.exit(0);
}

writeFileSync(outPath, rows.join("\n") + "\n");
console.log(`wrote ${rows.length - 1} lead rows for ${solved} positions -> ${outPath} (${unsolvable} unsolved/skipped)`);
if (!solved) {
  console.error("::error::no position could be solved - publishing an empty regret table would look like a green run");
  process.exit(1);
}

//  A regret table in which every lead is worth the same everywhere is not a measurement.
{
  const byPosition = {};
  for (const r of rows.slice(1)) {
    const f = r.split(",");
    const k = `${f[0]}|${f[1]}`;
    (byPosition[k] ??= []).push(Number(f[11]));
  }
  const spreads = Object.values(byPosition).map((v) => Math.max(...v) - Math.min(...v));
  const mean = spreads.reduce((a, b) => a + b, 0) / (spreads.length || 1);
  const flat = spreads.filter((s) => s === 0).length;
  console.log(`regret spread: mean ${mean.toFixed(2)} tricks, ${flat}/${spreads.length} positions flat`);
  if (mean <= 0) { console.error("::error:: every lead has zero regret - the encoding, not the defence, is broken"); process.exit(1); }
}
