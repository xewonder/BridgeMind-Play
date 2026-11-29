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
| Linux note | call `SetMaxThreads(0)` first, per the upstream docs |

The deal string is `"N:... E:... S:... W:..."`, suits dot-separated, voids empty — 75 characters worst
case, which is why the field is `char[80]`.


## Files

| file | role |
|---|---|
| `../../.github/workflows/dds-benchmark.yml` | manual dispatch, build, validate, benchmark, upload |
| `dds_driver.cpp` | calls `CalcDDtablePBN` and `SolveBoardPBN`; one line per request |
| `dds-common.mjs` | the seat/suit/PBN mapping, defined **once** |
| `dds-validate.mjs` | the gate. No DD number may be quoted while it fails |
| `dds-bench.mjs` | full-board table, plus mid-play nodes from the replay's own node dump |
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
- repeated identical calls are byte-identical.

## Reading the output

`gap = ddTricks - engineTricks` is the distance to perfect **declarer-side** play. It is *not* a
head-to-head improvement figure and must never be added to an A/B delta: the engine's numbers come from
playing against its own imperfect defence, so a self-play result can legitimately exceed a ceiling
computed under a different assumption. `dd-join.mjs` flags any such row as an error instead of
accepting it, and reports unmatched rows rather than quietly shrinking the sample.

## Honest status

The C++ driver and these scripts have **not been executed**: there is no compiler on this host, so the
first real run is the CI validation step itself. Treat the first green validation as the point at which
the numbers become usable, and the first red as expected until then.

## Engine isolation

DDS is never reachable from `TricksterBots`, `BridgeMindPlay.Api` or the Dockerfile. Production card
selection continues to see only the two declaring hands and the cards already played.
