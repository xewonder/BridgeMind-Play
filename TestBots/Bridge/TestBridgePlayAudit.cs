using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  DIAGNOSTIC ONLY - two hindsight instruments over the committed A/B deck.
    //
    //  Both grade a decision AFTER the engine has answered, holding the rest of the trick fixed.
    //  The hindsight is an EVALUATION instrument and never an input to a decision: every state is
    //  built by exactly the visibility rule the production harness in TestBridgeNtBenchmark uses
    //  (own hand, dummy once exposed, declarer's hand for the declaring side, thirteen unknowns for
    //  everyone else), so no concealed card can reach the bot through this file. The full deal is
    //  written to the DETAIL csv only, after the fact, so a finding can be replayed by hand.
    //
    //  Two questions are answered per decision:
    //    WASTE - the card played was more expensive than the cheapest card that would have left the
    //            trick with the same side. An upper bound on sloppiness; a pointer, not a target,
    //            because prudence under uncertainty legitimately costs cards.
    //    FLIP  - some other legal card would have moved the trick to the actor's OWN side. This is
    //            the strong signal: a trick the position offered and the engine did not take.
    //
    //  PlayAudit_...        plays the deck freely and reports both, optionally dumping the lines.
    //    BM_AUDIT_OUT       required; summary csv
    //    BM_AUDIT_DETAIL    optional; one row per WASTE / FLIP finding, with the full deal
    //    BM_AUDIT_LINES     optional; one row per scenario: board,contract,declarer,<52 seat+card>
    //
    //  ReplayAudit_...      DECISION-LOCAL A/B. It walks a line recorded from a reference build and,
    //                       at every one of its nodes, asks the CURRENT build what it would play -
    //                       while still playing the recorded card. Because the trajectory never
    //                       diverges, the comparison has none of the cascade noise that makes a
    //                       whole-board trick total unreadable for a one-card change.
    //    BM_REPLAY_IN       required; a BM_AUDIT_LINES file
    //    BM_REPLAY_OUT      required; summary csv
    //    BM_REPLAY_DETAIL   optional; one row per node where the current build differs
    //
    //  BM_PBN               optional deck override (defaults to test-fixtures/tournaments/nt-ab-deck.pbn)
    [TestClass]
    public class TestBridgePlayAudit
    {
        private static readonly string[] Seats = { "North", "East", "South", "West" };
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private const string RankLetters = "23456789TJQKA";

        private static int IndexOf(string seat) => Array.IndexOf(Seats, seat);
        private static string SeatAt(int i) => Seats[((i % 4) + 4) % 4];
        private static string SuitOf(string card) => card.Substring(1);
        private static int RankOf(string card) => RankLetters.IndexOf(card[0], StringComparison.Ordinal);

        private sealed class Board
        {
            public int Number;
            public string[] Cards = new string[4];
        }

        private sealed class Scenario
        {
            public Board Board;
            public int Level;
            public char SuitLetter;
            public int Declarer;
            public string Contract => $"{Level}{(SuitLetter == 'N' ? "NT" : SuitLetter.ToString())}";
        }

        private static List<Board> Parse(string path)
        {
            var boards = new List<Board>();
            var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>();

            void Flush()
            {
                if (!pending.TryGetValue("Deal", out var dealText)) return;
                if (seen.Add(dealText.Replace(" ", "")))
                    boards.Add(Build(boards.Count + 1, dealText));
                pending.Clear();
            }

            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0) { Flush(); continue; }
                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    var body = line.Substring(1, line.Length - 2);
                    var eq = body.IndexOf('"');
                    if (eq < 0) continue;
                    pending[body.Substring(0, eq).Trim()] = body.Substring(eq + 1).Trim('"');
                }
            }
            Flush();
            Assert.IsTrue(boards.Count >= 4, $"only {boards.Count} boards parsed from {path}");
            return boards;
        }

        private static Board Build(int ordinal, string dealText)
        {
            var tokens = dealText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(4, tokens.Length, "expected four hands");
            var cards = new string[4];
            for (var h = 0; h < 4; h++)
            {
                var token = tokens[h];
                var suitIndex = h;
                if (token.Length > 1 && token[1] == ':')
                {
                    suitIndex = "NESW".IndexOf(char.ToUpperInvariant(token[0]));
                    Assert.IsTrue(suitIndex >= 0, "unknown seat prefix");
                    token = token.Substring(2);
                }

                var suits = token.Split('.');
                Assert.AreEqual(4, suits.Length, "a deal hand is S.H.D.C");
                var list = new List<string>();
                for (var s = 0; s < 4; s++)
                {
                    if (suits[s] == "-" || suits[s].Length == 0) continue;
                    foreach (var r in suits[s])
                    {
                        Assert.IsTrue(RankLetters.Contains(r.ToString(CultureInfo.InvariantCulture)), "bad rank");
                        list.Add(r.ToString(CultureInfo.InvariantCulture) + "SHDC"[s]);
                    }
                }
                cards[suitIndex] = string.Join("", list);
            }

            Assert.AreEqual(52, cards.Sum(c => c.Length / 2), "52 cards");
            foreach (var c in cards)
                Assert.AreEqual(13, c.Length / 2, "13 cards per hand");
            return new Board { Number = ordinal, Cards = cards };
        }

        private static Suit TrumpOf(char c) => c switch
        {
            'S' => Suit.Spades, 'H' => Suit.Hearts, 'D' => Suit.Diamonds, 'C' => Suit.Clubs,
            _ => Suit.Unknown
        };

        private static string TrumpLetter(Suit trump) => trump switch
        {
            Suit.Spades => "S", Suit.Hearts => "H", Suit.Diamonds => "D", Suit.Clubs => "C", _ => "?"
        };

        //  index (in play order) of the card that wins the trick
        private static int WinnerIndex(IReadOnlyList<string> cards, string trumpLetter)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            var bestIsTrump = SuitOf(cards[0]) == trumpLetter;
            for (var i = 1; i < cards.Count; i++)
            {
                var isTrump = SuitOf(cards[i]) == trumpLetter;
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                            || (isTrump && !bestIsTrump)
                            || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return best;
        }

        //  cost ordering: a plain suit card is always cheaper than a ruff; within a kind, lower rank wins
        private static int CostOf(string card, string trumpLetter) =>
            SuitOf(card) == trumpLetter ? 100 + RankOf(card) : RankOf(card);

        private static string Notation(Card card)
        {
            var rank = card.rank switch
            {
                Rank.Ten => "T", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A",
                _ => ((int)card.rank).ToString(CultureInfo.InvariantCulture)
            };
            var suit = card.suit switch
            {
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Hearts => "H", Suit.Spades => "S",
                _ => "?"
            };
            return rank + suit;
        }

        private static List<Scenario> Scenarios(List<Board> boards)
        {
            var shapes = new List<(int, char)>
            {
                (1, 'N'), (2, 'N'), (3, 'N'), (4, 'H'), (4, 'S'), (5, 'D'), (5, 'C')
            };
            return (from b in boards
                    from d in Enumerable.Range(0, 4)
                    from s in shapes
                    select new Scenario { Board = b, Declarer = d, Level = s.Item1, SuitLetter = s.Item2 }).ToList();
        }

        private static string DealOf(Board b, int seatIndex) =>
            string.Join(" ", Enumerable.Range(0, b.Cards[seatIndex].Length / 2)
                .Select(i => b.Cards[seatIndex].Substring(i * 2, 2)));

        private sealed class Row
        {
            public int Decisions;
            public int Waste;
            public int CostSum;
            public int HonourWaste;
            public int RuffWaste;
            public int Flip;
            public int Changed;
            public int FlipFixed;
            public int FlipIntroduced;
        }

        private sealed class Decision
        {
            public int Pos;
            public string Seat;
            public string Side;
            public string Action;
            public string Card;
            public List<string> Legal;
            public string Scenario;
            public int Trick;
            public string Trump;
            public string Context;
        }

        private static Row Bucket(SortedDictionary<string, Row> buckets, string key)
        {
            if (!buckets.TryGetValue(key, out var row))
                buckets[key] = row = new Row();
            return row;
        }

        //  builds the production-equivalent state for one actor and returns the engine's answer
        private static string AskEngine(Scenario sc, List<List<string>> held, string[] taken,
            List<KeyValuePair<int, string>> played, List<string> current, int j, string seat, string declarerName, string dummy)
        {
            var trump = TrumpOf(sc.SuitLetter);
            var si = IndexOf(seat);
            var exposed = played.Count >= 4;
            var declaringSide = seat == declarerName || seat == dummy;
            var bot = new BridgeBot(new BridgeOptions(), trump);

            var players = Seats.Select((lookedAt, li) => new TestPlayer(
                bid: lookedAt == declarerName ? new DeclareBid(sc.Level, trump)
                    : lookedAt == dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                hand: lookedAt == seat || (declaringSide && (lookedAt == declarerName || (lookedAt == dummy && exposed)))
                    ? string.Join("", held[li])
                    : UnknownHand,
                cardsTaken: taken[li],
                seat: li)
            {
                BidHistory = new List<int> { lookedAt == declarerName ? new DeclareBid(sc.Level, trump) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - si) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, string.Join("", current))
            {
                cardsPlayedInOrder = string.Join("", played.Select(p => p.Key + p.Value)),
                trumpSuit = trump
            };

            return Notation(bot.SuggestNextCard(state));
        }

        [TestMethod]
        public void PlayAudit_ReportsCheapestCardWastePerDecisionBucket()
        {
            var outPath = Environment.GetEnvironmentVariable("BM_AUDIT_OUT");
            if (string.IsNullOrEmpty(outPath))
                Assert.Inconclusive("set BM_AUDIT_OUT to run the play audit");

            var detailPath = Environment.GetEnvironmentVariable("BM_AUDIT_DETAIL");
            var linesPath = Environment.GetEnvironmentVariable("BM_AUDIT_LINES");
            var pbn = Environment.GetEnvironmentVariable("BM_PBN") ?? FindDeck();
            Assert.IsNotNull(pbn, "no deck found");

            var boards = Parse(pbn);
            var buckets = new SortedDictionary<string, Row>(StringComparer.Ordinal);
            var detail = new List<string>();
            var scenarioLines = new List<string>();
            var totalTricks = 0;
            var scenarios = 0;

            foreach (var sc in Scenarios(boards))
            {
                var trumpLetter = TrumpLetter(TrumpOf(sc.SuitLetter));
                var dummy = SeatAt(sc.Declarer + 2);
                var declarerName = SeatAt(sc.Declarer);
                bool IsDeclaring(string seat) => seat == declarerName || seat == dummy;

                var held = Seats.Select((s, i) => Enumerable.Range(0, sc.Board.Cards[i].Length / 2)
                    .Select(k => sc.Board.Cards[i].Substring(k * 2, 2)).ToList()).ToList();
                var taken = new[] { "", "", "", "" };
                var played = new List<KeyValuePair<int, string>>();
                var leader = SeatAt(sc.Declarer + 3);
                var declarerTricks = 0;

                for (var trickNo = 0; trickNo < 13; trickNo++)
                {
                    var current = new List<string>();
                    var playedBefore = played.Select(p => $"{p.Key}{p.Value}").ToList();
                    var order = Enumerable.Range(0, 4).Select(j => SeatAt(IndexOf(leader) + j)).ToList();
                    var decisions = new List<Decision>();

                    for (var j = 0; j < 4; j++)
                    {
                        var seat = order[j];
                        var si = IndexOf(seat);
                        var legal = held[si].ToList();
                        if (current.Count > 0)
                        {
                            var following = legal.Where(c => SuitOf(c) == SuitOf(current[0])).ToList();
                            if (following.Count > 0) legal = following;
                        }

                        var card = AskEngine(sc, held, taken, played, current, j, seat, declarerName, dummy);
                        if (!legal.Contains(card))
                            throw new InvalidOperationException(
                                $"board {sc.Board.Number} {sc.Contract} {declarerName} T{trickNo + 1} {seat}: engine proposed " +
                                $"{card}, not among {string.Join(" ", legal)}");

                        decisions.Add(new Decision
                        {
                            Pos = j + 1,
                            Seat = seat,
                            Side = IsDeclaring(seat) ? "decl" : "def",
                            Action = j == 0
                                ? "lead"
                                : SuitOf(card) == SuitOf(current[0]) ? "follow"
                                : SuitOf(card) == trumpLetter ? "ruff" : "discard",
                            Card = card,
                            Legal = legal.ToList(),
                            Scenario = $"{sc.Board.Number},{sc.Contract},{declarerName}",
                            Trick = trickNo + 1,
                            Trump = trumpLetter,
                            Context = string.Join(";", Seats.Select((s, i) => $"{s}={DealOf(sc.Board, i)}")) +
                                      $"|order={string.Join("", order)}|before={string.Join(" ", playedBefore)}"
                        });

                        if (!held[si].Remove(card))
                            throw new InvalidOperationException($"board {sc.Board.Number}: {seat} never held {card}");
                        current.Add(card);
                        played.Add(new KeyValuePair<int, string>(si, card));
                    }

                    var winnerPos = WinnerIndex(current, trumpLetter);
                    var winnerSeat = order[winnerPos];
                    var declaringWon = IsDeclaring(winnerSeat);
                    Grade(decisions, current, order, trumpLetter, declaringWon, IsDeclaring, buckets, detail);

                    leader = winnerSeat;
                    if (declaringWon) declarerTricks++;
                    taken[IndexOf(leader)] += string.Join("", current);
                }

                Assert.AreEqual(0, held.Sum(h => h.Count), "all fifty-two cards must be played");
                totalTricks += declarerTricks;
                scenarios++;
                scenarioLines.Add($"{sc.Board.Number},{sc.Contract},{declarerName}," +
                                  string.Join("", played.Select(p => $"{p.Key}{p.Value}")));
            }

            WriteSummary(outPath, buckets, scenarios, totalTricks);
            WriteDetail(detailPath, detail);
            if (!string.IsNullOrEmpty(linesPath))
                File.WriteAllLines(linesPath, new[] { "board,contract,declarer,line" }.Concat(scenarioLines));
        }

        //  grades every decision of one completed trick against the way the trick actually finished
        private static void Grade(List<Decision> decisions, List<string> current, List<string> order,
            string trumpLetter, bool declaringWon, Func<string, bool> isDeclaring,
            SortedDictionary<string, Row> buckets, List<string> detail)
        {
            var winnerSeat = order[WinnerIndex(current, trumpLetter)];
            foreach (var d in decisions)
            {
                var row = Bucket(buckets, $"{d.Side}/p{d.Pos}/{d.Action}");
                row.Decisions++;

                var soFar = current.Take(d.Pos - 1).ToList();
                var rest = current.Skip(d.Pos).ToList();
                var chosenCost = CostOf(d.Card, trumpLetter);
                var actorIsDeclaring = d.Side == "decl";

                string cheapestEquivalent = null;
                string cheapestFlip = null;
                //  A lead fixes the suit everyone else must follow, so substituting a card of a
                //  DIFFERENT suit on a lead describes a trick that could never have happened - the
                //  recorded replies would be illegal. Grade a lead only against leads of the same
                //  suit. Every later position is safe to substitute, because the led suit is already
                //  fixed by trick[0] and the recorded replies stay legal.
                var candidates = d.Pos == 1
                    ? d.Legal.Where(c => SuitOf(c) == SuitOf(d.Card)).ToList()
                    : d.Legal;
                foreach (var cand in candidates.OrderBy(c => CostOf(c, trumpLetter)))
                {
                    var trial = soFar.Concat(new[] { cand }).Concat(rest).ToList();
                    var trialDeclaringWon = isDeclaring(order[WinnerIndex(trial, trumpLetter)]);
                    if (trialDeclaringWon == declaringWon)
                        cheapestEquivalent ??= cand;
                    else if (trialDeclaringWon == actorIsDeclaring)
                        cheapestFlip ??= cand;
                }

                if (cheapestFlip != null)
                {
                    row.Flip++;
                    if (detail != null)
                        detail.Add($"FLIP,{d.Scenario},{d.Trick},{d.Seat},{d.Side},{d.Pos},{d.Action}," +
                                   $"\"{string.Join(" ", soFar)}\",{d.Card},{cheapestFlip},0," +
                                   $"\"{string.Join(" ", d.Legal.OrderBy(c => CostOf(c, trumpLetter)))}\"," +
                                   $"\"{string.Join(" ", current)}\",{winnerSeat},\"{d.Context}\"");
                }

                if (cheapestEquivalent == null || cheapestEquivalent == d.Card) continue;
                var delta = chosenCost - CostOf(cheapestEquivalent, trumpLetter);
                if (delta <= 0) continue;
                row.Waste++;
                row.CostSum += delta;
                if (chosenCost < 100 && RankOf(d.Card) >= RankOf("TS")) row.HonourWaste++;
                if (chosenCost >= 100) row.RuffWaste++;
                if (detail != null)
                    detail.Add($"WASTE,{d.Scenario},{d.Trick},{d.Seat},{d.Side},{d.Pos},{d.Action}," +
                               $"\"{string.Join(" ", soFar)}\",{d.Card},{cheapestEquivalent},{delta}," +
                               $"\"{string.Join(" ", d.Legal.OrderBy(c => CostOf(c, trumpLetter)))}\"," +
                               $"\"{string.Join(" ", current)}\",{winnerSeat},\"{d.Context}\"");
            }
        }

        private static void WriteSummary(string outPath, SortedDictionary<string, Row> buckets, int scenarios, int totalTricks)
        {
            var lines = new List<string>
            {
                "bucket,decisions,wasteEvents,wasteCostSum,honourWaste,ruffWaste,flipEvents,changed,flipFixed,flipIntroduced"
            };
            foreach (var kv in buckets)
            {
                var v = kv.Value;
                lines.Add($"{kv.Key},{v.Decisions},{v.Waste},{v.CostSum},{v.HonourWaste},{v.RuffWaste},{v.Flip},{v.Changed},{v.FlipFixed},{v.FlipIntroduced}");
            }

            string Tot(Func<Row, int> f) => buckets.Sum(b => f(b.Value)).ToString(CultureInfo.InvariantCulture);
            lines.Add($"TOTAL,{Tot(r => r.Decisions)},{Tot(r => r.Waste)},{Tot(r => r.CostSum)},{Tot(r => r.HonourWaste)}," +
                      $"{Tot(r => r.RuffWaste)},{Tot(r => r.Flip)},{Tot(r => r.Changed)},{Tot(r => r.FlipFixed)},{Tot(r => r.FlipIntroduced)}");
            lines.Add($"DECLARER_TRICKS,{scenarios},{totalTricks},0,0,0,0,0,0");
            File.WriteAllLines(outPath, lines);
        }

        private static void WriteDetail(string detailPath, List<string> detail)
        {
            if (string.IsNullOrEmpty(detailPath)) return;
            File.WriteAllLines(detailPath, new List<string>
            {
                "kind,board,contract,declarer,trick,seat,side,pos,action,trickSoFar,played,alternative,altValue,legal,trickFinished,winner,context"
            }.Concat(detail));
        }

        //  ---- decision-local A/B: walk a recorded line and ask the current build at every node ----
        [TestMethod]
        public void ReplayAudit_ComparesCurrentBuildAgainstRecordedLine()
        {
            var inPath = Environment.GetEnvironmentVariable("BM_REPLAY_IN");
            var outPath = Environment.GetEnvironmentVariable("BM_REPLAY_OUT");
            if (string.IsNullOrEmpty(inPath) || string.IsNullOrEmpty(outPath))
                Assert.Inconclusive("set BM_REPLAY_IN and BM_REPLAY_OUT to run the replay audit");

            var detailPath = Environment.GetEnvironmentVariable("BM_REPLAY_DETAIL");
            var pbn = Environment.GetEnvironmentVariable("BM_PBN") ?? FindDeck();
            Assert.IsNotNull(pbn, "no deck found");

            var boards = Parse(pbn);
            var byNumber = boards.ToDictionary(b => b.Number);
            var recorded = File.ReadAllLines(inPath).Skip(1)
                .Select(l => l.Split(','))
                .ToDictionary(p => $"{p[0]}|{p[1]}|{p[2]}", p => p[3]);

            var buckets = new SortedDictionary<string, Row>(StringComparer.Ordinal);
            var detail = new List<string>();
            var nodes = 0;
            var changed = 0;

            foreach (var sc in Scenarios(boards))
            {
                var key = $"{sc.Board.Number}|{sc.Contract}|{SeatAt(sc.Declarer)}";
                if (!recorded.TryGetValue(key, out var line)) continue;
                Assert.AreEqual(156, line.Length, $"recorded line for {key} must be 52 seat+card triples");

                var trumpLetter = TrumpLetter(TrumpOf(sc.SuitLetter));
                var dummy = SeatAt(sc.Declarer + 2);
                var declarerName = SeatAt(sc.Declarer);
                bool IsDeclaring(string seat) => seat == declarerName || seat == dummy;

                var held = Seats.Select((s, i) => Enumerable.Range(0, sc.Board.Cards[i].Length / 2)
                    .Select(k => sc.Board.Cards[i].Substring(k * 2, 2)).ToList()).ToList();
                var taken = new[] { "", "", "", "" };
                var played = new List<KeyValuePair<int, string>>();

                for (var trickNo = 0; trickNo < 13; trickNo++)
                {
                    var current = new List<string>();
                    var order = new List<string>();
                    var decisions = new List<Decision>();
                    var engineCards = new List<string>();

                    for (var j = 0; j < 4; j++)
                    {
                        var token = line.Substring((trickNo * 4 + j) * 3, 3);
                        var seat = Seats[int.Parse(token.Substring(0, 1), CultureInfo.InvariantCulture)];
                        var card = token.Substring(1);
                        if (j == 0)
                            order = Enumerable.Range(0, 4).Select(k => SeatAt(IndexOf(seat) + k)).ToList();
                        Assert.AreEqual(order[j], seat, $"{key} T{trickNo + 1}: recorded line is out of seat order");

                        var si = IndexOf(seat);
                        var legal = held[si].ToList();
                        if (current.Count > 0)
                        {
                            var following = legal.Where(c => SuitOf(c) == SuitOf(current[0])).ToList();
                            if (following.Count > 0) legal = following;
                        }

                        var engineCard = AskEngine(sc, held, taken, played, current, j, seat, declarerName, dummy);
                        if (!legal.Contains(engineCard))
                            throw new InvalidOperationException(
                                $"{key} T{trickNo + 1} {seat}: current build proposed {engineCard}, " +
                                $"not among {string.Join(" ", legal)}");
                        engineCards.Add(engineCard);

                        decisions.Add(new Decision
                        {
                            Pos = j + 1,
                            Seat = seat,
                            Side = IsDeclaring(seat) ? "decl" : "def",
                            Action = j == 0
                                ? "lead"
                                : SuitOf(card) == SuitOf(current[0]) ? "follow"
                                : SuitOf(card) == trumpLetter ? "ruff" : "discard",
                            Card = card,
                            Legal = legal.ToList(),
                            Scenario = key.Replace('|', ','),
                            Trick = trickNo + 1,
                            Trump = trumpLetter,
                            Context = string.Join(";", Seats.Select((s, i) => $"{s}={DealOf(sc.Board, i)}")) +
                                      $"|order={string.Join("", order)}|before={string.Join(" ", played.Select(p => $"{p.Key}{p.Value}"))}"
                        });

                        if (!held[si].Remove(card))
                            throw new InvalidOperationException($"{key}: {seat} never held {card}");
                        current.Add(card);
                        played.Add(new KeyValuePair<int, string>(si, card));
                    }

                    var winnerPos = WinnerIndex(current, trumpLetter);
                    var winnerSeat = order[winnerPos];
                    var declaringWon = IsDeclaring(winnerSeat);

                    for (var j = 0; j < 4; j++)
                    {
                        var d = decisions[j];
                        var engineCard = engineCards[j];
                        var row = Bucket(buckets, $"{d.Side}/p{d.Pos}/{d.Action}");
                        row.Decisions++;
                        nodes++;

                        var soFar = current.Take(d.Pos - 1).ToList();
                        var rest = current.Skip(d.Pos).ToList();
                        var actorIsDeclaring = d.Side == "decl";
                        bool ActorSideWins(string cand)
                        {
                            var trial = soFar.Concat(new[] { cand }).Concat(rest).ToList();
                            return IsDeclaring(order[WinnerIndex(trial, trumpLetter)]) == actorIsDeclaring;
                        }

                        var recordedWins = declaringWon == actorIsDeclaring;
                        var engineWins = ActorSideWins(engineCard);
                        var differs = engineCard != d.Card;
                        if (differs) { changed++; row.Changed++; }
                        if (!recordedWins && engineWins) { row.FlipFixed++; }
                        if (recordedWins && !engineWins) { row.FlipIntroduced++; }

                        if (differs && detail != null)
                            detail.Add($"{(engineWins && !recordedWins ? "FIXED" : recordedWins && !engineWins ? "BROKE" : "SWAP")}," +
                                       $"{d.Scenario},{d.Trick},{d.Seat},{d.Side},{d.Pos},{d.Action}," +
                                       $"\"{string.Join(" ", soFar)}\",{d.Card},{engineCard},{CostOf(engineCard, trumpLetter) - CostOf(d.Card, trumpLetter)}," +
                                       $"\"{string.Join(" ", d.Legal.OrderBy(c => CostOf(c, trumpLetter)))}\"," +
                                       $"\"{string.Join(" ", current)}\",{winnerSeat},\"{d.Context}\"");
                    }

                    taken[IndexOf(winnerSeat)] += string.Join("", current);
                }
            }

            var lines = new List<string>
            {
                "bucket,decisions,changed,flipFixed,flipIntroduced"
            };
            foreach (var kv in buckets)
                lines.Add($"{kv.Key},{kv.Value.Decisions},{kv.Value.Changed},{kv.Value.FlipFixed},{kv.Value.FlipIntroduced}");
            lines.Add($"TOTAL,{nodes},{changed},{buckets.Sum(b => b.Value.FlipFixed)},{buckets.Sum(b => b.Value.FlipIntroduced)}");
            File.WriteAllLines(outPath, lines);
            WriteReplayDetail(detailPath, detail);
        }

        private static void WriteReplayDetail(string detailPath, List<string> detail)
        {
            if (string.IsNullOrEmpty(detailPath)) return;
            File.WriteAllLines(detailPath, new List<string>
            {
                "kind,board,contract,declarer,trick,seat,side,pos,action,trickSoFar,recorded,current,costDelta,legal,trickFinished,winner,context"
            }.Concat(detail));
        }

        private static string FindDeck()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "test-fixtures", "tournaments", "nt-ab-deck.pbn");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }
}
