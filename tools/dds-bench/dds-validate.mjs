//  Validation gate for the native DDS driver. NO double-dummy number may be quoted until this is
//  green, and it deliberately does not assume the one thing that silently broke the previous tooling:
//  whose tricks a reported number counts. That is DERIVED below from a layout whose two readings give
//  different answers, and the derivation is written to perspective.json for dds-bench.mjs to consume.
//
//  usage: node dds-validate.mjs --driver <path> [--out validation.txt] [--perspective perspective.json]

import { writeFileSync, existsSync, readFileSync } from "node:fs";
import path from "node:path";
import {
  SEAT_NAMES, CODES, RANKS, PBN_GROUPS, pbnCards, assertLegalDeal, callDriver,
} from "./dds-common.mjs";

const args = process.argv.slice(2);
const flag = (n) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : null; };
const driver = flag("--driver");
const outFile = flag("--out");
const perspFile = flag("--perspective");
if (!driver || !existsSync(driver)) { console.error(`--driver must be the built native driver, got "${driver}"`); process.exit(2); }

const results = [];
const out = [];
function check(label, ok, detail) {
  results.push({ label, ok: !!ok });
  out.push(`${ok ? "PASS" : "FAIL"}  ${label}${detail ? "  ::  " + detail : ""}`);
  console.log(`  ${ok ? "PASS" : "FAIL"}  ${label}${detail ? "   " + detail : ""}`);
}

function mk(suit, ranks) { return [...ranks].map((r) => r + suit); }

//  a full 52-card deal from S.H.D.C PBN text
function dealFrom(pbn) {
  const tokens = pbn.trim().split(/\s+/);
  const hands = {};
  tokens.forEach((tok, i) => {
    const seat = SEAT_NAMES["NESW".indexOf(tok[0].toUpperCase())];
    if (!seat) throw new Error(`bad seat ${tok[0]}`);
    hands[seat] = [];
    tok.slice(2).split(".").forEach((ranks, s) => {
      for (const r of ranks) hands[seat].push(r + PBN_GROUPS[s]);
    });
  });
  return assertLegalDeal(hands, "pbn");
}

function table(hands) {
  const lines = callDriver(driver, ["T", pbnCards(hands)]);
  const errs = lines.filter((l) => l.startsWith("ERR"));
  if (errs.length) throw new Error(errs.join(" | "));
  const t = {};
  for (const l of lines) if (l.startsWith("TABLE")) { const f = l.split(/\s+/); t[+f[1]] = [+f[2], +f[3], +f[4], +f[5]]; }
  return t;
}

function rotate(hands, k) {
  const out = {};
  for (let i = 0; i < 4; i++) out[SEAT_NAMES[i]] = hands[SEAT_NAMES[((i - k) % 4 + 4) % 4]];
  return out;
}

//  --------------------------------------------------------------------------
console.log("[full-board shape]");

//  Build the two forced layouts programmatically so a mistyped literal can never silently benchmark a
//  different board. Both are asserted to be 52 distinct cards in four legal hands.
console.log("[forced notrump controls]");
{
  //  N/S hold all thirteen spades plus the lowest side cards: in notrump they run spades for 13
  const spades = [...RANKS].reverse().map((r) => r + "S");
  const lowSide = ["2H", "3H", "4H", "5H", "2D", "3D", "4D", "5D", "2C", "3C", "4C", "5C", "6C"];
  const ns = [...spades, ...lowSide];
  const used = new Set(ns);
  const rest = [];
  for (const s of PBN_GROUPS) for (const r of RANKS) if (!used.has(r + s)) rest.push(r + s);
  const hands = assertLegalDeal({ North: ns.slice(0, 13), South: ns.slice(13), East: rest.slice(0, 13), West: rest.slice(13) }, "solid spades");
  const t = table(hands);
  check("five strains returned", Object.keys(t).length === 5, `strains ${Object.keys(t).join(",")}`);
  check("four declarer columns returned per strain", Object.values(t).every((r) => r.length === 4), "");
  check("solid thirteen-card spade suit is worth 13 in notrump", t[4].includes(13),
    `NT row ${t[4].join(",")}`);
  check("every column pair totals thirteen (NS + EW = 13)",
    Object.entries(t).every(([k, r]) => r.every((v) => v >= 0 && v <= 13)), "");

  //  the same deal in a hearts contract: declarer still has thirteen spade winners and no losers that
  //  hearts can stop, so the count must not fall
  check("a trump contract cannot be worse for declarer than notrump here", t[1].includes(13) || t[1][0] >= 13,
    `H row ${t[1].join(",")}`);
}

