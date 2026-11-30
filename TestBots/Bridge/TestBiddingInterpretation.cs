using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots.Bridge
{
    /// <summary>
    /// Interpretation-layer tests for the explicit bidding configuration.
    ///
    /// EXECUTION LAYER: in-process library calls against <c>TricksterBots.dll</c>, compiled against
    /// the BridgeMind-Bidding submodule at the coordinated revision.  These are NOT HTTP results -
    /// the HTTP layer is covered by <c>BridgeMindPlay.Api.Tests/BiddingConfigApiTests.cs</c>.  They are
    /// also not source-text scans: every assertion reads a value the interpretation engine computed.
    ///
    /// The type under test is reached only through public surface (<c>InterpretedBid.InterpretHistory</c>
    /// and <c>BridgeBotOptions</c>); <c>PrecisionSystem</c> and <c>Cappelletti</c> are internal and
    /// there is no InternalsVisibleTo, so nothing here depends on test-only access.
    /// </summary>
    [TestClass]
    public class TestBiddingInterpretation
    {
        private const int Pass = BidBase.Pass;
        private const int Double = BridgeBid.Double;

        //  ── helpers ──────────────────────────────────────────────────────────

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

        private static List<InterpretedBid> Interpret(
            IEnumerable<int> auction, BridgeBiddingConfiguration config, BridgeOptions options = null)
        {
            var botOptions = new BridgeBotOptions(options ?? new BridgeOptions(), config);
            return InterpretedBid.InterpretHistory(new BridgeBidHistory(auction.ToList()), botOptions);
        }

        /// <summary>The pre-existing behaviour: no configuration at all.</summary>
        private static List<InterpretedBid> InterpretUnconfigured(IEnumerable<int> auction)
        {
            var botOptions = new BridgeBotOptions(new BridgeOptions());
            return InterpretedBid.InterpretHistory(new BridgeBidHistory(auction.ToList()), botOptions);
        }

        //  ── D1: the contract itself ──────────────────────────────────────────

        [TestMethod]
        public void AbsentConfigurationResolvesToUnconfigured()
        {
            var config = Config();
            Assert.IsTrue(config.IsUnconfigured, "an empty configuration must be the unconfigured one");
            Assert.IsNull(config.BidSystemIdentifier,
                "an unconfigured request must leave Game.BidSystemNS/EW null so the library applies its own default");
            Assert.IsNull(config.ConventionsSpecification);
            Assert.IsFalse(config.IsPrecision);
            Assert.IsFalse(config.PlaysCappellettiFamily);
            Assert.IsFalse(config.UsesAuthoritativeBiddingEngine);
        }

        [TestMethod]
        public void UnconfiguredIsTheSameInstanceEveryLegacyCallerGets()
        {
            var legacy = new BridgeBotOptions(new BridgeOptions()).Configuration;
            Assert.AreSame(BridgeBiddingConfiguration.Unconfigured, legacy);
            Assert.AreSame(legacy, new BridgeBotOptions(new BridgeOptions(), null).Configuration);
        }

        [TestMethod]
        public void AliasesCollapseOntoTheCanonicalIdentifier()
        {
            Assert.AreEqual(BiddingSystemKind.PrecisionClub, Config("Precision").System);
            Assert.AreEqual(BiddingSystemKind.PrecisionClub, Config("precisionclub").System);
            Assert.AreEqual(BridgeBidding.BiddingIdentifiers.PrecisionClub, Config("Precision").BidSystemIdentifier);
            Assert.AreEqual(BridgeBidding.BiddingIdentifiers.TwoOverOneGameForce, Config("TwoOverOneGameForce").BidSystemIdentifier);
            Assert.AreEqual(BridgeBidding.BiddingIdentifiers.Cappelletti, Config(null, "Hamilton").ConventionsSpecification);
        }

        [TestMethod]
        public void UnknownSystemTokenIsRefusedNotDefaulted()
        {
            var config = BridgeBiddingConfiguration.Resolve("Bogus", null, null, null, out var error);
            Assert.IsNull(config);
            StringAssert.Contains(error, "Bogus");
        }

        [TestMethod]
        public void SaycIsRefusedRatherThanAliasedOntoStandardAmerican()
        {
            //  The authoritative library refuses SAYC on POST /suggest-bid.  Accepting it here would let
            //  a caller configure a token the engine then rejects, so the two must agree.
            var config = BridgeBiddingConfiguration.Resolve("SAYC", null, null, null, out var error);
            Assert.IsNull(config);
            StringAssert.Contains(error, "SAYC");
        }

        [TestMethod]
        public void BothCappellettiTreatmentsAreMutuallyExclusive()
        {
            var config = BridgeBiddingConfiguration.Resolve(
                null, "Cappelletti,ModifiedCappelletti", null, null, out var error);
            Assert.IsNull(config);
            StringAssert.Contains(error, "incompatible");
        }

        [TestMethod]
        public void ContradictoryVariantAndConventionsAreRefusedNotGuessed()
        {
            var config = BridgeBiddingConfiguration.Resolve(null, "Cappelletti", "modified", null, out var error);
            Assert.IsNull(config);
            StringAssert.Contains(error, "contradicts");
        }

        [TestMethod]
        public void VariantAloneSelectsTheTreatment()
        {
            Assert.AreEqual(CappellettiVariant.Modified, Config(null, null, "modified").Cappelletti);
            Assert.AreEqual(CappellettiVariant.Standard, Config(null, null, "standard").Cappelletti);
            Assert.AreEqual(
                BridgeBidding.BiddingIdentifiers.ModifiedCappelletti,
                Config(null, null, "modified").ConventionsSpecification);
        }

        [TestMethod]
        public void UnknownVariantTokenIsRefused()
        {
            var config = BridgeBiddingConfiguration.Resolve(null, null, "romex", null, out var error);
            Assert.IsNull(config);
            StringAssert.Contains(error, "cappellettiVariant");
        }

        [TestMethod]
        public void PrecisionVariantIsReservedAndRefusedWhenSet()
        {
            var config = BridgeBiddingConfiguration.Resolve("PrecisionClub", null, null, "v2", out var error);
            Assert.IsNull(config);
            Assert.AreEqual(BridgeBiddingConfiguration.PrecisionVariantRejection, error);

            //  Blank and null are both accepted and mean the same as absent.
            Assert.IsNotNull(BridgeBiddingConfiguration.Resolve("PrecisionClub", null, null, null, out _));
            Assert.IsNotNull(BridgeBiddingConfiguration.Resolve("PrecisionClub", null, null, "  ", out _));
        }

        //  ── D4: Precision must not be read as Standard American ──────────────

        [TestMethod]
        public void StandardAmericanReadsOneClubAsPromisingThreeClubs()
        {
            //  The pre-existing reading, pinned so the Precision assertions below have a real contrast.
            var opening = InterpretUnconfigured(new[] { Bid(1, Suit.Clubs) })[0];
            Assert.AreEqual(3, opening.HandShape[Suit.Clubs].Min);
            Assert.AreNotEqual(BidConvention.StrongOpening, opening.BidConvention);
        }

        [TestMethod]
        public void PrecisionOneClubIsArtificialAndPromisesNoClubs()
        {
            var opening = Interpret(new[] { Bid(1, Suit.Clubs) }, Config("PrecisionClub"))[0];

            Assert.AreEqual(0, opening.HandShape[Suit.Clubs].Min,
                "a Precision 1C promises no club length; a minimum here would take clubs out of GetUnbidSuits");
            Assert.AreEqual(0, opening.HandShape[Suit.Diamonds].Min);
            Assert.AreEqual(0, opening.HandShape[Suit.Hearts].Min);
            Assert.AreEqual(0, opening.HandShape[Suit.Spades].Min);
            Assert.AreEqual(BidConvention.StrongOpening, opening.BidConvention);
            Assert.AreEqual(BidMessage.Forcing, opening.BidMessage);
            Assert.AreEqual(BidPointType.Hcp, opening.BidPointType);
            Assert.AreEqual(16, opening.Points.Min);
        }

        [TestMethod]
        public void PrecisionTwoClubsIsNaturalAndLimitedNotTheStrongArtificialOpening()
        {
            var standard = InterpretUnconfigured(new[] { Bid(2, Suit.Clubs) })[0];
            Assert.AreEqual(BidConvention.StrongOpening, standard.BidConvention,
                "pre-existing behaviour: Standard American 2C is the strong artificial opening");
            Assert.AreEqual(22, standard.Points.Min);

            var precision = Interpret(new[] { Bid(2, Suit.Clubs) }, Config("PrecisionClub"))[0];
            Assert.AreNotEqual(BidConvention.StrongOpening, precision.BidConvention,
                "a Precision 2C must not be read as the strong artificial opening");
            Assert.AreEqual(11, precision.Points.Min);
            Assert.AreEqual(15, precision.Points.Max);
            Assert.AreEqual(6, precision.HandShape[Suit.Clubs].Min);
        }

        [TestMethod]
        public void PrecisionOneDiamondMayBeShortAndOneNotrumpIsNarrow()
        {
            var precision = Config("PrecisionClub");

            var oneDiamond = Interpret(new[] { Bid(1, Suit.Diamonds) }, precision)[0];
            Assert.AreEqual(2, oneDiamond.HandShape[Suit.Diamonds].Min,
                "a Precision 1D may be a prepared short diamond; Standard American reads four");
            Assert.AreEqual(4, oneDiamond.HandShape[Suit.Hearts].Max);

            var oneNotrump = Interpret(new[] { NT(1) }, precision)[0];
            Assert.AreEqual(13, oneNotrump.Points.Min, "Precision 1NT is 13-15, not 15-17");
            Assert.AreEqual(15, oneNotrump.Points.Max);
            Assert.IsTrue(oneNotrump.IsBalanced);

            Assert.AreEqual(15, InterpretUnconfigured(new[] { NT(1) })[0].Points.Min,
                "pre-existing Standard American 1NT range must be unchanged");
        }

        [TestMethod]
        public void PrecisionTwoDiamondsIsThreeSuitedNotAWeakTwo()
        {
            var twoDiamonds = Interpret(new[] { Bid(2, Suit.Diamonds) }, Config("PrecisionClub"))[0];
            Assert.AreEqual(1, twoDiamonds.HandShape[Suit.Diamonds].Max,
                "a Precision 2D is short in diamonds; Standard American reads six of them");
            Assert.AreEqual(4, twoDiamonds.HandShape[Suit.Clubs].Min);
            Assert.AreEqual(4, twoDiamonds.HandShape[Suit.Hearts].Min);
            Assert.AreEqual(4, twoDiamonds.HandShape[Suit.Spades].Min);
        }

        [TestMethod]
        public void PrecisionNegativeOneDiamondIsArtificialAndPromisesNoDiamonds()
        {
            //  1C - Pass - 1D.  The negative is the artificial response that must not direct a lead.
            var auction = new[] { Bid(1, Suit.Clubs), Pass, Bid(1, Suit.Diamonds) };

            var negative = Interpret(auction, Config("PrecisionClub"))[2];
            Assert.AreEqual(0, negative.HandShape[Suit.Diamonds].Min,
                "the Precision negative shows 0-7 HCP and any shape; it promises no diamonds at all");
            Assert.AreEqual(7, negative.Points.Max);
            Assert.AreEqual(BidConvention.Waiting, negative.BidConvention);

            var standard = InterpretUnconfigured(auction)[2];
            Assert.IsTrue(standard.HandShape[Suit.Diamonds].Min > 0,
                "contrast: without the configuration the same 1D is read as a natural diamond response");
        }

        [TestMethod]
        public void PrecisionPositiveResponsesAreTheNaturalOnes()
        {
            var precision = Config("PrecisionClub");

            var positive = Interpret(new[] { Bid(1, Suit.Clubs), Pass, Bid(1, Suit.Spades) }, precision)[2];
            Assert.AreEqual(5, positive.HandShape[Suit.Spades].Min);
            Assert.AreEqual(8, positive.Points.Min);
            Assert.AreEqual(BidMessage.GameForcing, positive.BidMessage);

            var positiveNotrump = Interpret(new[] { Bid(1, Suit.Clubs), Pass, NT(1) }, precision)[2];
            Assert.AreEqual(8, positiveNotrump.Points.Min);
            Assert.AreEqual(13, positiveNotrump.Points.Max);
            Assert.IsTrue(positiveNotrump.IsBalanced);
            //  A balanced reading floors every suit at two, so "no five-card suit" is expressed as a
            //  cap of four rather than a minimum of zero.
            foreach (var suit in SuitRank.stdSuits)
            {
                Assert.AreEqual(4, positiveNotrump.HandShape[suit].Max,
                    $"a positive notrump denies a five-card {suit}");
            }
        }

        [TestMethod]
        public void PrecisionRebidAfterTheNegativeIsNatural()
        {
            var precision = Config("PrecisionClub");

            //  1C - Pass - 1D (negative) - Pass - 1NT (16-18 balanced)
            var rebid = Interpret(
                new[] { Bid(1, Suit.Clubs), Pass, Bid(1, Suit.Diamonds), Pass, NT(1) }, precision)[4];
            Assert.AreEqual(16, rebid.Points.Min);
            Assert.AreEqual(18, rebid.Points.Max);
            Assert.IsTrue(rebid.IsBalanced);
        }

        [TestMethod]
        public void UnsupportedPrecisionContinuationsAreLeftUnsetNotReadAsStandardAmerican()
        {
            var precision = Config("PrecisionClub");

            //  Responses to the limited openings are a named gap in the authoritative engine.  Left
            //  unset means no length and no points are claimed, so GetUnbidSuits reads MORE suits and
            //  GetCardsInPartnersBestBidSuit finds no three-card minimum.  Reading them with the
            //  Standard American response structure instead would invent a promise partner never made.
            var response = Interpret(new[] { Bid(1, Suit.Hearts), Pass, Bid(2, Suit.Clubs) }, precision)[2];
            Assert.AreEqual(0, response.HandShape[Suit.Clubs].Min,
                "an unsupported Precision continuation must not claim club length");
            Assert.AreEqual(0, response.Points.Min);
            Assert.AreEqual(37, response.Points.Max);

            var standard = InterpretUnconfigured(new[] { Bid(1, Suit.Hearts), Pass, Bid(2, Suit.Clubs) })[2];
            Assert.IsTrue(standard.Points.Min > 0 || standard.HandShape[Suit.Clubs].Min > 0,
                "contrast: the same call IS given a meaning when no system is configured");
        }

        [TestMethod]
        public void PrecisionLeavesCompetitiveCallsToTheExistingInterpreters()
        {
            var precision = Config("PrecisionClub");

            //  An overcall is natural in essentially every system and the authoritative engine defines
            //  no Precision-specific overcall structure, so claiming it would suppress working
            //  inference for no gain.  Overcall phase must therefore read the same either way.
            var auction = new[] { Bid(1, Suit.Diamonds), Bid(1, Suit.Spades) };
            var withPrecision = Interpret(auction, precision)[1];
            var without = InterpretUnconfigured(auction)[1];

            Assert.AreEqual(without.BidConvention, withPrecision.BidConvention);
            Assert.AreEqual(without.HandShape[Suit.Spades].Min, withPrecision.HandShape[Suit.Spades].Min);
        }

        //  ── D4: the two Cappelletti treatments are different agreements ──────

        [TestMethod]
        public void StandardCappellettiTwoDiamondsShowsBothMajors()
        {
            var overcall = Interpret(new[] { NT(1), Bid(2, Suit.Diamonds) }, Config(null, "Cappelletti"))[1];
            Assert.AreEqual(BidConvention.Cappelletti, overcall.BidConvention);
            Assert.AreEqual(5, overcall.HandShape[Suit.Hearts].Min);
            Assert.AreEqual(5, overcall.HandShape[Suit.Spades].Min);
        }

        [TestMethod]
        public void StandardCappellettiTwoClubsShowsOneLongSuit()
        {
            var overcall = Interpret(new[] { NT(1), Bid(2, Suit.Clubs) }, Config(null, "Cappelletti"))[1];
            Assert.AreEqual(BidConvention.Cappelletti, overcall.BidConvention);
            Assert.IsTrue(overcall.IsGood);
            Assert.AreEqual(0, overcall.HandShape[Suit.Hearts].Min,
                "the one-suited bid names no particular suit, so it must not promise a major");
            Assert.AreEqual(0, overcall.HandShape[Suit.Spades].Min);
        }

        [TestMethod]
        public void ModifiedCappellettiSwapsExactlyTheTwoAmbiguousDenominations()
        {
            var modified = Config(null, "ModifiedCappelletti");

            //  Modified 2C is the both-majors bid - the standard treatment's 2D.
            var twoClubs = Interpret(new[] { NT(1), Bid(2, Suit.Clubs) }, modified)[1];
            Assert.AreEqual(BidConvention.Cappelletti, twoClubs.BidConvention);
            Assert.AreEqual(5, twoClubs.HandShape[Suit.Hearts].Min,
                "under Modified, 2C shows both majors");
            Assert.AreEqual(5, twoClubs.HandShape[Suit.Spades].Min);

            //  Modified 2D is the one-suited bid - the standard treatment's 2C.
            var twoDiamonds = Interpret(new[] { NT(1), Bid(2, Suit.Diamonds) }, modified)[1];
            Assert.AreEqual(BidConvention.Cappelletti, twoDiamonds.BidConvention);
            Assert.IsTrue(twoDiamonds.IsGood);
            Assert.AreEqual(0, twoDiamonds.HandShape[Suit.Hearts].Min,
                "under Modified, 2D shows one long suit and must not promise a major");
            Assert.AreEqual(0, twoDiamonds.HandShape[Suit.Spades].Min);
        }

        [TestMethod]
        public void TheSameAuctionMeansOppositeThingsUnderTheTwoTreatments()
        {
            //  This is the test that would fail if Modified simply reused the standard mapping.
            var auction = new[] { NT(1), Bid(2, Suit.Clubs) };

            var standard = Interpret(auction, Config(null, "Cappelletti"))[1];
            var modified = Interpret(auction, Config(null, "ModifiedCappelletti"))[1];

            Assert.AreEqual(0, standard.HandShape[Suit.Hearts].Min);
            Assert.AreEqual(5, modified.HandShape[Suit.Hearts].Min);
            Assert.AreNotEqual(standard.HandShape[Suit.Hearts].Min, modified.HandShape[Suit.Hearts].Min,
                "2C over 1NT promises hearts under Modified and denies them under standard");
        }

        [TestMethod]
        public void ModifiedRelayIsTwoHeartsAndPassingItShowsSixHearts()
        {
            var modified = Config(null, "ModifiedCappelletti");

            //  (1NT) - 2D (one long suit) - Pass - 2H (relay ask) - Pass - Pass (shows hearts)
            var auction = new[] { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Pass };
            var interpreted = Interpret(auction, modified);

            var relay = interpreted[3];
            Assert.AreEqual(BidConvention.Waiting, relay.BidConvention,
                "under Modified the relay ask is 2H, because the one-suited hand was shown with 2D");
            Assert.AreEqual(BidMessage.Forcing, relay.BidMessage);
            Assert.AreEqual(0, relay.HandShape[Suit.Hearts].Min,
                "the relay asks a question; reading it as natural hearts would misdirect the opening lead");

            var rebid = interpreted[5];
            Assert.AreEqual(6, rebid.HandShape[Suit.Hearts].Min,
                "there is no room above 2H to name hearts, so passing the relay shows them");
        }

        [TestMethod]
        public void StandardRelayIsTwoDiamondsAndPassingItDoesNotShowHearts()
        {
            //  The same six calls under the standard treatment: 2D is the both-majors bid, so 2H is a
            //  preference rather than a relay, and a pass of it carries no heart promise.
            var standard = Config(null, "Cappelletti");
            var auction = new[] { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Pass };
            var interpreted = Interpret(auction, standard);

            Assert.AreNotEqual(BidConvention.Waiting, interpreted[3].BidConvention);
            Assert.AreEqual(0, interpreted[5].HandShape[Suit.Hearts].Min);
        }

        [TestMethod]
        public void PassingTheBothMajorsBidPromisesTheDenominationActuallyBid()
        {
            //  Standard: the both-majors bid is 2D, so passing it promises six diamonds.
            //  Modified: the both-majors bid is 2C, so passing it promises six CLUBS.  Reading the
            //  modified auction with the standard mapping would promise six diamonds instead.
            var standardPass = Interpret(
                new[] { NT(1), Bid(2, Suit.Diamonds), Pass, Pass }, Config(null, "Cappelletti"))[3];
            Assert.AreEqual(6, standardPass.HandShape[Suit.Diamonds].Min);
            Assert.AreEqual(0, standardPass.HandShape[Suit.Clubs].Min);

            var modifiedPass = Interpret(
                new[] { NT(1), Bid(2, Suit.Clubs), Pass, Pass }, Config(null, "ModifiedCappelletti"))[3];
            Assert.AreEqual(6, modifiedPass.HandShape[Suit.Clubs].Min);
            Assert.AreEqual(0, modifiedPass.HandShape[Suit.Diamonds].Min);
        }

        [TestMethod]
        public void CappellettiIsNotReadOverAnythingButAOneNotrumpOpening()
        {
            //  A 2C call after a 1D opening is natural, not Cappelletti: only a 1NT opening triggers it.
            var config = Config(null, "ModifiedCappelletti");
            var overcall = Interpret(new[] { Bid(1, Suit.Diamonds), Bid(2, Suit.Clubs) }, config)[1];
            Assert.AreNotEqual(BidConvention.Cappelletti, overcall.BidConvention);
        }

        //  ── backward compatibility ───────────────────────────────────────────

        [TestMethod]
        public void LegacyWithCappellettiFlagStillWorksWithoutAnyConfiguration()
        {
            //  The pre-existing channel: options.withCappelletti with no biddingConfig at all.
            var botOptions = new BridgeBotOptions(new BridgeOptions { withCappelletti = true });
            var interpreted = InterpretedBid.InterpretHistory(
                new BridgeBidHistory(new List<int> { NT(1), Bid(2, Suit.Diamonds) }), botOptions);

            Assert.AreEqual(BidConvention.Cappelletti, interpreted[1].BidConvention);
            Assert.AreEqual(5, interpreted[1].HandShape[Suit.Hearts].Min,
                "the legacy flag selects the STANDARD treatment, as it always has");
        }

        [TestMethod]
        public void ExplicitConfigurationWinsOverTheLegacyFlag()
        {
            //  "Cappelletti is on" cannot say WHICH treatment is on, so an explicit variant governs.
            var botOptions = new BridgeBotOptions(
                new BridgeOptions { withCappelletti = true }, Config(null, "ModifiedCappelletti"));
            var interpreted = InterpretedBid.InterpretHistory(
                new BridgeBidHistory(new List<int> { NT(1), Bid(2, Suit.Clubs) }), botOptions);

            Assert.AreEqual(5, interpreted[1].HandShape[Suit.Hearts].Min,
                "the explicit Modified variant must win over the legacy boolean");
        }

        [TestMethod]
        public void CappellettiIsOffWhenNothingConfiguresIt()
        {
            var overcall = InterpretUnconfigured(new[] { NT(1), Bid(2, Suit.Diamonds) })[1];
            Assert.AreNotEqual(BidConvention.Cappelletti, overcall.BidConvention,
                "with no configuration a 2-level call over 1NT keeps its natural meaning");
        }

        [TestMethod]
        public void ConfiguringStandardAmericanChangesNoInterpretation()
        {
            //  Standard American is what the unconfigured path already reads, so naming it explicitly
            //  must be inert.  This is the backward-compatibility guarantee, measured rather than
            //  asserted: every value the interpretation produced before must be produced again.
            var auctions = new[]
            {
                new[] { Bid(1, Suit.Clubs) },
                new[] { NT(1) },
                new[] { Bid(2, Suit.Clubs) },
                new[] { Bid(1, Suit.Hearts), Pass, Bid(2, Suit.Clubs) },
                new[] { NT(1), Bid(2, Suit.Diamonds) },
                new[] { Bid(1, Suit.Diamonds), Bid(1, Suit.Spades) },
            };

            foreach (var auction in auctions)
            {
                var before = InterpretUnconfigured(auction);
                var after = Interpret(auction, Config("TwoOverOneGameForce"));

                Assert.AreEqual(before.Count, after.Count);
                for (var i = 0; i < before.Count; i++)
                {
                    Assert.AreEqual(before[i].BidConvention, after[i].BidConvention, $"auction {auction.Length} index {i}");
                    Assert.AreEqual(before[i].Points.Min, after[i].Points.Min, $"index {i} points min");
                    Assert.AreEqual(before[i].Points.Max, after[i].Points.Max, $"index {i} points max");
                    foreach (var suit in SuitRank.stdSuits)
                    {
                        Assert.AreEqual(before[i].HandShape[suit].Min, after[i].HandShape[suit].Min, $"index {i} {suit} min");
                        Assert.AreEqual(before[i].HandShape[suit].Max, after[i].HandShape[suit].Max, $"index {i} {suit} max");
                    }
                }
            }
        }

        //  ── D4: concealed-hand protection ────────────────────────────────────

        /// <summary>
        /// Real, parseable 13-card hands in the engine's rank-then-suit notation.  Deliberately valid
        /// rather than placeholder text: if the interpretation layer ever started reading a concealed
        /// hand, a malformed string might be silently ignored and the test would pass for the wrong
        /// reason.  Three genuinely different hands are used so any dependence shows up.
        ///
        /// That rationale is only real if the strings ARE parseable, and <see cref="HandC"/> originally
        /// was not: it was 25 characters long (so <c>new Hand(HandC)</c> threw "Serialized cards must
        /// contain an even number of characters") and, once padded, its rank-then-suit pairs did not
        /// tokenise into legal cards either.  Nothing caught it, because these tests never parse the
        /// hands they substitute: the interpretation layer reads only seat and bid history, which is the
        /// very property under test.  <see cref="TheConcealedHandFixturesAreRealParseableHands"/> now
        /// executes the claim instead of documenting it, and the card-play layer
        /// (<c>TestBiddingInterpretationCardPlay</c>) parses all of them for real.
        /// </summary>
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private const string HandA = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
        private const string HandB = "2S3S4S2H3H4H2D3D4D2C3C4C5C";
        private const string HandC = "KSQSJS2HAHQH2DADQD2CACKCQC";

        [TestMethod]
        public void TheConcealedHandFixturesAreRealParseableHands()
        {
            //  Executed, not asserted in a comment: a malformed fixture would let every test below pass
            //  for the wrong reason.
            foreach (var hand in new[] { HandA, HandB, HandC })
                Assert.AreEqual(13, new Hand(hand).Count,
                    $"\"{hand}\" must be a parseable 13-card hand");
            Assert.AreEqual(26, UnknownHand.Length,
                "CanSeeHand hides a dummy while Hand.Length < 26, so the placeholder must stay 26 characters");
        }

        [TestMethod]
        public void InterpretationCannotDependOnAConcealedHand()
        {
            //  The auction-interpretation layer feeds the opening-lead choice, so if any part of it
            //  read a hand the seat cannot legally see, a defender would be inferring from cards it is
            //  not entitled to know.  Two player collections are built that are IDENTICAL in seat and
            //  bid history and differ ONLY in the concealed hand strings; every interpreted value must
            //  be equal.  This is a behavioural proof, not a source scan.
            var bids = new[] { Bid(1, Suit.Clubs), Pass, Bid(1, Suit.Hearts), Pass, Bid(4, Suit.Hearts), Pass, Pass, Pass };

            var baseline = InterpretFromPlayers(bids, UnknownHand, UnknownHand, UnknownHand);
            var perturbed = InterpretFromPlayers(bids, HandA, HandB, HandC);

            AssertInterpretationEqual(baseline, perturbed);
        }

        [TestMethod]
        public void InterpretationCannotDependOnAConcealedHandUnderPrecisionEither()
        {
            //  The Precision interpreter is new code, so the same guarantee is proven for it separately
            //  rather than assumed to be inherited.
            var bids = new[] { Bid(1, Suit.Clubs), Pass, Bid(1, Suit.Diamonds), Pass, NT(1) };
            var config = Config("PrecisionClub");

            var baseline = InterpretFromPlayers(bids, UnknownHand, UnknownHand, UnknownHand, config);
            var perturbed = InterpretFromPlayers(bids, HandC, HandA, HandB, config);

            AssertInterpretationEqual(baseline, perturbed);
        }

        [TestMethod]
        public void InterpretationCannotDependOnAConcealedHandUnderCappellettiEither()
        {
            var bids = new[] { NT(1), Bid(2, Suit.Clubs), Pass, Bid(2, Suit.Hearts), Pass, Pass };
            var config = Config(null, "ModifiedCappelletti");

            var baseline = InterpretFromPlayers(bids, UnknownHand, UnknownHand, UnknownHand, config);
            var perturbed = InterpretFromPlayers(bids, HandB, HandC, HandA, config);

            AssertInterpretationEqual(baseline, perturbed);
        }

        private static void AssertInterpretationEqual(
            List<InterpretedBid> baseline, List<InterpretedBid> perturbed)
        {
            Assert.AreEqual(baseline.Count, perturbed.Count);
            Assert.IsTrue(baseline.Count > 0, "the fixture must produce a non-empty auction");

            for (var i = 0; i < baseline.Count; i++)
            {
                Assert.AreEqual(baseline[i].BidConvention, perturbed[i].BidConvention, $"index {i} convention");
                Assert.AreEqual(baseline[i].BidMessage, perturbed[i].BidMessage, $"index {i} message");
                Assert.AreEqual(baseline[i].BidPointType, perturbed[i].BidPointType, $"index {i} point type");
                Assert.AreEqual(baseline[i].Points.Min, perturbed[i].Points.Min, $"index {i} points min");
                Assert.AreEqual(baseline[i].Points.Max, perturbed[i].Points.Max, $"index {i} points max");
                Assert.AreEqual(baseline[i].IsBalanced, perturbed[i].IsBalanced, $"index {i} balanced");
                Assert.AreEqual(baseline[i].IsGood, perturbed[i].IsGood, $"index {i} good");
                Assert.AreEqual(baseline[i].Description, perturbed[i].Description, $"index {i} description");
                foreach (var suit in SuitRank.stdSuits)
                {
                    Assert.AreEqual(baseline[i].HandShape[suit].Min, perturbed[i].HandShape[suit].Min, $"index {i} {suit} min");
                    Assert.AreEqual(baseline[i].HandShape[suit].Max, perturbed[i].HandShape[suit].Max, $"index {i} {suit} max");
                }
            }
        }

        private static List<InterpretedBid> InterpretFromPlayers(
            int[] bids, string seat0Hand, string seat1Hand, string seat2Hand,
            BridgeBiddingConfiguration config = null)
        {
            var hands = new[] { seat0Hand, seat1Hand, seat2Hand, seat0Hand };
            var players = new List<PlayerBase>();
            for (var seat = 0; seat < 4; seat++)
            {
                players.Add(new PlayerBase
                {
                    Seat = seat,
                    Bid = BidBase.NoBid,
                    BidHistory = bids.Where((_, index) => index % 4 == seat).ToList(),
                    Hand = hands[seat],
                });
            }

            var botOptions = new BridgeBotOptions(new BridgeOptions(), config);
            return InterpretedBid.InterpretHistory(new BridgeBidHistory(players, 0), botOptions);
        }
    }
}
