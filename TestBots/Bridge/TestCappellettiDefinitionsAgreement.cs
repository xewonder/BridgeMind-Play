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

        //  ── the after-pass sub-agreement, read from the export rather than hard-coded ─────────────
        //
        //  Two published trigger rows are decided by the CappellettiAfterPass agreement, so asking
        //  about them with a spec that never carries the token measures a DIFFERENT agreement than
        //  the one the row describes.  The set of positions the token moves is not invented here: it
        //  is read from the export's own sub-agreement record, and both arms below additionally
        //  require the token to change the answer on exactly those rows and to leave every other row
        //  alone - so a stale or inflated `changesPositions` list reddens the arm instead of hiding.

        private const string AfterPassToken = "CappellettiAfterPass";

        private static HashSet<string> AfterPassPositions(JsonElement definitions)
        {
            var positions = new HashSet<string>();
            if (!definitions.TryGetProperty("variantDiscriminator", out var discriminator)
                || !discriminator.TryGetProperty("subAgreements", out var subs))
                return positions;

            foreach (var sub in subs.EnumerateArray())
            {
                if (sub.GetProperty("id").GetString() != AfterPassToken) continue;
                foreach (var p in sub.GetProperty("changesPositions").EnumerateArray())
                    positions.Add(p.GetString());
            }

            return positions;
        }

        private static string PositionOf(JsonElement row) =>
            row.TryGetProperty("modelledPosition", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;

        private static BridgeBotOptions OptionsWithAfterPass(string variant)
        {
            var config = BridgeBiddingConfiguration.Resolve(
                null, $"{variant},{AfterPassToken}", null, null, out var error);
            Assert.IsNull(error, $"Play's resolver refused {variant} + {AfterPassToken}: {error}");
            Assert.IsNotNull(config);
            Assert.IsTrue((config.ConventionsSpecification ?? "").Contains(AfterPassToken),
                $"Play's resolver dropped {AfterPassToken} on the way through: it carried " +
                $"'{config.ConventionsSpecification}' onward instead of the engine's own spec");
            return new BridgeBotOptions(new BridgeOptions(), config);
        }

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
        //
        //  These arms hold NO inventory of rows.  They read each probed position straight out of the
        //  export - dealer, auction, seat, expected answer - and ask Play the same question about the
        //  same seat through CappellettiScope.AskForSeat.  A previous revision restated every row as
        //  "the auction truncated to the point where the probed seat is next to call", which needed a
        //  hand-kept dictionary of labels; when the bidding side added five rows that dictionary went
        //  stale and both arms reddened on the LABEL rather than on any behaviour.  Restating is also
        //  lossy: three of the published rows probe a seat that is not next to call, and truncating or
        //  padding the auction to make it so changes which gate condition decides the answer.  Asking
        //  about the named seat removes both the inventory and the paraphrase, so a row the export
        //  adds is compared automatically instead of failing on an unknown name.

        private static List<int> ParseAuction(string auctionText) =>
            auctionText
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(ParseCall)
                .ToList();

        private static int SuitOrder(Suit s) => s switch
        {
            Suit.Clubs => 1,
            Suit.Diamonds => 2,
            Suit.Hearts => 3,
            Suit.Spades => 4,
            _ => 5, // notrump ranks above every suit
        };

        private static int CallRank(DeclareBid db) => db.level * 8 + SuitOrder(db.suit);

        /// <summary>
        /// The cheapest 2-level call - the level the whole Cappelletti structure lives on - that
        /// legally outranks everything already bid, or null once the auction has passed the 2-level
        /// (a 2NT opening, for instance, leaves nothing at the 2-level to bid).  Used to turn a probed
        /// POSITION into an actual CALL so the claim can be compared and not only the scope answer.
        /// </summary>
        private static int? CheapestTwoLevelCall(IEnumerable<int> auction)
        {
            var highest = auction.Where(DeclareBid.Is).Select(b => new DeclareBid(b))
                .OrderByDescending(CallRank).FirstOrDefault();

            foreach (var suit in new[] { Suit.Clubs, Suit.Diamonds, Suit.Hearts, Suit.Spades, Suit.Unknown })
            {
                var candidate = new DeclareBid(2, suit);
                if (highest == null || CallRank(candidate) > CallRank(highest))
                    return candidate;
            }

            return null;
        }

        private static string NearMissGapOf(JsonElement row) =>
            row.TryGetProperty("nearMissGap", out var gap) && gap.ValueKind == JsonValueKind.String
                ? gap.GetString()
                : null;

        private static string ReasonOf(JsonElement row) =>
            row.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String
                ? reason.GetString()
                : "(the export published no reason for this row)";

        [TestMethod]
        public void PlayAgreesWithEveryRowOfTheEnginesOwnTriggerTruthTable()
        {
            var definitions = Definitions();
            var afterPass = AfterPassPositions(definitions);
            Assert.IsTrue(afterPass.Count > 0,
                "the export publishes no sub-agreement positions, so the after-pass rows below would " +
                "be probed with a spec that cannot reach them");

            var checkedRows = 0;
            var appliesRows = 0;
            var movedByAgreement = 0;

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                CollectionAssert.Contains(VariantIds, variantId,
                    $"the export names a variant this cross-check does not cover: {variantId}");

                var options = Options(variantId);
                var agreed = OptionsWithAfterPass(variantId);
                var liveGaps = BridgeBidding.BiddingIdentifiers
                    .UnsupportedContinuationsForConvention(variantId).ToList();

                foreach (var row in variant.GetProperty("trigger").GetProperty("probedPositions").EnumerateArray())
                {
                    var label = row.GetProperty("label").GetString();
                    var dealer = ParseSeat(row.GetProperty("dealer").GetString());
                    var seat = ParseSeat(row.GetProperty("seat").GetString());
                    var auction = ParseAuction(row.GetProperty("auction").GetString());
                    var expected = row.GetProperty("cappellettiApplies").GetBoolean();
                    var sensitive = afterPass.Contains(PositionOf(row));

                    Assert.IsTrue(auction.Count > 0, $"{variantId} / {label}: the export probed an empty auction");

                    //  Every row is asked BOTH ways.  A row the export lists among the positions the
                    //  after-pass token moves must flip with the token and match the published answer
                    //  on exactly one side of it; a row it does not list must match on BOTH sides.  That
                    //  is the falsifiable form: it reddens if the token stops moving a listed position,
                    //  if it moves one the export does not list, or if Play's probe cannot carry it.
                    var answer = CappellettiScope.AskForSeat(auction, dealer, seat, options);
                    var agreedAnswer = CappellettiScope.AskForSeat(auction, dealer, seat, agreed);
                    Assert.AreNotEqual(CappellettiScopeAnswer.CouldNotAsk, answer,
                        $"{variantId} / {label}: Play could not ask the engine about " +
                        $"{row.GetProperty("auction").GetString()} with '{variantId}', so nothing was compared");
                    Assert.AreNotEqual(CappellettiScopeAnswer.CouldNotAsk, agreedAnswer,
                        $"{variantId} / {label}: Play could not ask the engine about " +
                        $"{row.GetProperty("auction").GetString()} with '{variantId},{AfterPassToken}'");

                    var offActual = answer == CappellettiScopeAnswer.Applies;
                    var onActual = agreedAnswer == CappellettiScopeAnswer.Applies;
                    var matchesOff = offActual == expected;
                    var matchesOn = onActual == expected;

                    if (sensitive)
                    {
                        Assert.IsTrue(matchesOff != matchesOn,
                            $"{variantId} / {label}: the export lists '{PositionOf(row)}' among the positions " +
                            $"{AfterPassToken} moves, but Play answers {answer} with it off and {agreedAnswer} " +
                            "with it on - the token changes nothing, or changes both sides of a row that names " +
                            "only one agreement state");
                        movedByAgreement++;
                    }
                    else
                    {
                        Assert.IsTrue(matchesOff && matchesOn,
                            $"{variantId} / {label} ({row.GetProperty("auction").GetString()}, dealer " +
                            $"{row.GetProperty("dealer").GetString()}, seat {row.GetProperty("seat").GetString()}): " +
                            $"the export says cappellettiApplies={expected} but Play's card-play trigger scope " +
                            $"answered {answer} (and {agreedAnswer} with {AfterPassToken} agreed). " +
                            $"Reason published by the engine: {ReasonOf(row)}");
                    }

                    //  A row the engine flags as a NEAR MISS is one it treats as Cappelletti-shaped but
                    //  outside the agreement, and it names the published gap it falls into.  That name
                    //  must exist in the live registry, or the export is advertising a gap the engine
                    //  no longer reports - and the conservative fall-through arms that quote it would
                    //  be quoting nothing.
                    var gap = NearMissGapOf(row);
                    if (gap != null)
                    {
                        CollectionAssert.Contains(liveGaps, gap,
                            $"{variantId} / {label}: the export names a near-miss gap the live registry " +
                            "does not publish. Regenerate the export and re-read every fall-through arm.");
                        Assert.IsFalse(expected,
                            $"{variantId} / {label}: a near miss cannot also be a position the trigger fires in");
                    }

                    checkedRows++;
                    if (expected) appliesRows++;
                }
            }

            //  Both directions must be represented, or "Play agrees with every row" could pass on a
            //  table of nothing but non-triggers.
            Assert.IsTrue(checkedRows >= 2 * VariantIds.Length,
                $"only {checkedRows} probed positions were compared - the export shrank");
            Assert.IsTrue(appliesRows >= VariantIds.Length,
                $"only {appliesRows} rows say the trigger fires; a table with no positive rows would " +
                "let a scope that always answers 'no' pass");
            Assert.IsTrue(checkedRows - appliesRows >= VariantIds.Length,
                "a table with no negative rows would let a scope that always answers 'yes' pass");
            Assert.IsTrue(movedByAgreement >= VariantIds.Length,
                $"only {movedByAgreement} rows were shown to depend on {AfterPassToken}; if the export " +
                "lists positions the token does not move, the agreement claim is untested");
        }

        [TestMethod]
        public void PlayClaimsTheOvercallExactlyWhereTheExportsTriggerTableSaysItApplies()
        {
            //  The same rows, one layer down: where the probed seat is the one about to call and the
            //  auction can still take a 2-level bid, append that bid and ask whether Play TAGS it
            //  Cappelletti.  This is the layer that moves an opening lead, so agreeing about the scope
            //  is not enough - the interpreter has to agree too.  Rows that cannot be extended are
            //  counted and named, never silently dropped.  Rows whose published answer depends on the
            //  after-pass sub-agreement are probed WITH it, for the same reason the scope arm does.
            var definitions = Definitions();
            var afterPass = AfterPassPositions(definitions);
            var checkedRows = 0;
            var positives = 0;
            var negatives = 0;
            var skipped = new List<string>();

            foreach (var variant in definitions.GetProperty("variants").EnumerateArray())
            {
                var variantId = variant.GetProperty("id").GetString();
                var options = Options(variantId);
                var agreed = OptionsWithAfterPass(variantId);

                foreach (var row in variant.GetProperty("trigger").GetProperty("probedPositions").EnumerateArray())
                {
                    var label = row.GetProperty("label").GetString();
                    var dealer = ParseSeat(row.GetProperty("dealer").GetString());
                    var seat = ParseSeat(row.GetProperty("seat").GetString());
                    var auction = ParseAuction(row.GetProperty("auction").GetString());

                    //  Appending a call makes it the NEXT seat's call.  Where the export probes a seat
                    //  that is not next to call, the appended call would belong to somebody else and
                    //  the comparison would be meaningless, so the row is named and skipped.
                    if ((dealer + auction.Count) % 4 != seat)
                    {
                        skipped.Add($"{variantId}/{label} (probed seat is not next to call)");
                        continue;
                    }

                    var next = CheapestTwoLevelCall(auction);
                    if (next == null)
                    {
                        skipped.Add($"{variantId}/{label} (auction is already above the 2-level)");
                        continue;
                    }

                    var extended = auction.Concat(new[] { next.Value }).ToList();
                    var claimed = InterpretedBid.InterpretHistory(new BridgeBidHistory(extended), options)
                        [auction.Count].BidConvention == BidConvention.Cappelletti;
                    var claimedAgreed = InterpretedBid.InterpretHistory(new BridgeBidHistory(extended), agreed)
                        [auction.Count].BidConvention == BidConvention.Cappelletti;
                    var expected = row.GetProperty("cappellettiApplies").GetBoolean();

                    //  Same rule as the scope arm: the appended call is read under both agreement
                    //  states, and the published answer must be reproduced by the state the row
                    //  describes - while the token must not be able to move a row it does not claim.
                    Assert.IsTrue(afterPass.Contains(PositionOf(row))
                            ? (claimed != claimedAgreed) && (claimed == expected || claimedAgreed == expected)
                            : claimed == expected && claimedAgreed == expected,
                        $"{variantId} / {label} (probed with '{options.Configuration.ConventionsSpecification}' " +
                        $"and '{agreed.Configuration.ConventionsSpecification}'): Play tagged the appended " +
                        $"2-level call as Cappelletti={claimed}/{claimedAgreed} where the engine's own truth " +
                        $"table says cappellettiApplies={expected}");
                    checkedRows++;
                    if (expected) positives++; else negatives++;
                }
            }

            //  Non-vacuity in BOTH directions.  A table of nothing but non-triggers would let an
            //  interpreter that never claims Cappelletti pass, and a table of nothing but triggers
            //  would let one that always claims it pass.
            Assert.IsTrue(positives >= VariantIds.Length,
                $"only {positives} rows exercised a claimed Cappelletti overcall; skipped: {string.Join("; ", skipped)}");
            Assert.IsTrue(negatives >= VariantIds.Length,
                $"only {negatives} rows exercised a correctly REJECTED overcall; skipped: {string.Join("; ", skipped)}");
            Assert.IsTrue(checkedRows + skipped.Count >= 2 * VariantIds.Length,
                "rows were neither compared nor accounted for");
            TestContext.WriteLine(
                $"compared {checkedRows} rows ({positives} claimed, {negatives} rejected); " +
                $"skipped {skipped.Count}: {string.Join("; ", skipped)}");
        }

        /// <summary>Shared so the two arms above report through the test output.</summary>
        public TestContext TestContext { get; set; }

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
