using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots.Bridge
{
    /// <summary>
    /// CARD-PLAY-LEVEL tests for the explicit bidding configuration.
    ///
    /// EXECUTION LAYER: in-process library calls against <c>TricksterBots.dll</c>, driven through the
    /// PUBLIC <see cref="BridgeBot.SuggestNextCard"/> entry point - the same method
    /// <c>POST /suggest-card</c> answers with.  These are NOT HTTP results (see
    /// <c>BridgeMindPlay.Api.Tests/BiddingConfigApiTests.cs</c>) and they are NOT interpretation-value
    /// comparisons (see <c>TestBiddingInterpretation.cs</c>).
    ///
    /// WHY THIS FILE EXISTS.  Asserting that <c>HandShape[Clubs].Min</c> is 3 under Standard American
    /// and 0 under Precision proves the interpreter read the agreement.  It does NOT prove the engine
    /// then did the right thing with it.  Every test here therefore asserts the CARD the engine
    /// actually suggests for a real opening lead, so a configuration that is interpreted correctly but
    /// never reaches the lead logic - or that reaches it and mis-identifies partner's suit - fails.
    ///
    /// The private inference helpers under test are reached only through that public surface:
    /// <c>GetUnbidSuits</c> (BridgeBot.cs:818) and <c>GetCardsInPartnersBestBidSuit</c>
    /// (BridgeBot.cs:676), both of which call <c>InterpretedBid.InterpretHistory</c> with
    /// <c>CreateBotOptions()</c> - the configuration-aware factory.
    /// </summary>
    [TestClass]
    public class TestBiddingInterpretationCardPlay
    {
        private const int Pass = BidBase.Pass;

        /// <summary>
        /// 13 cards the seat is NOT entitled to see.  26 characters matters: <c>CanSeeHand</c> hides a
        /// dummy while <c>target.Hand.Length &lt; 26</c> is false, so a placeholder of the wrong length
        /// would silently expose a hand and invalidate the concealed-hand test below.
        /// </summary>
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U";

        private static int Bid(int level, Suit suit) => new DeclareBid(level, suit);

        private static int NT(int level) => new DeclareBid(level, Suit.Unknown);

        private static BridgeBiddingConfiguration Config(
            string system = null, string conventions = null, string variant = null)
        {
            var config = BridgeBiddingConfiguration.Resolve(system, conventions, variant, null, out var error);
            Assert.IsNull(error, $"Resolve should have succeeded but reported: {error}");
            Assert.IsNotNull(config);
            return config;
        }

        //  ── the state builder ────────────────────────────────────────────────

        /// <summary>
        /// Builds an opening-lead position and returns the card the engine actually suggests.
        ///
        /// <paramref name="auction"/> is the COMPLETE CHRONOLOGICAL auction, starting with the dealer -
        /// the shape Greta now supplies.  Per-seat histories are derived from it exactly the way the
        /// service derives them, so <c>FindDealerSeat</c> sees the same bid counts production sees.
        /// Seats are North=0, East=1, South=2, West=3, rotating clockwise.
        /// </summary>
        private static Card OpeningLead(
            int dealerSeat, int[] auction, int contractBid, int declarerSeat, int actorSeat,
            string actorHand, BridgeBiddingConfiguration config,
            string partnerHand = null, string dummyHand = null, string fourthHand = null)
        {
            var perSeat = Enumerable.Range(0, 4).Select(_ => new List<int>()).ToArray();
            for (var i = 0; i < auction.Length; i++)
                perSeat[(dealerSeat + i) % 4].Add(auction[i]);

            var trump = new DeclareBid(contractBid).suit;
            Assert.AreEqual(13, new Hand(actorHand).Count,
                "the fixture must give the actor a real 13-card hand in rank-then-suit notation");
            foreach (var concealed in new[] { partnerHand, dummyHand, fourthHand })
                if (concealed != null)
                    Assert.AreEqual(13, new Hand(concealed).Count,
                        "a substituted concealed hand must also be a real 13-card hand");

            //  variation is set to Rubber (1) because that is what the production request carries; the
            //  Mini variation deliberately disables both auction-inference helpers, so a test that left
            //  the default in place could pass without ever reaching the code under test.
            var options = new BridgeOptions { variation = BridgeVariation.Rubber };
            var bot = new BridgeBot(options, trump, config);

            var dummySeat = (declarerSeat + 2) % 4;
            var partnerSeat = (actorSeat + 2) % 4;
            var fourthSeat = Enumerable.Range(0, 4)
                .Single(s => s != actorSeat && s != partnerSeat && s != dummySeat);

            var hands = new Dictionary<int, string>
            {
                [actorSeat] = actorHand,
                [partnerSeat] = partnerHand ?? UnknownHand,
                [dummySeat] = dummyHand ?? UnknownHand,
                [fourthSeat] = fourthHand ?? UnknownHand,
            };

            //  actor first, then clockwise - the order the production request uses
            var players = Enumerable.Range(0, 4).Select(k => (actorSeat + k) % 4).Select(seat =>
                new TestPlayer(
                    bid: seat == declarerSeat ? contractBid
                        : seat == dummySeat ? BidBase.Dummy
                        : BridgeBid.Defend,
                    hand: hands[seat],
                    cardsTaken: "",
                    seat: seat)
                { BidHistory = perSeat[seat] }).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, "")
            {
                cardsPlayedInOrder = "",
                trumpSuit = trump
            };

            Assert.AreEqual(actorSeat, state.player.Seat, "the actor must be the seat on lead");
            Assert.IsTrue(IsOpeningLeadPosition(state), "the fixture must be an opening lead");

            var card = bot.SuggestNextCard(state);
            Assert.IsTrue(new Hand(actorHand).Any(c => c.suit == card.suit && c.rank == card.rank),
                $"the suggested card {card.StdNotation} must be one the actor holds");
            return card;
        }

        private static bool IsOpeningLeadPosition(SuggestCardState<BridgeOptions> state) =>
            state.cardsPlayedInOrder.Length == 0 && state.trick.Count == 0;

        private static Suit SuitOf(Card card) => card.suit;

        //  ── C4: Precision's artificial strong 1C must not invent a club lead target ──────────────

        /// <summary>
        /// dealer East.  East opens 1C, North overcalls 1S, three passes close it: 1S by North, so West
        /// (East's partner) is on lead.  Per-seat bid counts are 2/2/2/1, which is the shape
        /// <c>FindDealerSeat</c> infers correctly from - dealer resolves to East.
        ///
        /// West holds three small clubs and no other three-small unbid suit.  Under Standard American
        /// East's 1C promises 3+ clubs, so clubs are NOT unbid and the engine leads a heart.  Under
        /// Precision East's 1C is artificial and promises NO clubs, so clubs ARE unbid and the
        /// engine's own "prefer an unbid suit with three small" rule fires on them.
        /// </summary>
        private const string PrecisionLeadWestHand = "9S6S2SKH4H2HQD6D3D7C5C3C2C";

        private static readonly int[] PrecisionClubAuction =
            { Bid(1, Suit.Clubs), Pass, Pass, Bid(1, Suit.Spades), Pass, Pass, Pass };

        [TestMethod]
        public void PrecisionStrongClubLetsTheEngineReadClubsAsUnbidAndLeadThem()
        {
            var card = OpeningLead(
                dealerSeat: 1, auction: PrecisionClubAuction, contractBid: Bid(1, Suit.Spades),
                declarerSeat: 0, actorSeat: 3, actorHand: PrecisionLeadWestHand,
                config: Config("PrecisionClub"));

            Assert.AreEqual(Suit.Clubs, SuitOf(card),
                "Precision's artificial 1C denies clubs, so clubs are genuinely unbid and are the " +
                "only three-small unbid suit West holds - the engine must lead them");
            Assert.AreEqual(Rank.Two, card.rank, "fourth best from four small clubs");
        }

        [TestMethod]
        public void UnconfiguredStrongClubKeepsClubsOutOfTheUnbidSuitsAndLeadsAHeart()
        {
            //  The control for the test above, and the pre-existing behaviour: with no configuration a
            //  1C opening still promises 3+ clubs, so clubs are partner's suit rather than an unbid one.
            var card = OpeningLead(
                dealerSeat: 1, auction: PrecisionClubAuction, contractBid: Bid(1, Suit.Spades),
                declarerSeat: 0, actorSeat: 3, actorHand: PrecisionLeadWestHand,
                config: Config());

            Assert.AreEqual(Suit.Hearts, SuitOf(card),
                "Standard American reads 1C as promising clubs, so clubs must NOT be treated as unbid");
            Assert.AreNotEqual(Suit.Clubs, SuitOf(card));
        }

        [TestMethod]
        public void TheTwoSystemsDisagreeOnTheActualLeadFromTheSameHandAndAuction()
        {
            var precision = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                PrecisionLeadWestHand, Config("PrecisionClub"));
            var standard = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                PrecisionLeadWestHand, Config("TwoOverOneGameForce"));
            var unconfigured = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                PrecisionLeadWestHand, Config());

            Assert.AreNotEqual(standard.StdNotation, precision.StdNotation,
                "the configuration must change the card actually led, not merely an internal value");
            Assert.AreEqual(standard.StdNotation, unconfigured.StdNotation,
                "explicit Standard American must be inert against the unconfigured path");
        }

        //  ── C4: Precision's three-suited 2D promises SHORT diamonds ──────────────────────────────

        /// <summary>
        /// dealer East.  East opens 2D, North bids 3NT, three passes close it, so West leads.
        ///
        /// Under Standard American 2D is a weak two-bid promising SIX diamonds, so partner's suit is
        /// diamonds and the engine leads one.  Under Precision 2D is three-suited and SHORT in
        /// diamonds (D &lt;= 1, the other three suits 4+), so leading a diamond leads straight into
        /// partner's void.  The engine must lead a major instead.
        /// </summary>
        private const string PrecisionTwoDiamondWestHand = "9S7S4S6H3H2HKD8D5D2DAC6C3C";

        private static readonly int[] PrecisionTwoDiamondAuction =
            { Bid(2, Suit.Diamonds), Pass, Pass, NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void PrecisionThreeSuitedTwoDiamondsDoesNotLeadIntoPartnersDiamondVoid()
        {
            var card = OpeningLead(
                dealerSeat: 1, auction: PrecisionTwoDiamondAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 3, actorHand: PrecisionTwoDiamondWestHand,
                config: Config("PrecisionClub"));

            Assert.AreNotEqual(Suit.Diamonds, SuitOf(card),
                "Precision's 2D denies diamonds, so a diamond lead would be leading into partner's void");
            Assert.IsTrue(card.suit == Suit.Spades || card.suit == Suit.Hearts || card.suit == Suit.Clubs,
                $"Precision's 2D promises 4+ in each of the other three suits, got {card.StdNotation}");
        }

        [TestMethod]
        public void UnconfiguredWeakTwoDiamondsStillLeadsPartnersDiamonds()
        {
            var card = OpeningLead(
                dealerSeat: 1, auction: PrecisionTwoDiamondAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 3, actorHand: PrecisionTwoDiamondWestHand,
                config: Config());

            Assert.AreEqual(Suit.Diamonds, SuitOf(card),
                "a natural weak two in diamonds is partner's suit, and that reading must be unchanged");
        }

        //  ── C4: Cappelletti artificial calls are not natural denomination promises ───────────────

        /// <summary>
        /// dealer North.  N 1NT - P - P - 2D - 3NT - P - P - P.  West's 2D is the Cappelletti overcall
        /// and North declares 3NT, so East (West's partner) is on lead.  East holds three spades, three
        /// hearts and five diamonds, so every branch of the notrump lead logic has a candidate.
        /// </summary>
        private const string CappellettiEastHand = "8S5S2S8H5H3HKDJD7D4D2D9C3C";

        private static readonly int[] CappellettiAuction =
            { NT(1), Pass, Pass, Bid(2, Suit.Diamonds), NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void StandardCappellettiTwoDiamondsLeadsAMajorBecauseItShowsBothMajors()
        {
            var card = OpeningLead(
                dealerSeat: 0, auction: CappellettiAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 1, actorHand: CappellettiEastHand,
                config: Config(null, "Cappelletti"));

            Assert.IsTrue(card.suit == Suit.Spades || card.suit == Suit.Hearts,
                $"standard Cappelletti 2D shows 5-5 in the majors, so partner's suit is a major; got {card.StdNotation}");
        }

        [TestMethod]
        public void UnconfiguredTwoDiamondOvercallLeadsDiamondsBecauseItIsNatural()
        {
            var card = OpeningLead(
                dealerSeat: 0, auction: CappellettiAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 1, actorHand: CappellettiEastHand,
                config: Config());

            Assert.AreEqual(Suit.Diamonds, SuitOf(card),
                "with no convention configured a 2D overcall is natural and diamonds are partner's suit");
        }

        /// <summary>
        /// THE CONSERVATIVE FALLBACK, measured at the card-play layer.
        ///
        /// Under MODIFIED Cappelletti the same 2D call is the ONE-SUITED bid: it promises a good six-card
        /// suit but does not say which.  There is no suit to identify, so the interpretation must claim
        /// nothing - and the engine must then fall back to its own longest/strongest suit rather than
        /// guess.  Reusing the standard mapping here would read 2D as "both majors" and lead a major the
        /// overcall never promised; that is a confident wrong reading, which is the failure the brief
        /// forbids.  Reading no suit at all is the correct conservative direction.
        /// </summary>
        [TestMethod]
        public void ModifiedCappellettiTwoDiamondsClaimsNoSuitAndFallsBackConservatively()
        {
            var modified = OpeningLead(
                dealerSeat: 0, auction: CappellettiAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 1, actorHand: CappellettiEastHand,
                config: Config(null, "ModifiedCappelletti"));

            var standard = OpeningLead(
                dealerSeat: 0, auction: CappellettiAuction, contractBid: NT(3),
                declarerSeat: 0, actorSeat: 1, actorHand: CappellettiEastHand,
                config: Config(null, "Cappelletti"));

            Assert.AreNotEqual(Suit.Spades, SuitOf(modified),
                "modified Cappelletti 2D is one-suited and unknown; it must not be read as both majors");
            Assert.AreNotEqual(Suit.Hearts, SuitOf(modified));
            Assert.AreNotEqual(standard.StdNotation, modified.StdNotation,
                "the two treatments must produce different leads from the identical auction");
            Assert.AreEqual(Suit.Diamonds, SuitOf(modified),
                "with no partner suit identified the engine falls back to its own longest and strongest suit");
        }

        [TestMethod]
        public void ModifiedCappellettiTwoClubsIsTheBothMajorsBidAndLeadsAMajor()
        {
            //  The mirror image: under MODIFIED the both-majors call is 2C, not 2D.  Proving this from
            //  the lead is what shows the variant is interpreted by its OWN treatment rather than by a
            //  shared mapping keyed on the denomination bid.
            var auction = new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass };
            //  East holds three cards in EACH major and five clubs.  Three in each major so the
            //  notrump "partner's suit" gate is satisfied whichever major the both-majors reading names
            //  first - the test must not depend on the ordering of SuitRank.stdSuits.  Five clubs with
            //  the ace so that, when no partner suit is identified, East's own longest and strongest
            //  suit is unambiguously clubs.
            var eastHand = "8S5S2S8H5H3HKDJDAC9C6C5C3C";
            Assert.AreEqual(13, new Hand(eastHand).Count, "fixture must be a 13-card hand");

            var modified = OpeningLead(0, auction, NT(3), 0, 1, eastHand, Config(null, "ModifiedCappelletti"));
            var standard = OpeningLead(0, auction, NT(3), 0, 1, eastHand, Config(null, "Cappelletti"));

            Assert.IsTrue(modified.suit == Suit.Spades || modified.suit == Suit.Hearts,
                $"modified Cappelletti 2C shows both majors; got {modified.StdNotation}");
            Assert.AreEqual(Suit.Clubs, SuitOf(standard),
                $"standard Cappelletti 2C is one-suited and unknown, so no partner suit is claimed and the " +
                $"engine falls back to East's own longest and strongest suit; got {standard.StdNotation}");
            Assert.AreNotEqual(standard.StdNotation, modified.StdNotation,
                "the two treatments must produce different leads from the identical auction");
        }

        //  ── C4: concealed-hand protection at the card-play layer ─────────────────────────────────

        [TestMethod]
        public void TheOpeningLeadCannotDependOnAHandTheDefenderCannotSee()
        {
            //  The interpretation layer is proven hand-independent in TestBiddingInterpretation.  This
            //  proves the same at the layer that actually chooses a card: the three hands West is not
            //  entitled to see are replaced with real, parseable, genuinely different 13-card hands and
            //  the suggested lead must not move.  All three configurations are exercised.
            const string handA = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
            const string handB = "2S3S4S2H3H4H2D3D4D2C3C4C5C";
            const string handC = "KSQSJS2HAHQH2DADQD2CACKCQC";
            foreach (var hand in new[] { handA, handB, handC })
                Assert.AreEqual(13, new Hand(hand).Count, "the substituted hands must be real 13-card hands");

            var configs = new[]
            {
                ("unconfigured", Config()),
                ("precision", Config("PrecisionClub")),
                ("modifiedCappelletti", Config(null, "ModifiedCappelletti")),
            };

            foreach (var (name, config) in configs)
            {
                var baseline = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                    PrecisionLeadWestHand, config);
                var perturbed = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                    PrecisionLeadWestHand, config,
                    partnerHand: handA, dummyHand: handB, fourthHand: handC);
                var rotated = OpeningLead(1, PrecisionClubAuction, Bid(1, Suit.Spades), 0, 3,
                    PrecisionLeadWestHand, config,
                    partnerHand: handC, dummyHand: handA, fourthHand: handB);

                Assert.AreEqual(baseline.StdNotation, perturbed.StdNotation,
                    $"{name}: replacing the three concealed hands changed the lead");
                Assert.AreEqual(baseline.StdNotation, rotated.StdNotation,
                    $"{name}: rotating the three concealed hands changed the lead");
            }
        }

        [TestMethod]
        public void ADefenderCannotSeeThePartnerOrTheDeclarerHand()
        {
            //  The visibility rule the test above relies on, executed rather than quoted.
            var options = new BridgeOptions { variation = BridgeVariation.Rubber };
            var bot = new BridgeBot(options, Suit.Spades, Config("PrecisionClub"));
            var actor = new TestPlayer(bid: BridgeBid.Defend, hand: PrecisionLeadWestHand, seat: 3);
            var partner = new TestPlayer(bid: BridgeBid.Defend, hand: UnknownHand, seat: 1);
            var declarer = new TestPlayer(bid: Bid(1, Suit.Spades), hand: UnknownHand, seat: 0);
            var dummy = new TestPlayer(bid: BidBase.Dummy, hand: UnknownHand, seat: 2);
            var players = new PlayersCollectionBase(bot, new[] { actor, declarer, partner, dummy });

            Assert.IsTrue(bot.CanSeeHand(players, actor, actor), "a defender sees its own hand");
            Assert.IsFalse(bot.CanSeeHand(players, actor, partner), "a defender must not see partner's hand");
            Assert.IsFalse(bot.CanSeeHand(players, actor, declarer), "a defender must not see declarer's hand");
            Assert.IsFalse(bot.CanSeeHand(players, actor, dummy),
                "a defender must not see an untabled dummy hand");
        }
    }
}
