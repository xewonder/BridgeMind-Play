using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BridgeBidding;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BridgeMindPlay.Api.Tests
{
    /// <summary>
    /// Package B4, Play half: the response-shape capability mechanism, pinned over REAL HTTP.
    ///
    /// WHY THESE TESTS EXIST.  Production BridgeMind-Greta refuses a 200 whose top-level key set is
    /// not EXACTLY the documented one, in two independent places:
    ///   * the gateway, <c>server/tricksterService.js</c> -> <c>RESPONSE_SHAPES</c> is
    ///     <c>{'play/suggest-card': ['suit','rank'], 'bid/suggest-bid': ['bid']}</c> and
    ///     <c>matchesShape</c> requires the sorted key sets to be EQUAL, replacing an over-wide 200
    ///     with <c>502 trickster_unexpected_shape</c> - for every request, not one;
    ///   * the browser, <c>src/services/tricksterBid.js</c> -> <c>parseTricksterBidResponse</c> throws
    ///     unless <c>keys.length === 1 &amp;&amp; keys[0] === 'bid'</c>.
    /// So "add a field to the response" is an outage, not a cosmetic change.  The mechanism these tests
    /// pin is: one frozen DEFAULT profile per operation, and a richer answer only for a caller that
    /// sends the opt-in request field.  <c>GET /bidding-capabilities</c> publishes both, including the
    /// sibling bid service's, marked <c>servedHere: false</c>.
    ///
    /// EXECUTION LAYER: real HTTP over a loopback socket to the actual <c>WebApplication</c> from
    /// <c>Program.BuildApp</c>, on an EPHEMERAL port.  Port 8080 is never bound.
    /// </summary>
    [TestClass]
    public class WireContractApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        /// <summary>
        /// Production Greta's gateway allow-list, transcribed from <c>server/tricksterService.js</c>
        /// <c>RESPONSE_SHAPES</c>.  Deliberately hardcoded rather than read from the service under
        /// test: the whole point is that an independent, already-deployed consumer pins these sets, so
        /// copying them from the publisher would make the comparison vacuous.
        /// </summary>
        private static readonly string[] GretaAllowListSuggestCard = { "suit", "rank" };
        private static readonly string[] GretaAllowListSuggestBid = { "bid" };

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

        //  ── helpers ──────────────────────────────────────────────────────────

        private static async Task<JsonElement> Capabilities()
        {
            var response = await _client.GetAsync("/bidding-capabilities");
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
            return JsonDocument.Parse(body).RootElement.Clone();
        }

        private static JsonElement Contract(JsonElement root, string service) =>
            root.GetProperty("wireContracts").EnumerateArray()
                .First(c => c.GetProperty("service").GetString() == service);

        private static JsonElement Profile(JsonElement contract, string name) =>
            contract.GetProperty("profiles").EnumerateArray()
                .First(p => p.GetProperty("name").GetString() == name);

        private static List<string> Fields(JsonElement profile) =>
            profile.GetProperty("fields").EnumerateArray().Select(f => f.GetString()!).ToList();

        private static async Task<string> PostSuggestCard(Dictionary<string, object?> request)
        {
            var content = new StringContent(Fixture.ToJson(request), Encoding.UTF8, "application/json");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            var response = await _client.PostAsync("/suggest-card", content);
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"expected 200, got {response.StatusCode}: {body}");
            return body;
        }

        private static List<string> TopLevelKeys(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        }

        //  ── 1. the frozen default is what a non-opting-in client actually receives ─────────

        [TestMethod]
        public async Task SuggestCardOnTheBotPathAnswersWithExactlyThePublishedKeySet()
        {
            //  The multi-card request goes through BridgeBot.  Before this test only the single-legal-card
            //  fast path was pinned byte-for-byte, so a field added to the bot path's answer would have
            //  reddened nothing here and 502'd every production card suggestion.
            var body = await PostSuggestCard(Fixture.ValidRequest());
            CollectionAssert.AreEquivalent(GretaAllowListSuggestCard, TopLevelKeys(body), body);
        }

        [TestMethod]
        public async Task SuggestCardOnTheFastPathAnswersWithExactlyThePublishedKeySet()
        {
            var request = Fixture.ValidRequest();
            request["legalCards"] = Fixture.LegalCards("5S");

            var body = await PostSuggestCard(request);
            CollectionAssert.AreEquivalent(GretaAllowListSuggestCard, TopLevelKeys(body), body);
        }

        [TestMethod]
        public async Task HealthAnswersWithExactlyThePublishedKeySet()
        {
            var body = await _client.GetStringAsync("/health");
            CollectionAssert.AreEquivalent(new List<string> { "status" }, TopLevelKeys(body), body);
        }

        //  ── 2. the publication agrees with the independent consumer ────────────────────────

        [TestMethod]
        public async Task EveryPublishedDefaultProfileEqualsTheProductionGatewayAllowList()
        {
            var root = await Capabilities();

            var card = Contract(root, "play");
            Assert.AreEqual("/suggest-card", card.GetProperty("path").GetString());
            Assert.IsTrue(card.GetProperty("servedHere").GetBoolean());

            //  Exactly one profile, and it is the default: nothing a caller can send makes this
            //  service's answer grow a key today.
            Assert.AreEqual(1, card.GetProperty("profiles").GetArrayLength());
            var cardDefault = Profile(card, "card.v1");
            Assert.IsFalse(cardDefault.GetProperty("requiresOptIn").GetBoolean());
            CollectionAssert.AreEquivalent(GretaAllowListSuggestCard, Fields(cardDefault));

            var bid = Contract(root, "bid");
            var bidDefault = Profile(bid, "bid.v1");
            Assert.IsFalse(bidDefault.GetProperty("requiresOptIn").GetBoolean());
            CollectionAssert.AreEquivalent(GretaAllowListSuggestBid, Fields(bidDefault));
        }

        [TestMethod]
        public async Task OptInIsASingleNamedRequestFieldSharedByBothServices()
        {
            var root = await Capabilities();

            var optIn = root.GetProperty("wireContracts").EnumerateArray()
                .Select(c => c.GetProperty("optInField").GetString()).ToList();

            Assert.AreEqual(2, optIn.Count);
            CollectionAssert.AllItemsAreNotNull(optIn);
            Assert.AreEqual(1, optIn.Distinct().Count(), "one opt-in signal, not one per service");
            Assert.AreEqual("explain", optIn[0],
                "a body field, because the deployed Greta gateway forwards the JSON body verbatim but " +
                "attaches only Content-Type and Accept - a header opt-in would need the gateway changed first");
        }

        //  ── 3. the opt-in profile adds exactly one top-level key ───────────────────────────

        [TestMethod]
        public async Task TheOptInProfileAddsExactlyOneTopLevelKeyAndNestsEverythingInsideIt()
        {
            var root = await Capabilities();
            var bid = Contract(root, "bid");

            var extended = Profile(bid, "bid.v2");
            Assert.IsTrue(extended.GetProperty("requiresOptIn").GetBoolean(),
                "an extended profile that does not require the opt-in is the outage this design prevents");

            var fields = Fields(extended);
            CollectionAssert.AreEquivalent(new List<string> { "bid", "explain" }, fields);
            CollectionAssert.Contains(GretaAllowListSuggestBid.ToList(), "bid",
                "the frozen key must survive into the extended profile");
            Assert.AreEqual(GretaAllowListSuggestBid.Length + 1, fields.Count,
                "exactly one new top-level key, so the gateway's decision stays two-entry forever");
        }

        [TestMethod]
        public async Task ThePublishedExplainShapeIsClosedAndMatchesTheLibraryAnnotationEnum()
        {
            var root = await Capabilities();
            var explain = Profile(Contract(root, "bid"), "bid.v2").GetProperty("explain");

            Assert.AreEqual("explain.v1", explain.GetProperty("profile").GetString());

            CollectionAssert.AreEquivalent(
                new List<string> { "profile", "gap", "supported", "system", "annotations", "languages" },
                explain.GetProperty("fields").EnumerateArray().Select(f => f.GetString()!).ToList());

            //  Projected from the library enum, not transcribed: CallAnnotation.AnnotationType is the
            //  only source of annotation kinds, so a new kind reddens here instead of silently
            //  reaching a front end that has no rendering for it.
            CollectionAssert.AreEquivalent(
                Enum.GetNames(typeof(CallAnnotation.AnnotationType))
                    .Select(n => n.ToLowerInvariant()).ToList(),
                explain.GetProperty("annotationKinds").EnumerateArray().Select(k => k.GetString()!).ToList());
        }

        [TestMethod]
        public async Task ThePublishedGapVocabularyIsTheRegistrysOwnListAndNothingElse()
        {
            var root = await Capabilities();
            var extended = Profile(Contract(root, "bid"), "bid.v2");
            var published = extended.GetProperty("gapVocabulary").EnumerateArray()
                .Select(g => g.GetString()!).ToList();

            var fromRegistry = BiddingIdentifiers.SelectableSystems
                .SelectMany(BiddingIdentifiers.UnsupportedContinuationsForSystem)
                .Where(name => name is not null)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            CollectionAssert.AreEquivalent(fromRegistry, published,
                "an explain.gap value outside the published list is the drift the list exists to prevent");
            Assert.IsTrue(published.Count > 0, "an empty vocabulary would make the opt-in useless");

            //  The vocabulary belongs to the partially supported system; the fully supported default
            //  names no gaps at all, so an opted-in answer under it must carry gap: null.
            Assert.AreEqual(0,
                BiddingIdentifiers.UnsupportedContinuationsForSystem(BiddingIdentifiers.TwoOverOneGameForce).Length);
            CollectionAssert.IsSubsetOf(
                BiddingIdentifiers.UnsupportedContinuationsForSystem(BiddingIdentifiers.PrecisionClub).ToList(),
                published);
        }

        [TestMethod]
        public async Task TheDefaultProfilesPublishNoExplanationAtAll()
        {
            var root = await Capabilities();

            foreach (var contract in root.GetProperty("wireContracts").EnumerateArray())
            {
                foreach (var profile in contract.GetProperty("profiles").EnumerateArray())
                {
                    var isDefault = !profile.GetProperty("requiresOptIn").GetBoolean();
                    var hasExplain = profile.TryGetProperty("explain", out var explain)
                                     && explain.ValueKind == JsonValueKind.Object;
                    Assert.AreEqual(!isDefault, hasExplain,
                        $"{profile.GetProperty("name").GetString()}: only an opt-in profile may carry an explain shape");
                    if (isDefault)
                        Assert.AreEqual(0, profile.GetProperty("gapVocabulary").GetArrayLength());
                }
            }
        }

        //  ── 4. publishing the bid contract is not a claim that this process serves it ──────

        [TestMethod]
        public async Task TheBidContractIsPublishedAsNotServedHereAndThisServiceDoesNotAnswerIt()
        {
            var root = await Capabilities();
            var bid = Contract(root, "bid");

            Assert.AreEqual("/suggest-bid", bid.GetProperty("path").GetString());
            Assert.IsFalse(bid.GetProperty("servedHere").GetBoolean(),
                "POST /suggest-bid is served by the sibling bidding deployment; claiming it here " +
                "would send a caller to the wrong host");

            var response = await _client.PostAsync("/suggest-bid",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode,
                "this process must not answer /suggest-bid");
        }
    }
}