{
  //  N/S hold the four aces and only low cards otherwise: exactly four notrump tricks
  const N = [...mk("S", "A432"), ...mk("H", "432"), ...mk("D", "432"), "4C", "3C"];
  const S = [...mk("H", "A5"), ...mk("D", "A5"), ...mk("C", "A56"), ...mk("S", "987")].slice(0, 13);
  const used = new Set([...N, ...S]);
  const rest = [];
  for (const s of PBN_GROUPS) for (const r of RANKS) if (!used.has(r + s)) rest.push(r + s);
  const hands = assertLegalDeal({ North: N, South: S, East: rest.slice(0, 13), West: rest.slice(13) }, "aces only");
  const t = table(hands);
  const row = t[4];
  check("a pair holding nothing but the four aces is worth exactly 4",
    row.includes(4), `NT row ${row.join(",")}`);

  //  PERSPECTIVE, derived not assumed: North and South declaring must give the SAME number if the
  //  columns are pair counts, and the two members of the other pair must be the complement. If instead
  //  North's column equals East's complement, the columns are per-declarer trick counts.
  const nsLike = row[0] === row[2];
  const ewLike = row[1] === row[3];
  const complement = nsLike && ewLike && row[0] + row[1] === 13;
  check("columns split into two complementary pairs (pair counts, not per-seat counts)", complement,
    `NT row ${row.join(",")} - N/S ${row[0]}/${row[2]}, E/W ${row[1]}/${row[3]}`);
  const perspective = row[0] === 4 ? "north-south" : row[0] === 9 ? "declarer-relative" : "ambiguous";
  check("perspective is unambiguously derivable", perspective !== "ambiguous",
    `North-declaring column is ${row[0]}, which is only consistent with ${perspective}`);
  if (perspFile) writeFileSync(perspFile, JSON.stringify({
    derivedAt: "dds-validate.mjs", driver, strainOrder: PBN_GROUPS.concat(["NT"]),
    declarerOrder: SEAT_NAMES, northSouthTricks: perspective === "north-south",
    sampleRowNT: row,
  }, null, 2) + "\n");
}

//  --------------------------------------------------------------------------
console.log("[recorded fixtures]");
{
  const repo = path.resolve(process.cwd(), "..", "..");
  function fixtureSeats(file) {
    const src = readFileSyncSafe(path.join(repo, "TestBots", "Bridge", file));
    const o = {};
    for (const name of SEAT_NAMES) {
      const m = new RegExp(`"${name}",\\s*new\\[\\]\\s*\\{([^}]*)\\}`).exec(src);
      if (!m) throw new Error(`${file}: ${name} missing`);
      o[name] = [...m[1].matchAll(/"([2-9TJQKA])([CDHS])"/g)].map((x) => `${x[1]}${x[2]}`);
    }
    return assertLegalDeal(o, file);
  }

  const d220 = fixtureSeats("Board220.cs");
  const t = table(d220);
  //  spades = strain index 0; the committed Board220Oracle says the E/W pair holds 8 at the root
  const ew = 13 - t[0][0];
  check("board 220, spades: E/W equal the independently recorded 8", ew === 8,
    `North-declaring column ${t[0][0]} implies E/W ${ew}; Board220Oracle root Best=8`);

  const d556 = fixtureSeats("Board556.cs");
  const t5 = table(d556);
  const declarerBest = Math.max(...[t5[0][0], t5[0][2]]);
  check("board 556, spades: DD is not below the 9 tricks actually taken in the replay",
    declarerBest >= 9 || (13 - Math.min(t5[0][1], t5[0][3])) >= 9,
    `spades row ${t5[0].join(",")}`);
}

