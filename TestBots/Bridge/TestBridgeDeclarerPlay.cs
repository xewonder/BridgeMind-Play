using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Board #220 / game 220 declarer-play harness, with the three measurements kept apart:
    //
    //    Mode A  HISTORICAL REPRODUCTION - the recorded game replayed from the export's own cards,
//  and the recorded line's ceiling accounting read from the offline oracle. No engine is
//  consulted at all, so it describes the baseline and cannot be "fixed" by changing the engine.
    //
    //    Mode B  AUTONOMOUS REPLAY - every seat asks the engine for a fresh legal card from the
//  position its own previous cards produced. This is the mode that measures a changed declarer.
    //
    //    Mode C  DOUBLE-DUMMY DEFENCE - declaring side from the engine, defence from the
//  double-dummy best card, looked up by position fingerprint in the captured traces, with an
//  independent ceiling checkpoint on every card.
    //
    //  The oracle and both DD traces are DATA produced offline by @bridge-tools/dd (the engine
    //  BridgeMind's review screen already uses). Nothing here references or depends on a solver.
    [TestClass]
    public class TestBridgeDeclarerPlay
    {
        private const string DeclarerSeat = Board220.Declarer;

        private static BridgeBot Bot() => new BridgeBot(new BridgeOptions(), Suit.Unknown);

        //  ── Mode A.1: the recorded game, replayed from recorded cards only ─────────────────
        [TestMethod]
        public void Board220_ModeA_RecordedGame_IsLegalAndCompletes()
        {
            var replay = new Replay();

            for (var trick = 1; trick <= 13; trick++)
            {
                Assert.IsFalse(replay.IsComplete, $"trick {trick} of a board that already finished");
                Assert.AreEqual(Board220.RecordedLeaders[trick - 1], replay.Leader,
                    $"trick {trick} must be led by {Board220.RecordedLeaders[trick - 1]}");

                for (var j = 0; j < 4; j++)
                {
                    var seat = Board220.SeatAt(Board220.IndexOf(replay.Leader) + j);
                    var card = Board220.RecordedTricks[trick - 1][j];

                    //  Play() rejects a card not held, a wrong turn and a revoke
                    CollectionAssert.Contains(replay.LegalCards(seat).ToList(), card,
                        $"T{trick} {seat}: recorded {card} is not legal among {string.Join(" ", replay.LegalCards(seat))}");
                    replay.Play(seat, card);
                }

                //  a trick's winner must be the next trick's leader
                if (trick < 13)
                    Assert.AreEqual(Board220.RecordedLeaders[trick], replay.Leader,
                        $"T{trick} winner must lead T{trick + 1}");
            }

            Assert.IsTrue(replay.IsComplete, "thirteen tricks did not complete");
            Assert.AreEqual(0, Board220.SeatOrder.Sum(s => replay.HeldCards(s).Count), "all fifty-two cards must be played");
            //  measured from the replay itself, not from the fixture's two constants
            Assert.AreEqual(13, replay.TricksWonBy("North") + replay.TricksWonBy("East"),
                "the recorded trick split must account for all thirteen tricks");
        }

        //  ── Mode A.2: the recorded game's outcome, against the export's own result block ────
        [TestMethod]
        public void Board220_ModeA_RecordedOutcome_MatchesTheExportedResult()
        {
            var replay = ReplayRecordedGame();
            var taken = replay.TricksWonBy(DeclarerSeat);
            var under = Board220.RequiredTricks - taken;

            Assert.AreEqual(Board220.Recorded.DeclarerTricks, taken, "tricks taken by E/W in the recorded game");
            Assert.AreEqual(Board220.Recorded.DefenderTricks, 13 - taken, "tricks taken by N/S in the recorded game");
            Assert.AreEqual(Board220.Recorded.UnderTricks, under, "undertricks in the recorded game");
            Assert.AreEqual(Board220.Recorded.Score, under * -50,
                "E/W not vulnerable, undoubled: the export's -50 is one undertrick at 50");
        }

        //  ── Mode A.3: ceiling accounting on the recorded line, read from the offline oracle ─
        [TestMethod]
        public void Board220_ModeA_RecordedLineCeiling_IsTheHistoricalBaselineDefect()
        {
            var decreases = new List<string>();
            var detail = new List<string>();

            foreach (var node in Board220Oracle.Nodes.Where(n => Board220.IsEastWest(n.Seat)))
            {
                Assert.IsTrue(node.Chosen <= node.Best, $"T{node.Trick} {node.Seat}: recorded card scores above the node best");
                if (node.Chosen == node.Best)
                    continue;

                decreases.Add($"T{node.Trick} {node.Seat} -{node.Best - node.Chosen}");
                detail.Add($"T{node.Trick} {node.Seat} {node.Card}: {node.Best} -> {node.Chosen}, best {node.BestCards}");
            }

            //  BASELINE, measured against unchanged a8847f0. Which tricks lose ceiling, and by how
            //  much - deliberately not the literal card, so the check documents the defect without
            //  enshrining it and survives any re-pin of the cards themselves.
            CollectionAssert.AreEqual(new[] { "T4 West -1", "T6 West -1" }, decreases,
                $"the recorded line's ceiling fingerprint changed.\n  measured: {string.Join("; ", detail)}");

            Assert.AreEqual(8, Board220Oracle.Nodes[0].Best, "board #220 is worth eight tricks to E/W");
            Assert.AreEqual(Board220.Recorded.DeclarerTricks, Board220Oracle.Nodes[^1].Chosen,
                "the recorded line ends on its own last card's ceiling");
        }

        //  ── Mode B.1: the engine plays all four seats; legality and completion ──────────────
        [TestMethod]
        public void Board220_ModeB_AutonomousReplay_IsLegalAndCompletes()
        {
            var replay = ReplayAutonomous(out var decisions, out _);

            Assert.AreEqual(52, decisions, "fifty-two fresh decisions over thirteen tricks");
            Assert.IsTrue(replay.IsComplete, "the autonomous replay did not finish");
            Assert.AreEqual(13, replay.TricksWonBy("North") + replay.TricksWonBy("East"),
                "the two partnerships must divide thirteen tricks");
            Assert.AreEqual(0, Board220.SeatOrder.Sum(s => replay.HeldCards(s).Count));
        }

        //  ── Mode B.2: what the CLEAN engine actually achieves on this board ────────────────
        //  HISTORY, kept because it is measured, not hypothetical: the preserved experimental patch
        //  (.qwen/tmp/b220/audit/REJECTED-PATCH-RECORD.md, diff sha256 980dd118…) took 8 tricks here and
        //  made the contract — but the controlled A/B over all 3,500 scenarios showed it costing 13 tricks
        //  net on this same arm and flipping three other contracts from made to down, so it was rejected.
        //  This assertion therefore pins the BASELINE (7), not the aspiration; it is the floor any future
        //  declarer change must beat, and the #220 gate in the planner spec is "no worse than this".
        [TestMethod]
        public void Board220_ModeB_AutonomousReplay_TakesTheMeasuredBaselineTricks()
        {
            ReplayAutonomous(out var decisions, out var taken);

            Assert.AreEqual(52, decisions, "the replay must ask for all fifty-two cards");
            Assert.AreEqual(7, taken,
                "clean a8847f0 takes 7 of the 8 needed on board #220 against its own defence; " +
                $"measured {taken}");
            Assert.IsTrue(taken < Board220.RequiredTricks,
                "the baseline does NOT make the contract — this is the defect the planner exists to fix, " +
                $"so pinning it here is what stops a later change being credited for tricks it never gained " +
                $"(taken={taken}, needed={Board220.RequiredTricks})");
        }

        //  ── Mode C: declarer from the engine, defence from double-dummy, ceiling per card ───
        [TestMethod]
        public void Board220_ModeC_DdDefenceReplay_IsLegalAndHeldToItsCeiling()
        {
            var bot = Bot();
            var replay = new Replay();

            var ddByFingerprint = new Dictionary<string, string>();
            foreach (var row in CapturedRows())
            {
                if (row.Source != "dd")
                    continue;
                if (ddByFingerprint.TryGetValue(row.Fingerprint, out var seen) && seen != row.Card)
                    Assert.Fail($"two captured traces disagree on the defence card for one position ({seen} vs {row.Card})");
                ddByFingerprint[row.Fingerprint] = row.Card;
            }

            var captured = CapturedRows();
            var byPosition = new Dictionary<(string, string), List<CapturedRow>>();
            foreach (var row in captured)
            {
                if (!byPosition.TryGetValue((row.Fingerprint, row.Seat), out var bucket))
                    byPosition[(row.Fingerprint, row.Seat)] = bucket = new List<CapturedRow>();
                bucket.Add(row);
            }

            var matched = new List<string>();
            var decreases = new List<string>();
            var decisions = 0;

            while (!replay.IsComplete)
            {
                for (var j = 0; j < 4; j++)
                {
                    var seat = Board220.SeatAt(Board220.IndexOf(replay.Leader) + j);
                    var legal = replay.LegalCards(seat).ToList();
                    var fingerprint = Fingerprint(replay);

                    string card;
                    if (Board220.IsEastWest(seat))
                    {
                        card = Notation(bot.SuggestNextCard(replay.StateFor(bot, seat, Suit.Unknown)));
                        CollectionAssert.Contains(legal, card,
                            $"DD replay T{replay.TricksCompleted + 1} {seat}: engine proposed illegal {card}");
                    }
                    else
                    {
                        Assert.IsTrue(ddByFingerprint.TryGetValue(fingerprint, out card),
                            $"DD replay reached a position no captured trace contains (T{replay.TricksCompleted + 1} {seat}). " +
                            "The declarer line changed; regenerate the DD traces before reading this mode.");
                        CollectionAssert.Contains(legal, card, $"captured defence card {card} is not legal at T{replay.TricksCompleted + 1} {seat}");
                    }

                    //  a position shared by both traces is disambiguated by the card actually played
                    byPosition.TryGetValue((fingerprint, seat), out var candidates);
                    var row = candidates?.FirstOrDefault(c => c.Card == card);
                    if (row != null)
                    {
                        matched.Add($"{fingerprint}:{card}");
                        if (Board220.IsEastWest(seat) && row.After < row.Before)
                            decreases.Add($"T{row.Trick} {seat} {card}: {row.Before} -> {row.After} (best {row.Best} via {row.BestCards})");
                    }

                    replay.Play(seat, card);
                    decisions++;
                }
            }

            Assert.AreEqual(52, decisions);
            Assert.AreEqual(52, matched.Count, "every card of this replay must sit on a captured trace position");

            var taken = replay.TricksWonBy(DeclarerSeat);
            Assert.AreEqual(Board220DdLine.DeclarerTricks, taken,
                $"E/W tricks against double-dummy defence (decreases: {string.Join("; ", decreases)})");
            Assert.IsTrue(taken < Board220.RequiredTricks,
                "measured, not assumed: perfect defence still holds E/W below the eight the board is worth");
        }

        //  ── control: the harness must be able to certify success, not only failure ──────────
        [TestMethod]
        public void Board220_Control_BestPlayLine_IsLegalAndMakesContract()
        {
            var replay = new Replay();

            for (var i = 0; i < Board220BestLine.Rows.Length; i++)
            {
                var row = Board220BestLine.Rows[i];
                Assert.AreEqual(replay.Turn, row.Seat, $"best-line row {i + 1} expects {row.Seat} but {replay.Turn} plays");
                Assert.AreEqual(replay.TricksCompleted + 1, row.Trick, $"best-line row {i + 1} trick number");
                Assert.AreEqual(Fingerprint(replay), row.Fingerprint,
                    $"best-line row {i + 1} is stale: the position it was computed for no longer matches");
                CollectionAssert.Contains(replay.LegalCards(row.Seat).ToList(), row.Card,
                    $"best-line row {i + 1} plays {row.Card}, not legal for {row.Seat}");
                replay.Play(row.Seat, row.Card);
            }

            Assert.AreEqual(52, Board220BestLine.Rows.Length);
            Assert.IsTrue(replay.IsComplete);
            Assert.IsTrue(replay.TricksWonBy(DeclarerSeat) >= Board220.RequiredTricks,
                $"a double-dummy best line for both sides gave E/W only {replay.TricksWonBy(DeclarerSeat)}");
        }

        //  ── the oracle is only as good as its arithmetic; pin its invariants ────────────────
        [TestMethod]
        public void Board220_OracleRows_AreInternallyConsistentWithTheFixture()
        {
            Assert.AreEqual(52, Board220Oracle.Nodes.Length, "one row per card played");
            Assert.AreEqual(26, Board220Oracle.Nodes.Count(n => Board220.IsEastWest(n.Seat)));

            foreach (var node in Board220Oracle.Nodes)
            {
                Assert.IsTrue(node.Chosen >= 0 && node.Chosen <= 13, $"T{node.Trick} {node.Seat} Chosen {node.Chosen}");
                Assert.IsTrue(node.Best >= 0 && node.Best <= 13, $"T{node.Trick} {node.Seat} Best {node.Best}");

                var j = Board220.IndexOf(node.Seat) - Board220.IndexOf(Board220.RecordedLeaders[node.Trick - 1]);
                if (j < 0) j += 4;
                Assert.AreEqual(Board220.RecordedTricks[node.Trick - 1][j], node.Card,
                    $"oracle row T{node.Trick} {node.Seat} does not match the fixture");

                //  each actor optimises for ITSELF, so the sign of the gap is scale-dependent
                if (Board220.IsEastWest(node.Seat))
                    Assert.IsTrue(node.Chosen <= node.Best, $"T{node.Trick} {node.Seat}: E/W row is above its own best");
                else
                    Assert.IsTrue(node.Chosen >= node.Best, $"T{node.Trick} {node.Seat}: N/S row is below what N/S can force");

                foreach (var pair in node.Ceilings.Split(' '))
                {
                    var bits = pair.Split('=');
                    Assert.AreEqual(2, bits.Length, $"malformed ceiling '{pair}' at T{node.Trick} {node.Seat}");
                    var value = int.Parse(bits[1]);
                    Assert.IsTrue(value >= 0 && value <= 13, $"ceiling {value} out of range at T{node.Trick} {node.Seat}");
                }
            }

            Assert.AreEqual(8, Board220Oracle.Nodes[0].Best, "E/W double-dummy ceiling at the start of the board");
        }

        //  ── helpers ─────────────────────────────────────────────────────────────────────────
        //  the two captured traces are generated as separate nested Row types, so they cannot be
        //  concatenated; normalise them into one shape and let the played card disambiguate a
        //  position that both traces happen to contain.
        private sealed class CapturedRow
        {
            public int Trick; public string Seat; public string Source; public string Card;
            public int Before; public int After; public int Best; public string BestCards; public string Fingerprint;
        }

        private static List<CapturedRow> CapturedRows()
        {
            CapturedRow From<T>(T src, System.Func<T, int> trick, System.Func<T, string> seat, System.Func<T, string> source,
                System.Func<T, string> card, System.Func<T, int> before, System.Func<T, int> after, System.Func<T, int> best,
                System.Func<T, string> bestCards, System.Func<T, string> fingerprint) => new CapturedRow
            {
                Trick = trick(src), Seat = seat(src), Source = source(src), Card = card(src),
                Before = before(src), After = after(src), Best = best(src), BestCards = bestCards(src),
                Fingerprint = fingerprint(src)
            };

            var rows = new List<CapturedRow>();
            foreach (var r in Board220DdLine.Rows)
                rows.Add(From(r, x => x.Trick, x => x.Seat, x => x.Source, x => x.Card, x => x.Before, x => x.After,
                    x => x.Best, x => x.BestCards, x => x.Fingerprint));
            foreach (var r in Board220DdLineBaseline.Rows)
                rows.Add(From(r, x => x.Trick, x => x.Seat, x => x.Source, x => x.Card, x => x.Before, x => x.After,
                    x => x.Best, x => x.BestCards, x => x.Fingerprint));
            return rows;
        }

        private static Replay ReplayRecordedGame()
        {
            var replay = new Replay();
            for (var trick = 1; trick <= 13; trick++)
                for (var j = 0; j < 4; j++)
                    replay.Play(Board220.SeatAt(Board220.IndexOf(replay.Leader) + j), Board220.RecordedTricks[trick - 1][j]);
            return replay;
        }

        private static Replay ReplayAutonomous(out int decisions, out int declarerTricks)
        {
            var bot = Bot();
            var replay = new Replay();
            decisions = 0;

            while (!replay.IsComplete)
            {
                for (var j = 0; j < 4; j++)
                {
                    var seat = Board220.SeatAt(Board220.IndexOf(replay.Leader) + j);
                    var legal = replay.LegalCards(seat).ToList();
                    var card = Notation(bot.SuggestNextCard(replay.StateFor(bot, seat, Suit.Unknown)));

                    CollectionAssert.Contains(legal, card,
                        $"autonomous T{replay.TricksCompleted + 1} {seat}: {card} is not legal among {string.Join(" ", legal)}");
                    replay.Play(seat, card);
                    decisions++;
                }
            }

            declarerTricks = replay.TricksWonBy(DeclarerSeat);
            return replay;
        }

        //  must agree with the generators: each seat's cards still held in ordinal order, then the
        //  cards on the table as seat-initial plus card
        private static string Fingerprint(Replay replay)
        {
            var hands = string.Join("|", Board220.SeatOrder.Select(
                s => $"{s}:{string.Join("", replay.HeldCards(s).OrderBy(c => c, StringComparer.Ordinal))}"));
            var table = string.Join("", replay.CurrentTrickSeats.Select(
                (s, k) => $"{s.Substring(0, 1)}{replay.CurrentTrick[k]}"));
            return $"{hands}|t={table}";
        }

        private static string Notation(Card card) => $"{RankChar(card.rank)}{SuitChar(card.suit)}";

        private static string RankChar(Rank rank) =>
            rank switch
            {
                Rank.Ten => "T", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A",
                _ => ((int)rank).ToString()
            };

        private static string SuitChar(Suit suit) =>
            suit switch
            {
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Spades => "S", Suit.Hearts => "H",
                _ => $"?{suit}"
            };
    }
}
