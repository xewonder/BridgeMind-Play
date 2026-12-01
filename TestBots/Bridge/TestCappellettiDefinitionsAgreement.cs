using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots.Bridge
{
    /// <summary>
    /// CROSS-CHECK AGAINST THE ENGINE-GENERATED DEFINITIONS EXPORT.
    ///
    /// EXECUTION LAYER: in-process, against <c>TricksterBots.dll</c>, reading
    /// <c>Bridgit/BridgeMindBidding.Api/cappelletti-definitions.json</c> - the golden copy emitted by
    /// <c>BridgeMindBidding.Api.CappellettiDefinitions.BuildJson()</c> and pinned by
    /// <c>CappellettiDefinitionsExportTests</c> on the bidding side.  That document is the SAME source
    /// the Greta Knowledge Engine transcribes into <c>src/services/biddingConventions.js</c> for the
    /// Instant Coach, the Auction Tutor and the Hand Tutor.  So this file is the executable form of
    /// the question "will the tutor's explanation and the card the play engine actually leads be
    /// talking about the same agreement?" - asked against the shared source rather than against a
    /// third copy.
    ///
    /// Two things are compared, both measured from the engine rather than asserted from prose:
    ///
    ///   1. THE TRIGGER.  <c>variants[*].trigger.probedPositions</c> is the engine's own truth table
    ///      for <c>Cappelletti.AppliesAt</c>.  Every row must be covered here by name, and
    ///      <see cref="CappellettiScope"/> must give the same answer - so a position the tutor would
    ///      explain as Cappelletti is a position the play engine reads as Cappelletti, and vice versa.
    ///
    ///   2. THE MEANINGS.  <c>variants[*].calls[*].suitsShown</c> is what the engine publishes as the
    ///      suits a call promises.  Play's card-play lead logic keys off <c>HandShape[suit].Min</c>
    ///      (a suit with a minimum of three or more is "partner's suit", and below three it counts as
    ///      unbid), so the comparison is: a suit is shown to Play exactly when the export says it is
    ///      shown.  This is what proves an artificial call is not read as a natural denomination
    ///      promise - the one-suited bid has <c>denominationIsAmbiguous: true</c> and an EMPTY
    ///      suitsShown, and Play must leave every suit minimum at zero for it.
    /// </summary>
    [TestClass]
    public class TestCappellettiDefinitionsAgreement
    {
        private const int Pass = BidBase.Pass;

        private static int Bid(int level, Suit suit) => new DeclareBid(level, suit);
        private static int NT(int level) => new DeclareBid(level, Suit.Unknown);

        private static readonly string[] VariantIds = { "Cappelletti", "ModifiedCappelletti" };

        private static JsonElement Definitions()
        {
            //  The submodule is a ProjectReference of TricksterBots, so a tree that can build at all
            //  has it checked out; there is no configuration in which this path is optional.
            var path = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Bridgit", "BridgeMindBidding.Api", "cappelletti-definitions.json"));
            Assert.IsTrue(File.Exists(path), $"the engine-generated definitions export must exist at {path}");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.Clone();
        }

        private static BridgeBiddingConfiguration Config(string variant) =>
            BridgeBiddingConfiguration.Resolve(null, variant, null, null, out _);

        private static BridgeBotOptions Options(string variant) =>
            new BridgeBotOptions(new BridgeOptions(), Config(variant));

        /// <summary>
        /// The export spells the dealer as a single letter ("N") and the probed seat as a full name
        /// ("East").  Both are accepted; anything else is a shape change this cross-check must not
        /// guess its way past.
        /// </summary>
        private static int ParseSeat(string direction) => direction switch
        {
            "N" or "North" => 0,
            "E" or "East" => 1,
            "S" or "South" => 2,
            "W" or "West" => 3,
            _ => throw new AssertFailedException($"unknown direction '{direction}'"),
        };

        private static int ParseCall(string token) => token switch
        {
            "Pass" => Pass,
            "X" => BridgeBid.Double,
            "XX" => BridgeBid.Redouble,
            _ => ParseDeclare(token),
        };

        private static int ParseDeclare(string token)
        {
            var level = int.Parse(token.Substring(0, 1));
            var suit = token.Substring(1) switch
            {
                "NT" => Suit.Unknown,
                "C" => Suit.Clubs,
                "D" => Suit.Diamonds,
                "H" => Suit.Hearts,
                "S" => Suit.Spades,
                _ => throw new AssertFailedException($"unknown call '{token}'"),
            };
            return new DeclareBid(level, suit);
        }

        //  ── 1. the trigger truth table ───────────────────────────────────────────────────────────

        /// <summary>
        /// The engine's probed positions, restated as the auction PREFIX Play would be handed at the
        /// moment the probed seat is about to call.  Two rows need restating and both are labelled:
        /// the export probes a named seat against a longer auction, whereas Play always asks about the
        /// seat whose turn it is, so the prefix is cut to the point where that seat is next.  The
        /// condition being probed is unchanged in both cases.
        /// </summary>
        private static readonly Dictionary<string, (string dealer, int[] prefix)> TriggerRows = new()
        {
            ["direct seat, dealer North"] = ("N", new[] { NT(1) }),
            ["direct seat, dealer East"] = ("E", new[] { NT(1) }),
            ["direct seat, dealer South"] = ("S", new[] { NT(1) }),
            ["direct seat, dealer West"] = ("W", new[] { NT(1) }),
            ["balancing seat"] = ("N", new[] { NT(1), Pass, Pass }),
            ["passed hand: opened with Pass, RoleRound is 2"] = ("W", new[] { Pass, NT(1), Pass, Pass }),
            ["opponent opened 1H, not 1NT"] = ("N", new[] { Bid(1, Suit.Hearts) }),
            ["opponent opened 1C, not 1NT"] = ("N", new[] { Bid(1, Suit.Clubs) }),
            //  export probes East against "1NT Pass 2H"; cut to the point where East is next to call.
            //  The condition under test - 1NT is no longer the contract - is identical.
            ["1NT is no longer the contract: they transferred"] =
                ("N", new[] { NT(1), Pass, Bid(2, Suit.Hearts), Pass, Pass }),
            //  export probes East against "1NT Pass Pass 2C Pass Pass"; same cut, same RoleRound.
            ["overcaller's second call, not the first"] =
                ("N", new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs), Pass }),
            //  North is next to call only after a full round, and a completed auction cannot be
            //  extended, so the prefix stops at the fourth call.  What is probed is unchanged: 1NT is
            //  OUR contract, so IsOpponentsContract is false.
            ["our side opened: 1NT is our contract"] = ("N", new[] { NT(1), Pass, Pass, Pass }),
        };

        [TestMethod]
        public void PlayAgreesWithEveryRowOfTheEnginesOwnTriggerTruthTable()
        {
            var definitions = Definitions();
            var checkedRows = 0;

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                CollectionAssert.Contains(VariantIds, variantId,
                    $"the export names a variant this cross-check does not cover: {variantId}");

                var options = Options(variantId);
                foreach (var row in variant.GetProperty("trigger").GetProperty("probedPositions").EnumerateArray())
                {
                    var label = row.GetProperty("label").GetString();
                    Assert.IsTrue(TriggerRows.ContainsKey(label),
                        $"the export added or renamed a probed trigger position ('{label}') that this " +
                        "cross-check does not restate. Add it to TriggerRows and re-verify Play against it.");

                    var (dealer, prefix) = TriggerRows[label];
                    var answer = CappellettiScope.Ask(prefix, prefix.Length, options);
                    Assert.AreNotEqual(CappellettiScopeAnswer.CouldNotAsk, answer,
                        $"{variantId} / {label}: Play could not ask the engine, so nothing was compared");

                    var expected = row.GetProperty("cappellettiApplies").GetBoolean();
                    var actual = answer == CappellettiScopeAnswer.Applies;
                    Assert.IsTrue(expected == actual,
                        $"{variantId} / {label}: the export says cappellettiApplies={expected} but Play's " +
                        $"card-play trigger scope answered {answer}");

                    //  The export's own dealer and the seat it probes must line up with the prefix this
                    //  cross-check restated, or the comparison above is about a different position.
                    var expectedSeat = (ParseSeat(dealer) + prefix.Length) % 4;
                    var probedSeat = ParseSeat(row.GetProperty("seat").GetString());
                    Assert.AreEqual(expectedSeat, probedSeat,
                        $"{variantId} / {label}: the restated prefix does not leave the probed seat to call");

                    checkedRows++;
                }
            }

            Assert.AreEqual(VariantIds.Length * TriggerRows.Count, checkedRows,
                "every probed position of every variant must have been compared");
        }

        [TestMethod]
        public void PlayClaimsTheOvercallExactlyWhereTheExportsTriggerTableSaysItApplies()
        {
            //  The row-by-row claim, at the layer that would move an opening lead: append a 2C to the
            //  prefix and ask whether Play tags it Cappelletti.  Rows whose auction is already complete
            //  cannot take another call, and are named rather than silently skipped.
            var definitions = Definitions();
            const string completed = "our side opened: 1NT is our contract";
            var checkedRows = 0;

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                var options = Options(variantId);

                foreach (var row in variant.GetProperty("trigger").GetProperty("probedPositions").EnumerateArray())
                {
                    var label = row.GetProperty("label").GetString();
                    if (label == completed) continue;

                    var (_, prefix) = TriggerRows[label];
                    var auction = prefix.Concat(new[] { Bid(2, Suit.Clubs) }).ToList();
                    var interpreted = InterpretedBid.InterpretHistory(new BridgeBidHistory(auction), options);
                    var claimed = interpreted[prefix.Length].BidConvention == BidConvention.Cappelletti;

                    Assert.AreEqual(row.GetProperty("cappellettiApplies").GetBoolean(), claimed,
                        $"{variantId} / {label}: Play tagged a 2C as Cappelletti={claimed} where the " +
                        "engine's own truth table says otherwise");
                    checkedRows++;
                }
            }

            Assert.AreEqual(VariantIds.Length * (TriggerRows.Count - 1), checkedRows);
        }

        //  ── 2. the published meanings ────────────────────────────────────────────────────────────

        [TestMethod]
        public void PlayShowsExactlyTheSuitsTheExportSaysEachCallShows()
        {
            var definitions = Definitions();
            var compared = 0;

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                var options = Options(variantId);

                foreach (var call in variant.GetProperty("calls").EnumerateArray())
                {
                    var token = call.GetProperty("engineToken").GetString();
                    var role = call.GetProperty("role").GetString();
                    var denominationBid = call.GetProperty("denominationBid").ValueKind == JsonValueKind.Null
                        ? null
                        : call.GetProperty("denominationBid").GetString();
                    var ambiguous = call.GetProperty("denominationIsAmbiguous").GetBoolean();

                    var shown = call.GetProperty("suitsShown").EnumerateArray()
                        .Select(e => e.GetString()).ToHashSet();

                    var bidValue = ParseCall(token);
                    var auction = new List<int> { NT(1), bidValue };
                    //  The Double is only Cappelletti when it is an overcall of their 1NT, which is
                    //  exactly this two-call auction; a declare bid at the 2-level is the same shape.
                    var overcall = InterpretedBid.InterpretHistory(new BridgeBidHistory(auction), options)[1];

                    Assert.AreEqual(BidConvention.Cappelletti, overcall.BidConvention,
                        $"{variantId} {token} ({role}) must be claimed as Cappelletti in the direct seat");

                    foreach (Suit suit in new[] { Suit.Clubs, Suit.Diamonds, Suit.Hearts, Suit.Spades })
                    {
                        //  Three is the threshold that matters to the lead logic: at three or more the
                        //  suit counts as partner's (GetCardsInPartnersBestBidSuit) and stops counting
                        //  as unbid (GetUnbidSuits).  Below it, the suit is not a lead target.
                        var playShows = overcall.HandShape[suit].Min >= 3;
                        var exportShows = shown.Contains(suit.ToString());

                        Assert.AreEqual(exportShows, playShows,
                            $"{variantId} {token} ({role}): the export says {(exportShows ? "" : "no ")}" +
                            $"{suit} is shown, but Play's interpretation puts HandShape[{suit}].Min at " +
                            $"{overcall.HandShape[suit].Min}. The card engine would " +
                            $"{(playShows ? "lead" : "not lead")} a suit the tutor " +
                            $"{(exportShows ? "says" : "does not say")} partner promised.");
                        compared++;
                    }

                    if (ambiguous && denominationBid != null)
                    {
                        var bidSuit = (Suit)Enum.Parse(typeof(Suit), denominationBid);
                        Assert.AreEqual(0, overcall.HandShape[bidSuit].Min,
                            $"{variantId} {token} is denominationIsAmbiguous, so the {denominationBid} it was " +
                            "BID IN must not leak a length promise into partner-suit identification");
                        Assert.IsFalse(shown.Contains(denominationBid),
                            $"{variantId} {token}: an ambiguous call must not publish the denomination it was bid in");
                    }
                }
            }

            Assert.AreEqual(VariantIds.Length * 6 * 4, compared,
                "every call of every variant must have had all four suits compared");
        }

        [TestMethod]
        public void TheExportStillPublishesTheGapsThisBuildFallsBackOn()
        {
            //  The conservative fall-through arms in TestCappellettiScope and
            //  TestBiddingInterpretationCardPlay all rest on a published gap.  Comparing the export's
            //  registry copy against the live registry keeps the two from drifting, and tells a
            //  coordinator the moment a gap closes and those arms need re-reading.
            var definitions = Definitions();

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                var exported = variant.GetProperty("registry").GetProperty("unsupportedContinuations")
                    .EnumerateArray().Select(e => e.GetString()).ToList();
                var live = BridgeBidding.BiddingIdentifiers
                    .UnsupportedContinuationsForConvention(variantId).ToList();

                //  Non-vacuity only: the list is expected to SHRINK as the bidding side completes each
                //  position, so the count is deliberately not pinned.  What must never happen is an
                //  empty list on one side and an equal-but-empty list on the other passing silently.
                Assert.IsTrue(live.Count >= 1,
                    $"{variantId}: the live registry published no unsupported positions at all, so this " +
                    "comparison would pass without comparing anything. If every gap really has been " +
                    "closed, delete this arm and re-read the conservative fall-through arms instead.");

                CollectionAssert.AreEqual(live, exported,
                    $"{variantId}: the checked-in definitions export and the live registry disagree about " +
                    "the unsupported positions. Regenerate the export (the Greta Knowledge Engine " +
                    "transcribes from it) and re-read every arm that asserts a conservative fall-through.");
            }
        }
    }
}
