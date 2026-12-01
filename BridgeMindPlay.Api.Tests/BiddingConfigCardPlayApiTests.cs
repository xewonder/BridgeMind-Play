using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BridgeMindPlay.Api.Tests
{
    /// <summary>
    /// HTTP-layer tests that the configured bidding system changes the CARD ACTUALLY SUGGESTED.
    ///
    /// EXECUTION LAYER: REAL HTTP.  JSON is serialised, sent over a loopback socket to the actual
    /// <c>WebApplication</c> from <c>Program.BuildApp(bindUrlOverride: "http://127.0.0.1:0")</c>,
    /// deserialised by the production <c>JsonSerializer</c> options, validated by the production
    /// <c>RequestBuilder</c>, and answered by the production <c>BridgeBot.SuggestNextCard</c>.  The
    /// bound port is OS-assessed and asserted not to be 8080, so these tests cannot contend with any
    /// other Play instance.
    ///
    /// WHY THIS IS SEPARATE FROM <c>BiddingConfigApiTests</c>.  That file proves the contract: the field
    /// is accepted, refused, or inert as specified, and the answer is a legal card.  It does not prove
    /// the engine understood the agreement.  A configuration could be accepted, validated, carried all
    /// the way to <c>BridgeBot</c>, and still change nothing about the card - and every test there would
    /// stay green.  These tests assert the SUIT AND RANK of the suggested card against the meaning of
    /// the auction under each system, so an interpretation that is parsed but never applied fails here.
    ///
    /// The same fixtures are exercised in-process, with the reasoning written out step by step, in
    /// <c>TestBots/Bridge/TestBiddingInterpretationCardPlay.cs</c>.
    /// </summary>
    [TestClass]
    public class BiddingConfigCardPlayApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        [ClassInitialize]
        public static void StartApp(TestContext _)
        {
            _app = Program.BuildApp(bindUrlOverride: "http://127.0.0.1:0");
            _app.StartAsync().GetAwaiter().GetResult();
            _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };

            var bound = new Uri(_app.Urls.First());
            Assert.AreEqual("127.0.0.1", bound.Host);
            Assert.AreNotEqual(8080, bound.Port, "these tests must never bind the shared Play port");
        }

        [ClassCleanup]
        public static void StopApp()
        {
            _client.Dispose();
            _app.StopAsync().GetAwaiter().GetResult();
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        //  ── wire encoding ────────────────────────────────────────────────────
        //  The same encoding the production contract uses: rank 2..14 with T=10, J=11, Q=12, K=13,
        //  A=14; suit Clubs=1, Diamonds=2, Spades=3, Hearts=4; a declare bid is
        //  404 + suit + (level << 3); Dummy = -5; Defend = 401; Pass = -2.

        private const int Dummy = -5;
        private const int Defend = 401;
        private const int Pass = -2;
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U"; // 13 unknown cards, 26 chars

        private static int Rank(char c) => c switch
        {
            'A' => 14, 'K' => 13, 'Q' => 12, 'J' => 11, 'T' => 10, _ => c - '0',
        };

        private static int SuitOf(char c) => c switch
        {
            'C' => 1, 'D' => 2, 'S' => 3, 'H' => 4, _ => throw new ArgumentException($"bad suit letter {c}"),
        };

        private static int Declare(int level, char suitLetter) =>
            suitLetter == 'N' ? 404 + (level << 3) : 404 + SuitOf(suitLetter) + (level << 3);

        private static Dictionary<string, object?> Card(string token) => new()
        {
            ["rank"] = Rank(token[0]),
            ["suit"] = SuitOf(token[1]),
        };

        private static List<Dictionary<string, object?>> Cards(string hand) =>
            Enumerable.Range(0, hand.Length / 2).Select(i => Card(hand.Substring(i * 2, 2))).ToList();

        private static Dictionary<string, object?> Player(int seat, int bid, string hand, List<int> bidHistory) => new()
        {
            ["seat"] = seat,
            ["bid"] = bid,
            ["bidHistory"] = bidHistory,
            ["hand"] = hand,
            ["cardsTaken"] = "",
            ["gameScore"] = 0,
            ["handScore"] = 0,
            ["folded"] = false,
            ["goodSuit"] = 0,
            ["playedCards"] = new List<object>(),
            ["voidSuits"] = new List<object>(),
        };

        /// <summary>
        /// Builds an opening-lead request from a COMPLETE CHRONOLOGICAL auction, the shape Greta now
        /// supplies.  Seats are North=0, East=1, South=2, West=3; the partner of a seat is seat+2.
        /// <paramref name="players"/> is rotated actor-first, as production does.
        /// </summary>
        private static Dictionary<string, object?> LeadRequest(
            int dealerSeat, int[] auction, int contractBid, int declarerSeat, int actorSeat,
            string actorHand, string? partnerHand = null, string? dummyHand = null, string? fourthHand = null)
        {
            var perSeat = Enumerable.Range(0, 4).Select(_ => new List<int>()).ToArray();
            for (var i = 0; i < auction.Length; i++)
                perSeat[(dealerSeat + i) % 4].Add(auction[i]);

            Assert.AreEqual(13, actorHand.Length / 2, "the actor must hold exactly 13 cards");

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

            var actor = Player(actorSeat, Defend, actorHand, perSeat[actorSeat]);
            var players = Enumerable.Range(0, 4).Select(k => (actorSeat + k) % 4).Select(seat =>
                Player(seat,
                    seat == declarerSeat ? contractBid : seat == dummySeat ? Dummy : Defend,
                    hands[seat], perSeat[seat])).ToList();

            return new Dictionary<string, object?>
            {
                //  variation 1 (Rubber) and bidding 0 are exactly what the production request carries.
                //  Mini (2) would disable both auction-inference helpers, so a test that left the
                //  variation at its default could pass without reaching the code under test.
                ["options"] = new Dictionary<string, object?> { ["variation"] = 1, ["bidding"] = 0 },
                ["trumpSuit"] = TrumpOf(contractBid),
                ["player"] = actor,
                ["players"] = players,
                ["legalCards"] = Cards(actorHand),
                ["trick"] = new List<object>(),
                ["cardsPlayed"] = new List<object>(),
                ["cardsPlayedInOrder"] = "",
                ["cardTakingTrick"] = null,
                ["isPartnerTakingTrick"] = false,
                ["trickTaker"] = null,
                ["cloudCard"] = null,
            };
        }

        /// <summary>The encoded suit of a declare bid: (bid - 404) &amp; 7.  Notrump encodes suit 0.</summary>
        private static int TrumpOf(int contractBid) => (contractBid - 404) & 7;

        private static Dictionary<string, object?> WithConfig(Dictionary<string, object?> request, object? config)
        {
            if (config is not null) request["biddingConfig"] = config;
            return request;
        }

        private static async Task<(int suit, int rank)> Suggest(Dictionary<string, object?> request)
        {
            var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            var response = await _client.PostAsync("/suggest-card", content);
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"expected 200, got {response.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            return (doc.RootElement.GetProperty("suit").GetInt32(), doc.RootElement.GetProperty("rank").GetInt32());
        }

        private static string Name(int suit) => suit switch { 1 => "Clubs", 2 => "Diamonds", 3 => "Spades", 4 => "Hearts", _ => $"suit {suit}" };

        //  ── fixture 1: Precision's artificial 1C must not invent a club lead target ──────────────
        //
        //  dealer East.  1C - P - P - 1S - P - P - P, so North declares 1S and West (East's partner)
        //  is on lead.  West holds three small clubs and no other three-small unbid suit.
        //    Standard American: East's 1C promises 3+ clubs, so clubs are PARTNER'S suit, not unbid,
        //                       and the engine leads a heart.
        //    Precision:         East's 1C is artificial 16+ and promises NO clubs, so clubs are unbid
        //                       and the engine's own "prefer an unbid suit with three small" rule
        //                       leads the 2C.
        //  This is the exact defect that was fixed upstream: a Precision 1C that set Clubs.Min = 3
        //  invented a lead target in the suit the opening denied.

        private const string PrecisionWestHand = "9S6S2SKH4H2HQD6D3D7C5C3C2C";

        private static readonly int[] PrecisionClubAuction =
            { Declare(1, 'C'), Pass, Pass, Declare(1, 'S'), Pass, Pass, Pass };

        private static Dictionary<string, object?> PrecisionRequest(object? config) => WithConfig(
            LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand), config);

        [TestMethod]
        public async Task PrecisionClubMakesClubsAnUnbidSuitAndChangesTheCardActuallySuggested()
        {
            var unconfigured = await Suggest(PrecisionRequest(null));
            var precision = await Suggest(PrecisionRequest(new Dictionary<string, object?> { ["system"] = "PrecisionClub" }));
            var standard = await Suggest(PrecisionRequest(new Dictionary<string, object?> { ["system"] = "TwoOverOneGameForce" }));

            Assert.AreEqual(4, unconfigured.suit, $"unconfigured must lead a heart, got {Name(unconfigured.suit)}");
            Assert.AreEqual(1, precision.suit, $"Precision must lead a club, got {Name(precision.suit)}");
            Assert.AreEqual(2, precision.rank, "fourth best from four small clubs");
            Assert.AreEqual(unconfigured.suit, standard.suit, "explicit Standard American must be inert");
            Assert.AreEqual(unconfigured.rank, standard.rank, "explicit Standard American must be inert");
            Assert.AreNotEqual(unconfigured.rank * 10 + unconfigured.suit, precision.rank * 10 + precision.suit,
                "the configuration must change the suggested card over the wire");
        }

        [TestMethod]
        public async Task PrecisionAliasTokenProducesTheSameCardAsTheCanonicalName()
        {
            var canonical = await Suggest(PrecisionRequest(new Dictionary<string, object?> { ["system"] = "PrecisionClub" }));
            var alias = await Suggest(PrecisionRequest(new Dictionary<string, object?> { ["system"] = "Precision" }));
            Assert.AreEqual(canonical.suit, alias.suit);
            Assert.AreEqual(canonical.rank, alias.rank);
        }

        [TestMethod]
        public async Task TheSuggestedCardOverHttpCannotDependOnAConcealedHand()
        {
            //  The three hands West is not entitled to see are replaced with real, different 13-card
            //  hands over a live socket, under all three configurations.  The answer must not move.
            const string handA = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
            const string handB = "2S3S4S2H3H4H2D3D4D2C3C4C5C";
            const string handC = "KSQSJS2HAHQH2DADQD2CACKCQC";
            foreach (var h in new[] { handA, handB, handC })
                Assert.AreEqual(13, h.Length / 2, "each substituted hand must be 13 real cards");

            var configs = new (string name, object? config)[]
            {
                ("unconfigured", null),
                ("precision", new Dictionary<string, object?> { ["system"] = "PrecisionClub" }),
                ("modifiedCappelletti", new Dictionary<string, object?> { ["conventions"] = new[] { "ModifiedCappelletti" } }),
            };

            foreach (var (name, config) in configs)
            {
                var baseline = await Suggest(WithConfig(
                    LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand), config));
                var perturbed = await Suggest(WithConfig(
                    LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand,
                        partnerHand: handA, dummyHand: handB, fourthHand: handC), config));
                var rotated = await Suggest(WithConfig(
                    LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand,
                        partnerHand: handC, dummyHand: handA, fourthHand: handB), config));

                Assert.AreEqual(baseline.suit, perturbed.suit, $"{name}: concealed hands changed the suit");
                Assert.AreEqual(baseline.rank, perturbed.rank, $"{name}: concealed hands changed the rank");
                Assert.AreEqual(baseline.suit, rotated.suit, $"{name}: rotating concealed hands changed the suit");
                Assert.AreEqual(baseline.rank, rotated.rank, $"{name}: rotating concealed hands changed the rank");
            }
        }

        [TestMethod]
        public void TheConcealedHandSubstitutionActuallyReachesTheWire()
        {
            //  POSITIVE CONTROL for the invariance test above, and the reason that test is not
            //  vacuous.  "The answer did not move when the concealed hands changed" is only evidence
            //  if the concealed hands really did change on the wire; a harness that silently dropped
            //  the overrides would keep that test green while proving nothing.  This asserts the
            //  substitution is present in the serialised request, seat by seat.
            const string handA = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
            const string handB = "2S3S4S2H3H4H2D3D4D2C3C4C5C";
            const string handC = "KSQSJS2HAHQH2DADQD2CACKCQC";

            var baseline = JsonSerializer.Serialize(
                LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand));
            var perturbed = JsonSerializer.Serialize(
                LeadRequest(1, PrecisionClubAuction, Declare(1, 'S'), 0, 3, PrecisionWestHand,
                    partnerHand: handA, dummyHand: handB, fourthHand: handC));

            //  Baseline: the three seats West is not entitled to see all carry the placeholder.
            Assert.AreEqual(3, Count(baseline, UnknownHand),
                "the baseline must conceal partner, dummy and the fourth seat");

            //  Perturbed: no placeholder survives, and each substituted hand is on the wire once.
            Assert.AreEqual(0, Count(perturbed, UnknownHand),
                "a concealed seat still carrying the placeholder means the substitution was dropped");
            foreach (var hand in new[] { handA, handB, handC })
                Assert.AreEqual(1, Count(perturbed, hand), $"{hand} did not reach the request");

            //  And the substitution touched ONLY the concealed seats: the actor's own hand is
            //  carried the same number of times before and after (once as `player`, once in `players`).
            Assert.AreEqual(Count(baseline, PrecisionWestHand), Count(perturbed, PrecisionWestHand));
            Assert.AreEqual(2, Count(perturbed, PrecisionWestHand));
        }

        private static int Count(string haystack, string needle)
        {
            var count = 0;
            for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
                 i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
                count++;
            return count;
        }

        //  ── fixture 2: Cappelletti artificial calls are not natural denomination promises ────────
        //
        //  dealer North.  1NT - P - P - 2D - 3NT - P - P - P, so North declares 3NT and East
        //  (West's partner) is on lead.  East holds three spades, three hearts and five diamonds.
        //    no convention:           West's 2D is a natural overcall  -> lead a DIAMOND
        //    standard Cappelletti:    West's 2D shows 5-5 in the majors -> lead a MAJOR
        //    MODIFIED Cappelletti:    West's 2D is the one-suited bid and does not say which suit, so
        //                             nothing may be claimed; the engine falls back to East's own
        //                             longest and strongest suit -> a DIAMOND, never a major.
        //  Reading Modified's 2D with the standard mapping would send the opening lead into a major
        //  the overcall never promised: a confident wrong reading rather than a conservative one.

        private const string CappellettiEastHand = "8S5S2S8H5H3HKDJD7D4D2D9C3C";

        private static readonly int[] CappellettiAuction =
            { Declare(1, 'N'), Pass, Pass, Declare(2, 'D'), Declare(3, 'N'), Pass, Pass, Pass };

        private static Dictionary<string, object?> CappellettiRequest(object? config) => WithConfig(
            LeadRequest(0, CappellettiAuction, Declare(3, 'N'), 0, 1, CappellettiEastHand), config);

        [TestMethod]
        public async Task StandardCappellettiTwoDiamondsLeadsAMajorOverHttpNotDiamonds()
        {
            var natural = await Suggest(CappellettiRequest(null));
            var cappelletti = await Suggest(CappellettiRequest(
                new Dictionary<string, object?> { ["conventions"] = new[] { "Cappelletti" } }));

            Assert.AreEqual(2, natural.suit, $"an unconfigured 2D overcall is natural: expected a diamond, got {Name(natural.suit)}");
            Assert.IsTrue(cappelletti.suit is 3 or 4,
                $"standard Cappelletti 2D shows both majors, so partner's suit is a major; got {Name(cappelletti.suit)}");
            Assert.AreNotEqual(2, cappelletti.suit, "the artificial call must not be read as a diamond promise");
        }

        [TestMethod]
        public async Task ModifiedCappellettiClaimsNoSuitAndFallsBackConservativelyOverHttp()
        {
            var standard = await Suggest(CappellettiRequest(
                new Dictionary<string, object?> { ["conventions"] = new[] { "Cappelletti" } }));
            var modified = await Suggest(CappellettiRequest(
                new Dictionary<string, object?> { ["conventions"] = new[] { "ModifiedCappelletti" } }));

            Assert.AreNotEqual(3, modified.suit, $"modified 2D is one-suited and unnamed; must not lead a spade");
            Assert.AreNotEqual(4, modified.suit, $"modified 2D is one-suited and unnamed; must not lead a heart");
            Assert.AreEqual(2, modified.suit,
                $"with no partner suit identified the engine falls back to East's own longest suit; got {Name(modified.suit)}");
            Assert.IsTrue(standard.suit is 3 or 4, "the standard treatment must still identify a major");
        }

        [TestMethod]
        public async Task TheCappellettiVariantTokenAloneSelectsTheSameTreatmentAsTheConventionsList()
        {
            var byList = await Suggest(CappellettiRequest(
                new Dictionary<string, object?> { ["conventions"] = new[] { "ModifiedCappelletti" } }));
            var byVariant = await Suggest(CappellettiRequest(
                new Dictionary<string, object?> { ["cappellettiVariant"] = "modified" }));

            Assert.AreEqual(byList.suit, byVariant.suit);
            Assert.AreEqual(byList.rank, byVariant.rank);
        }

        //  ── fixture 3: Precision's three-suited 2D promises SHORT diamonds ───────────────────────

        private const string PrecisionTwoDiamondWestHand = "9S7S4S6H3H2HKD8D5D2DAC6C3C";

        private static readonly int[] PrecisionTwoDiamondAuction =
            { Declare(2, 'D'), Pass, Pass, Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task PrecisionThreeSuitedTwoDiamondsDoesNotLeadIntoPartnersVoidOverHttp()
        {
            Dictionary<string, object?> Request(object? config) => WithConfig(
                LeadRequest(1, PrecisionTwoDiamondAuction, Declare(3, 'N'), 0, 3, PrecisionTwoDiamondWestHand), config);

            var natural = await Suggest(Request(null));
            var precision = await Suggest(Request(new Dictionary<string, object?> { ["system"] = "PrecisionClub" }));

            Assert.AreEqual(2, natural.suit,
                $"a natural weak two in diamonds is partner's suit; got {Name(natural.suit)}");
            Assert.AreNotEqual(2, precision.suit,
                $"Precision's 2D is three-suited and SHORT in diamonds, so a diamond lead goes into " +
                $"partner's void; got {Name(precision.suit)}");
        }

        //  ── the answer is always one of the cards that were sent ─────────────────────────────────

        [TestMethod]
        public async Task EveryConfiguredAnswerIsAmongTheLegalCardsThatWereSent()
        {
            var requests = new[]
            {
                PrecisionRequest(null),
                PrecisionRequest(new Dictionary<string, object?> { ["system"] = "PrecisionClub" }),
                CappellettiRequest(null),
                CappellettiRequest(new Dictionary<string, object?> { ["conventions"] = new[] { "Cappelletti" } }),
                CappellettiRequest(new Dictionary<string, object?> { ["conventions"] = new[] { "ModifiedCappelletti" } }),
            };

            foreach (var request in requests)
            {
                var legal = ((List<Dictionary<string, object?>>)request["legalCards"]!)
                    .Select(c => (rank: (int)c["rank"]!, suit: (int)c["suit"]!)).ToList();
                var (suit, rank) = await Suggest(request);
                Assert.IsTrue(legal.Any(c => c.suit == suit && c.rank == rank),
                    $"suggested {rank} of {Name(suit)} is not among the {legal.Count} legal cards sent");
            }
        }

        //  ── fixture 4: the trigger scope the authoritative engine publishes ──────────────────────
        //
        //  Same four situations as TestBots/Bridge/TestBiddingInterpretationCardPlay.cs, driven over a
        //  real loopback socket through the production serialiser, validator, RequestBuilder and
        //  BridgeBot.  A configuration that is only honoured in-process, or only when the request is
        //  built by hand, fails here and nowhere else.

        private const int Double = 402;
        private const int Redouble = 403;

        /// <summary>3 spades, 3 hearts, 4 diamonds, 3 small clubs.</summary>
        private const string ScopeHand = "8S5S2S8H5H3HKD7D4D2D9C6C3C";

        /// <summary>3 small spades, 3 small hearts, FIVE diamonds, 2 clubs - a spade or heart lead can
        /// only come from a promise partner made, never from this hand's own length.</summary>
        private const string RelayHand = "8S5S2SKH9H4HAD9D6D3D2D7C5C";

        private static Dictionary<string, object?> Capp(string token) =>
            new() { ["conventions"] = new[] { token } };

        //  A. PASSED HAND.  dealer West: P - 1NT - P - P - 2C - 3NT - P - P - P.
        private static readonly int[] PassedHandAuction =
            { Pass, Declare(1, 'N'), Pass, Pass, Declare(2, 'C'), Declare(3, 'N'), Pass, Pass, Pass };

        //  The minimal pair: identical except that West did not pass first.
        private static readonly int[] BalancingAuction =
            { Declare(1, 'N'), Pass, Pass, Declare(2, 'C'), Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task APassedHandTwoClubsOverHttpStaysNaturalWhileTheSameCallByAnUnpassedHandDoesNot()
        {
            var passedHand = await Suggest(WithConfig(
                LeadRequest(3, PassedHandAuction, Declare(3, 'N'), 0, 1, ScopeHand), Capp("Cappelletti")));
            var passedHandUnconfigured = await Suggest(
                LeadRequest(3, PassedHandAuction, Declare(3, 'N'), 0, 1, ScopeHand));

            Assert.AreEqual(1, passedHand.suit,
                $"a passed-hand 2C is outside the published trigger, so it stays a natural club overcall " +
                $"and clubs are partner's suit; got {Name(passedHand.suit)}");
            Assert.AreEqual(passedHandUnconfigured.suit, passedHand.suit,
                "configuring Cappelletti must change nothing in a position the agreement does not cover");
            Assert.AreEqual(passedHandUnconfigured.rank, passedHand.rank);

            //  The minimal pair: same hand, same 2C, same contract, same leader - only the first pass
            //  differs, and the lead must move with it.
            var balancing = await Suggest(WithConfig(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand), Capp("Cappelletti")));
            var balancingUnconfigured = await Suggest(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand));

            Assert.AreEqual(1, balancingUnconfigured.suit, "unconfigured, the same 2C is natural clubs");
            Assert.AreNotEqual(1, balancing.suit,
                $"an unpassed hand's 2C IS Cappelletti and names no denomination, so clubs must not be " +
                $"read as partner's suit; got {Name(balancing.suit)}");
        }

        //  B. INTERFERENCE.  dealer North: 1NT - 2C - X - P - 3NT - P - P - P.
        private static readonly int[] InterferenceAuction =
            { Declare(1, 'N'), Declare(2, 'C'), Double, Pass, Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task InterferenceOverOurCappellettiBidOverHttpStopsTheSixClubAdvanceBeingClaimed()
        {
            var contested = await Suggest(WithConfig(
                LeadRequest(0, InterferenceAuction, Declare(3, 'N'), 0, 1, ScopeHand), Capp("Cappelletti")));

            Assert.AreNotEqual(1, contested.suit,
                $"a pass over a double of our 2C is not the uncontested '6+ clubs' advance, so clubs must " +
                $"not be identified as partner's suit; got {Name(contested.suit)}");
            Assert.AreEqual(2, contested.suit,
                $"with no partner suit claimed the engine leads from East's own longest suit; got {Name(contested.suit)}");
        }

        //  C. REDOUBLED 1NT.  dealer North: 1NT - X - XX - 2C - 3NT - P - P - P.
        private static readonly int[] RedoubledAuction =
            { Declare(1, 'N'), Double, Redouble, Declare(2, 'C'), Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task AWeakRunOutOverTheirRedoubledOneNotrumpOverHttpIsTheAgreedClubSuit()
        {
            //  RE-AIMED for the Bidding pin at 9aaa17d, disclosed old->new.  OLD: this was the HTTP twin
            //  of the 'doubled or redoubled 1NT' published GAP, so the service was expected to know
            //  nothing about West's 2C and to lead from its own length.  NEW: the engine MODELS
            //  AdvancerOverTheirRedouble and publishes Shape(clubs, 5-13) with 0-9 points for the
            //  run-out, so the service must lead partner's clubs - and must still not do so when the
            //  family is not configured at all, which is the second half of this arm.
            var contested = await Suggest(WithConfig(
                LeadRequest(0, RedoubledAuction, Declare(3, 'N'), 0, 1, ScopeHand), Capp("Cappelletti")));

            Assert.AreEqual(1, contested.suit,
                $"the run-out over their redouble is the agreement's natural 5+ clubs; got {Name(contested.suit)}");

            var natural = await Suggest(WithConfig(
                LeadRequest(0, RedoubledAuction, Declare(3, 'N'), 0, 1, ScopeHand), null));

            Assert.AreEqual(2, natural.suit,
                $"with no family configured nothing promises clubs, so the lead is East's own diamonds; " +
                $"got {Name(natural.suit)}");
        }

        //  D & E. MODIFIED dispatches on ROLE, not on the denomination bid.
        //  dealer North: 1NT - 2D - P - 2H - P - P - 3NT - P - P - P, declarer South, West leads.
        private static readonly int[] RelayPassedAuction =
            { Declare(1, 'N'), Declare(2, 'D'), Pass, Declare(2, 'H'), Pass, Pass, Declare(3, 'N'), Pass, Pass, Pass };

        private static readonly int[] RelayAnsweredAuction =
            { Declare(1, 'N'), Declare(2, 'D'), Pass, Declare(2, 'H'), Pass, Declare(2, 'S'), Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task PassingTheModifiedRelayShowsHeartsOverHttpAndThatIsTheSuitLed()
        {
            Dictionary<string, object?> Request(object? config) => WithConfig(
                LeadRequest(0, RelayPassedAuction, Declare(3, 'N'), 2, 3, RelayHand), config);

            var modified = await Suggest(Request(Capp("ModifiedCappelletti")));
            var standard = await Suggest(Request(Capp("Cappelletti")));
            var natural = await Suggest(Request(null));

            Assert.AreEqual(4, modified.suit,
                $"under Modified the relay is 2H and passing it shows six hearts; got {Name(modified.suit)}");
            Assert.AreNotEqual(2, modified.suit,
                "the 2D the overcall was bid in must not leak a diamond promise into partner-suit identification");
            Assert.AreEqual(2, natural.suit, "unconfigured, the same 2D is a natural diamond overcall");
            Assert.AreNotEqual(modified.suit, standard.suit,
                $"under standard Cappelletti 2D shows both majors, so the same auction must not produce the " +
                $"modified treatment's heart lead; got {Name(standard.suit)}");
        }

        [TestMethod]
        public async Task AModifiedOneSuitedTwoDiamondsAnsweredWithTwoSpadesLeaksNoDiamondPromiseOverHttp()
        {
            Dictionary<string, object?> Request(object? config) => WithConfig(
                LeadRequest(0, RelayAnsweredAuction, Declare(3, 'N'), 2, 3, RelayHand), config);

            var modified = await Suggest(Request(Capp("ModifiedCappelletti")));
            var natural = await Suggest(Request(null));

            Assert.AreEqual(3, modified.suit,
                $"partner named spades in answer to the relay and West holds three small spades against five " +
                $"diamonds, so a spade lead can only come from partner's promise; got {Name(modified.suit)}");
            Assert.AreEqual(2, natural.suit, "unconfigured, the same 2D is natural and diamonds are partner's suit");
        }

        //  F. OUT OF SCOPE.  dealer South: 1C - P - P - 2D - 3NT - P - P - P.
        private static readonly int[] StrongClubAuction =
            { Declare(1, 'C'), Pass, Pass, Declare(2, 'D'), Declare(3, 'N'), Pass, Pass, Pass };

        [TestMethod]
        public async Task AStrongClubAuctionOverHttpIsNeverInterpretedAsCappelletti()
        {
            Dictionary<string, object?> Request(object? config) => WithConfig(
                LeadRequest(2, StrongClubAuction, Declare(3, 'N'), 2, 3, ScopeHand), config);

            var unconfigured = await Suggest(Request(null));
            var standard = await Suggest(Request(Capp("Cappelletti")));
            var modified = await Suggest(Request(Capp("ModifiedCappelletti")));

            Assert.AreEqual(2, unconfigured.suit,
                $"2D over a 1C opening is natural, so diamonds are partner's suit; got {Name(unconfigured.suit)}");
            Assert.AreEqual(unconfigured.suit, standard.suit, "configuring Cappelletti must change nothing here");
            Assert.AreEqual(unconfigured.rank, standard.rank);
            Assert.AreEqual(unconfigured.suit, modified.suit, "nor may configuring Modified Cappelletti");
            Assert.AreEqual(unconfigured.rank, modified.rank);
        }

        //  ── one agreement for all four seats: a mismatch is REPORTED, never silently assumed ─────

        private static async Task<(int status, string body)> PostRaw(Dictionary<string, object?> request)
        {
            var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            var response = await _client.PostAsync("/suggest-card", content);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        [TestMethod]
        public async Task ASymmetricPerSideConfigurationIsCollapsedOntoTheOneAgreementThisEndpointCanHonour()
        {
            var baseline = await Suggest(WithConfig(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand), Capp("Cappelletti")));

            //  The bid-wire vocabulary, sent symmetrically on the play wire: same answer, not a 400.
            var perSide = await Suggest(WithConfig(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand),
                new Dictionary<string, object?>
                {
                    ["conventionsNS"] = new[] { "Cappelletti" },
                    ["conventionsEW"] = new[] { "Cappelletti" },
                }));

            Assert.AreEqual(baseline.suit, perSide.suit);
            Assert.AreEqual(baseline.rank, perSide.rank);
        }

        [TestMethod]
        public async Task AnAsymmetricPartnershipAgreementIs400AndNamesBothSidesRatherThanBeingDropped()
        {
            var (status, body) = await PostRaw(WithConfig(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand),
                new Dictionary<string, object?>
                {
                    ["conventionsNS"] = new[] { "Cappelletti" },
                    ["conventionsEW"] = new[] { "ModifiedCappelletti" },
                }));

            Assert.AreEqual(400, status,
                $"two partnerships cannot play two different treatments of the same calls, and the play " +
                $"request cannot tell them apart; got {status}: {body}");
            StringAssert.Contains(body, "conventionsNS");
            StringAssert.Contains(body, "conventionsEW");
            StringAssert.Contains(body, "Cappelletti");
            StringAssert.Contains(body, "ModifiedCappelletti");

            using var doc = JsonDocument.Parse(body);
            Assert.AreEqual(1, doc.RootElement.EnumerateObject().Count(),
                "the 400 must carry only the documented 'error' member");
            Assert.IsFalse(body.Contains("Stack") || body.Contains("Exception"),
                "the 400 must not leak internals");
        }

        [TestMethod]
        public async Task OneSidedAndSelfContradictoryConfigurationsAre400NotSilentlyDowngraded()
        {
            Dictionary<string, object?> With(object? config) => WithConfig(
                LeadRequest(0, BalancingAuction, Declare(3, 'N'), 0, 1, ScopeHand), config);

            //  One side only: this endpoint honours one agreement for all four seats, so half an
            //  asymmetric configuration is a request it cannot answer, not one it may guess at.
            var (oneSided, oneSidedBody) = await PostRaw(With(new Dictionary<string, object?>
            {
                ["conventionsNS"] = new[] { "Cappelletti" },
            }));
            Assert.AreEqual(400, oneSided, oneSidedBody);
            StringAssert.Contains(oneSidedBody, "conventionsEW");

            //  Per-side and symmetric members disagreeing: two spellings of two different agreements.
            var (contradiction, contradictionBody) = await PostRaw(With(new Dictionary<string, object?>
            {
                ["conventions"] = new[] { "Cappelletti" },
                ["conventionsNS"] = new[] { "ModifiedCappelletti" },
                ["conventionsEW"] = new[] { "ModifiedCappelletti" },
            }));
            Assert.AreEqual(400, contradiction, contradictionBody);

            //  The same rule on the system axis.
            var (systemMismatch, systemBody) = await PostRaw(With(new Dictionary<string, object?>
            {
                ["systemNS"] = "PrecisionClub",
                ["systemEW"] = "TwoOverOneGameForce",
            }));
            Assert.AreEqual(400, systemMismatch, systemBody);
            StringAssert.Contains(systemBody, "PrecisionClub");
            StringAssert.Contains(systemBody, "TwoOverOneGameForce");

            //  And a symmetric per-side system still works, and still validates its token.
            var symmetric = await Suggest(With(new Dictionary<string, object?>
            {
                ["systemNS"] = "PrecisionClub",
                ["systemEW"] = "PrecisionClub",
            }));
            var bySystem = await Suggest(With(new Dictionary<string, object?> { ["system"] = "PrecisionClub" }));
            Assert.AreEqual(bySystem.suit, symmetric.suit);
            Assert.AreEqual(bySystem.rank, symmetric.rank);
        }

        [TestMethod]
        public async Task OmittingThePerSideMembersEntirelyKeepsEveryExistingCallerOnTodaysBehaviour()
        {
            //  Backward compatibility, stated as a measurement: the requests the deployed frontend
            //  sends today carry none of the four new members, so their answers cannot move.
            var withoutConfig = await Suggest(LeadRequest(0, CappellettiAuction, Declare(3, 'N'), 0, 1, CappellettiEastHand));
            Assert.AreEqual(2, withoutConfig.suit,
                $"an unconfigured 2D overcall is natural; got {Name(withoutConfig.suit)}");

            var withOnlySymmetric = await Suggest(WithConfig(
                LeadRequest(0, CappellettiAuction, Declare(3, 'N'), 0, 1, CappellettiEastHand), Capp("Cappelletti")));
            Assert.IsTrue(withOnlySymmetric.suit is 3 or 4,
                $"the symmetric member alone must still select the treatment; got {Name(withOnlySymmetric.suit)}");
        }
    }
}
