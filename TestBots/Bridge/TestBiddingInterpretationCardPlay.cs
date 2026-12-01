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

        //  ── Package B: the trigger scope the authoritative engine publishes ──────────────────────
        //
        //  Everything below is measured at the layer that CHOOSES A CARD, through the public
        //  SuggestNextCard entry point - the same one POST /suggest-card answers with.
        //
        //  The three situations the bidding side is completing (a passed hand, interference over our
        //  Cappelletti bid, and a doubled or redoubled 1NT) are, at the coordinated pin, published
        //  GAPS in BiddingIdentifiers.UnsupportedContinuationsForConvention.  Play must read those
        //  positions the way the engine reads them - through the generic ladder - and must NOT
        //  publish a Cappelletti-specific promise the partnership never agreed.  Out-of-scope
        //  positions (a strong-club opening, a 1NT overcall, a 2NT opening) must likewise be
        //  interpreted by whatever agreement genuinely applies, never as Cappelletti.
        //
        //  Each gap arm FIRST asserts the gap is still published.  When the bidding side closes one,
        //  that assertion reddens with a message naming this arm, so a stale expectation cannot keep
        //  passing quietly after the agreement underneath it has changed.

        /// <summary>3 spades, 3 hearts, 4 diamonds, 3 small clubs. Clubs are the shortest minor.</summary>
        private const string ScopeHand = "8S5S2S8H5H3HKD7D4D2D9C6C3C";

        /// <summary>3 small spades, 3 small hearts, FIVE diamonds, 2 clubs - so a spade or heart lead
        /// can only come from a promise partner made, never from this hand's own length.</summary>
        private const string RelayHand = "8S5S2SKH9H4HAD9D6D3D2D7C5C";

        private const string GapCappelletti = BridgeBidding.BiddingIdentifiers.Cappelletti;

        private static CappellettiScopeAnswer ScopeOf(int[] prefix, BridgeBiddingConfiguration config)
        {
            return CappellettiScope.Ask(prefix, prefix.Length, new BridgeBotOptions(new BridgeOptions(), config));
        }

        /// <summary>
        /// Fails with an actionable message when the authoritative engine does not publish the position
        /// this arm's expectation rests on as MODELLED.
        ///
        /// UPDATED for the Bidding pin at 9aaa17d, disclosed old->new.  OLD: these arms rested on a
        /// published GAP ("the agreement stops here, so Play claims nothing"), and this helper refused
        /// to run when the gap disappeared.  NEW: passed hand, ordinary interference and the applicable
        /// doubled/redoubled 1NT are fundamentals the pair is taken to have agreed, so the honest
        /// precondition is the engine's own `registry.fundamentals.modelled` list - read from the
        /// generated export, never restated here.  An arm whose position is not modelled is not
        /// evidence about the agreement, so it still fails; and if the engine ever retracts a position
        /// the arm reddens instead of passing stale.
        /// </summary>
        private static void RequireModelledPosition(string variant, string position, string arm)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Bridgit", "BridgeMindBidding.Api", "cappelletti-definitions.json"));
            Assert.IsTrue(System.IO.File.Exists(path), $"the engine definitions export must exist at {path}");
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
            foreach (var v in doc.RootElement.GetProperty("variants").EnumerateArray())
            {
                if (v.GetProperty("id").GetString() != variant) continue;
                var modelled = v.GetProperty("registry").GetProperty("fundamentals")
                    .GetProperty("modelled").EnumerateArray()
                    .Select(e => e.GetString()).ToList();
                Assert.IsTrue(modelled.Contains(position),
                    $"{arm}: BridgeMind-Bidding does not model '{position}' (modelled at {variant}: " +
                    $"{string.Join(", ", modelled)}). This arm asserts what that position resolves to, so " +
                    "its expectation must be re-read against the engine rather than left to pass stale.");
                Assert.IsTrue(v.GetProperty("registry").GetProperty("fundamentals")
                        .GetProperty("complete").GetBoolean(),
                    $"{arm}: {variant} reports fundamentals incomplete, so no position here is settled");
                return;
            }

            Assert.Fail($"{arm}: the export publishes no variant named {variant}");
        }

        /// <summary>
        /// The retired guard, kept so a coordinator can see what these arms used to require.  It now
        /// asserts the OPPOSITE precondition: the gap must be GONE.  A test that quietly kept passing
        /// while the engine still published the gap would be asserting a hole, not an agreement.
        /// </summary>
        private static void RequireGapRetired(string convention, string fragment, string arm)
        {
            var gaps = BridgeBidding.BiddingIdentifiers.UnsupportedContinuationsForConvention(convention);
            Assert.IsFalse(gaps.Any(g => g.Contains(fragment)),
                $"{arm}: BridgeMind-Bidding still publishes the gap '{fragment}' for {convention}, so the " +
                "position is unimplemented after all and this arm's modelled expectation is wrong.");
        }

        //  A. PASSED HAND ─────────────────────────────────────────────────────────────────────────
        //
        //  dealer West.  P - 1NT - P - P - 2C - 3NT - P - P - P, so North declares 3NT and East leads.
        //  West passed before overcalling, which is exactly the position the published gap names.
        //  The ONLY difference from BalancingAuction below is that first pass, so the two form a
        //  minimal pair: same hand, same 2C, same contract, same leader.

        private static readonly int[] PassedHandAuction =
            { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass };

        private static readonly int[] BalancingAuction =
            { NT(1), Pass, Pass, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void APassedHandTwoClubsStaysOnTheNaturalLadderAndLeadsPartnersClubSuit()
        {
            var config = Config(null, "Cappelletti");
            RequireGapRetired(GapCappelletti, "passed hand", nameof(APassedHandTwoClubsStaysOnTheNaturalLadderAndLeadsPartnersClubSuit));
            RequireModelledPosition("Cappelletti", "PassedHandAgreementOffNaturalLadder",
                nameof(APassedHandTwoClubsStaysOnTheNaturalLadderAndLeadsPartnersClubSuit));

            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                ScopeOf(new[] { Pass, NT(1), Pass, Pass }, config),
                "the agreement is OFF by default, so the authoritative trigger is not live for the seat " +
                "that already passed - and the natural overcall ladder is the MODELLED answer, not a gap");

            var card = OpeningLead(3, PassedHandAuction, NT(3), 0, 1, ScopeHand, config);

            Assert.AreEqual(Suit.Clubs, card.suit,
                $"a passed-hand 2C with the agreement off is a natural club overcall, so clubs are " +
                $"partner's suit; got {card.StdNotation}");
        }

        [TestMethod]
        public void APassedHandThatAgreedCappellettiAfterPassLeadsAwayFromItsClubsInstead()
        {
            //  THE MINIMAL PAIR FOR THE NEW POSITION: same dealer, same six calls up to the 2C, same
            //  hand, same contract, same leader - the ONLY difference is the extra token on the wire.
            //  With it, the engine's modelled position is PassedHandOverTheirOneNotrump and the 2C is
            //  the artificial one-suited rung, so reading it as clubs would lead partner INTO the
            //  denomination the call denies.
            var agreed = Config(null, "Cappelletti,CappellettiAfterPass");
            RequireModelledPosition("Cappelletti", "PassedHandOverTheirOneNotrump",
                nameof(APassedHandThatAgreedCappellettiAfterPassLeadsAwayFromItsClubsInstead));

            Assert.AreEqual(CappellettiScopeAnswer.Applies,
                ScopeOf(new[] { Pass, NT(1), Pass, Pass }, agreed),
                "with the agreement on, the same seat is inside the trigger scope");

            var off = OpeningLead(3, PassedHandAuction, NT(3), 0, 1, ScopeHand, Config(null, "Cappelletti"));
            var on = OpeningLead(3, PassedHandAuction, NT(3), 0, 1, ScopeHand, agreed);

            Assert.AreEqual(Suit.Clubs, off.suit, "control: agreement off leads partner's clubs");
            Assert.AreNotEqual(Suit.Clubs, on.suit,
                $"agreement on must move the lead away from clubs; got {on.StdNotation} " +
                $"(off gave {off.StdNotation})");
        }

        [TestMethod]
        public void TheIdenticalTwoClubsByAnUnpassedHandIsCappellettiAndLeadsAwayFromClubs()
        {
            //  THE MINIMAL PAIR.  Same hand, same 2C, same 3NT contract, same leader - the only
            //  difference is that West did not pass first.  That single pass is what moves the
            //  position in and out of the agreement, and the lead must move with it.
            var config = Config(null, "Cappelletti");

            Assert.AreEqual(CappellettiScopeAnswer.Applies,
                ScopeOf(new[] { NT(1), Pass, Pass }, config),
                "the balancing seat has not called yet, so the trigger is live for it");

            var configured = OpeningLead(0, BalancingAuction, NT(3), 0, 1, ScopeHand, config);
            var natural = OpeningLead(0, BalancingAuction, NT(3), 0, 1, ScopeHand, Config());

            Assert.AreEqual(Suit.Clubs, natural.suit,
                $"unconfigured, 2C is a natural club overcall and partner's suit; got {natural.StdNotation}");
            Assert.AreNotEqual(Suit.Clubs, configured.suit,
                $"standard Cappelletti 2C is the one-suited bid and names no denomination, so clubs must " +
                $"not be read as partner's suit; got {configured.StdNotation}");
        }

        //  B. INTERFERENCE OVER OUR CAPPELLETTI BID ───────────────────────────────────────────────
        //
        //  dealer North.  1NT - 2C - X - P - 3NT - P - P - P.  West's pass comes over a double of our
        //  2C.  Uncontested, that pass shows six cards in the denomination partner bid.  RE-AIMED for
        //  Bidding 9aaa17d: the position is no longer a gap but the modelled interference ladder, whose
        //  PASS rung is "no fit and nothing to describe now" - so the asserted outcome is the same and
        //  the reason is not: the silence is now an agreed answer.  The rungs of that ladder that DO
        //  publish a promise are covered in TestCappellettiScope.

        private static readonly int[] InterferenceAuction =
            { NT(1), Bid(2, Suit.Clubs), BridgeBid.Double, Pass, NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void InterferenceOverOurCappellettiBidStopsTheUncontestedAdvanceFromBeingClaimed()
        {
            var config = Config(null, "Cappelletti");
            RequireGapRetired(GapCappelletti, "interference over our Cappelletti bid",
                nameof(InterferenceOverOurCappellettiBidStopsTheUncontestedAdvanceFromBeingClaimed));
            RequireModelledPosition("Cappelletti", "AdvancerOverTheirInterference",
                nameof(InterferenceOverOurCappellettiBidStopsTheUncontestedAdvanceFromBeingClaimed));

            var card = OpeningLead(0, InterferenceAuction, NT(3), 0, 1, ScopeHand, config);

            Assert.AreNotEqual(Suit.Clubs, card.suit,
                $"a pass over a double of our 2C is not the uncontested 'six clubs' advance, so clubs must " +
                $"not be identified as partner's suit; got {card.StdNotation}");
            Assert.AreEqual(Suit.Diamonds, card.suit,
                "with no partner suit claimed the engine leads from East's own longest suit");
        }

        //  C. DOUBLED / REDOUBLED 1NT ─────────────────────────────────────────────────────────────
        //
        //  dealer North.  1NT - X - XX - 2C - 3NT - P - P - P.  East's double is the Cappelletti
        //  penalty double; South redoubles; West's 2C is the run-out.  RE-AIMED for Bidding 9aaa17d
        //  (disclosed old->new): this used to be the published 'doubled or redoubled 1NT' gap, so Play
        //  claimed nothing and the lead ignored partner's suit.  The engine now MODELS the position
        //  (AdvanceOverTheirRedouble: Shows(suit, 5-13) with Points 0-9), so the artificial rungs are
        //  off but the natural 5+ run-out promise is live - and the opening lead must find it.

        private static readonly int[] RedoubledAuction =
            { NT(1), BridgeBid.Double, BridgeBid.Redouble, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void AWeakRunOutOverTheirRedoubledOneNotrumpIsReadAsTheAgreedClubSuit()
        {
            var config = Config(null, "Cappelletti");
            RequireGapRetired(GapCappelletti, "doubled or redoubled",
                nameof(AWeakRunOutOverTheirRedoubledOneNotrumpIsReadAsTheAgreedClubSuit));
            RequireModelledPosition("Cappelletti", "AdvancerOverTheirRedouble",
                nameof(AWeakRunOutOverTheirRedoubledOneNotrumpIsReadAsTheAgreedClubSuit));

            var card = OpeningLead(0, RedoubledAuction, NT(3), 0, 1, ScopeHand, config);

            Assert.AreEqual(Suit.Clubs, card.suit,
                $"the run-out over their redouble is the agreement's natural 5+ clubs, so partner's suit " +
                $"must be led; got {card.StdNotation}");

            //  And without the family there is no such agreement, so the same auction must fall back to
            //  leading from the hand's own length - the claim above is the agreement's, not a rule.
            var plain = OpeningLead(0, RedoubledAuction, NT(3), 0, 1, ScopeHand, Config());
            Assert.AreEqual(Suit.Diamonds, plain.suit,
                $"unconfigured, nothing promises clubs; got {plain.StdNotation}");
        }

        //  D & E. MODIFIED CAPPELLETTI DISPATCHES ON ROLE, NOT ON THE DENOMINATION BID ────────────
        //
        //  dealer North.  1NT - 2D - P - 2H - P - P - 3NT - P - P - P: under MODIFIED, 2D is the
        //  ONE-SUITED bid and 2H is the relay ask.  2H is above hearts, so there is no room to name
        //  hearts and the overcaller PASSES the relay to show them.  South declares 3NT and West
        //  leads, holding five diamonds and three small hearts - so a heart lead can only come from
        //  partner's relay pass, and a diamond lead would be the 2D denomination leaking through.

        private static readonly int[] RelayPassedAuction =
            { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Pass, NT(3), Pass, Pass, Pass };

        private static readonly int[] RelayAnsweredAuction =
            { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Bid(2, Suit.Spades), NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void PassingTheModifiedRelayShowsHeartsAndThatIsTheSuitTheEngineLeads()
        {
            var modified = OpeningLead(0, RelayPassedAuction, NT(3), 2, 3, RelayHand, Config(null, "ModifiedCappelletti"));
            var standard = OpeningLead(0, RelayPassedAuction, NT(3), 2, 3, RelayHand, Config(null, "Cappelletti"));
            var natural = OpeningLead(0, RelayPassedAuction, NT(3), 2, 3, RelayHand, Config());

            Assert.AreEqual(Suit.Hearts, modified.suit,
                $"under Modified the relay is 2H and passing it shows six hearts, so partner's suit is " +
                $"hearts; got {modified.StdNotation}");
            Assert.AreNotEqual(Suit.Diamonds, modified.suit,
                "the 2D the overcall was BID IN is the one-suited bid and must not leak a diamond promise");

            Assert.AreEqual(Suit.Diamonds, natural.suit,
                $"unconfigured, the same 2D is a natural diamond overcall; got {natural.StdNotation}");
            Assert.AreNotEqual(modified.StdNotation, standard.StdNotation,
                "under standard Cappelletti 2D shows both majors, so the same auction must not produce " +
                "the modified treatment's heart lead");
        }

        [TestMethod]
        public void AModifiedOneSuitedTwoDiamondsAnsweredWithTwoSpadesLeaksNoDiamondPromise()
        {
            var modified = OpeningLead(0, RelayAnsweredAuction, NT(3), 2, 3, RelayHand, Config(null, "ModifiedCappelletti"));
            var natural = OpeningLead(0, RelayAnsweredAuction, NT(3), 2, 3, RelayHand, Config());

            Assert.AreEqual(Suit.Spades, modified.suit,
                $"partner named spades in answer to the relay, and West holds only three small spades " +
                $"against five diamonds - a spade lead can only come from partner's promise; got {modified.StdNotation}");
            Assert.AreNotEqual(Suit.Diamonds, modified.suit,
                "the 2D the overcall was bid in must not be read as a diamond promise under Modified");
            Assert.AreEqual(Suit.Diamonds, natural.suit,
                $"unconfigured, the same 2D is natural and diamonds are partner's suit; got {natural.StdNotation}");
        }

        //  F. OUT OF SCOPE: a strong-club auction ─────────────────────────────────────────────────
        //
        //  dealer South.  1C - P - P - 2D - 3NT - P - P - P.  The opening is a club, not 1NT, so
        //  nothing here is Cappelletti whichever variant is configured.  West leads with three small
        //  spades, three small hearts and four diamonds, so a wrongly claimed both-majors reading of
        //  East's 2D would move the lead onto a major.

        private static readonly int[] StrongClubAuction =
            { Bid(1, Suit.Clubs), Pass, Pass, Bid(2, Suit.Diamonds), NT(3), Pass, Pass, Pass };

        [TestMethod]
        public void AStrongClubAuctionIsNeverInterpretedAsCappellettiAtTheCardLayer()
        {
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                ScopeOf(new[] { Bid(1, Suit.Clubs), Pass, Pass }, Config(null, "Cappelletti")),
                "only a 1NT opening is a trigger; a strong or natural club opening is not");

            var configured = OpeningLead(2, StrongClubAuction, NT(3), 2, 3, ScopeHand, Config(null, "Cappelletti"));
            var modified = OpeningLead(2, StrongClubAuction, NT(3), 2, 3, ScopeHand, Config(null, "ModifiedCappelletti"));
            var unconfigured = OpeningLead(2, StrongClubAuction, NT(3), 2, 3, ScopeHand, Config());

            Assert.AreEqual(Suit.Diamonds, configured.suit,
                $"2D over a 1C opening is a natural diamond overcall, so diamonds are partner's suit; " +
                $"got {configured.StdNotation}");
            Assert.AreEqual(unconfigured.StdNotation, configured.StdNotation,
                "configuring standard Cappelletti must change nothing in a strong-club auction");
            Assert.AreEqual(unconfigured.StdNotation, modified.StdNotation,
                "configuring Modified Cappelletti must change nothing in a strong-club auction either");
        }

        //  ── concealed-hand protection over every fixture above ───────────────────────────────────

        [TestMethod]
        public void NoneOfTheScopeOrRelayFixturesCanDependOnAConcealedHand()
        {
            //  The scope probe is handed NO deal at all, so this is a second, behavioural proof at the
            //  layer that chooses a card: replace the three hands the leader cannot see with real,
            //  different, parseable 13-card hands and rotate them.  The lead must not move.
            const string handA = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
            const string handB = "2S3S4S2H3H4H2D3D4D2C3C4C5C";
            const string handC = "KSQSJS2HAHQH2DADQD2CACKCQC";
            foreach (var hand in new[] { handA, handB, handC })
                Assert.AreEqual(13, new Hand(hand).Count, "the substituted hands must be real 13-card hands");

            var fixtures = new (string name, int dealer, int[] auction, int contract, int declarer, int actor, string hand, BridgeBiddingConfiguration config)[]
            {
                ("passed hand", 3, PassedHandAuction, NT(3), 0, 1, ScopeHand, Config(null, "Cappelletti")),
                ("balancing seat", 0, BalancingAuction, NT(3), 0, 1, ScopeHand, Config(null, "Cappelletti")),
                ("interference", 0, InterferenceAuction, NT(3), 0, 1, ScopeHand, Config(null, "Cappelletti")),
                ("redoubled 1NT", 0, RedoubledAuction, NT(3), 0, 1, ScopeHand, Config(null, "Cappelletti")),
                ("modified relay passed", 0, RelayPassedAuction, NT(3), 2, 3, RelayHand, Config(null, "ModifiedCappelletti")),
                ("modified relay answered", 0, RelayAnsweredAuction, NT(3), 2, 3, RelayHand, Config(null, "ModifiedCappelletti")),
                ("strong club", 2, StrongClubAuction, NT(3), 2, 3, ScopeHand, Config(null, "Cappelletti")),
            };

            foreach (var f in fixtures)
            {
                var baseline = OpeningLead(f.dealer, f.auction, f.contract, f.declarer, f.actor, f.hand, f.config);
                var perturbed = OpeningLead2(f, handA, handB, handC);
                var rotated = OpeningLead2(f, handC, handA, handB);

                Assert.AreEqual(baseline.StdNotation, perturbed.StdNotation,
                    $"{f.name}: replacing the three concealed hands changed the lead");
                Assert.AreEqual(baseline.StdNotation, rotated.StdNotation,
                    $"{f.name}: rotating the three concealed hands changed the lead");
            }
        }

        private static Card OpeningLead2(
            (string name, int dealer, int[] auction, int contract, int declarer, int actor, string hand, BridgeBiddingConfiguration config) f,
            string partnerHand, string dummyHand, string fourthHand)
        {
            return OpeningLead(f.dealer, f.auction, f.contract, f.declarer, f.actor, f.hand, f.config,
                partnerHand, dummyHand, fourthHand);
        }
    }
}
