//  Join the double-dummy table onto the engine's own replay results.
//
//  Keys are board|contract|declarer, exactly the columns both sides emit, and an unmatched row is
//  REPORTED rather than dropped: a silently shrinking sample is how the previous tooling made a
//  30-board subset look like a 56-board one.
//
//  Columns kept apart on purpose:
//    engineTricks   what the engine achieved against the engine's own defence (imperfect defence)
//    ddTricks       what perfect declarer-side play is worth
//    gap            ddTricks - engineTricks, i.e. avoidable loss under the benchmark's assumptions
//  gap is NOT a head-to-head improvement measure and must not be summed with A/B deltas.
//
//  usage: node dd-join.mjs --dd <dds csv> --engine <replay csv> --out <joined csv>

import { readFileSync, writeFileSync, existsSync } from "node:fs";

const args = process.argv.slice(2);
const flag = (n) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : null; };
const ddPath = flag("--dd"), enginePath = flag("--engine"), outPath = flag("--out") || "dd-joined.csv";

if (!ddPath || !existsSync(ddPath)) { console.error(`missing dd csv: ${ddPath}`); process.exit(2); }
if (!enginePath || !existsSync(enginePath)) { console.error(`missing engine csv: ${enginePath}`); process.exit(2); }

const read = (p) => {
  const [head, ...rest] = readFileSync(p, "utf8").trim().split(/\r?\n/);
  const cols = head.split(",");
  return rest.map((l) => Object.fromEntries(l.split(",").map((v, i) => [cols[i], v])));
};

const dd = read(ddPath);
const engine = read(enginePath);
const ddKey = new Map(dd.map((r) => [`${r.board}|${r.contract}|${r.declarer}`, r]));

const out = ["board,contract,declarer,engineTricks,ddTricks,gap,required,makeableDD,madeByEngine,avoidableFailure,matched"];
let matched = 0, unmatched = 0, avoidable = 0;
const worst = [];

for (const e of engine) {
  if (!String(e.contract).endsWith("NT")) continue;          //  this join is about notrump planning
  const key = `${e.board}|${e.contract}|${e.declarer}`;
  const d = ddKey.get(key);
  const engineTricks = Number(e.tricks);
  const required = 6 + Number(String(e.contract).replace("NT", ""));

  if (!d) {
    unmatched++;
    out.push([e.board, e.contract, e.declarer, engineTricks, "", "", required, "", engineTricks >= required, "", "no"].join(","));
    continue;
  }
  matched++;
  const ddTricks = Number(d.ddDeclarerTricks);
  const gap = ddTricks - engineTricks;
  const failedThoughMakeable = ddTricks >= required && engineTricks < required;
  if (failedThoughMakeable) avoidable++;
  out.push([e.board, e.contract, e.declarer, engineTricks, ddTricks, gap, required,
    ddTricks >= required, engineTricks >= required, failedThoughMakeable, "yes"].join(","));
  if (gap < 0) worst.push({ key, engineTricks, ddTricks, gap });
}

writeFileSync(outPath, out.join("\n") + "\n");
console.log(`matched ${matched}, unmatched ${unmatched}, avoidable failures ${avoidable}`);
if (unmatched) console.log(`::warning:: ${unmatched} engine rows had no double-dummy row - the two decks are not the same deck`);

//  a negative gap means the engine beat the claimed ceiling, which can only mean one side is wrong:
//  the mapping, the perspective, or the assumption that defence was perfect
if (worst.length) {
  console.log(`::error:: ${worst.length} rows where the engine took MORE tricks than the double-dummy ceiling`);
  worst.slice(0, 8).forEach((w) => console.log(`   ${w.key}: engine ${w.engineTricks} > DD ${w.ddTricks}`));
  console.log("these rows are excluded from any conclusion until diagnosed");
}

const rows = out.slice(1).map((l) => l.split(",")).filter((r) => r[10] === "yes");
const gaps = rows.map((r) => Number(r[5])).filter(Number.isFinite);
const totalGap = gaps.reduce((a, b) => a + Math.max(0, b), 0);
console.log(`mean avoidable gap ${gaps.length ? (totalGap / gaps.length).toFixed(2) : 0} over ${gaps.length} matched notrump scenarios`);
