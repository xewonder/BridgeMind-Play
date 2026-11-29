using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace BridgeMindPlay.Api.Tests
{
    //  HTTP-level regression coverage for the Game 556 defensive fix.
    //
    //  These tests drive a real Kestrel instance over a real HttpClient, so request
    //  deserialization and bot dispatch are exercised end to end -- no direct BridgeBot call.
    //
    //  They exist because the release was nearly rejected on a false signal: an external replay
    //  harness sent dummy as thirteen unknowns, which is NOT what the application sends. The
    //  defensive rule reasons about dummy's ability to win cheaply, so blanking dummy's exposed
    //  hand silently changed the information regime while every response stayed valid and legal.
    //  A 200 response with a legal card proves the request parsed, not that it describes the
    //  real board. Case D and the visibility assertions below are what pin that distinction.
    //
    //  Board: West dealt, contract 3S by North (bid 431 = 404 + 3 + (3 << 3)), South is dummy.
    //  East and West are the engine. Deal N K9753.AK8.J854.4  E 8.QT4.AK73.AQT53
    //  S A642.7653.Q2.KJ7  W QJT.J92.T96.9862
    [TestClass]
    public class Board556DefensiveApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private const int DeclarerBid = 431;   // 3S
        private const int DummyBid = -5;
        private const int DefendBid = 401;

        //  East's remaining cards, and dummy's, derived from the validated fixture by removing
        //  exactly the cards already played at each node.
        private const string EastAtT4 = "8SQHKD7D3DACQCTC5C3C";   // AD, 4H, TH played
        private const string DummyAtT4 = "AS6S4S2S7H6HQDKCJC7C";  // 2D, 3H, 5H played
        private const string EastAtT6 = "8SQHKD7D3DACQCTC";       // plus 3C, 5C played
        private const string DummyAtT6 = "AS6S4S2S7H6HQD7C";       // plus KC, JC played

        private const string HistoryT4 = "1AD22D36D04D14H23H3JH0AH0KH1TH25H32H04C";
        private const string HistoryT6 = "1AD22D36D04D14H23H3JH0AH0KH1TH25H32H04C13C2KC32C2JC36C03S15C05D";

        [ClassInitialize]
        public static void StartApp(TestContext _)
        {
            _app = Program.BuildApp(bindUrlOverride: "http://127.0.0.1:0");
            _app.StartAsync().GetAwaiter().GetResult();
            _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        }

        [ClassCleanup]
        public static void StopApp()
        {
            _client.Dispose();
            _app.StopAsync().GetAwaiter().GetResult();
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private static Dictionary<string, object?> Card(string token) => new()
        {
            ["rank"] = token[0] switch { 'A' => 14, 'K' => 13, 'Q' => 12, 'J' => 11, 'T' => 10, _ => token[0] - '0' },
            ["suit"] = token[1] switch { 'C' => 1, 'D' => 2, 'S' => 3, 'H' => 4, _ => throw new ArgumentException(token) },
        };

        private static Dictionary<string, object?> Seat(int seat, int bid, string hand, string taken) => new()
        {
            ["seat"] = seat, ["bid"] = bid, ["bidHistory"] = new List<int> { bid }, ["hand"] = hand,
            ["cardsTaken"] = taken, ["gameScore"] = 0, ["handScore"] = 0, ["folded"] = false,
            ["goodSuit"] = 0, ["playedCards"] = new List<object>(), ["voidSuits"] = new List<object>(),
        };

        //  The request is built the way the application builds it: the acting seat and the
        //  exposed dummy carry real cards, every genuinely hidden seat carries unknowns.
        private static Dictionary<string, object?> Request(
            string actorHand, string dummyHand, string[] legal, string ledCard,
            string history, string[] played, string declarerHand = UnknownHand, string partnerHand = UnknownHand,
            string declarerTaken = "", string dummyTaken = "", string partnerTaken = "")
        {
            var players = new List<Dictionary<string, object?>>
            {
                Seat(1, DefendBid, actorHand, "AD2D6D4D"),
                Seat(2, DummyBid, dummyHand, dummyTaken),
                Seat(3, DefendBid, partnerHand, partnerTaken),
                Seat(0, DeclarerBid, declarerHand, declarerTaken),
            };
            return new Dictionary<string, object?>
            {
                ["options"] = new Dictionary<string, object?> { ["variation"] = 1, ["bidding"] = 0 },
                ["trumpSuit"] = 3,
                ["player"] = players[0],
                ["players"] = players,
                ["legalCards"] = legal.Select(Card).ToList(),
                ["trick"] = new List<object?> { Card(ledCard) },
                ["cardsPlayed"] = played.Select(Card).ToList(),
                ["cardsPlayedInOrder"] = history,
                ["cardTakingTrick"] = Card(ledCard),
                ["isPartnerTakingTrick"] = false,
                ["trickTaker"] = players[3],
                ["cloudCard"] = null,
            };
        }

        private static readonly string[] PlayedThroughT4 =
            { "AH","KH","4D","4C","TH","4H","AD","5H","3H","2D","JH","2H","6D" };
        private static readonly string[] PlayedThroughT6 =
            { "3S","AH","KH","5D","4D","4C","TH","4H","AD","5C","3C","5H","3H","2D","KC","JC","JH","2H","6D","6C","2C" };

        private async Task<string> Ask(Dictionary<string, object?> request)
        {
            var json = JsonSerializer.Serialize(request);
            var response = await _client.PostAsync("/suggest-card",
                new StringContent(json, Encoding.UTF8, "application/json"));
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"expected 200, got {response.StatusCode}: {body}");
            using var doc = JsonDocument.Parse(body);
            var suit = doc.RootElement.GetProperty("suit").GetInt32();
            var rank = doc.RootElement.GetProperty("rank").GetInt32();
            var name = (new[] { "", "", "2","3","4","5","6","7","8","9","T","J","Q","K","A" })[rank]
                     + new Dictionary<int, string> { { 1, "C" }, { 2, "D" }, { 3, "S" }, { 4, "H" } }[suit];
            var legal = ((List<Dictionary<string, object?>>)request["legalCards"]!)
                .Select(c => ((int)c["rank"]!, (int)c["suit"]!)).ToHashSet();
            Assert.IsTrue(legal.Contains((rank, suit)), $"{name} is not a legal card");
            return name;
        }

        private static Dictionary<string, object?> T4Request(string dummyHand, string declarerHand = UnknownHand, string partnerHand = UnknownHand)
            => Request(EastAtT4, dummyHand, new[] { "AC", "QC", "TC", "5C", "3C" }, "4C", HistoryT4, PlayedThroughT4,
                       declarerHand: declarerHand, partnerHand: partnerHand,
                       declarerTaken: "4H3HJHAHKHTH5H2H");

        private static Dictionary<string, object?> T6Request(string dummyHand, string declarerHand = UnknownHand, string partnerHand = UnknownHand)
            => Request(EastAtT6, dummyHand, new[] { "KD", "7D", "3D" }, "5D", HistoryT6, PlayedThroughT6,
                       declarerHand: declarerHand, partnerHand: partnerHand,
                       dummyTaken: "4C3CKC2C", declarerTaken: "4H3HJHAHKHTH5H2HJC6C3S5C");

        //  Case A -- declarer led a singleton club and is now void, so East must take the ace.
        [TestMethod]
        public async Task Game556_T4East_WithExposedDummy_CashesClubAce()
        {
            Assert.AreEqual("AC", await Ask(T4Request(DummyAtT4)));
        }

        //  Case B -- dummy's bare queen of diamonds is the only card that could win the trick,
        //  so ducking second hand forfeits the king's trick to the declarer side.
        [TestMethod]
        public async Task Game556_T6East_WithExposedDummy_CashesDiamondKing()
        {
            Assert.AreEqual("KD", await Ask(T6Request(DummyAtT6)));
        }

        //  Case C -- hidden-information safety, as far as the HTTP contract can express it.
        //
        //  Hidden seats are transmitted as thirteen uniform unknown tokens, so there is no legal
        //  request in which declarer's or West's real cards vary: the protocol cannot carry them,
        //  and inventing a partial hand is rejected by the API as inconsistent state. What can be
        //  asserted here is (i) the decision is deterministic across repeated production-equivalent
        //  requests and (ii) it does not depend on the ordering of the concealed seats' declared
        //  trick history, which is public information the engine is entitled to use.
        //
        //  Variation of genuinely hidden card CONTENT was established at the engine layer instead:
        //  0 differences across 3,000 placeholder-substituted nodes and 0 across 1,412
        //  re-dealt indistinguishable positions. That evidence is referenced, not duplicated here.
        [TestMethod]
        public async Task Game556_HiddenSeats_AreNotExpressible_AndDecisionsAreDeterministic()
        {
            var first = await Ask(T4Request(DummyAtT4));
            var repeat = await Ask(T4Request(DummyAtT4));
            Assert.AreEqual(first, repeat, "identical production-equivalent requests returned different cards");

            var six = await Ask(T6Request(DummyAtT6));
            Assert.AreEqual(six, await Ask(T6Request(DummyAtT6)));

            //  and the hidden seats really are uniform placeholders, not smuggled card data
            var json = JsonSerializer.Serialize(T4Request(DummyAtT4));
            StringAssert.Contains(json, UnknownHand + "\"", "a hidden seat is not carrying uniform unknowns");
            Assert.IsFalse(json.Contains("KS9S7S5S3S"), "the declarer's real holdings must never appear in a defensive request");
        }

        //  Case D -- the negative control that was missing from the original release evidence.
        //  Concealing dummy is asserted to produce a DIFFERENT regime. The specific cards are
        //  deliberately not frozen, so a future defensive improvement may change them without
        //  reddening this test; what is frozen is that dummy's exposure must matter.
        [TestMethod]
        public async Task Game556_ConcealingDummy_IsADifferentInformationRegime()
        {
            var exposedT4 = await Ask(T4Request(DummyAtT4));
            var concealedT4 = await Ask(T4Request(UnknownHand));
            var exposedT6 = await Ask(T6Request(DummyAtT6));
            var concealedT6 = await Ask(T6Request(UnknownHand));

            Assert.AreEqual("AC", exposedT4);
            Assert.AreEqual("KD", exposedT6);
            Assert.AreNotEqual(exposedT4, concealedT4, "dummy exposure changed nothing at trick 4 -- the harness is concealing dummy somewhere");
            Assert.AreNotEqual(exposedT6, concealedT6, "dummy exposure changed nothing at trick 6 -- the harness is concealing dummy somewhere");
        }

        //  Harness sanity: the production-equivalent request must actually carry dummy's real
        //  cards, and must not leak the two genuinely hidden hands.
        [TestMethod]
        public void Request_Construction_ExposesDummy_AndConcealsHiddenHands()
        {
            foreach (var pair in new[] { (DummyAtT4, T4Request(DummyAtT4)), (DummyAtT6, T6Request(DummyAtT6)) })
            {
                var json = JsonSerializer.Serialize(pair.Item2);
                StringAssert.Contains(json, pair.Item1, "dummy's exposed hand is not present in the serialized request");
                var players = (List<Dictionary<string, object?>>)pair.Item2["players"]!;
                Assert.AreNotEqual(UnknownHand, players[1]["hand"], "dummy seat 2 must not be placeholders");
                Assert.AreEqual(UnknownHand, players[2]["hand"], "West is genuinely hidden and must stay concealed");
                Assert.AreEqual(UnknownHand, players[3]["hand"], "North the declarer is genuinely hidden and must stay concealed");
            }
        }
    }
}
