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
    }
}
