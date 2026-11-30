using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots.Bridge
{
    /// <summary>
    /// Proof that the configured system and conventions actually REACH the authoritative
    /// BridgeMind-Bidding implementation through <c>BridgitAdapter.ConvertState</c>.
    ///
    /// EXECUTION LAYER: in-process library calls.  <c>BridgeBot.DescribeBidHistoryBySeat</c> is the
    /// real production entry point that routes to <c>BridgitAdapter</c>, and the explanations it
    /// returns are produced by <c>BridgeBidding.CallDetails.GetCallDescriptions()</c> and
    /// <c>CallAnnotation</c> inside the submodule compiled at the coordinated revision.  The asserted
    /// strings are the authoritative engine's own <c>UserText</c> literals - they cannot appear unless
    /// <c>Game.BidSystemNS/EW</c> and <c>Game.ConventionsNS/EW</c> were populated, because
    /// <c>BiddingState.GetBidSystem(null)</c> returns <c>LCStandard</c> and
    /// <c>ConventionSet.Parse(null)</c> returns <c>None</c>.
    ///
    /// Before this change <c>ConvertState</c> built <c>new BridgeBidding.Game { Vulnerable = ... }</c>
    /// and never set those four fields, so every configuration produced the same explanations.
    /// </summary>
    [TestClass]
    public class TestBridgitAdapterConfiguration
    {
        //  The authoritative engine's own alert and convention text, quoted from
        //  BridgeBidder/LCStandard/UserText.cs at the coordinated revision.
        private const string PrecisionStrongClubAlert =
            "Precision: artificial, 16+ HCP, forcing one round; promises no clubs";
        private const string PrecisionStrongClubConvention = "Precision strong club";
        private const string ModifiedCappellettiName = "Modified Cappelletti";
        private const string BothMajorsText = "5-5 or better in both majors";
        private const string OneSuitedText = "one long suit (6+), any denomination";

        private const int Pass = BidBase.Pass;

        private static int Bid(int level, Suit suit) => new DeclareBid(level, suit);

        private static int NT(int level) => new DeclareBid(level, Suit.Unknown);

        /// <summary>
        /// A four-seat bidding state whose auction is <paramref name="callsBySeat"/>, dealt from seat 0.
        /// </summary>
        private static SuggestBidState<BridgeOptions> State(
            BridgeBiddingScheme scheme, int[] seat0, int[] seat1, int[] seat2, int[] seat3)
        {
            var histories = new[] { seat0, seat1, seat2, seat3 };
            var players = new List<PlayerBase>();
            for (var seat = 0; seat < 4; seat++)
            {
                players.Add(new PlayerBase
                {
                    Seat = seat,
                    Bid = BidBase.NoBid,
                    BidHistory = histories[seat].ToList(),
                    Hand = "0U0U0U0U0U0U0U0U0U0U0U0U0U",
                });
            }

            return new SuggestBidState<BridgeOptions>
            {
                options = new BridgeOptions { bidding = scheme },
                dealerSeat = 0,
                players = players,
                vulnerabilityBySeat = new List<bool> { false, false, false, false },
                legalBids = new List<BidBase>(),
            };
        }

        private static Dictionary<int, List<BidBase>> Describe(
            SuggestBidState<BridgeOptions> state, BridgeBiddingConfiguration config)
        {
            var bot = new BridgeBot(state.options, Suit.Unknown, config);
            return bot.DescribeBidHistoryBySeat(state);
        }

        private static string AllText(Dictionary<int, List<BidBase>> history, int seat, int index)
        {
            var explanation = history[seat][index].explanation;
            Assert.IsNotNull(explanation, $"seat {seat} call {index} produced no explanation");
            return string.Join(
                " | ", explanation.Alert, explanation.Convention, explanation.Description, explanation.Announce);
        }

        private static BridgeBiddingConfiguration Config(
            string system = null, string conventions = null)
        {
            var config = BridgeBiddingConfiguration.Resolve(system, conventions, null, null, out var error);
            Assert.IsNull(error, error);
            return config;
        }

        //  ── the system field reaches the engine ──────────────────────────────

        [TestMethod]
        public void PrecisionSystemProducesTheAuthoritativePrecisionAlert()
        {
            var state = State(
                BridgeBiddingScheme.SAYC,
                new[] { Bid(1, Suit.Clubs) }, new[] { Pass }, new[] { Pass }, new[] { Pass });

            var history = Describe(state, Config("PrecisionClub"));
            var text = AllText(history, 0, 0);

            StringAssert.Contains(text, PrecisionStrongClubAlert,
                "the 1C alert text is the authoritative engine's own literal; it can only appear if " +
                "Game.BidSystemNS was set to PrecisionClub");
            StringAssert.Contains(text, PrecisionStrongClubConvention);
        }

        [TestMethod]
        public void UnconfiguredRequestProducesNoPrecisionText()
        {
            //  The contrast that makes the test above meaningful: with no configuration the same auction
            //  goes through the same adapter and the library default, and says nothing about Precision.
            var state = State(
                BridgeBiddingScheme.TwoOverOne,
                new[] { Bid(1, Suit.Clubs) }, new[] { Pass }, new[] { Pass }, new[] { Pass });

            var history = Describe(state, BridgeBiddingConfiguration.Unconfigured);
            var text = AllText(history, 0, 0);

            Assert.IsFalse(text.Contains("Precision"),
                $"an unconfigured request must not produce Precision text, got: {text}");
        }

        [TestMethod]
        public void ExplicitConfigurationOverridesTheLegacyBiddingInteger()
        {
            //  options.bidding is the LEGACY selector: SAYC here means "use the internal bridgebid
            //  engine".  An explicit biddingConfig names Precision, and an explicit configuration must
            //  win.  The discriminator is airtight - the internal engine cannot produce the
            //  authoritative Precision alert text at all, so if this passes the adapter really ran.
            //
            //  A weaker version of this guard (asserting only "no Precision text") was planted and
            //  stayed green with the precedence rule deleted, because the internal SAYC path also
            //  produces no Precision text.  This version fails under that same plant.
            var state = State(
                BridgeBiddingScheme.SAYC,
                new[] { Bid(1, Suit.Clubs) }, new[] { Pass }, new[] { Pass }, new[] { Pass });

            var history = Describe(state, Config("PrecisionClub"));
            var text = AllText(history, 0, 0);

            StringAssert.Contains(text, PrecisionStrongClubAlert,
                "an explicit system must take precedence over the legacy options.bidding integer");
        }

        [TestMethod]
        public void ExplicitStandardAmericanStillUsesTheAuthoritativeEngine()
        {
            var state = State(
                BridgeBiddingScheme.SAYC,
                new[] { Bid(1, Suit.Clubs) }, new[] { Pass }, new[] { Pass }, new[] { Pass });

            //  Naming the system explicitly routes through the adapter even though the legacy
            //  options.bidding integer says SAYC.  Proven by differing from what the internal SAYC
            //  path produces for the identical auction, not merely by producing some text.
            var viaAdapter = AllText(Describe(state, Config("TwoOverOneGameForce")), 0, 0);
            var viaInternalSayc = AllText(
                Describe(state, BridgeBiddingConfiguration.Unconfigured), 0, 0);

            Assert.IsNotNull(viaAdapter);
            Assert.IsFalse(viaAdapter.Contains("Precision"),
                "Standard American must not be described as Precision");
            Assert.AreNotEqual(viaInternalSayc, viaAdapter,
                "an explicit TwoOverOneGameForce must be answered by the authoritative engine, " +
                "which describes the call differently from the internal SAYC interpreter");
        }

        //  ── the conventions field reaches the engine ─────────────────────────

        [TestMethod]
        public void StandardCappellettiTwoClubsIsDescribedAsOneLongSuit()
        {
            var state = State(
                BridgeBiddingScheme.TwoOverOne,
                new[] { NT(1) }, new[] { Bid(2, Suit.Clubs) }, new[] { Pass }, new[] { Pass });

            var history = Describe(state, Config(null, "Cappelletti"));
            var text = AllText(history, 1, 0);

            StringAssert.Contains(text, OneSuitedText,
                "Game.ConventionsNS/EW must have been set for the engine to describe the Cappelletti 2C");
            Assert.IsFalse(text.Contains(ModifiedCappellettiName),
                $"standard Cappelletti must not be described as Modified, got: {text}");
        }

        [TestMethod]
        public void ModifiedCappellettiTwoClubsIsDescribedAsBothMajors()
        {
            var state = State(
                BridgeBiddingScheme.TwoOverOne,
                new[] { NT(1) }, new[] { Bid(2, Suit.Clubs) }, new[] { Pass }, new[] { Pass });

            var history = Describe(state, Config(null, "ModifiedCappelletti"));
            var text = AllText(history, 1, 0);

            StringAssert.Contains(text, ModifiedCappellettiName,
                "the variant name is prepended only by the authoritative engine's Modified treatment");
            StringAssert.Contains(text, BothMajorsText,
                "under Modified, 2C is the both-majors bid - the opposite of the standard treatment");
        }

        [TestMethod]
        public void TheTwoCappellettiVariantsProduceDifferentEngineTextForTheSameCall()
        {
            var state = State(
                BridgeBiddingScheme.TwoOverOne,
                new[] { NT(1) }, new[] { Bid(2, Suit.Clubs) }, new[] { Pass }, new[] { Pass });

            var standard = AllText(Describe(state, Config(null, "Cappelletti")), 1, 0);
            var modified = AllText(Describe(state, Config(null, "ModifiedCappelletti")), 1, 0);

            Assert.AreNotEqual(standard, modified,
                "the same 2C call must be described differently by the two variants");
            StringAssert.Contains(standard, OneSuitedText);
            StringAssert.Contains(modified, BothMajorsText);
        }

        [TestMethod]
        public void NoConventionsConfiguredLeavesTheCallNatural()
        {
            var state = State(
                BridgeBiddingScheme.TwoOverOne,
                new[] { NT(1) }, new[] { Bid(2, Suit.Clubs) }, new[] { Pass }, new[] { Pass });

            var text = AllText(Describe(state, BridgeBiddingConfiguration.Unconfigured), 1, 0);

            Assert.IsFalse(text.Contains("Cappelletti"),
                $"with no conventions configured the 2C call keeps its natural meaning, got: {text}");
        }

        //  ── the authoritative call-selection path ────────────────────────────

        /// <summary>
        /// A balanced 20 HCP hand: S AJ2, H KQ3, D KQ4, C KQ53.  Precision has no 2NT opening - every
        /// hand of 16+ opens the strong artificial 1C - while Standard American opens 2NT with 20-21
        /// balanced.  The two systems therefore MUST disagree on this hand, which is what makes it a
        /// discriminating fixture rather than a hand both systems happen to bid the same way.
        /// </summary>
        private const string StrongBalancedHand = "ASJS2SKHQH3HKDQD4DKCQC5C3C";

        [TestMethod]
        public void SuggestBridgitBidAcceptsThePrecisionSystemAndReturnsALegalCall()
        {
            //  SuggestBridgitBid is the call-SELECTION entry point (as opposed to the explanation entry
            //  point above).  It previously passed three arguments to BridgeBidder.SuggestBid and so
            //  could never select anything but the hardcoded default system.
            var history = new BridgeBidHistory(new List<int>());
            var hand = new Hand(StrongBalancedHand);

            var unconfigured = BridgeBot.SuggestBridgitBid(history, hand, "None");
            var precision = BridgeBot.SuggestBridgitBid(history, hand, "None", Config("PrecisionClub"));

            Assert.IsNotNull(unconfigured);
            Assert.IsNotNull(precision);

            //  Asserting the actual call is what proves the system identifier reached the call-selection
            //  rules rather than only the explanation formatter.
            Assert.AreEqual((int)new DeclareBid(1, Suit.Clubs), precision.value,
                "a balanced 20 HCP hand must open the strong artificial 1C under Precision");

            Assert.AreNotEqual(unconfigured.value, precision.value,
                "Standard American opens 2NT with 20-21 balanced, so the two systems must differ here");
        }

        [TestMethod]
        public void SuggestBridgitBidWithoutConfigurationMatchesTheHistoricalDefault()
        {
            var history = new BridgeBidHistory(new List<int>());
            var hand = new Hand(StrongBalancedHand);

            var viaNull = BridgeBot.SuggestBridgitBid(history, hand, "None", null);
            var viaUnconfigured = BridgeBot.SuggestBridgitBid(
                history, hand, "None", BridgeBiddingConfiguration.Unconfigured);
            var viaStandardAmerican = BridgeBot.SuggestBridgitBid(
                history, hand, "None", Config("TwoOverOneGameForce"));

            Assert.AreEqual(viaNull.value, viaUnconfigured.value);
            Assert.AreEqual(viaNull.value, viaStandardAmerican.value,
                "naming Standard American explicitly must select the same call as the historical default");
        }
    }
}
