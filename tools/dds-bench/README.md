#  Native DDS benchmark - development only

Offline double-dummy evaluation for notrump declarer planning. **Nothing here is a production
dependency.** No workflow other than `workflow_dispatch` can start it, it holds no credentials, it has
read-only `contents` permission, it cannot deploy, and it is bounded by `timeout-minutes: 20`.

## Why a Linux runner

Every option on the development host failed for a measured reason, not a guess:

| option | outcome |
|---|---|
| official DDS Windows releases | x86 binaries (PE machine `0x014C`); host is ARM64, and the DLL cannot be loaded |
| building DDS here | no C++ toolchain: `cl`, `clang`, `g++`, `cmake` all absent |
| `@bridge-tools/dd` 0.2.2 (WASM) | errors on 26 of 56 deck boards, returns raw dds codes (`160`, `-147`), leaks state between calls, and ignores its `trick` argument |
| in-house JS minimax (Greta) | exact and deterministic, but exhausts a 3.7 GB heap on a full 13-card board |
| bundled zero-window JS | solves 7-card positions in ~0.5 s, intractable at 13 cards |

An Ubuntu runner has `g++`, so the documented upstream makefile works. The repository is **public**, so
GitHub-hosted minutes cost nothing.

## Pinned upstream

`dds-bridge/dds` at commit **`8d75755c8df81999557758c9757514edb94017bc`** (tag `v2.9.0`), built with
`src/Makefiles/Makefile_linux_static` - the documented Linux method for that release. `v3.1.1` exists
but needs Bazel plus a pinned LLVM 21.1.8 toolchain, which is more infrastructure than a benchmark
justifies. The workflow fetches the **SHA**, not the tag, and asserts the checkout matches it.

## Verified API (read from the pinned tree, not recalled)

An earlier draft of `dds_driver.cpp` assumed the wrong names and would not have compiled. The pinned
headers say:

| thing | actual |
|---|---|
| header | `include/dll.h` — lowercase; `Portab.h` does not exist and Linux is case-sensitive |
| full board | `CalcDDtablePBN(ddTableDealPBN{char cards[80]}, ddTableResults*)` |
| result | `resTable[5][4]` = `[strain][declarer]`, hand order `0=N 1=E 2=S 3=W`, strain order `S H D C NT` |
| mid-play | `SolveBoardPBN(dealPBN, target, solutions, mode, futureTricks*, thrId)` |
| position | `dealPBN{ trump, first, currentTrickSuit[3], currentTrickRank[3], remainCards[80] }` — up to three cards may already be on the trick, ranks `2..14`, `0` = not played |
| per-card answers | `futureTricks{ nodes, cards, suit[13], rank[13], equals[13], score[13] }` |
| success | `RETURN_NO_FAULT == 1`, **not** `0` |
| Linux note | call `SetMaxThreads(0)` first, per the upstream docs — and see the memory defect below |

The deal string is `"N:... E:... S:... W:..."`, suits dot-separated, voids empty — 75 characters worst
case, which is why the field is `char[80]`. When the first hand carries a prefix other than `N:`, the
four hands are listed **clockwise from that seat**, not from North; `dds-common.mjs parseDeal` handles
that, and two fixtures in `TestBots/Bridge/SAYC/1NT Basic.pbn` only make sense under that reading.

## Whose tricks an answer counts (quoted, not assumed)

`doc/dll-description.md`, SolveBoard: *"the target is the number of tricks to be won (at least) by the
side to play"*, and `target = -1, solutions = 1` means *"Find the maximum number of tricks for the side
to play."* Which hand that is comes from `src/SolverIF.cpp:154-158`:

```cpp
thrp->iniDepth = cardCount - 4;              // cardCount = cards in remainCards
int handRelFirst = (48 - iniDepth) % 4;      // == (52 - cardCount) % 4 == cards already on the trick
int handToPlay   = handId(dl.first, handRelFirst);   // src/dds.h:44  (hand + relative) & 3
```

