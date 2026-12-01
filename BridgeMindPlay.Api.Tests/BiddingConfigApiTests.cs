using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BridgeBidding;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;

namespace BridgeMindPlay.Api.Tests
{
    /// <summary>
    /// HTTP-layer tests for the explicit bidding configuration contract.
    ///
    /// EXECUTION LAYER: REAL HTTP.  Each test posts JSON over a loopback socket to the actual
    /// <c>WebApplication</c> built by <c>Program.BuildApp</c>, hosted on an EPHEMERAL port
    /// (<c>http://127.0.0.1:0</c>) chosen by the OS.  Port 8080 is never bound, so these tests cannot
    /// contend with any other service.  Nothing here is an in-process shortcut: the JSON is serialised,
    /// sent, deserialised by the production <c>JsonSerializer</c> options, validated by the production
    /// <c>RequestBuilder</c>, and answered by the production <c>BridgeBot</c>.
    ///
    /// The library-level interpretation behaviour itself is covered by
    /// <c>TestBots/Bridge/TestBiddingInterpretation.cs</c> and the adapter wiring by
    /// <c>TestBots/Bridge/TestBridgitAdapterConfiguration.cs</c>.
    /// </summary>
    [TestClass]
    public class BiddingConfigApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        [ClassInitialize]
        public static void StartApp(TestContext _)
        {
            _app = Program.BuildApp(bindUrlOverride: "http://127.0.0.1:0");
            _app.StartAsync().GetAwaiter().GetResult();
            _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };

