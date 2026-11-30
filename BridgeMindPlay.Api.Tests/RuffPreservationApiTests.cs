using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace BridgeMindPlay.Api.Tests
{
    //  HTTP-level regression coverage for "preserve dummy's ruffing value before drawing trumps".
    //
    //  These tests drive a real Kestrel instance over a real HttpClient, so request
    //  deserialization and bot dispatch are exercised end to end -- no direct BridgeBot call.
    //
    //  They exist because the engine-side position tests (TestBots TestBridgeRuffPreservation) run
    //  the bot in process, and an in-process green does not prove the rule survives the wire: the
    //  request builder has to classify seat 0 as declarer and seat 2 as dummy from the bid fields,
    //  and BridgeBot has to take its trump suit from the request's trumpSuit member. The overnight
    //  port-8080 probes (reports/.../http-r1-void.json, http-r2-singleton.json) did demonstrate
    //  this once by hand, but they were single-shot captures, they were not committed, and their
    //  declarer bid was encoded as 432 -- which DeclareBid decodes as 3H, not the 4S the position
    //  describes. Nothing here reproduces that mismatch: the bid is built with DeclareBid itself.
    //
    //  Position (identical to the engine test R1/R2, transcribed not reconstructed): 4S by North,
    //  South is dummy, East and West defend and are genuinely hidden. Trick one was West 4C,
    //  North AC, East 8C, South 9C, so declarer is on lead for trick two with dummy face up.
    //
    //      declarer  AS KS QS JS TS AH 2H AD KD 5D 3C 2C     (AC played to trick one)
    //      dummy     3S 2S KH QH JH TH 9H 8H KC QC JC TC     (9C played to trick one)
    //
    //  The declaring side holds seven of the thirteen trumps, so TryTakeEm's draw block fires.
    //  Dummy is VOID in diamonds while declarer holds AD KD 5D, and dummy still has two trumps, so
    //  two diamond losers can be ruffed -- worth more than one more round of trumps. The expected
    //  answer is AD. Replacing dummy's diamond void with the bare 2D removes the ruffing asset and
    //  the answer must revert to the trump draw, AS: a singleton is deliberately not enough, which
    //  is what board 556 (QD singleton opposite JD85 with KD out) pinned.
    [TestClass]
    public class RuffPreservationApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";

        //  4S by North (seat 0); South (seat 2) is dummy; East and West defend.
        private static readonly int Contract4S = new DeclareBid(4, Suit.Spades);
        private const int DummyBid = -5;
        private const int DefendBid = 401;

        //  North's twelve remaining cards, and the twelve dummy holds in each of the two positions.
        private static readonly string[] DeclarerCards =
            { "AS", "KS", "QS", "JS", "TS", "AH", "2H", "AD", "KD", "5D", "3C", "2C" };
        private static readonly string[] DummyVoidInDiamonds =
            { "3S", "2S", "KH", "QH", "JH", "TH", "9H", "8H", "KC", "QC", "JC", "TC" };
        private static readonly string[] DummySingletonDiamond =
            { "3S", "2S", "KH", "QH", "JH", "9H", "8H", "2D", "KC", "QC", "JC", "TC" };

        //  Trick one, led by West (declarer's LHO) and won by North's AC.
        private const string TrickOneHistory = "34C0AC18C29C";
        private static readonly string[] TrickOne = { "4C", "AC", "8C", "9C" };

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
            ["seat"] = seat, ["bid"] = bid, ["bidHistory"] = new List<int> { bid },
            ["hand"] = hand, ["cardsTaken"] = taken, ["gameScore"] = 0, ["handScore"] = 0,
            ["folded"] = false, ["goodSuit"] = 0, ["playedCards"] = new List<object>(),
            ["voidSuits"] = new List<object>(),
        };

        //  Built the way the play service builds it: the acting seat first, the actor and the
        //  exposed dummy carrying real cards, both defenders uniform placeholders.
        private static Dictionary<string, object?> Request(string[] dummyCards)
        {
            var declarerHand = string.Concat(DeclarerCards);
            var players = new List<Dictionary<string, object?>>
            {
                Seat(0, Contract4S, declarerHand, string.Join("", TrickOne)),  //  North, declarer, on lead
                Seat(1, DefendBid, UnknownHand, ""),
                Seat(2, DummyBid, string.Concat(dummyCards), ""),
                Seat(3, DefendBid, UnknownHand, ""),
            };
            return new Dictionary<string, object?>
            {
                ["options"] = new Dictionary<string, object?> { ["variation"] = 1, ["bidding"] = 0 },
                ["trumpSuit"] = 3,
                ["player"] = players[0],
                ["players"] = players,
                ["legalCards"] = DeclarerCards.Select(Card).ToList(),
                ["trick"] = new List<object?>(),
                ["cardsPlayed"] = TrickOne.Select(Card).ToList(),
                ["cardsPlayedInOrder"] = TrickOneHistory,
                ["cardTakingTrick"] = null,
                ["isPartnerTakingTrick"] = false,
                ["trickTaker"] = null,
                ["cloudCard"] = null,
            };
        }

        private async Task<string> Ask(Dictionary<string, object?> request)
        {
            var response = await _client.PostAsync("/suggest-card",
                new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));
            var body = await response.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"expected 200, got {response.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            var rank = doc.RootElement.GetProperty("rank").GetInt32();
            var suit = doc.RootElement.GetProperty("suit").GetInt32();
            var name = (new[] { "", "", "2", "3", "4", "5", "6", "7", "8", "9", "T", "J", "Q", "K", "A" })[rank]
                     + new Dictionary<int, string> { { 1, "C" }, { 2, "D" }, { 3, "S" }, { 4, "H" } }[suit];

            var legal = ((List<Dictionary<string, object?>>)request["legalCards"]!)
                .Select(c => ((int)c["rank"]!, (int)c["suit"]!)).ToHashSet();
            Assert.IsTrue(legal.Contains((rank, suit)), $"{name} is not a card declarer holds");
            return name;
        }

        //  The rule firing, over the wire. This is the arm that reddens if GetDummyRuffSuit stops
        //  being consulted in TryTakeEm: with the rule removed the draw block is unopposed and the
        //  answer becomes AS, so the AreNotEqual below is the non-vacuity proof rather than
        //  decoration.
        [TestMethod]
        public async Task DummyVoidInASideSuit_LeadsTheRuffableSuitInsteadOfDrawingTrumps()
        {
            var card = await Ask(Request(DummyVoidInDiamonds));

            Assert.AreEqual("AD", card,
                "dummy is void in diamonds and still holds two trumps, so declarer must start " +
                $"cashing diamonds to ruff them in dummy; the API answered {card}");
            Assert.AreNotEqual("AS", card,
                "AS is the answer with the ruffing-value rule removed - if this fails the rule has " +
                "stopped reaching the wire, and if it fails on a build without the rule the test is " +
                "doing its job");
        }

        //  The negative arm: the same position with dummy's void replaced by the bare 2D must
        //  still draw trumps. This passes both with and without the rule, and that is the point --
        //  it pins the voids-only scope that board 556 demanded, so a future widening of the rule
        //  to singletons reddens here before it reddens the 556 canary.
        [TestMethod]
        public async Task DummySingletonInASideSuit_StillDrawsTrumps()
        {
            var card = await Ask(Request(DummySingletonDiamond));

            Assert.AreEqual("AS", card,
                "a singleton in dummy is not a ruffing asset, so the trump draw stands; " +
                $"the API answered {card}");
        }

        //  The two requests differ by exactly one dummy card, so a harness that failed to carry
        //  dummy's exposed hand would answer both identically. This is the arm that proves the
        //  distinguishing information actually crossed the wire.
        [TestMethod]
        public async Task TheVoidAndTheSingleton_AreAnsweredDifferently()
        {
            var voidAnswer = await Ask(Request(DummyVoidInDiamonds));
            var singletonAnswer = await Ask(Request(DummySingletonDiamond));

            Assert.AreNotEqual(voidAnswer, singletonAnswer,
                "dummy's diamond void changed nothing over the wire - either the request is not " +
                "carrying dummy's exposed hand or the rule is not being consulted");
        }

        //  Information-contract guards. These must hold on both builds, so a red above is
        //  attributable to the rule and not to a request that smuggles or hides information.
        [TestMethod]
        public void Request_Construction_ExposesTheDeclaringSide_AndConcealsBothDefenders()
        {
            var request = Request(DummyVoidInDiamonds);
            var json = JsonSerializer.Serialize(request);
            var players = (List<Dictionary<string, object?>>)request["players"]!;

            Assert.AreEqual(string.Concat(DeclarerCards), players[0]["hand"],
                "the actor must carry its own real cards");
            Assert.AreEqual(string.Concat(DummyVoidInDiamonds), players[2]["hand"],
                "dummy is face up and must be transmitted in full");
            Assert.AreEqual(UnknownHand, players[1]["hand"], "East is genuinely hidden");
            Assert.AreEqual(UnknownHand, players[3]["hand"], "West is genuinely hidden");
            Assert.IsFalse(json.Contains("QD"), "no concealed defender diamond may appear in the request");
            Assert.IsFalse(json.Contains("JD"), "no concealed defender diamond may appear in the request");
            Assert.AreEqual(3, request["trumpSuit"], "a spade contract must be transmitted as trumpSuit 3");
            Assert.AreEqual(Contract4S, players[0]["bid"],
                "declarer's bid must be the DeclareBid encoding of 4S (439), not a hand-written constant");
        }

        //  Determinism over the wire: the API builds a fresh BridgeBot per request.
        [TestMethod]
        public async Task SameRequest_IsAnsweredIdenticallyEveryTime()
        {
            var first = await Ask(Request(DummyVoidInDiamonds));
            for (var i = 0; i < 4; i++)
                Assert.AreEqual(first, await Ask(Request(DummyVoidInDiamonds)),
                    $"repeat {i + 2} of the same request returned a different card");
        }
    }
}