So the answer belongs to the pair containing **`(first + cardsOnTrick) & 3`** — `first`'s own pair only
when 0 or 2 cards are on the trick, and the **opposing** pair when 1 or 3 are. Three consequences that
were each gotten wrong once and are now pinned:

* an **opening lead probe** (`C`, one card on the trick) answers for the **declaring** pair, because the
  leader is declarer's LHO. The defence's tricks are `totalTricks - score`. The first lead table
  reported the raw score as the defence's, inverting every regret in it.
* the **opening leader** is declarer's **LHO**, `(declarer + 1) & 3`. Upstream agrees:
  `src/CalcTables.cpp` stores the solve made with `first = k` at declarer `rho[k] = (k + 3) & 3`. The
  first lead table used `(declarer + 3) & 3`, i.e. the wrong defender.
* `totalTricks = ceil(cardsInRemain / 4)` (`src/SolverIF.cpp:1052-1056`), so "13 minus it" is only
  correct on a full board. `dds-semantics.mjs` derives it for every position size.

What is **not** a theorem: `resTable[strain][North] == resTable[strain][South]`. The two declarers of a
pair face *different* opening leaders, so their double-dummy values can differ. Measured on the real
native table (672 rows, run 46299071478): **11 of 168** board/strain groups have `North != South` and
11 have `East != West`, with a largest difference of 2 tricks. An arm asserting that equality can
redden on a perfectly correct solve, so it was replaced by the relation that *is* valid — each table
cell must equal `totalTricks - SolveBoard(first = lho[declarer])`.

## Known upstream defect: `Memory::GetPtr: 0 vs. 0`

