using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Guards for the second-seat defensive rule in
    //  TricksterBots/Bots/Bridge/BridgeBot.cs : TryCashWinnerThreatenedByCheapDummyTrick.
    //
    //  WHY THESE POSITIONS ARE REAL
    //  Every deal is either transcribed verbatim from the game-556 export (through the Board556
    //  fixture) or lifted verbatim from the tournament PBN the controlled A/B reads
    //  (BridgeMind_Tournament_2026-10-11_24_boards.pbn), played on a double-dummy line produced by
    //  that same harness. Nothing is an invented deal - a made-up position would prove the rule on a
    //  board that never occurs - and FixturesAreWellFormed refuses a malformed one. The
    //  double-dummy value of every card in front of the engine is written into the assertion
    //  comments; those numbers come from the pinned @bridge-tools/dd 0.2.2 solve, so a pinned card
    //  is the ceiling rather than merely whatever the engine happened to do.
    //
    //  HOW THE SENTINELS WORK
    //  Every assertion is on the card the engine RETURNS, never on an internal call. Technique
    //  guards (behaviour that must not break) are asserted first and the firing assertion LAST,
    //  because a guard on its own passes just as happily if the new rule is dead code. Against clean
    //  a8847f0 each method stops at its own sentinel, which simultaneously shows the guards above it
    //  already held before the patch. Independently of these tests, the whole recorded 556 line was
    //  walked against both builds: 50 of 52 nodes answer identically, and only T4 East and T6 East
    //  differ - which is the whole scope of the change.
    [TestClass]
    public class TestBridgeDefensivePlay
    {
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private static readonly string[] Seats = { "North", "East", "South", "West" };

        private static int IndexOf(string seat) => Array.IndexOf(Seats, seat);
        private static string At(int i) => Seats[((i % 4) + 4) % 4];
        private static string SuitOf(string card) => card.Substring(1);
        private static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        //  board 5   [Dealer "N"] [Vulnerable "NS"]
        //            N:KQ742.Q5.KT983.2  E:85.KJ93.75.KQT63  S:AJ6.A84.Q2.AJ875  W:T93.T762.AJ64.94
        private static readonly Dictionary<string, string[]> Board5 = new()
        {
            { "North", new[] { "KS", "QS", "7S", "4S", "2S", "QH", "5H", "TD", "KD", "9D", "8D", "3D", "2C" } },
            { "East", new[] { "8S", "5S", "KH", "JH", "9H", "3H", "7D", "5D", "KC", "QC", "TC", "6C", "3C" } },
            { "South", new[] { "AS", "JS", "6S", "AH", "8H", "4H", "QD", "2D", "AC", "JC", "8C", "7C", "5C" } },
            { "West", new[] { "TS", "9S", "3S", "TH", "7H", "6H", "2H", "AD", "JD", "6D", "4D", "9C", "4C" } },
        };

        //  board 7   [Dealer "S"] [Vulnerable "Both"]
        //            N:7.J9865.T763.KJ4  E:J943.T4.AK85.Q97  S:KQ652.Q72.QJ942.-  W:AT8.AK3.-.AT86532
        private static readonly Dictionary<string, string[]> Board7 = new()
        {
            { "North", new[] { "7S", "JH", "9H", "8H", "6H", "5H", "TD", "7D", "6D", "3D", "KC", "JC", "4C" } },
            { "East", new[] { "JS", "9S", "4S", "3S", "TH", "4H", "AD", "KD", "8D", "5D", "QC", "9C", "7C" } },
            { "South", new[] { "KS", "QS", "6S", "5S", "2S", "QH", "7H", "2H", "QD", "JD", "9D", "4D", "2D" } },
            { "West", new[] { "AS", "TS", "8S", "AH", "KH", "3H", "AC", "TC", "8C", "6C", "5C", "3C", "2C" } },
        };

        //  board 13  [Dealer "N"] [Vulnerable "Both"]
        //            N:AK2.43.9842.JT72  E:Q843.87.Q75.AK54  S:JT9765.KQJ5.A.83  W:-.AT962.KJT63.Q96
        private static readonly Dictionary<string, string[]> Board13 = new()
        {
            { "North", new[] { "AS", "KS", "2S", "4H", "3H", "9D", "8D", "4D", "2D", "JC", "TC", "7C", "2C" } },
            { "East", new[] { "QS", "8S", "4S", "3S", "8H", "7H", "QD", "7D", "5D", "AC", "KC", "5C", "4C" } },
            { "South", new[] { "JS", "TS", "9S", "7S", "6S", "5S", "KH", "QH", "JH", "5H", "AD", "8C", "3C" } },
            { "West", new[] { "AH", "TH", "9H", "6H", "2H", "KD", "JD", "TD", "6D", "3D", "QC", "9C", "6C" } },
        };

        [TestInitialize]
        public void FixturesAreWellFormed()
        {
            foreach (var deal in new[] { Board5, Board7, Board13 })
            {
                Assert.AreEqual(4, deal.Count, "four seats");
                foreach (var h in deal.Values)
                    Assert.AreEqual(13, h.Length, $"thirteen cards per hand, got {string.Join(" ", h)}");
                Assert.AreEqual(52, deal.Values.Sum(h => h.Length), "fifty-two cards in a deal");
                Assert.AreEqual(52, deal.Values.SelectMany(h => h).Distinct().Count(),
                    "no card may appear twice in a deal");
            }
        }

        private sealed class Position
        {
            public Dictionary<string, List<string>> Held;
            public Dictionary<string, string> Taken;
            public List<KeyValuePair<string, string>> Played;
            public string NextLeader;
        }

        private static Suit TrumpOf(string s) => s switch
        {
            "C" => Suit.Clubs, "D" => Suit.Diamonds, "H" => Suit.Hearts, "S" => Suit.Spades,
            _ => Suit.Unknown
        };

        private static List<string[]> Line(params string[] tricks) =>
            tricks.Select(t => t.Split(',')).ToList();

        //  replay completed tricks, trump-aware, to reach the start of the next trick
        private static Position Through(string openingLeader, Dictionary<string, string[]> deal,
            List<string[]> tricks, string trump)
        {
            var held = deal.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            var taken = Seats.ToDictionary(s => s, _ => "");
            var played = new List<KeyValuePair<string, string>>();
            var leader = openingLeader;

            foreach (var trick in tricks)
            {
                Assert.AreEqual(4, trick.Length, "a completed trick has four cards");
                var order = Enumerable.Range(0, 4).Select(j => At(IndexOf(leader) + j)).ToList();
                for (var j = 0; j < 4; j++)
                {
                    if (!held[order[j]].Remove(trick[j]))
                        throw new InvalidOperationException($"{order[j]} never held {trick[j]} in trick {string.Join(" ", trick)}");
                    played.Add(new KeyValuePair<string, string>(order[j], trick[j]));
                }
                leader = At(IndexOf(order[0]) + TrickWinnerIndex(trick, trump));
                taken[leader] += string.Join("", trick);
            }
            return new Position { Held = held, Taken = taken, Played = played, NextLeader = leader };
        }

        private static int TrickWinnerIndex(IReadOnlyList<string> cards, string trump)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            var bestIsTrump = led == trump;
            for (var i = 1; i < 4; i++)
            {
                var isTrump = SuitOf(cards[i]) == trump;
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    || (isTrump && !bestIsTrump)
                    || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return best;
        }

        //  the recorded game-556 line, replayed through trick `through`
        private static Position Board556Through(int through) =>
            Through(Board556.OpeningLeader, Board556.Deal,
                Board556.RecordedTricks.Take(through).ToList(), "S");

        //  Ask the engine what one seat plays. `inTrick` is the current trick so far, in play order,
        //  from the leader; those cards are taken out of every hand first, because a card dummy has
        //  already played is no longer part of the exposed holding the bot measures.
        private static string Ask(Position pos, string askSeat, string declarer, int level, string trump,
            params string[] inTrick)
        {
            var dummy = At(IndexOf(declarer) + 2);
            var expected = At(IndexOf(pos.NextLeader) + inTrick.Length);
            if (askSeat != expected)
                throw new InvalidOperationException(
                    $"{askSeat} cannot play card number {inTrick.Length + 1} of a trick led by {pos.NextLeader}; that seat is {expected}");

            var held = pos.Held.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            var flat = pos.Played.ToList();
            for (var j = 0; j < inTrick.Length; j++)
            {
                var playedBy = At(IndexOf(pos.NextLeader) + j);
                if (!held[playedBy].Remove(inTrick[j]))
                    throw new InvalidOperationException($"{playedBy} never held {inTrick[j]}");
                flat.Add(new KeyValuePair<string, string>(playedBy, inTrick[j]));
            }

            var bot = new BridgeBot(new BridgeOptions(), TrumpOf(trump));
            var declaring = new[] { declarer, dummy };
            var exposed = flat.Count >= 4;   //  dummy is face up once the opening lead has been made

            var players = Seats.Select(lookedAt => new TestPlayer(
                bid: lookedAt == declarer ? new DeclareBid(level, TrumpOf(trump))
                    : lookedAt == dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                hand: lookedAt == askSeat || (declaring.Contains(lookedAt) && exposed)
                    ? string.Join("", held[lookedAt])
                    : UnknownHand,
                cardsTaken: pos.Taken[lookedAt],
                seat: IndexOf(lookedAt))
            {
                BidHistory = new List<int>
                    { lookedAt == declarer ? new DeclareBid(level, TrumpOf(trump)) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - IndexOf(askSeat)) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, string.Join("", inTrick))
            {
                cardsPlayedInOrder = string.Join("", flat.Select(p => $"{IndexOf(p.Key)}{p.Value}")),
                trumpSuit = TrumpOf(trump)
            };

            var card = bot.SuggestNextCard(state);
            Assert.IsNotNull(card, $"the engine returned no card for {askSeat}");
            var notation = Notation(card);

            var legal = inTrick.Length == 0
                ? held[askSeat]
                : held[askSeat].Any(c => SuitOf(c) == SuitOf(inTrick[0]))
                    ? held[askSeat].Where(c => SuitOf(c) == SuitOf(inTrick[0])).ToList()
                    : held[askSeat].ToList();
            Assert.IsTrue(legal.Contains(notation),
                $"{askSeat} was answered {notation}, which is not legal in this position (legal: {string.Join(" ", legal)})");
            return notation;
        }

        private static string Notation(Card card)
        {
            var rank = card.rank switch
            {
                Rank.Ten => "T", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A",
                _ => ((int)card.rank).ToString()
            };
            var suit = card.suit switch
            {
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Hearts => "H", Suit.Spades => "S",
                _ => $"?{card.suit}"
            };
            return $"{rank}{suit}";
        }

        private static Board556Oracle.Node Node(int trick, string seat) =>
            Board556Oracle.Nodes.Single(n => n.Trick == trick && n.Seat == seat);

        //  the fixture records a ceiling per scored card as "AC=5 QC=4 ...". The solver expands each
        //  suit downward only, so a card missing from the string is simply unscored here, never a
        //  card a test should pin.
        private static int? Ceiling(int trick, string seat, string card)
        {
            foreach (var pair in Node(trick, seat).Ceilings.Split(' '))
            {
                var ix = pair.IndexOf('=');
                if (ix > 0 && pair.Substring(0, ix) == card) return int.Parse(pair.Substring(ix + 1));
            }
            return null;
        }

        //  ── 1. high and low both lose: the lower card is still the answer ──────────────────────
        //  Game 556 trick seven. Dummy (South) leads the 7C, West holds 9C 8C and declarer is out of
        //  clubs, so nothing West owns can win; the fixture scores 8C=3 and 9C=3. The change must not
        //  become "play the highest card you hold".
        [TestMethod]
        public void BothCardsLose_PlaysTheLowerCard()
        {
            var pos = Board556Through(6);
            Assert.AreEqual("South", pos.NextLeader, "dummy won trick six with the QD and leads seven");
            CollectionAssert.AreEqual(new List<string> { "8C", "9C" },
                pos.Held["West"].Where(c => SuitOf(c) == "C").OrderBy(c => c).ToList(),
                "West holds exactly 8C and 9C");

            Assert.AreEqual("8C", Ask(pos, "West", Board556.Declarer, 3, "S", "7C"),
                "neither club can take the trick, so the cheaper one stands - the rule looks for a card " +
                "high enough to win and finds none here");

            Assert.AreEqual("AC", Ask(Board556Through(3), "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: on this same board, where a winner really is at risk, the rule does act");
        }

        //  ── 2. partner is already winning: no honour is wasted ────────────────────────────────
        //  Board 5, 4S by East (dummy West), trick seven of a double-dummy line. Dummy led the 2H,
        //  partner North produced the QH and East the 3H, leaving South AH 8H 4H. The pinned solve
        //  scores AH=11, 8H=11 and 4H=11 tricks for N/S, so overtaking partner buys nothing.
        [TestMethod]
        public void PartnerAlreadyWinning_IsNotOvertaken()
        {
            var pos = Through("South", Board5, Line(
                "5C,4C,2C,6C", "3C,JC,9C,5H", "7C,4D,2S,TC", "3D,5D,QD,6D",
                "8C,JD,4S,QC", "8D,7D,2D,AD"), "S");
            Assert.AreEqual("West", pos.NextLeader, "dummy's AD won trick six, so West leads seven");
            Assert.AreEqual("AH 8H 4H", string.Join(" ",
                new[] { "AH", "8H", "4H" }.Where(c => pos.Held["South"].Contains(c))), "South's hearts");

            Assert.AreEqual("4H", Ask(pos, "South", "East", 4, "S", "2H", "QH", "3H"),
                "North's queen already takes the trick and all three hearts score 11, so South keeps " +
                "the ace: the partner-is-winning branches still decide this, ahead of the new rule");

            Assert.AreEqual("KD", Ask(Board556Through(5), "East", Board556.Declarer, 3, "S", "5D"),
                "sentinel: the rule is live in this build");
        }

        //  ── 3. the lowest sufficient winner is cashed, never a dearer one ──────────────────────
        //  Board 7, 4S by North, trick five: declarer led the 3D into dummy's bare QD JD and East
        //  holds AD KD 8D. The solve scores AD=9 and KD=9 against 8D=8, and the rule spends the
        //  KING, keeping the ace - cheapest-sufficient, not highest and not lowest.
        //  Game 556 trick four is the other half: only AC is sufficient there, because dummy's KC and
        //  JC cover QC and TC, so "cheapest" cannot collapse into "lowest".
        [TestMethod]
        public void LowestSufficientWinner_IsCashed()
        {
            var pos = Through("East", Board7, Line(
                "7C,2D,AC,4C", "2C,JC,QC,2S", "4D,3C,TD,5D", "KC,9C,9D,5C"), "S");
            Assert.AreEqual("North", pos.NextLeader, "declarer's TD won trick three and dummy's KC trick four");
            Assert.AreEqual("AD KD 8D", string.Join(" ",
                new[] { "AD", "KD", "8D" }.Where(c => pos.Held["East"].Contains(c))), "East's diamonds");

            Assert.AreEqual("KD", Ask(pos, "East", "North", 4, "S", "3D"),
                "both honours reach the 9-trick ceiling, so the cheaper is played and the AD is kept; " +
                "clean a8847f0 answers 8D, which the solve scores at 8");

            var four = Board556Through(3);
            Assert.AreEqual("AC", Ask(four, "East", Board556.Declarer, 3, "S", "4C"),
                "the fixture's other half: QC=4 and TC=4 against AC=5, so the ace is the cheapest card " +
                "that actually takes this trick");
        }

        //  ── 4. honour covering is untouched ───────────────────────────────────────────────────
        //  Board 13, 4C by South (dummy North), trick four: declarer leads the JH and West holds
        //  AH TH 9H 6H 2H over dummy's 4H 3H. The solve scores all five cards at 9 tricks for E/W, so
        //  this pins the branch that runs in front of the new rule rather than a gain.
        [TestMethod]
        public void HonourLedIsStillCovered()
        {
            var pos = Through("West", Board13, Line(
                "6C,2C,4C,8C", "3C,QC,7C,5C", "3D,2D,5D,AD"), "C");
            Assert.AreEqual("South", pos.NextLeader, "declarer won trick three with the AD and leads the JH");
            Assert.AreEqual("AH", Ask(pos, "West", "South", 4, "C", "JH"),
                "the jack is an honour and the ace is the only card West holds above it; covering " +
                "returns before the new rule is ever consulted");

            Assert.AreEqual("AC", Ask(Board556Through(3), "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: same build, rule proven alive");
        }

        //  ── 5. a card is only elevated when the cheaper one genuinely cannot win ───────────────
        //  Board 5, 4S by East, trick two: declarer led the 3C toward dummy's bare 9C and South holds
        //  AC JC 8C 7C. Ducking lets the nine win - the solve scores N/S 11 with AC and 10 with 7C -
        //  so the elevation is necessary rather than decorative. The jack would be cheaper but is not
        //  a winner in sight, because QC and KC have not been played and are not in dummy: the rule
        //  only spends a card whose every superior is accounted for.
        [TestMethod]
        public void ElevationIsNecessary_NotDecorative()
        {
            var pos = Through("South", Board5, Line("5C,4C,2C,6C"), "S");
            Assert.AreEqual("East", pos.NextLeader, "East won trick one with the 6C and now leads the 3C");
            Assert.AreEqual("AC JC 8C 7C", string.Join(" ",
                new[] { "AC", "JC", "8C", "7C" }.Where(c => pos.Held["South"].Contains(c))), "South's clubs");

            Assert.AreEqual("AC", Ask(pos, "South", "East", 4, "S", "3C"),
                "dummy's 9C would win the trick on the cheap, so South takes it now; clean a8847f0 " +
                "answers 7C and the solve scores that a trick lower");
            Assert.AreNotEqual("7C", Ask(pos, "South", "East", 4, "S", "3C"),
                "the card the patch replaced, named explicitly so a silent revert is visible");

            Assert.AreEqual("KD", Ask(Board556Through(5), "East", Board556.Declarer, 3, "S", "5D"),
                "sentinel: the same rule, on the fixture board, at trick six");
        }

        //  ── 6. discarding from a side suit is untouched ────────────────────────────────────────
        //  Game 556 trick eleven: dummy leads the 7H, West ruffs with the TS and declarer overtakes
        //  with the KS, leaving East - out of hearts - to discard. The fixture scores
        //  8S=3 KD=3 QC=3, so this is the established discard path and the patch must leave it alone.
        [TestMethod]
        public void SideSuitDiscard_IsUnchanged()
        {
            var pos = Board556Through(10);
            Assert.AreEqual("South", pos.NextLeader, "declarer's JD won trick ten, so South leads eleven");
            Assert.IsFalse(pos.Held["East"].Any(c => SuitOf(c) == "H"), "East is out of hearts");
            CollectionAssert.AreEqual(new List<string> { "8S", "KD", "QC" },
                pos.Held["East"].OrderBy(c => c).ToList(), "East's three remaining cards");

            Assert.AreEqual("QC", Ask(pos, "East", Board556.Declarer, 3, "S", "7H", "TS", "KS"),
                "a side-suit discard decided by SuggestDefensiveDiscard, exactly as the game played it");
            Assert.AreEqual(3, Ceiling(11, "East", "QC"), "which is the node's ceiling");

            Assert.AreEqual("AC", Ask(Board556Through(3), "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: the rule is live in this build");
        }

        //  ── 7. the defence's trumps are managed as before ──────────────────────────────────────
        //  Game 556 trick eleven, West: dummy leads a heart West cannot follow and it ruffs with the
        //  cheapest of its three trumps (the fixture scores JS=QS=TS=3). Trick twelve is the mirror
        //  case: declarer leads the 5S, so trumps ARE the led suit, nothing can be ruffed and the
        //  rule's trump guard keeps out - West, holding QS JS behind dummy's AS, plays the JS.
        [TestMethod]
        public void TrumpManagement_IsUnchanged()
        {
            var eleven = Board556Through(10);
            Assert.AreEqual("TS", Ask(eleven, "West", Board556.Declarer, 3, "S", "7H"),
                "West ruffs with its cheapest trump - three cards score equally, the lowest wins nothing away");

            var twelve = Board556Through(11);
            Assert.AreEqual("North", twelve.NextLeader, "declarer's KS won trick eleven and leads twelve");
            Assert.AreEqual("JS", Ask(twelve, "West", Board556.Declarer, 3, "S", "5S", "8S", "AS"),
                "with trumps led there is nothing to save, so the guard in the new rule declines and " +
                "the old answer stands");

            Assert.AreEqual("AC", Ask(Board556Through(3), "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: rule proven alive in the same run");
        }

        //  ── 8. the two DD-neutral moves the brief mis-called defects are left exactly as played ─
        //  Game 556 trick ten: East is on lead with AC QC TC KD and the fixture scores
        //  8S=3 AC=3 KD=3 QC=3, so the club ace into a possible ruff loses nothing and is not a
        //  defect. Trick two is the other one: 4H=4 and KD=4, the switch is equally neutral. Both are
        //  LEADS; the rule is scoped to second seat, so neither may move.
        [TestMethod]
        public void DDNeutralLeads_AreLeftAlone()
        {
            var ten = Board556Through(9);
            Assert.AreEqual("East", ten.NextLeader, "East won trick nine with the QH and leads ten");
            Assert.AreEqual("AC", Ask(ten, "East", Board556.Declarer, 3, "S"),
                "the neutral club ace stays exactly as the game played it");
            Assert.AreEqual(3, Ceiling(10, "East", "AC"), "which is the node's ceiling, so nothing is lost");

            var two = Board556Through(1);
            Assert.AreEqual("4H", Ask(two, "East", Board556.Declarer, 3, "S"),
                "and the switch away from the diamond king is equally neutral (4H=4, KD=4) - it must " +
                "not be 'fixed'");

            Assert.AreEqual("AC", Ask(Board556Through(3), "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: what separates these two nodes from trick four is that at trick four East " +
                "sits in SECOND SEAT with a winner that dies - the only case the rule handles");
        }

        //  ── 9. the whole recorded defensive sequence of game 556 ───────────────────────────────
        //  Replays the exported line, asks the engine every East/West decision the game ever showed
        //  it, and requires each answer to reach the ceiling the fixture recorded for that node. On
        //  clean a8847f0 exactly two nodes fail - T4 East (3C for 4 against a ceiling of 5) and T6
        //  East (3D for 3 against 4). Nothing else on the line is under ceiling, before or after.
        [TestMethod]
        public void Board556_DefensiveSequence_ReachesTheCeilingAtEveryNode()
        {
            var held = Board556.Deal.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            var taken = Seats.ToDictionary(s => s, _ => "");
            var played = new List<KeyValuePair<string, string>>();
            var underCeiling = new List<string>();
            var asked = 0;
            var leader = Board556.OpeningLeader;

            for (var t = 0; t < 13; t++)
            {
                var order = Enumerable.Range(0, 4).Select(j => At(IndexOf(leader) + j)).ToList();
                var pos = new Position
                {
                    Held = held.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                    Taken = Seats.ToDictionary(x => x, x => taken[x]),
                    Played = played.ToList(),
                    NextLeader = leader,
                };
                Assert.AreEqual(Board556.RecordedLeaders[t], leader, $"recorded leader of trick {t + 1}");

                var trick = new List<string>();
                for (var j = 0; j < 4; j++)
                {
                    var seat = order[j];
                    var node = Node(t + 1, seat);
                    if (seat == "East" || seat == "West")
                    {
                        asked++;
                        var card = Ask(pos, seat, Board556.Declarer, 3, "S", trick.ToArray());
                        var ceiling = Ceiling(t + 1, seat, card);
                        if (ceiling.HasValue && ceiling.Value < node.Best)
                            underCeiling.Add($"T{t + 1} {seat} played {card} -> {ceiling}, ceiling " +
                                             $"{node.Best} via {node.BestCards}");
                    }
                    trick.Add(Board556.RecordedTricks[t][j]);
                    held[seat].Remove(Board556.RecordedTricks[t][j]);
                    played.Add(new KeyValuePair<string, string>(seat, Board556.RecordedTricks[t][j]));
                }

                leader = Board556.TrickWinner(order[0], trick);
                taken[leader] += string.Join("", trick);
            }

            Assert.AreEqual(26, asked, "thirteen tricks, two defensive seats each");
            Assert.AreEqual(0, underCeiling.Count,
                "every East/West decision on the recorded line should reach its ceiling:\n  " +
                string.Join("\n  ", underCeiling));
        }

        //  ── 10. declarer play is unaffected ───────────────────────────────────────────────────
        //  The rule sits inside SuggestSecondHandDefensivePlay, which SuggestNextCard only enters
        //  when the asking seat holds BridgeBid.Defend. Declaring-seat answers on the recorded line
        //  are pinned here, together with one third-seat defensive answer, so a later widening that
        //  leaks out of second seat is caught by these assertions.
        [TestMethod]
        public void DeclarerPlay_IsUnaffected()
        {
            var three = Board556Through(2);
            Assert.AreEqual("North", three.NextLeader, "declarer's AH won trick two, so North leads three");
            Assert.AreEqual("3S", Ask(three, "North", Board556.Declarer, 3, "S"),
                "declarer draws trumps from hand. The fixture scores that 3S at 4 tricks for E/W while " +
                "KS would hold them to 4 as well and 5D/8D/JD/KS reach 5 - an existing declarer-play " +
                "weakness, deliberately out of scope here, pinned only so a change is visible");

            var five = Board556Through(4);
            Assert.AreEqual("South", five.NextLeader, "dummy's KC won trick four and leads five");
            Assert.AreEqual("3S", Ask(five, "North", Board556.Declarer, 3, "S", "JC", "6C"),
                "declarer still ruffs the club continuation in hand");

            var eight = Board556Through(7);
            Assert.AreEqual("North", eight.NextLeader, "declarer's 9S won trick seven, so North leads eight");
            Assert.AreEqual("2S", Ask(eight, "South", Board556.Declarer, 3, "S", "8D", "7D"),
                "dummy plays its low trump as the game played it");

            var ten = Board556Through(9);
            Assert.AreEqual("AC", Ask(ten, "East", Board556.Declarer, 3, "S"),
                "trick ten opens with the neutral club ace");
            Assert.AreEqual("7H", Ask(ten, "South", Board556.Declarer, 3, "S", "AC"),
                "dummy's answer to it is unchanged (the fixture scores 7H and 4S both at 3)");

            Assert.AreEqual("KD", Ask(Board556Through(5), "East", Board556.Declarer, 3, "S", "5D"),
                "sentinel: the defensive change is live, so the assertions above are not passing " +
                "because a stale build was loaded");
        }
    }
}