            //  Proves the port discipline claim rather than asserting it: an ephemeral loopback port was
            //  bound, and it is not 8080.
            var bound = new Uri(_app.Urls.First());
            Assert.AreEqual("127.0.0.1", bound.Host);
            Assert.AreNotEqual(8080, bound.Port, "these tests must never bind the shared Play port");
            Assert.IsTrue(bound.Port > 0);
        }

        [ClassCleanup]
        public static void StopApp()
        {
            _client.Dispose();
            _app.StopAsync().GetAwaiter().GetResult();
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        //  ── helpers ──────────────────────────────────────────────────────────

        private static async Task<HttpResponseMessage> Post(Dictionary<string, object?> request)
        {
            var content = new StringContent(Fixture.ToJson(request), Encoding.UTF8, "application/json");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return await _client.PostAsync("/suggest-card", content);
        }

        private static async Task<string> PostAndRead(Dictionary<string, object?> request)
        {
            var response = await Post(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"expected 200, got {response.StatusCode}: {body}");
            return body;
        }

        private static async Task<string> AssertBadRequest(Dictionary<string, object?> request)
        {
            var response = await Post(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, $"expected 400, got {response.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            Assert.AreEqual(JsonValueKind.Object, root.ValueKind, body);
            Assert.AreEqual(1, root.EnumerateObject().Count(), $"error responses must carry only {{\"error\": ...}}: {body}");
            Assert.AreEqual(JsonValueKind.String, root.GetProperty("error").ValueKind, body);

            var error = root.GetProperty("error").GetString()!;
            foreach (var marker in new[] { "Stack", "stack", "Exception", "Trickster", "BridgeBot", "System.", "at Microsoft", ".dll", ".cs", "\\\\" })
                Assert.IsFalse(error.Contains(marker, StringComparison.Ordinal), $"response leaks internals (marker '{marker}'): {body}");

            return error;
        }

        private static Dictionary<string, object?> WithConfig(object? config)
        {
            var request = Fixture.ValidRequest();
            request["biddingConfig"] = config;
            return request;
        }

        //  ── backward compatibility: absent means today ───────────────────────

        [TestMethod]
        public async Task OmittedBiddingConfigStillReturns200AndALegalCard()
        {
            //  The pre-existing request, byte for byte, with no biddingConfig key at all.
            var request = Fixture.ValidRequest();
            Assert.IsFalse(request.ContainsKey("biddingConfig"), "the fixture must not carry the new field");

            var body = await PostAndRead(request);
            using var doc = JsonDocument.Parse(body);
            Assert.AreEqual(2, doc.RootElement.EnumerateObject().Count(), $"success shape must stay {{suit,rank}}: {body}");
        }

        [TestMethod]
        public async Task NullEmptyAndStandardAmericanConfigsAreAllInertOnTheCardPath()
        {
            //  This is the backward-compatibility PROOF required by the contract, measured over HTTP
            //  rather than asserted: every one of these must produce the SAME card as a request that
            //  carries no biddingConfig at all.  Naming Standard American explicitly changes nothing,
            //  because Standard American is what the unconfigured path already interprets.
            var baseline = await PostAndRead(Fixture.ValidRequest());

            var variants = new (string Name, object? Config)[]
            {
                ("explicit null", null),
                ("empty object", new Dictionary<string, object?>()),
                ("all fields null", new Dictionary<string, object?>
                {
                    ["system"] = null, ["conventions"] = null,
                    ["cappellettiVariant"] = null, ["precisionVariant"] = null,
                }),
                ("empty conventions", new Dictionary<string, object?> { ["conventions"] = new List<object?>() }),
                ("standard american", new Dictionary<string, object?> { ["system"] = "TwoOverOneGameForce" }),
                ("standard american, no conventions", new Dictionary<string, object?>
                {
                    ["system"] = "TwoOverOneGameForce", ["conventions"] = new List<object?>(),
                }),
            };

            foreach (var (name, config) in variants)
            {
                var body = await PostAndRead(WithConfig(config));
                Assert.AreEqual(baseline, body, $"the '{name}' configuration must be inert on the card path");
            }
        }

        [TestMethod]
        public async Task UnconfiguredPrecisionAndCappellettiStillReturnALegalCard()
        {
            //  A configured system must be ACCEPTED end to end over HTTP and must still answer with a
            //  card drawn from the legalCards that were sent.
            var request = Fixture.ValidRequest();
            var legal = ((List<Dictionary<string, object?>>)request["legalCards"]!)
                .Select(c => ((int)c["rank"]!, (int)c["suit"]!)).ToHashSet();

            foreach (var config in new object?[]
                     {
                         new Dictionary<string, object?> { ["system"] = "PrecisionClub" },
                         new Dictionary<string, object?> { ["system"] = "Precision" },
                         new Dictionary<string, object?> { ["conventions"] = new List<object?> { "Cappelletti" } },
                         new Dictionary<string, object?> { ["conventions"] = new List<object?> { "ModifiedCappelletti" } },
                         new Dictionary<string, object?> { ["cappellettiVariant"] = "modified" },
                         new Dictionary<string, object?> { ["system"] = "PrecisionClub", ["conventions"] = new List<object?> { "Cappelletti" } },
                     })
            {
                var body = await PostAndRead(WithConfig(config));
                using var doc = JsonDocument.Parse(body);
                var suit = doc.RootElement.GetProperty("suit").GetInt32();
                var rank = doc.RootElement.GetProperty("rank").GetInt32();
                CollectionAssert.Contains(legal.ToList(), (rank, suit),
                    $"suggested {suit}/{rank} is not among legalCards for config {Fixture.ToJson((Dictionary<string, object?>)config!)}");
            }
        }

        //  ── validation: malformed configurations are refused, not defaulted ───

        [TestMethod]
        public async Task UnknownSystemIs400AndNamesTheToken()
        {
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?> { ["system"] = "Bogus" }));
            StringAssert.Contains(error, "biddingConfig");
            StringAssert.Contains(error, "Bogus");
        }

        [TestMethod]
        public async Task SaycIs400BecauseTheAuthoritativeLibraryRefusesIt()
        {
            //  Greta must not be able to configure a token that POST /suggest-bid answers with a 400.
            //  Accepting it here would create a configuration the two services disagree about.
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?> { ["system"] = "SAYC" }));
            StringAssert.Contains(error, "SAYC");
        }

        [TestMethod]
        public async Task MutuallyExclusiveCappellettiTreatmentsAre400()
        {
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?>
            {
                ["conventions"] = new List<object?> { "Cappelletti", "ModifiedCappelletti" },
            }));
            StringAssert.Contains(error, "incompatible");
        }

        [TestMethod]
        public async Task VariantContradictingConventionsIs400NotAGuess()
        {
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?>
            {
                ["conventions"] = new List<object?> { "Cappelletti" },
                ["cappellettiVariant"] = "modified",
            }));
            StringAssert.Contains(error, "contradicts");
        }

        [TestMethod]
        public async Task UnknownConventionAndVariantTokensAre400()
        {
            var conventionError = await AssertBadRequest(WithConfig(new Dictionary<string, object?>
            {
                ["conventions"] = new List<object?> { "RomanKeyCard" },
            }));
            StringAssert.Contains(conventionError, "RomanKeyCard");

            var variantError = await AssertBadRequest(WithConfig(new Dictionary<string, object?>
            {
                ["cappellettiVariant"] = "romex",
            }));
            StringAssert.Contains(variantError, "cappellettiVariant");
        }

        [TestMethod]
        public async Task PrecisionVariantIsReservedAnd400WhenSet()
        {
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?>
            {
                ["system"] = "PrecisionClub",
                ["precisionVariant"] = "v2",
            }));
            Assert.AreEqual(BridgeBiddingConfiguration.PrecisionVariantRejection, error.Substring(error.IndexOf(':') + 2),
                "the reserved-field reason must be published verbatim so a UI can show it");
        }

        [TestMethod]
        public async Task UnknownTopLevelFieldIsIgnoredSoOldAndNewClientsInteroperate()
        {
            //  An older service receiving a newer request must not fail: System.Text.Json ignores
            //  unmapped members by default, so a field this build does not know is dropped rather than
            //  rejected.  Pinned because the reverse direction (new Greta, old Play) depends on it.
            var request = Fixture.ValidRequest();
            request["someFutureField"] = new Dictionary<string, object?> { ["x"] = 1 };
            await PostAndRead(request);
        }

        //  ── capabilities discovery ───────────────────────────────────────────

        [TestMethod]
        public async Task CapabilitiesEndpointProjectsTheAuthoritativeRegistry()
        {
            var response = await _client.GetAsync("/bidding-capabilities");
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            Assert.AreEqual("bidding-config v1", root.GetProperty("protocol").GetString());
            Assert.AreEqual("biddingConfig", root.GetProperty("requestField").GetString());

            //  Every system the registry calls selectable must be advertised, with the registry's own
            //  support level and the registry's own named gaps.  Reading the expectations from
            //  BiddingIdentifiers means this test cannot drift from the engine it describes.
            var systems = root.GetProperty("systems").EnumerateArray().ToList();
            CollectionAssert.AreEquivalent(
                BiddingIdentifiers.SelectableSystems.ToList(),
                systems.Select(s => s.GetProperty("id").GetString()).ToList());

            foreach (var system in systems)
            {
                var id = system.GetProperty("id").GetString()!;
                var expectedSupport = BiddingIdentifiers.SupportForSystem(id);
                Assert.AreEqual(expectedSupport == BiddingSupport.Full ? "full" : "partial",
                    system.GetProperty("support").GetString(), $"{id} support");

                CollectionAssert.AreEquivalent(
                    BiddingIdentifiers.UnsupportedContinuationsForSystem(id).ToList(),
                    system.GetProperty("unsupportedContinuations").EnumerateArray()
                        .Select(g => g.GetString()).ToList(),
                    $"{id} gaps must be the registry's own list");

                CollectionAssert.AreEquivalent(
                    BiddingIdentifiers.AliasesForSystem(id).ToList(),
                    system.GetProperty("aliases").EnumerateArray().Select(a => a.GetString()).ToList());
            }

            var conventions = root.GetProperty("conventions").EnumerateArray().ToList();
            CollectionAssert.AreEquivalent(
                new List<string> { BiddingIdentifiers.Cappelletti, BiddingIdentifiers.ModifiedCappelletti },
                conventions.Select(c => c.GetProperty("id").GetString()).ToList(),
                "aliases must collapse onto one descriptor per distinct agreement");

            foreach (var convention in conventions)
            {
                var id = convention.GetProperty("id").GetString()!;
                CollectionAssert.AreEquivalent(
                    BiddingIdentifiers.UnsupportedContinuationsForConvention(id).ToList(),
                    convention.GetProperty("unsupportedContinuations").EnumerateArray()
                        .Select(g => g.GetString()).ToList(),
                    $"{id} gaps must be the registry's own list");
                CollectionAssert.AreEquivalent(
                    BiddingIdentifiers.IncompatibleWith(id).ToList(),
                    convention.GetProperty("incompatibleWith").EnumerateArray()
                        .Select(g => g.GetString()).ToList());
            }
        }

        [TestMethod]
        public async Task ServedCapabilitiesCarryTheEnginesOwnFundamentalsClaim()
        {
            //  WHY THIS TEST EXISTS, and why it is read off the SOCKET rather than off the registry.
            //  The pinned export at the current Bridgit commit publishes
            //  `variants[].registry.fundamentals.complete = true`, and for a long time that was the
            //  only place the claim existed.  The SERVED descriptor carried `support` and the gap
            //  list, and nothing else - so a consumer that asked this endpoint for an availability
            //  answer could never get one, and BridgeMind-Greta was left to decide convention
            //  availability from a fixture it shipped with.  A release whose "live capability"
            //  contract cannot be satisfied by its own live response is not live, however many
            //  tests pass over a hand-built object.
            //
            //  This asserts the served JSON.  Every value is compared against the engine, so the
            //  test cannot be satisfied by hard-coding a claim into the response.
            var body = await _client.GetStringAsync("/bidding-capabilities");
            using var doc = JsonDocument.Parse(body);

            foreach (var id in new[] { BiddingIdentifiers.Cappelletti, BiddingIdentifiers.ModifiedCappelletti })
            {
                var entry = doc.RootElement.GetProperty("conventions").EnumerateArray()
                    .First(c => c.GetProperty("id").GetString() == id);

                Assert.IsTrue(entry.TryGetProperty("fundamentals", out var fundamentals),
                    $"{id}: the served descriptor publishes no fundamentals claim, so a caller " +
                    "reading this endpoint cannot decide availability from it");
                Assert.AreEqual(JsonValueKind.Object, fundamentals.ValueKind,
                    $"{id}: fundamentals must be the engine's measured object, not a scalar");

                Assert.IsTrue(fundamentals.TryGetProperty("complete", out var complete)
                              && complete.ValueKind == JsonValueKind.True,
                    $"{id}: served complete=false while the engine's own report says otherwise");

                //  The claim must be the ENGINE'S, not a value this file could invent.  Ask the same
                //  member the descriptor projects and compare element by element.
                var report = global::BridgeBidding.Cappelletti.FundamentalsReport(id);
                Assert.AreEqual(report.complete, true, $"{id}: the engine itself does not certify this");
                CollectionAssert.AreEqual(
                    report.modelled.ToList(),
                    fundamentals.GetProperty("modelled").EnumerateArray().Select(m => m.GetString()).ToList(),
                    $"{id}: served modelled list is not the engine's measured list");
                CollectionAssert.AreEqual(
                    report.scopeExclusions.ToList(),
                    fundamentals.GetProperty("scopeExclusions").EnumerateArray().Select(s => s.GetString()).ToList(),
                    $"{id}: served scope exclusions are not the engine's");
                Assert.AreEqual(0, fundamentals.GetProperty("unmodelled").GetArrayLength(),
                    $"{id}: complete:true with unmodelled rows is a self-contradicting claim");
                Assert.AreEqual(global::BridgeBidding.Cappelletti.ReachablePositions.Length,
                    fundamentals.GetProperty("reachablePositionCount").GetInt32(),
                    $"{id}: served table size is not the size the claim was measured over");
                StringAssert.Contains(fundamentals.GetProperty("measuredBy").GetString(),
                    "Cappelletti.FundamentalsReport",
                    $"{id}: the claim must say where it was measured, so a reader can verify it");

                //  And the claim must not be smuggled in through `support`, which answers a
                //  different question and stays partial while legitimate exclusions exist.
                Assert.AreEqual("partial", entry.GetProperty("support").GetString(),
                    $"{id}: support is derived from the gap list and must not be inflated to match fundamentals");
            }

            //  A SYSTEM is not a convention: the engine makes no per-position claim for one, and
            //  publishing `false` there would be inventing a statement the engine never makes.
            foreach (var system in doc.RootElement.GetProperty("systems").EnumerateArray())
            {
                Assert.IsTrue(!system.TryGetProperty("fundamentals", out var f) || f.ValueKind == JsonValueKind.Null,
                    $"{system.GetProperty("id").GetString()}: a system must carry no fundamentals claim");
            }
        }

        [TestMethod]
        public async Task AnythingPartiallySupportedIsNotSelectable()
        {
            //  The product-level rule: a coach UI driven by this endpoint cannot offer a treatment the
            //  engine only partly implements.  Derived from `support`, so it cannot be hand-set wrong.
            var body = await _client.GetStringAsync("/bidding-capabilities");
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            foreach (var entry in root.GetProperty("systems").EnumerateArray()
                         .Concat(root.GetProperty("conventions").EnumerateArray()))
            {
                var id = entry.GetProperty("id").GetString();
                var partial = entry.GetProperty("support").GetString() == "partial";
                Assert.AreEqual(!partial, entry.GetProperty("selectable").GetBoolean(),
                    $"{id}: selectable must be exactly (support == full)");

                if (partial)
                {
                    Assert.IsTrue(entry.GetProperty("unsupportedContinuations").GetArrayLength() > 0,
                        $"{id} is partial but names no gaps, so a UI could not explain why it is off");
                }
            }

            var precision = root.GetProperty("systems").EnumerateArray()
                .First(s => s.GetProperty("id").GetString() == BiddingIdentifiers.PrecisionClub);
            Assert.IsFalse(precision.GetProperty("selectable").GetBoolean());
            Assert.AreEqual(BiddingIdentifiers.UnsupportedContinuationsForSystem(BiddingIdentifiers.PrecisionClub).Length,
                precision.GetProperty("unsupportedContinuations").GetArrayLength());

            var standard = root.GetProperty("systems").EnumerateArray()
                .First(s => s.GetProperty("id").GetString() == BiddingIdentifiers.TwoOverOneGameForce);
            Assert.IsTrue(standard.GetProperty("selectable").GetBoolean(),
                "Standard American is fully supported and must stay selectable - this is the default");
        }

        [TestMethod]
        public async Task NoPrecisionVariantIsAdvertisedBecauseNoneExists()
        {
            var body = await _client.GetStringAsync("/bidding-capabilities");
            using var doc = JsonDocument.Parse(body);

            Assert.AreEqual(0, doc.RootElement.GetProperty("precisionVariants").GetArrayLength(),
                "advertising a variant name here would offer a choice the API then rejects with a 400");

            var variants = doc.RootElement.GetProperty("cappellettiVariants").EnumerateArray()
                .Select(v => v.GetString()).ToList();
            CollectionAssert.AreEquivalent(
                BridgeBiddingConfiguration.CappellettiVariantTokens.ToList(), variants);
        }

        [TestMethod]
        public async Task RejectedTokensArePublishedWithTheirReasons()
        {
            var body = await _client.GetStringAsync("/bidding-capabilities");
            using var doc = JsonDocument.Parse(body);

            var rejected = doc.RootElement.GetProperty("rejectedTokens").EnumerateArray()
                .ToDictionary(t => t.GetProperty("token").GetString()!, t => t.GetProperty("reason").GetString()!);

            CollectionAssert.AreEquivalent(
                BiddingIdentifiers.RejectedTokens.Select(t => t.Token).ToList(), rejected.Keys.ToList());

            Assert.IsTrue(rejected.ContainsKey("SAYC"), "SAYC must be published as rejected, not silently accepted");

            //  And the published refusal must be the refusal the endpoint actually makes.
            var error = await AssertBadRequest(WithConfig(new Dictionary<string, object?> { ["system"] = "SAYC" }));
            StringAssert.Contains(error, "SAYC");
        }

        //  ── D4: concealed-hand protection over HTTP ──────────────────────────

        [TestMethod]
        public async Task SuggestedCardDoesNotDependOnAHandTheActorCannotSee()
        {
            //  Seat 2 is the actor (a defender).  Seats 0 and 1 are its partner and the declarer; the
            //  actor may legally see neither, and BridgeBot.CanSeeHand says so.  Replacing those two
            //  concealed placeholder hands with real, different 13-card hands must not change the
            //  answer.  If any inference leaked from a concealed hand, the lead would move.
            var baselineRequest = Fixture.ValidRequest();
            var baseline = await PostAndRead(baselineRequest);

            foreach (var config in new object?[]
                     {
                         null,
                         new Dictionary<string, object?> { ["system"] = "TwoOverOneGameForce" },
                         new Dictionary<string, object?> { ["system"] = "PrecisionClub" },
                         new Dictionary<string, object?> { ["conventions"] = new List<object?> { "Cappelletti" } },
                         new Dictionary<string, object?> { ["conventions"] = new List<object?> { "ModifiedCappelletti" } },
                     })
            {
                var request = Fixture.ValidRequest();
                var players = (List<Dictionary<string, object?>>)request["players"]!;

                //  Fixture order is [actor seat 2, dummy seat 3, defender seat 0, declarer seat 1].
                //  The dummy is left alone on purpose: giving it a real hand would make it legally
                //  VISIBLE and a different answer would then be correct rather than a leak.
                Assert.AreEqual(0, players[2]["seat"]);
                Assert.AreEqual(1, players[3]["seat"]);
                players[2]["hand"] = "ASJS2SKHQH3HKDQD4DKCQC5C3C";
                players[3]["hand"] = "KSQSTSAHQH5HADQD6DACKC7C8C";

                if (config is not null)
                    request["biddingConfig"] = config;

                var body = await PostAndRead(request);
                Assert.AreEqual(baseline, body,
                    $"the answer moved when a concealed hand changed (config {config?.ToString() ?? "none"})");
            }
        }

        [TestMethod]
        public void CanSeeHandDeniesThePartnerAndTheDeclarerToADefender()
        {
            //  The library-level half of the same guarantee, stated as an executable check on the
            //  visibility rule the API relies on rather than as a comment about it.
            var bot = new Trickster.Bots.BridgeBot(
                new Trickster.cloud.BridgeOptions(), Trickster.cloud.Suit.Unknown);

            var actor = new Trickster.cloud.PlayerBase { Seat = 2, Bid = 401, Hand = "ASJS2SKHQH3HKDQD4DKCQC5C3C" };
            var partner = new Trickster.cloud.PlayerBase { Seat = 0, Bid = 401, Hand = "KSQSTSAHQH5HADQD6DACKC7C8C" };
            var declarer = new Trickster.cloud.PlayerBase { Seat = 1, Bid = 439, Hand = "2S3S4S2H3H4H2D3D4D2C3C4C" };

            var players = new Trickster.Bots.PlayersCollectionBase(
                bot, new List<Trickster.cloud.PlayerBase> { actor, partner, declarer });

            Assert.IsTrue(bot.CanSeeHand(players, actor, actor), "a seat always sees its own hand");
            Assert.IsFalse(bot.CanSeeHand(players, actor, partner), "a defender cannot see its partner's hand");
            Assert.IsFalse(bot.CanSeeHand(players, actor, declarer), "a defender cannot see the declarer's hand");
        }
    }
}