The intermittent abort in run [46307826628](https://github.com/xewonder/BridgeMind-Play/actions/runs/46307826628)
is **not** a threading, `SolveAllChunks` or MaxMemory misconfiguration. It is a memory-probe failure,
and the chain is fully determined by the pinned source:

1. `src/System.cpp System::GetHardware()` on Linux reads available memory with
   `popen("free -k | tail -n+3 | head -n1 | awk '{print $NF}'")`. On an image whose third `free -k`
   line is `Swap:`, that value is the runner's **free swap**, which is 0 on a swap-less host.
2. `src/Init.cpp SetResources()` computes `memMaxMB = min(1.3 * maxMemoryMB, (int)(0.70 *
   kilobytesFree / 1024), cap)` → **0**.
3. With `memMaxMB < THREADMEM_SMALL_MAX_MB` (30, `src/dds.h`), it takes the branch
   `noOfThreads = (int)(memMaxMB / 30)` → **0 threads**.
4. `System::RegisterParams(0, ...)` returns `RETURN_THREAD_INDEX` **without** changing
   `System::numThreads`, which keeps its constructor default of **1** (`src/System.cpp System::Reset`).
   `memory.Resize` is therefore never called, so `Memory::nThreads` stays **0**.
5. `src/SolverIF.cpp:76-83 SolveBoard()` gates on `sysdep.ThreadOK(0)` — true, because `numThreads` is
   1 — then calls `memory.GetPtr(0)`, which for `thrId >= nThreads` prints
   `Memory::GetPtr: 0 vs. 0` and calls **`exit(1)`** (`src/Memory.cpp GetPtr`).

`SetMaxThreads(1)` cannot prevent this (the division by 30 happens *after* the request is clamped), and
neither can `SetResources(m, t)`, because `memMaxMB` is the **minimum** with 70% of the probed value.
`doc/dll-description.md` says a failed detection *"defaults to 1 thread which is allowed to use the
maximum memory size per thread"* — the pinned commit does not implement that documented fallback.
**That gap is the defect.**

It is intermittent because it depends on host state, not on code: run
[46299071478](https://github.com/xewonder/BridgeMind-Play/actions/runs/46299071478) (green, 20/20) and
run 46307826628 (abort) used the **same image** `ubuntu-26.04 / 20261122.9.1`, the **same runner**
`2.338.2`, and a driver whose `SetMaxThreads(1)` call is byte-identical between the two commits
(`bcd4e5a` → `ef8518b` changed only the additive `BATCH` handler).

The workflow now (a) prints `free -k` and the exact upstream expression, (b) runs `driver PROBE`, which
replicates the `SetResources` arithmetic and prints the thread count it implies, (c) enables a
runner-local swapfile if that count is 0 and re-checks, and (d) fails with this diagnosis named rather
than letting a solve abort two steps later. The driver's `PROBE` deliberately does **not** call
`GetDDSInfo`: `System::GetThreadSizes` indexes `memory.threadSizes` for `i < numThreads`, which is an
out-of-bounds read on an empty vector in exactly this state.

**Threading configuration actually used.** `src/Makefiles/Makefile_linux_static` sets
`THREADING = $(THR_BOOST) $(THR_OPENMP) $(THR_STL)`, and `src/System.cpp System::Reset` picks *"the
first of any multi-threading system defined"* in the order WINAPI, OpenMP, GCD, Boost, STL — so this
build runs **OpenMP**. With `SetMaxThreads(1)`, `RunThreadsOpenMP` does `omp_set_num_threads(1)` and a
single `#pragma omp for` iteration, i.e. one thread, in process order, with one private transposition
table. A no-Boost single-thread build is available at this version through the makefile's own documented
`THREADING` knob and would make `RunThreads()` literally `(*fptr)(0)`; it is **not** adopted, because
the numbers cannot change at one thread, the build compiles with `-Werror`, and swapping it in
untested would add risk without addressing the memory probe.

## Files

| file | role |
|---|---|
| `../../.github/workflows/dds-benchmark.yml` | manual dispatch, memory preflight, build, validate, benchmark, upload |
| `dds_driver.cpp` | calls `CalcDDtablePBN` and `SolveBoardPBN`; one line per request; `PROBE` diagnoses the thread/memory configuration |
| `dds-common.mjs` | the seat/suit/PBN mapping, defined **once** |
| `dds-semantics.mjs` | the position contract — `handRelFirst`, `handToPlay`, `totalTricks`, legality — with an upstream citation per rule |
| `dds-backends.mjs` | the native driver and the independent JS oracle behind one interface, plus `actorChoices` and deliberately broken backends |
| `dds-controls.mjs` | pinned control positions; `--derive` re-derives every pinned value with the oracle |
| `dds-checks.mjs` | the arm list shared by the CI gate and the local oracle run |
| `dds-local-bench.mjs` | runs everything above locally against the oracle and the real native table artifact |
| `dds-validate.mjs` | the gate. No DD number may be quoted while it fails |
| `dds-bench.mjs` | full-board table, plus mid-play nodes from the replay's own node dump |
| `dds-leads.mjs` | DD minimax regret for every legal opening lead of every deck board/contract |
| `dds-auction.mjs` | derives contract, declarer and opening leader from a real authored `[Auction]` |
| `dds-auction-leads.mjs` | lead regret for the auction-derived positions, labelled `authored` or `synthetic` |
| `dd-join.mjs` | joins DD to the engine CSV and reports unmatched rows instead of hiding them |

## Gate before use

`dds-validate.mjs` asserts things that can only be right if the mapping, the perspective and the trick
handling are all correct:

- a solid thirteen-card spade suit is worth thirteen in notrump for either declarer;
- a pair holding nothing but the four aces is worth exactly four;
- both pairs total thirteen for **every** strain;
- board 220 reproduces the eight E/W tricks recorded independently in `Board220Oracle`;
- board 556 is not below the nine tricks actually taken in the replay;
- board 4 - the position that produced the old wrapper's impossible `4` - is at least the nine tricks
  the engine took;
- an opening lead offers thirteen choices, one card later twelve, so `trick` is honoured;
- switching declarer North to East changes whose tricks are reported;
- repeated identical calls are byte-identical;
- after one card is played the answer is reported for the **opposing** pair (this used to assert only
  that *an* answer came back, which let it pass while the driver mislabelled every mid-trick number);
- every declarer column equals `13 - SolveBoard(first = lho[declarer])`.

On top of those, `dds-checks.mjs` runs the same arm list against both backends: pinned per-card values
for three control positions, the side-to-play rule at 1, 2 and 3 cards on the trick, the
`totalTricks = ceil(cardsInRemain / 4)` formula, the full pinned 5x4 table, four-seat rotation
invariance over all 20 cells x 3 rotations, determinism over three repeats, `B`-versus-`C` agreement,
the driver's own printed pair label versus the position's, scores inside their own trick total, and the
forced-play encoding regression for `ef8518b` - both that the clean encoding is legal and that the
stale one (led card left in `remainCards`) is **rejected** before it reaches the library.

### Non-vacuity, and how it is proved

A flat result table is **not** by itself evidence of a broken solve - plenty of real positions are
flat. What proves a solve is broken is a control that *must* be non-flat coming back flat. Each control
in `dds-controls.mjs` therefore carries a `minSpread`, and `dds-local-bench.mjs` runs the whole arm list
against five deliberately broken backends - `flat`, `inverted-perspective`, `stale-remainCards`,
`nondeterministic`, `wrong-total-tricks` - and requires each one to be caught. Measured locally:
26, 10, 1, 12 and 3 arms reddened respectively. An arm that cannot fail is not reported as a pass.

## Reading the output

`gap = ddTricks - engineTricks` is the distance to perfect **declarer-side** play. It is *not* a
head-to-head improvement figure and must never be added to an A/B delta: the engine's numbers come from
playing against its own imperfect defence, so a self-play result can legitimately exceed a ceiling
computed under a different assumption. `dd-join.mjs` flags any such row as an error instead of
accepting it, and reports unmatched rows rather than quietly shrinking the sample.

Three different lead numbers must never be averaged together:

1. **DD minimax regret** - `dds-leads.mjs` / `dds-auction-leads.mjs`. Perfect follow-up by both sides.
   A property of the position, so it is comparable across engine versions.
2. **Fixed-engine continuation regret** - the same lead, the rest of the hand played by a frozen
   engine (`TestBots/Bridge/TestBridgeLeadBenchmark.cs`).
3. **Actual self-play outcome** - both sides played by the current engine. May legitimately exceed (1).

## Honest status

The driver **has** been executed: run
[46299071478](https://github.com/xewonder/BridgeMind-Play/actions/runs/46299071478) at commit `bcd4e5a`
built it on `ubuntu-26.04`, passed the validation gate 20/20 and produced a 672-row full-board table.
The next run, `46307826628` at `ef8518b`, aborted in `Memory::GetPtr: 0 vs. 0` on the same image; the
cause and the preflight that now guards it are documented above. **The arms added since `bcd4e5a` have
not yet run against the native library** - they have only been run against the independent JS oracle.
Treat the next green CI validation as the point at which native numbers become quotable again.

Nothing here can be exercised natively on the development host: the official DDS Windows releases are
x86 and the host is ARM64, and there is no C++ toolchain. The local path is the JS oracle, which is
exact but cannot solve a 13-card board - measured 2026-11-30, `solveDoubleDummy` on board 1 of the deck
aborted with **exit 134** (V8 "Ineffective mark-compacts near heap limit") at **5.93 GB resident**,
`nodeBudget 5e7`, 120 s timeout. Local arms that need a full board are reported as SKIP with a reason,
never as PASS.

`dds-local-bench.mjs` imports that oracle from `../dd-bench/vendor/bridgeSolverMinimax.js`. `tools/dd-bench/`
is dev-host benchmark tooling and is deliberately **not tracked** by this repository, so the local bench
does not run on a fresh clone; it exits 2 with a message naming the three files it needs. The CI gate
never touches it - `dds-validate.mjs` uses the native backend only.

## Engine isolation

DDS is never reachable from `TricksterBots`, `BridgeMindPlay.Api` or the Dockerfile. Production card
selection continues to see only the two declaring hands and the cards already played.