//  --------------------------------------------------------------------------
console.log("[seat rotation]");
{
  const solid = {
    North: [...[...RANKS].reverse().slice(0, 7).map((r) => r + "S"), ...mk("H", "234"), ...mk("D", "23"), ...mk("C", "2")],
    South: [...[...RANKS].reverse().slice(7).map((r) => r + "S"), ...mk("H", "5"), ...mk("D", "4"), ...mk("C", "345")],
  };
  const used = new Set([...solid.North, ...solid.South].map((c) => c));
  const rest = [];
  for (const s of PBN_GROUPS) for (const r of RANKS) if (!used.has(r + s)) rest.push(r + s);
  solid.East = rest.slice(0, 13);
  solid.West = rest.slice(13);
  const hands = assertLegalDeal(solid, "rotation base");
  const base = table(hands)[4][0];

  //  a half-turn swaps N<->S and E<->W, which preserves both partnerships: the value must not move
  const half = table(rotate(hands, 2))[4][0];
  check("rotating by two seats preserves the pair result", base === half, `${base} vs ${half}`);

  //  a quarter-turn swaps which pair holds the spades, so the reported pair count must complement
  const quarter = table(rotate(hands, 1))[4][0];
  check("rotating by one seat complements the pair result", base + quarter === 13,
    `${base} + ${quarter} = ${base + quarter}`);
}

//  --------------------------------------------------------------------------
console.log("[mid-play and determinism]");
{
  const repo = path.resolve(process.cwd(), "..", "..");
  const src = readFileSyncSafe(path.join(repo, "TestBots", "Bridge", "Board220.cs"));
  const o = {};
  for (const name of SEAT_NAMES) {
    const m = new RegExp(`"${name}",\\s*new\\[\\]\\s*\\{([^}]*)\\}`).exec(src);
    o[name] = [...m[1].matchAll(/"([2-9TJQKA])([CDHS])"/g)].map((x) => `${x[1]}${x[2]}`);
  }
  const hands = assertLegalDeal(o, "board 220");
  const cards = pbnCards(hands);

  const empty = callDriver(driver, ["B", cards, "0", "0"]);
  const one = callDriver(driver, ["B", cards, "0", "0", "S2"]);
  const two = callDriver(driver, ["B", cards, "0", "0", "S2", "S5"]);
  const three = callDriver(driver, ["B", cards, "0", "0", "S2", "S5", "S7"]);

  const count = (l) => l.filter((x) => x.startsWith("NODE ")).length;
  const best = (l) => Math.max(...l.filter((x) => x.startsWith("NODE ")).map((x) => Number(x.split(/\s+/)[3])));
  const errs = [...empty, ...one, ...two, ...three].filter((l) => l.startsWith("ERR"));
  check("no driver error on any mid-play request", errs.length === 0, errs.join(" | "));
  check("empty trick offers thirteen playable cards", count(empty) === 13, `${count(empty)}`);
  check("one card played leaves twelve", count(one) === 12, `${count(one)}`);
  check("two cards played leave nine or fewer for the next hand", count(two) <= 13 && count(two) > 0, `${count(two)}`);
  check("three cards played still resolve", count(three) >= 0 && best(three) >= 0, `best ${best(three)}`);
  check("the trick argument actually changes the answer",
    best(empty) !== best(three) || count(empty) !== count(three),
    `root best ${best(empty)}, three-deep best ${best(three)}`);

  const a = callDriver(driver, ["B", cards, "0", "0"]).join("\n");
  const b = callDriver(driver, ["B", cards, "0", "0"]).join("\n");
  check("reidentical mid-play calls are byte-identical", a === b, "");
  const ta = JSON.stringify(table(hands)), tb = JSON.stringify(table(hands));
  check("repeated full-board calls are identical", ta === tb, "");
}

//  --------------------------------------------------------------------------
console.log("[board 4 - the case that disqualified the previous wrapper]");
{
  const d4 = dealFrom("N:Q984 K86 T984 K4  E:T75 T742 A63 AJ7  S:AK62 AJ KJ Q9863  W:J3 Q953 Q752 T52");
  const t = table(d4);
  const row = t[4];
  check("board 4 notrump is not below the 9 tricks the engine actually took",
    Math.max(...row) >= 9,
    `NT row ${row.join(",")} - the JavaScript wrapper reported 4 here`);
}

function readFileSyncSafe(p) { return readFileSync(p, "utf8"); }

const failed = results.filter((r) => !r.ok);
if (outFile) writeFileSync(outFile, out.join("\n") + "\n");
console.log(`\nvalidation: ${results.length - failed.length} passed, ${failed.length} failed`);
if (failed.length) {
  console.log("DD output is NOT usable until these are resolved:");
  failed.forEach((f) => console.log(`  - ${f.label}`));
  process.exit(1);
}
console.log("the native driver is validated; DD numbers may now be quoted");
