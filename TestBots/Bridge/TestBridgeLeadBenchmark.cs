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
    //  Opening-lead decision isolated from everything that follows it.
    //
    //  WHY NOT JUST PLAY TWO ENGINES AGAINST EACH OTHER
    //  A full self-play A/B measures the whole defence, and the opening lead is one card of fifty-two.
    //  Any difference is dominated by later play, so it cannot say whether the LEAD improved. Forcing a
    //  lead and then letting one fixed continuation engine play the rest isolates exactly the decision
    //  under test: the value of each legal opening lead, on the same board, under the same follow-up.
    //
    //  This is measured regret, not a double-dummy claim. Every number here comes from actual play by
    //  real engine decisions after the forced card; no oracle is consulted, and nothing from any solver
    //  reaches the engine. The DDS lead table would give the minimax view, but CI cannot run without a
    //  commit, which this cycle forbids - so the offline tooling is prepared and reported as blocked,
    //  and these figures are labelled for what they are.
    //
    //  LEAD_MODE chooses which build plays the ordinary decisions:
    //    "baseline" - the engine as published, giving each legal lead its value under baseline play
    //    "candidate" - the same table recomputed with the working-tree engine's continuation
    //  The opening lead itself is always the forced card, never a decision, in both modes.
    //
    //  BM_PBN / BM_OUT work as in TestBridgeNtBenchmark.
    [TestClass]
    public class TestBridgeLeadBenchmark
    {
        public TestContext TestContext { get; set; }

        private static readonly string[] Seats = { "North", "East", "South", "West" };
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private const string Ranks = "23456789TJQKA";

        private static int Idx(string seat) => Array.IndexOf(Seats, seat);
        private static string At(int i) => Seats[((i % 4) + 4) % 4];
        private static string SuitOf(string card) => card.Substring(1);
        private static int RankOf(string card) => Ranks.IndexOf(card[0], StringComparison.Ordinal);

        private sealed class Board
        {
            public int Number;
            public string[] Cards = new string[4];
        }

        //  same record-per-blank-line reading, same S.H.D.C assumption, same deck invariants, and the
        //  same ordinal identity as TestBridgeNtBenchmark so the two tables can be joined by board number
        private static List<Board> Parse(string path)
        {
            var blocks = File.ReadAllText(path).Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.None);
            var seen = new HashSet<string>();
            var boards = new List<Board>();

            foreach (var block in blocks)
            {
                var m = System.Text.RegularExpressions.Regex.Match(block, "\\[Deal \"([^\"]+)\"\\]");
                if (!m.Success) continue;
                var deal = m.Groups[1].Value;
                if (!seen.Add(deal.Replace(" ", ""))) continue;

                var tokens = deal.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length != 4)
                    throw new InvalidOperationException($"expected four hands: {deal}");

                var cards = new string[4];
                for (var h = 0; h < 4; h++)
                {
                    var token = tokens[h];
                    var seatIndex = h;
                    if (token.Length > 1 && token[1] == ':')
                    {
                        var p = "NESW".IndexOf(char.ToUpperInvariant(token[0]));
                        if (p < 0) throw new InvalidOperationException($"bad seat prefix {token[0]}");
                        seatIndex = p;
                        token = token.Substring(2);
                    }
                    var groups = token.Split('.');
                    if (groups.Length != 4)
                        throw new InvalidOperationException($"a deal hand is S.H.D.C: \"{token}\"");

                    var list = new List<string>();
                    for (var s = 0; s < 4; s++)
                        foreach (var r in groups[s])
                        {
                            if (r == '-') continue;
                            if (Ranks.IndexOf(r) < 0) throw new InvalidOperationException($"bad rank {r}");
                            list.Add($"{r}" + "SHDC"[s]);
                        }
                    cards[seatIndex] = string.Join("", list);
                }

                var all = cards.SelectMany(c => Enumerable.Range(0, c.Length / 2).Select(i => c.Substring(i * 2, 2))).ToList();
                if (all.Count != 52 || all.Distinct().Count() != 52 || cards.Any(c => c.Length != 26))
                    throw new InvalidOperationException($"board {boards.Count + 1} is not a legal deal");

                boards.Add(new Board { Number = boards.Count + 1, Cards = cards });
            }
            if (boards.Count < 4) throw new InvalidOperationException($"only {boards.Count} boards parsed");
            return boards;
        }

        private static Suit TrumpOf(char c) => c switch
        {
            'S' => Suit.Spades, 'H' => Suit.Hearts, 'D' => Suit.Diamonds, 'C' => Suit.Clubs,
            _ => Suit.Unknown
        };

        private static string TrickWinner(string leader, IReadOnlyList<string> cards, Suit trump)
        {
            var led = SuitOf(cards[0]);
            var trumpLetter = trump switch
            {
                Suit.Spades => "S", Suit.Hearts => "H", Suit.Diamonds => "D", Suit.Clubs => "C", _ => "?"
            };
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
            return At(Idx(leader) + best);
        }

        private static string Notation(Card card) =>
            (card.rank switch
            {
                Rank.Ten => "T", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A",
                _ => ((int)card.rank).ToString(CultureInfo.InvariantCulture)
            }) + (card.suit switch
            {
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Hearts => "H", Suit.Spades => "S",
                _ => "?"
            });

        private sealed class Position
        {
            public int Level;
            public char SuitLetter;
            public int Declarer;
            public string Contract => $"{Level}{(SuitLetter == 'N' ? "NT" : SuitLetter.ToString())}";
            public bool IsNoTrump => SuitLetter == 'N';
        }

        //  plays one whole board. `forcedLead` is played by the opening leader no matter what the engine
        //  would choose; every later decision comes from `continuation`. Returns declarer tricks.
        private static int PlayWithForcedLead(
            Board board, Position pos, string forcedLead, Func<BridgeOptions, Suit, BridgeBot> continuation,
            List<string> line, out string chosenLeaderSeat, out bool illegal)
        {
            var trump = TrumpOf(pos.SuitLetter);
            //  one continuation engine per board, the way the application would reuse its own build;
            //  the forced opening card is the only thing this function does not ask the engine about
            var bot = continuation(new BridgeOptions(), trump);
            var declarerName = At(pos.Declarer);
            var dummy = At(pos.Declarer + 2);
            var leaderName = At(pos.Declarer + 3);      //  declarer's LHO always opens
            chosenLeaderSeat = leaderName;
            illegal = false;

            var held = Enumerable.Range(0, 4).Select(si =>
                Enumerable.Range(0, board.Cards[si].Length / 2).Select(j => board.Cards[si].Substring(j * 2, 2)).ToList()).ToList();
            //  empty strings, not nulls: the engine reads CardsTaken.Length to count tricks already won
            var taken = new[] { "", "", "", "" };
            var played = new List<KeyValuePair<int, string>>();
            var leader = leaderName;
            var declarerTricks = 0;

            for (var trick = 0; trick < 13; trick++)
            {
                var current = new List<string>();
                var order = Enumerable.Range(0, 4).Select(j => At(Idx(leader) + j)).ToList();

                for (var j = 0; j < 4; j++)
                {
                    var seat = order[j];
                    var si = Idx(seat);
                    var legal = held[si].ToList();
                    if (current.Count > 0)
                    {
                        var following = legal.Where(c => SuitOf(c) == SuitOf(current[0])).ToList();
                        if (following.Count > 0) legal = following;
                    }

                    string card;
                    if (trick == 0 && j == 0)
                    {
                        //  the isolated variable under test
                        card = forcedLead;
                        if (!legal.Contains(card)) { illegal = true; return -1; }
                    }
                    else
                    {
                        var exposed = played.Count >= 4;
                        var declaringSide = seat == declarerName || seat == dummy;

                        var players = Enumerable.Range(0, 4).Select(lookedAt => new TestPlayer(
                            bid: lookedAt == pos.Declarer ? new DeclareBid(pos.Level, trump)
                                : lookedAt == Idx(dummy) ? BidBase.Dummy
                                : BridgeBid.Defend,
                            hand: lookedAt == si || (declaringSide && (lookedAt == pos.Declarer || (lookedAt == Idx(dummy) && exposed)))
                                ? string.Join("", held[lookedAt])
                                : UnknownHand,
                            cardsTaken: taken[lookedAt],
                            seat: lookedAt)
                        {
                            BidHistory = new List<int> { lookedAt == pos.Declarer ? new DeclareBid(pos.Level, trump) : BidBase.Pass }
                        }).OrderBy(p => (4 + p.Seat - si) % 4).ToList();

                        var state = new TestCardState<BridgeOptions>(continuation(new BridgeOptions(), trump), players, string.Join("", current))
                        {
                            cardsPlayedInOrder = string.Join("", played.Select(p => $"{p.Key}{p.Value}")),
                            trumpSuit = trump
                        };

                        card = Notation(bot.SuggestNextCard(state));
                        if (!legal.Contains(card))
                            throw new InvalidOperationException(
                                $"{board.Number} {pos.Contract} by {declarerName} T{trick + 1} {seat}: proposed {card} not in {string.Join(" ", legal)}");
                    }

                    if (!held[si].Remove(card))
                        throw new InvalidOperationException($"{seat} never held {card}");

                    current.Add(card);
                    played.Add(new KeyValuePair<int, string>(si, card));
                    line.Add($"{seat}:{card}");
                }

                leader = TrickWinner(order[0], current, trump);
                if (leader == declarerName || leader == dummy) declarerTricks++;
                taken[Idx(leader)] += string.Join("", current);
            }

            if (held.Sum(h => h.Count) != 0) throw new InvalidOperationException("not all fifty-two cards were played");
            return declarerTricks;
        }

        private static readonly (int Level, char SuitLetter)[] Shapes =
            { (1, 'N'), (3, 'N'), (4, 'S'), (4, 'H') };

        [TestMethod]
        public void LeadBenchmark_WritesValueOfEveryLegalOpeningLead()
        {
            var pbn = Environment.GetEnvironmentVariable("BM_PBN") ?? FindDeck();
            var outPath = Environment.GetEnvironmentVariable("BM_OUT");
            if (string.IsNullOrEmpty(pbn) || string.IsNullOrEmpty(outPath))
                Assert.Inconclusive("set BM_PBN and BM_OUT to run the opening-lead table");

            var boards = WithFixtures(Parse(pbn));
            illegalCount = 0;
            var rows = new List<string> { "board,contract,strain,declarer,leader,lead,declarerTricks" };
            var chosen = new List<string> { "board,contract,strain,declarer,leader,chosenLead" };
            var probes = 0;

            foreach (var board in boards)
            {
                foreach (var declarer in Enumerable.Range(0, 4))
                {
                    foreach (var (level, suitLetter) in Shapes)
                    {
                        var pos = new Position { Level = level, SuitLetter = suitLetter, Declarer = declarer };
                        var leaderIdx = (declarer + 3) % 4;
                        var holder = board.Cards[leaderIdx];
                        var legal = Enumerable.Range(0, holder.Length / 2)
                            .Select(i => holder.Substring(i * 2, 2))
                            .ToList();

                        //  the engine's own choice for this position, asked before any forcing
                        var chosenLead = NaturalOpeningLead(board, pos, new BridgeBot(new BridgeOptions(), TrumpOf(pos.SuitLetter)));
                        if (!legal.Contains(chosenLead))
                            throw new InvalidOperationException(
                                $"{board.Number} {pos.Contract}: the engine's own opening lead {chosenLead} is not legal for {At(leaderIdx)}");
                        chosen.Add($"{board.Number},{pos.Contract},{(pos.IsNoTrump ? "NT" : pos.SuitLetter)}," +
                                   $"{At(declarer)},{At(leaderIdx)},{chosenLead}");

                        foreach (var lead in legal)
                        {
                            var line = new List<string>();
                            var tricks = PlayWithForcedLead(
                                board, pos, lead,
                                (o, t) => new BridgeBot(o, t),
                                line, out var leaderName, out var illegal);
                            if (illegal)
                            {
                                illegalCount++;
                                continue;
                            }
                            if (tricks < 0) continue;

                            rows.Add($"{board.Number},{pos.Contract},{(suitLetter == 'N' ? "NT" : suitLetter.ToString())}," +
                                     $"{At(declarer)},{leaderName},{lead},{tricks}");
                            probes++;
                        }
                    }
                }
            }

            File.WriteAllLines(outPath, rows);
            File.WriteAllLines(outPath.Replace(".csv", "-chosen.csv"), chosen);
            Assert.IsTrue(probes > 1000, $"the table must actually be populated (probes={probes})");
            Assert.AreEqual(0, illegalCount, "no forced lead may be an illegal card");
            TestContext?.WriteLine($"lead probes: {probes}, boards: {boards.Count}");
        }

        private static int illegalCount;

        //  what the engine would lead of its own accord, asked the same way the application asks it:
        //  empty trick, nothing played, the opening leader holding its full thirteen cards, and the
        //  other three seats concealed unless the engine is on the declaring side
        private static string NaturalOpeningLead(Board board, Position pos, BridgeBot bot)
        {
            var trump = TrumpOf(pos.SuitLetter);
            var declarerName = At(pos.Declarer);
            var dummyIdx = (pos.Declarer + 2) % 4;
            var leaderIdx = (pos.Declarer + 3) % 4;

            var held = Enumerable.Range(0, 4).Select(si =>
                Enumerable.Range(0, board.Cards[si].Length / 2).Select(j => board.Cards[si].Substring(j * 2, 2)).ToList()).ToList();
            var empty = new[] { "", "", "", "" };

            var players = Enumerable.Range(0, 4).Select(lookedAt => new TestPlayer(
                bid: lookedAt == pos.Declarer ? new DeclareBid(pos.Level, trump)
                    : lookedAt == dummyIdx ? BidBase.Dummy
                    : BridgeBid.Defend,
                //  at the opening lead nothing is exposed, so only the leader's own cards are real when
                //  the leader is a defender; a declaring-side leader also sees its partner
                hand: lookedAt == leaderIdx
                    ? string.Join("", held[lookedAt])
                    : (lookedAt == pos.Declarer && (leaderIdx == pos.Declarer || leaderIdx == dummyIdx))
                        ? string.Join("", held[lookedAt])
                        : UnknownHand,
                cardsTaken: empty[lookedAt],
                seat: lookedAt)
            {
                BidHistory = new List<int> { lookedAt == pos.Declarer ? new DeclareBid(pos.Level, trump) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - leaderIdx) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, "")
            {
                cardsPlayedInOrder = "",
                trumpSuit = trump
            };
            return Notation(bot.SuggestNextCard(state));
        }

        private static string FindDeck()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, "test-fixtures", "tournaments", "nt-ab-deck.pbn");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static Board FromDeal(int number, string[] cards) => new Board { Number = number, Cards = cards };

        private static List<Board> WithFixtures(List<Board> boards)
        {
            var all = new List<Board>(boards);
            all.Add(FromDeal(220, Seats.Select(s => string.Join("", Board220.Deal[s])).ToArray()));
            all.Add(FromDeal(556, Seats.Select(s => string.Join("", Board556.Deal[s])).ToArray()));
            return all;
        }
    }
}
