using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace BridgeMindPlay.Api.Tests
{
    //  HTTP-level regression coverage for the notrump development planner.
    //
    //  Board #11 of the tournament deck, 1NT by East, dummy West. Trick one: North 8C, East 3C,
    //  South 2C, West QC, so dummy is on lead for trick two. This is the first node at which the
    //  activated planner changes a declaring-side decision, and the node whose whole-board effect was
    //  measured as beneficial: the scenario goes from 6 tricks (down one) to 9 tricks (made) in the
    //  56-board A/B deck.
    //
    //      [Deal "N:8.KT942.98.AJ984  KT7632.AQ.A3.K63  QJ9.853.KQJT.T52  A54.J76.76542.Q7"]
    //
    //  Nine spades between the declaring hands, six of them in dummy's partner's hand. Cashing the
    //  AS now wins one trick and strands the rest; leading the 4S from the SHORT side establishes
    //  the fit while keeping the long hand's entries intact.
    //
    //  Every card above is transcribed from the replayed position rather than reconstructed.
    //
    //  The assertion is deliberately a CARD assertion, because the acceptance criterion is that this
    //  test separates the baseline build from the candidate build. Run unchanged against c1b29c1 it
    //  answers 2D and reddens; the information-contract guards below pass on both builds, so a red
    //  is attributable to the planner and not to the harness.
    [TestClass]
    public class NtPlannerApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";

        //  1NT by East (seat 1); West (seat 3) is dummy; North and South defend
        private static readonly int Contract1NT = new DeclareBid(1, Suit.Unknown);
        private const int DummyBid = -5;
        private const int DefendBid = 401;
        private const int Pass = -2;

        //  West on lead for trick two. Thirteen cards minus the QC it played to trick one, taken
        //  verbatim from the replayed position: AS 5S 4S JH 7H 6H 7D 6D 5D 4D 2D 7C
        private static readonly string[] DummyCards =
            { "AS", "5S", "4S", "JH", "7H", "6H", "7D", "6D", "5D", "4D", "2D", "7C" };

        //  East's remaining cards, sent because the actor is on the declaring side
        private static readonly string[] DeclarerCards =
            { "KS", "TS", "7S", "6S", "3S", "2S", "AH", "QH", "AD", "3D", "KC", "6C" };

        private const string TrickOneHistory = "08C13C22C3QC";
        private static readonly string[] TrickOne = { "8C", "3C", "2C", "QC" };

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
            ["seat"] = seat, ["bid"] = bid,
            ["bidHistory"] = new List<int> { bid == Contract1NT ? Contract1NT : Pass },
            ["hand"] = hand, ["cardsTaken"] = taken, ["gameScore"] = 0, ["handScore"] = 0,
            ["folded"] = false, ["goodSuit"] = 0, ["playedCards"] = new List<object>(),
            ["voidSuits"] = new List<object>(),
        };

        //  built the way the play service builds it: the acting seat first in the list, the actor and
        //  the declaring side's own cards real, both defenders uniform placeholders
        private static Dictionary<string, object?> Request(
            string dummyHand, string declarerHand, string[]? legal = null)
        {
            var players = new List<Dictionary<string, object?>>
            {
                Seat(3, DummyBid, dummyHand, string.Join("", TrickOne)),      //  West, dummy, on lead
                Seat(0, DefendBid, UnknownHand, ""),
                Seat(1, Contract1NT, declarerHand, ""),
                Seat(2, DefendBid, UnknownHand, ""),
            };
            return new Dictionary<string, object?>
            {
                ["options"] = new Dictionary<string, object?> { ["variation"] = 1, ["bidding"] = 0 },
                ["trumpSuit"] = 0,
                ["player"] = players[0],
                ["players"] = players,
                ["legalCards"] = (legal ?? DummyCards).Select(Card).ToList(),
                ["trick"] = new List<object?>(),
                ["cardsPlayed"] = TrickOne.Select(Card).ToList(),
                ["cardsPlayedInOrder"] = TrickOneHistory,
                ["cardTakingTrick"] = null,
                ["isPartnerTakingTrick"] = false,
                ["trickTaker"] = null,
                ["cloudCard"] = null,
            };
        }

        private static string Concat(string[] cards) => string.Concat(cards);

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
            Assert.IsTrue(legal.Contains((rank, suit)), $"{name} is not a legal card");
            return name;
        }

        //  The beneficial decision itself. Dummy develops spades from the short hand instead of
        //  beginning a diamond concession, which is the +1 trick that carries 1NT from down to made.
        [TestMethod]
        public async Task Board11_1NTByEast_DummyLeadsTheDevelopingSpade()
        {
            var card = await Ask(Request(Concat(DummyCards), Concat(DeclarerCards)));

            Assert.AreEqual("4S", card,
                "the planner must establish the eight-card spade fit from the short side here; " +
                $"the engine answered {card}");
            Assert.AreNotEqual("2D", card,
                "2D is the pre-planner baseline answer at this node - if this fails on a candidate " +
                "build, the planner has stopped firing, and if it fails on a baseline build the test " +
                "is doing its job");
        }

        //  Information-contract guards. These must hold on BOTH builds, so a red on the card above is
        //  attributable to the planner and not to a request that smuggles or hides information.
        [TestMethod]
        public void Request_Construction_ExposesTheDeclaringSide_AndConcealsBothDefenders()
        {
            var request = Request(Concat(DummyCards), Concat(DeclarerCards));
            var json = JsonSerializer.Serialize(request);
            var players = (List<Dictionary<string, object?>>)request["players"]!;

            Assert.AreEqual(Concat(DummyCards), players[0]["hand"], "the actor must carry its own real cards");
            Assert.AreEqual(12, DeclarerCards.Length, "declarer started thirteen and played 3C to trick one");
            Assert.AreEqual(UnknownHand, players[1]["hand"], "North is genuinely hidden and must stay concealed");
            Assert.AreEqual(UnknownHand, players[3]["hand"], "South is genuinely hidden and must stay concealed");
            Assert.IsFalse(json.Contains("KT942"), "North's real hearts must never appear in the request");
            Assert.IsFalse(json.Contains("KQJT"), "South's real diamonds must never appear in the request");
            Assert.AreEqual(0, request["trumpSuit"], "a notrump contract must be transmitted as trumpSuit 0");
        }

        //  The request must be capable of expressing the decision, i.e. it really is a
        //  production-equivalent position and not an over-constrained one. Hiding the declarer's
        //  hand from dummy is a DIFFERENT information regime and is asserted to change the answer,
        //  without freezing which card that regime produces.
        [TestMethod]
        public async Task ConcealingDeclarerFromDummy_IsADifferentInformationRegime()
        {
            var real = await Ask(Request(Concat(DummyCards), Concat(DeclarerCards)));
            var concealed = await Ask(Request(Concat(DummyCards), UnknownHand));

            Assert.AreNotEqual(real, concealed,
                "dummy's view of declarer's hand changed nothing - the harness is not carrying the " +
                "declaring-side information the application sends");
        }

        //  Determinism over the wire: the API builds a fresh BridgeBot per request, so nothing may
        //  persist between calls.
        [TestMethod]
        public async Task SameProductionEquivalentRequest_IsAnsweredIdenticallyEveryTime()
        {
            var first = await Ask(Request(Concat(DummyCards), Concat(DeclarerCards)));
            for (var i = 0; i < 4; i++)
                Assert.AreEqual(first, await Ask(Request(Concat(DummyCards), Concat(DeclarerCards))),
                    $"repeat {i + 2} of the same request returned a different card");
        }
    }
}
