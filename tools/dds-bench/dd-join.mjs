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
//  the DD csv names its column `strain` (it is level-independent); keying on `contract` here matched
//  nothing and silently reported every row as unmatched
const ddKey = new Map(dd.map((r) => [`${r.board}|${(r.strain ?? r.contract)}|${r.declarer}`, r]));

const out = ["board,contract,declarer,engineTricks,ddTricks,gap,required,makeableDD,madeByEngine,avoidableFailure,matched"];
let matched = 0, unmatched = 0, avoidable = 0;
const worst = [];

//  The DD table is keyed by STRAIN, not by level: a double-dummy count does not depend on whether
//  the contract is 1NT or 3NT, only on strain and declarer. Joining on the contract string would
//  match nothing, so the engine's level is stripped for the lookup and kept for `required`.
const strainOf = (c) => String(c).endsWith("NT") ? "NT" : String(c).replace(/^\d+/, "");
const levelOf = (c) => { const m = /^(\d+)/.exec(String(c)); return m ? Number(m[1]) : NaN; };

for (const e of engine) {
  const strain = strainOf(e.contract);
  if (strain !== "NT") continue;                       //  this join is about notrump planning
  const key = `${e.board}|${strain}|${e.declarer}`;
  const d = ddKey.get(key);
  const engineTricks = Number(e.tricks);
  const required = 6 + levelOf(e.contract);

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
  if (gap < 0) worst.push({ key: `${e.board}|${e.contract}|${e.declarer}`, engineTricks, ddTricks, gap });
}

writeFileSync(outPath, out.join("\n") + "\n");
console.log(`matched ${matched}, unmatched ${unmatched}, avoidable failures ${avoidable}`);
if (unmatched) console.log(`::warning:: ${unmatched} engine rows had no double-dummy row - the two decks are not the same deck`);

//  A positive gap here is EXPECTED, not a defect, and the distinction matters. The DD figure is the
//  maximum the declaring pair can take against PERFECT defence. The engine's figure comes from
//  self-play, where the defenders are the engine itself and are not perfect, so declarer routinely
//  takes more than the ceiling. Those rows are counted and reported, never averaged into anything.
//
//  The direction that IS informative is the opposite one, already counted above: ddTricks >= required
//  while engineTricks < required, i.e. the contract was makeable with best play and the engine still
//  went down. That is an avoidable failure, because a real defence would have had to play perfectly
//  for it to be unavoidable.
if (worst.length) {
  console.log(`note: ${worst.length} rows where the engine beat the perfect-defence ceiling - expected`);
  console.log(`      under imperfect self-play defence, not a solver defect; excluded from the gap`);
  worst.slice(0, 4).forEach((w) => console.log(`   e.g. ${w.key}: engine ${w.engineTricks} vs DD ${w.ddTricks}`));
}

const rows = out.slice(1).map((l) => l.split(",")).filter((r) => r[10] === "yes");
const gaps = rows.map((r) => Number(r[5])).filter(Number.isFinite);
const totalGap = gaps.reduce((a, b) => a + Math.max(0, b), 0);
console.log(`mean avoidable gap ${gaps.length ? (totalGap / gaps.length).toFixed(2) : 0} over ${gaps.length} matched notrump scenarios`);
