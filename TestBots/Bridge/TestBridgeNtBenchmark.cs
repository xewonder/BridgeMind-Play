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
    //  A/B deck for declarer play: identical boards, identical contracts, identical information
    //  contract, driven by whichever engine build is under test. Run it once per arm and diff the
    //  CSV; nothing in this file encodes an expected result, so it cannot flatter either side.
    //
    //  BM_PBN = path to a PBN of real boards (required)
    //  BM_OUT = path to write the per-scenario CSV                (required)
    //  BM_KIND = "nt" | "suited" | "both"                         (default "both")
    //
    //  The visibility rules are copied from TestBridgeDefensivePlay.cs / Board220.cs, the two
    //  production-verified harnesses: an actor always sees its own hand, dummy becomes real once
    //  exposed, a declaring-side seat also sees declarer's hand, every other hand is thirteen
    //  unknowns. No seat is ever given a card it does not legally hold.
    [TestClass]
    public class TestBridgeNtBenchmark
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
            public int Dealer;
            public string[] Cards = new string[4];
        }

        //  A PBN deal line is S.H.D.C, single-character ranks, and the seat prefix appears only on
        //  the FIRST hand - a guessed suit order relabels every hand without throwing, so the order
        //  here is asserted against the deck invariant rather than trusted.
        private static List<Board> Parse(string path)
        {
            var boards = new List<Board>();
            var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenDeals = new HashSet<string>();

            //  a board is one tag block; the blocks are separated by blank lines and nothing else,
            //  so a blank line (or end of file) is what terminates a record
            void Flush()
            {
                if (!pending.TryGetValue("Deal", out var dealText)) return;

                //  the Board tag is NOT trusted as an identity: concatenating two exports repeats
                //  numbers, and a repeated key silently joins one arm's row to another board's row.
                //  Identity is the ordinal of the first block that carried this exact deal.
                if (seenDeals.Add(dealText.Replace(" ", "")))
                    boards.Add(Build(boards.Count + 1, pending, dealText));
                pending.Clear();
            }

            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                {
                    Flush();
                    continue;
                }

                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    var body = line.Substring(1, line.Length - 2);
                    var eq = body.IndexOf('"');
                    if (eq < 0) continue;
                    pending[body.Substring(0, eq).Trim()] = body.Substring(eq + 1).Trim('"');
                    continue;
                }
            }
            Flush();

            Assert.IsTrue(boards.Count >= 4, $"only {boards.Count} boards parsed from {path}");
            return boards;
        }

        private static Board Build(int ordinal, Dictionary<string, string> tags, string dealText)
        {
            var label = tags.GetValueOrDefault("Board", "?");
            var tokens = dealText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(4, tokens.Length, $"board {label}: expected four hands");

            var cards = new string[4];
            for (var h = 0; h < 4; h++)
            {
                var token = tokens[h];
                //  the seat prefix legally appears only on the first hand; honour it wherever it is
                //  found (identified by the ':' separator, never by assuming a rank letter is a seat)
                var suitIndex = h;
                if (token.Length > 1 && token[1] == ':')
                {
                    var prefixed = "NESW".IndexOf(char.ToUpperInvariant(token[0]));
                    Assert.IsTrue(prefixed >= 0, $"board {label}: unknown seat prefix '{token[0]}'");
                    suitIndex = prefixed;
                    token = token.Substring(2);
                }

                var suits = token.Split('.');
                Assert.AreEqual(4, suits.Length, $"board {label}: a deal hand is S.H.D.C, got \"{token}\"");

                var list = new List<string>();
                for (var s = 0; s < 4; s++)
                {
                    if (suits[s] == "-" || suits[s].Length == 0) continue;
                    foreach (var r in suits[s])
                    {
                        Assert.IsTrue(RankLetters.Contains(r.ToString(CultureInfo.InvariantCulture)),
                            $"board {label}: bad rank '{r}'");
                        list.Add($"{r}" + "SHDC"[s]);
                    }
                }
                cards[suitIndex] = string.Join("", list);
            }

            var all = cards.SelectMany(c => Enumerable.Range(0, c.Length / 2).Select(i => c.Substring(i * 2, 2))).ToList();
            Assert.AreEqual(52, cards.Sum(c => c.Length / 2), $"board {label}: 52 cards");
            Assert.AreEqual(52, all.Distinct().Count(), $"board {label}: duplicate card");
            foreach (var c in cards)
                Assert.AreEqual(13, c.Length / 2, $"board {label}: 13 cards per hand");

            var dealerLetter = tags.GetValueOrDefault("Dealer", "N").Trim().ToUpperInvariant();
            Assert.IsTrue(dealerLetter.Length > 0 && "NESW".Contains(dealerLetter[0]), $"board {label}: bad dealer tag");

            return new Board
            {
                Number = ordinal,
                Dealer = "NESW".IndexOf(dealerLetter[0]),
                Cards = cards
            };
        }

        //  a hand as S.H.D.C blocks of two-character cards, each sorted low-to-high: comparable
        //  against the token form used by the recorded fixtures
        private static string Canonical(string cards)
        {
            var list = Enumerable.Range(0, cards.Length / 2).Select(i => cards.Substring(i * 2, 2)).ToList();
            return string.Concat("SHDC".Select(s => string.Concat(
                list.Where(c => c[1] == s)
                    .OrderBy(c => RankLetters.IndexOf(c[0]))
                    .Select(c => c))));
        }

        private static Suit TrumpOf(char c) => c switch
        {
            'S' => Suit.Spades, 'H' => Suit.Hearts, 'D' => Suit.Diamonds, 'C' => Suit.Clubs,
            _ => Suit.Unknown
        };

        private static string WinnerOf(string leader, IReadOnlyList<string> cards, Suit trump)
        {
            var led = SuitOf(cards[0]);
            var trumpLetter = trump switch
            {
                Suit.Spades => "S", Suit.Hearts => "H", Suit.Diamonds => "D", Suit.Clubs => "C", _ => "?"
            };
            var best = 0;
            var bestIsTrump = SuitOf(cards[0]) == trumpLetter;
            for (var i = 1; i < 4; i++)
            {
                var isTrump = SuitOf(cards[i]) == trumpLetter;
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    || (isTrump && !bestIsTrump)
                    || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return SeatAt(IndexOf(leader) + best);
        }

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
                _ => $"?{card.suit}"
            };
            return $"{rank}{suit}";
        }

        private sealed class Scenario
        {
            public Board Board;
            public int Level;
            public char SuitLetter;
            public int Declarer;
            public string Contract => $"{Level}{(SuitLetter == 'N' ? "NT" : SuitLetter.ToString())}";
        }

        private static List<Scenario> Scenarios(List<Board> boards, string kind)
        {
            var shapes = new List<(int, char)>();
            if (kind != "suited") shapes.AddRange(new[] { (1, 'N'), (2, 'N'), (3, 'N') });
            if (kind != "nt") shapes.AddRange(new[] { (4, 'H'), (4, 'S'), (5, 'D'), (5, 'C') });

            return (from b in boards
                    from d in Enumerable.Range(0, 4)
                    from s in shapes
                    select new Scenario { Board = b, Declarer = d, Level = s.Item1, SuitLetter = s.Item2 }).ToList();
        }

        //  plays a whole board; returns declarer tricks. Throws on an illegal proposal.
        //  `nodes` optionally receives one row per DECLARING-SIDE LEAD, with everything an HTTP
        //  request must reproduce verbatim: the actor's cards, dummy's exposed cards, declarer's
        //  cards where the actor is entitled to see them, the public trick history, and the card
        //  this build chose.
        private static int Play(BridgeBot bot, Scenario sc, List<string> line, List<string> nodes = null)
        {
            var trump = TrumpOf(sc.SuitLetter);
            var dummy = SeatAt(sc.Declarer + 2);
            var declarerName = SeatAt(sc.Declarer);

            var held = Seats.Select((s, i) => Enumerable.Range(0, sc.Board.Cards[i].Length / 2)
                .Select(j => sc.Board.Cards[i].Substring(j * 2, 2)).ToList()).ToList();
            var taken = new[] { "", "", "", "" };
            var played = new List<KeyValuePair<int, string>>();

            var leader = SeatAt(sc.Declarer + 3);       //  LHO of the declarer always opens
            var declarerTricks = 0;

            for (var trick = 0; trick < 13; trick++)
            {
                var current = new List<string>();
                var order = Enumerable.Range(0, 4).Select(j => SeatAt(IndexOf(leader) + j)).ToList();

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

                    var exposed = played.Count >= 4;
                    var declaringSide = seat == declarerName || seat == dummy;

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
                        cardsPlayedInOrder = string.Join("", played.Select(p => $"{p.Key}{p.Value}")),
                        trumpSuit = trump
                    };

                    var card = Notation(bot.SuggestNextCard(state));
                    if (!legal.Contains(card))
                        throw new InvalidOperationException(
                            $"board {sc.Board.Number} {sc.Contract} by {declarerName} T{trick + 1} {seat}: engine proposed " +
                            $"{card}, not among {string.Join(" ", legal)}");

                    //  captured BEFORE the card is removed, so actorHand still contains the card the
                    //  engine chose and the row can be replayed verbatim over HTTP
                    if (nodes != null && current.Count == 0 && (seat == declarerName || seat == dummy))
                        nodes.Add(string.Join("|",
                            sc.Board.Number, $"{sc.Level}{(sc.SuitLetter == 'N' ? "NT" : sc.SuitLetter.ToString())}",
                            declarerName, dummy, trick + 1, seat,
                            string.Join("", held[si]),
                            string.Join("", held[IndexOf(dummy)]),
                            string.Join("", held[IndexOf(declarerName)]),
                            string.Join(" ", taken), string.Join("", played.Select(p => $"{p.Key}{p.Value}")),
                            card));

                    if (!held[si].Remove(card))
                        throw new InvalidOperationException($"board {sc.Board.Number}: {seat} never held {card}");

                    current.Add(card);
                    played.Add(new KeyValuePair<int, string>(si, card));
                    line.Add($"{seat}:{card}");
                }

                leader = WinnerOf(order[0], current, trump);
                if (leader == declarerName || leader == dummy) declarerTricks++;
                taken[IndexOf(leader)] += string.Join("", current);
            }

            Assert.AreEqual(0, held.Sum(h => h.Count), "all fifty-two cards must be played");
            return declarerTricks;
        }

        //  the two boards this repo already owns an oracle for are appended to every run, so the deck
        //  always contains at least one position whose correct outcome is independently known
        //  (#220: double-dummy worth 8 tricks to E/W; #556: suited control that must not move).
        private static Board FromDeal(int number, int dealer, Dictionary<string, string[]> deal) => new Board
        {
            Number = number,
            Dealer = dealer,
            Cards = Seats.Select(s => string.Join("", deal[s])).ToArray()
        };

        private static List<Board> WithFixtures(List<Board> boards)
        {
            var all = new List<Board>(boards);
            all.Add(FromDeal(220, IndexOf(Board220.Declarer), Board220.Deal));
            all.Add(FromDeal(556, IndexOf(Board556.Declarer), Board556.Deal));
            return all;
        }

        //  the committed 56-board deck, so the guard runs everywhere and not only when someone
        //  remembers to pass an environment variable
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

        [TestMethod]
        public void NtBenchmark_RunsDeckAndWritesCsv()
        {
            var pbn = Environment.GetEnvironmentVariable("BM_PBN") ?? FindDeck();
            //  true when this run uses the repository's own evidence deck, whether found by the
            //  default lookup or pointed at explicitly
            var usingCommittedDeck = string.Equals(Path.GetFileName(pbn), "nt-ab-deck.pbn",
                StringComparison.OrdinalIgnoreCase);
            var outPath = Environment.GetEnvironmentVariable("BM_OUT");
            var kind = Environment.GetEnvironmentVariable("BM_KIND") ?? "both";
            Assert.IsNotNull(pbn, "test-fixtures/tournaments/nt-ab-deck.pbn is missing from the repository");
            if (string.IsNullOrEmpty(outPath))
                outPath = Path.Combine(Path.GetTempPath(), "bridge-nt-benchmark.csv");

            var boards = WithFixtures(Parse(pbn));

            //  known-answer control on the suit order, applied to the committed deck only: board 3's
            //  North hand is recorded verbatim in TestBridgeNtPlanner.cs as T6.J632.Q76.AJ62. Parsed in
            //  any other suit order this fails loudly instead of quietly benchmarking a relabelled deck.
            //  An evaluation sample has its own board 3, so the constant cannot apply there - the
            //  structural invariants in Build (52 distinct cards, thirteen per hand, S.H.D.C groups) are
            //  still enforced on every deck.
            if (usingCommittedDeck)
            {
                var b3 = boards.FirstOrDefault(b => b.Number == 3);
                Assert.IsNotNull(b3, "the committed deck must contain board 3 for the suit-order control");
                Assert.AreEqual("6STS2H3H6HJH6D7DQD2C6CJCAC", Canonical(b3.Cards[0]),
                    "board 3 North must parse as T6.J632.Q76.AJ62 (S.H.D.C)");
            }
            var rows = new List<string> { "board,contract,declarer,tricks,linehash" };
            var illegal = 0;

            var keys = new HashSet<string>();
            var nodes = new List<string>();
            var wantNodes = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BM_NODES"));
            foreach (var sc in Scenarios(boards, kind))
            {
                Assert.IsTrue(keys.Add($"{sc.Board.Number}|{sc.Contract}|{SeatAt(sc.Declarer)}"),
                    $"duplicate scenario key {sc.Board.Number}/{sc.Contract}/{SeatAt(sc.Declarer)} - " +
                    "a repeated key makes an A/B join compare two different boards");

                var line = new List<string>();
                int taken;
                try
                {
                    taken = Play(new BridgeBot(new BridgeOptions(), TrumpOf(sc.SuitLetter)), sc, line,
                        wantNodes ? nodes : null);
                }
                catch (InvalidOperationException)
                {
                    illegal++;
                    throw;
                }
                using var sha = System.Security.Cryptography.SHA256.Create();
                var hash = Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("|", line))))[..12];
                rows.Add($"{sc.Board.Number},{sc.Contract},{SeatAt(sc.Declarer)},{taken},{hash}");
            }

            File.WriteAllLines(outPath, rows);

            //  BOARD 54, BOUNDED. In the previous release phase the planner lost exactly one trick here
            //  (baseline eight, candidate seven) and that loss was the accepted known negative. The
            //  running-suit rule recovers it: eight again, contract made. The bound freezes the
            //  RECOVERY rather than the defect, so the regression cannot silently return, while no
            //  individual card choice is pinned here.
            //
            //  Strict on the committed deck, where board #54 is part of the repository's evidence and
            //  its absence would mean the guard had silently stopped running. Best-effort on an
            //  evaluation-only sample deck, which is not expected to contain that board.
            var knownNegative = rows.FirstOrDefault(r => r.StartsWith("54,2NT,North,", StringComparison.Ordinal));
            if (usingCommittedDeck)
                Assert.IsNotNull(knownNegative,
                    "board #54 must be in the committed deck, or this bound never runs");
            if (knownNegative != null)
            {
                var taken = int.Parse(knownNegative.Split(',')[3], CultureInfo.InvariantCulture);
                Assert.IsTrue(taken >= 8,
                    $"board #54 2NT by North made eight tricks before the planner and should make eight " +
                    $"again now that a running suit is cashed rather than a second suit developed. It " +
                    $"takes {taken} - the known negative has come back");
            }
            var nodesPath = Environment.GetEnvironmentVariable("BM_NODES");
            if (!string.IsNullOrEmpty(nodesPath))
                File.WriteAllLines(nodesPath, nodes);
            Assert.AreEqual(0, illegal, "no illegal card may be chosen anywhere in the deck");
            Assert.IsTrue(rows.Count > 100, $"the deck must actually run scenarios (rows={rows.Count})");
        }
    }
}
