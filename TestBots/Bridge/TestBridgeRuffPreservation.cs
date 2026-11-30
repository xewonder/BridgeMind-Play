using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Position tests for the "preserve dummy's ruffing value" lead rule in TryTakeEm.
    //
    //  These are single-position tests, not a rotation harness - rotation coverage for the change
    //  comes from TestBridgeNtBenchmark, which already plays every board with each of the four
    //  seats as declarer, and from TestBridgeRotationInvariance, which this file does not touch.
    //
    //  Three things are pinned:
    //    R1 the rule FIRES - dummy void in a side suit, dummy still holding trump, declarer with
    //       cards left in that suit: declarer leads the ruffable suit instead of drawing trumps.
    //    R2 the rule does NOT fire on a singleton - board 556 is the evidence for the exclusion
    //       (QD singleton opposite JD85 with KD out, where leading the suit costs a trick), so the
    //       same shape with one small card in dummy's hand must still draw trumps.
    //    R3 hidden information - declarer's answer is identical under two different ways of
    //       splitting the defenders' 26 concealed cards behind an identical public history, so no
    //       concealed card can be reaching the decision.
    [TestClass]
    public class TestBridgeRuffPreservation
    {
        private static readonly string[] Seats = { "North", "East", "South", "West" };
        private const string Declarer = "North";
        private const string Dummy = "South";
        private const string Trump = "S";          //  4S by North
        private const int Level = 4;
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";

        private static int IndexOf(string seat) => Array.IndexOf(Seats, seat);
        private static string At(int i) => Seats[((i % 4) + 4) % 4];
        private static Suit TrumpOf(string s) => s switch
        {
            "S" => Suit.Spades, "H" => Suit.Hearts, "D" => Suit.Diamonds, "C" => Suit.Clubs, _ => Suit.Unknown
        };

        //  North is on lead at trick two in every position below: trick one was West 4C, North AC,
        //  East <c>, South <c>, won by North's ace of clubs. Dummy is therefore face up (four cards
        //  have been played), which is exactly the state the production rule is allowed to read.
        private static readonly string[] TrickOne = { "4C", "AC", "8C", "9C" };   //  West, North, East, South

        //  declaring hands are identical in both positions; only dummy's diamond holding differs
        private const string NorthHand = "AS KS QS JS TS AH 2H AD KD 5D AC 3C 2C";

        //  R1: dummy is VOID in diamonds -> declarer's three diamonds can be ruffed in dummy
        private const string DummyVoid = "3S 2S KH QH JH TH 9H 8H KC QC JC TC 9C";
        private const string EastVoidA = "9S 8S 7S 7H 6H QD JD TD 9D 8D 8C 7C 6C";
        private const string WestVoidA = "6S 5S 4S 5H 4H 3H 7D 6D 4D 3D 2D 5C 4C";
        private const string EastVoidB = "9S 6S 4S 7H 5H QD TD 8D 6D 2D 8C 7C 5C";
        private const string WestVoidB = "8S 7S 5S 6H 4H 3H JD 9D 7D 4D 3D 6C 4C";

        //  R2/R3: dummy holds the bare 2D instead -> a singleton is not a ruffing asset
        private const string DummySingleton = "3S 2S KH QH JH 9H 8H 2D KC QC JC TC 9C";
        private const string EastSplitA = "9S 8S 7S TH 7H QD JD TD 9D 8C 7C 6C 5C";
        private const string WestSplitA = "6S 5S 4S 6H 5H 4H 3H 8D 7D 6D 4D 3D 4C";
        private const string EastSplitB = "9S 6S TH 6H 3H QD TD 8D 6D 3D 8C 7C 5C";
        private const string WestSplitB = "8S 7S 5S 4S 7H 5H 4H JD 9D 7D 4D 6C 4C";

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

        private static List<string> Cards(string hand) =>
            hand.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        private static void AssertDealIsValid(string north, string south, string east, string west)
        {
            var all = new[] { north, south, east, west }.SelectMany(Cards).ToList();
            Assert.AreEqual(52, all.Count, "the position must deal 52 cards");
            Assert.AreEqual(52, all.Distinct().Count(), "the position must not duplicate a card: " +
                      string.Join(" ", all.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key)));
            foreach (var (seat, hand) in new[] { ("North", north), ("South", south), ("East", east), ("West", west) })
                Assert.AreEqual(13, Cards(hand).Count, $"{seat} must hold 13 cards");
        }

        //  asks North (declarer) for the lead to trick two, after the recorded trick one
        private static string LeadAtTrickTwo(string north, string south, string east, string west, string[] trickOne)
        {
            AssertDealIsValid(north, south, east, west);
            var held = new Dictionary<string, List<string>>
            {
                { "North", Cards(north) }, { "South", Cards(south) },
                { "East", Cards(east) }, { "West", Cards(west) }
            };
            var played = new List<KeyValuePair<string, string>>();
            var taken = Seats.ToDictionary(s => s, _ => "");

            //  trick one: led by West (declarer's LHO), as the benchmark and the recorded games do
            for (var j = 0; j < 4; j++)
            {
                var seat = At(IndexOf("West") + j);
                var playedCard = trickOne[j];
                CollectionAssert.Contains(held[seat], playedCard, $"{seat} must hold {playedCard} to play it in trick one");
                held[seat].Remove(playedCard);
                played.Add(new KeyValuePair<string, string>(seat, playedCard));
            }
            taken["North"] = string.Join("", trickOne);   //  North's AC won trick one

            var askSeat = "North";
            var bot = new BridgeBot(new BridgeOptions(), TrumpOf(Trump));
            var players = Seats.Select(lookedAt => new TestPlayer(
                bid: lookedAt == Declarer ? new DeclareBid(Level, TrumpOf(Trump))
                    : lookedAt == Dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                //  a declaring seat sees both declaring hands; a defender sees only its own
                hand: lookedAt == Declarer || lookedAt == Dummy ? string.Join("", held[lookedAt]) : UnknownHand,
                cardsTaken: taken[lookedAt],
                seat: IndexOf(lookedAt))
            {
                BidHistory = new List<int> { lookedAt == Declarer ? new DeclareBid(Level, TrumpOf(Trump)) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - IndexOf(askSeat)) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, "")
            {
                cardsPlayedInOrder = string.Join("", played.Select(p => $"{IndexOf(p.Key)}{p.Value}")),
                trumpSuit = TrumpOf(Trump)
            };

            var card = Notation(bot.SuggestNextCard(state));
            CollectionAssert.Contains(held[askSeat], card, $"the engine proposed {card}, which North does not hold");
            return card;
        }

        [TestMethod]
        public void R1_DummyVoidInSideSuit_LeadsTheRuffableSuitInsteadOfDrawingTrumps()
        {
            //  North holds 7 of the 13 trumps between the two hands (5 + dummy's 2), so the existing
            //  rule wants a trump draw. Dummy is void in diamonds and still holds two trumps, and
            //  North has three diamonds left, so two of them can be ruffed in dummy - worth more
            //  than one more round of trumps. The ace is led first because the rest of TryTakeEm
            //  still cashes a boss card from the suit it has been pointed at.
            var lead = LeadAtTrickTwo(NorthHand, DummyVoid, EastVoidA, WestVoidA, TrickOne);
            Assert.AreEqual("AD", lead,
                "dummy is void in diamonds and still holds trump, so declarer should start cashing " +
                "diamonds to ruff them in dummy rather than drawing a second round of trumps");
            Assert.AreNotEqual("AS", lead, "declarer must not draw trumps while dummy can still ruff");
        }

        [TestMethod]
        public void R2_DummySingletonInSideSuit_StillDrawsTrumps()
        {
            //  identical shape except that dummy's diamond void is replaced by the bare 2D. A
            //  singleton is deliberately NOT enough: board 556 has QD singleton opposite JD85 with
            //  KD still out, and leading that suit hands the defence a trick it would not otherwise
            //  have - the pinned DeclarerPlay_IsUnaffected assertion catches exactly that.
            var lead = LeadAtTrickTwo(NorthHand, DummySingleton, EastSplitA, WestSplitA, TrickOne);
            Assert.AreEqual("AS", lead,
                "with only a singleton in dummy there is no ruff to preserve, so the trump draw stands");
        }

        [TestMethod]
        public void R3_LeadingIsInvariantToHowTheConcealedDefensiveCardsAreSplit()
        {
            //  same 26 concealed cards, same public history (trick one is card-for-card identical),
            //  two completely different East/West splits. If any concealed defender card reached the
            //  decision, one of these two would answer differently.
            var a = LeadAtTrickTwo(NorthHand, DummySingleton, EastSplitA, WestSplitA, TrickOne);
            var b = LeadAtTrickTwo(NorthHand, DummySingleton, EastSplitB, WestSplitB, TrickOne);
            Assert.AreEqual(a, b, "declarer's lead must depend only on the two hands it may see");
            Assert.AreEqual("AS", a, "and in this shape that answer is the trump draw");

            //  the same invariance must hold when the rule DOES fire
            var c = LeadAtTrickTwo(NorthHand, DummyVoid, EastVoidA, WestVoidA, TrickOne);
            var d = LeadAtTrickTwo(NorthHand, DummyVoid, EastVoidB, WestVoidB, TrickOne);
            Assert.AreEqual(c, d, "the ruff-preserving lead must also depend only on the visible hands");
            Assert.AreEqual("AD", c, "and in this shape that answer is the ruffable suit");
        }

        [TestMethod]
        public void R4_ADefendersLeadIsPartnerBlindAndDeterministic()
        {
            //  CanSeeHand(players, player, partner) is false for a defender, so GetDummyRuffSuit
            //  returns Suit.Unknown without ever reading partner's hand - and SuggestNextCard does
            //  not route a defensive lead into TryTakeEm at all. Pin both halves: asking the same
            //  defender twice is deterministic, and the answer is produced with partner concealed
            //  (LeadForDefender hands East only East's own cards, exactly as production does).
            var east = LeadForDefender(EastSplitA, WestSplitA, NorthHand, DummySingleton);
            var eastAgain = LeadForDefender(EastSplitA, WestSplitA, NorthHand, DummySingleton);
            Assert.AreEqual(east, eastAgain, "a defender's lead must be deterministic");
            CollectionAssert.Contains(Cards(EastSplitA), east,
                "a defender may only be answered with a card it actually holds");
        }

        //  East on lead at trick two (West led 4C, North AC, East followed, South followed), asked
        //  with partner West concealed exactly as production would conceal it.
        private static string LeadForDefender(string east, string west, string north, string south)
        {
            AssertDealIsValid(north, south, east, west);
            var held = new Dictionary<string, List<string>>
            {
                { "North", Cards(north) }, { "South", Cards(south) },
                { "East", Cards(east) }, { "West", Cards(west) }
            };
            var played = new List<KeyValuePair<string, string>>();
            var taken = Seats.ToDictionary(s => s, _ => "");
            var trickOneEast = held["East"].First(c => c.EndsWith("C"));
            var trickOneSouth = held["South"].First(c => c.EndsWith("C"));
            foreach (var (seat, playedCard) in new[]
                     {
                         ("West", "4C"), ("North", "AC"), ("East", trickOneEast), ("South", trickOneSouth)
                     })
            {
                held[seat].Remove(playedCard);
                played.Add(new KeyValuePair<string, string>(seat, playedCard));
            }
            taken["North"] = string.Join("", played.Select(p => p.Value));

            const string askSeat = "East";
            var bot = new BridgeBot(new BridgeOptions(), TrumpOf(Trump));
            var players = Seats.Select(lookedAt => new TestPlayer(
                bid: lookedAt == Declarer ? new DeclareBid(Level, TrumpOf(Trump))
                    : lookedAt == Dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                //  East sees only East; dummy is face up for everyone once four cards are down
                hand: lookedAt == askSeat || lookedAt == Dummy ? string.Join("", held[lookedAt]) : UnknownHand,
                cardsTaken: taken[lookedAt],
                seat: IndexOf(lookedAt))
            {
                BidHistory = new List<int> { lookedAt == Declarer ? new DeclareBid(Level, TrumpOf(Trump)) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - IndexOf(askSeat)) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, "")
            {
                cardsPlayedInOrder = string.Join("", played.Select(p => $"{IndexOf(p.Key)}{p.Value}")),
                trumpSuit = TrumpOf(Trump)
            };

            var card = Notation(bot.SuggestNextCard(state));
            CollectionAssert.Contains(held[askSeat], card, $"the engine proposed {card}, which East does not hold");
            return card;
        }
    }
}
