using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace BridgeMindPlay.Api.Tests
{
    //  HTTP-level regression coverage for the running-suit branch of the notrump planner.
    //
    //  POSITION - board #4 of the committed deck, 1NT by North, dummy South on lead for trick four.
    //      [Deal "N:Q984.K86.T984.K4  T75.T742.A63.AJ7  AK62.AJ.KJ.Q9863  J3.Q953.Q752.T52"]
    //      trick 1: West 3H, North 6H, East 7H, South JH   -> South wins
    //      trick 2: South 2S, West 3S, North QS, East 5S   -> North wins
    //      trick 3: North 4S, East 7S, South KS, West JS   -> South wins
    //  Every value was read out of the deterministic replay's own node record, including the
    //  seat-tagged history, so the request describes the board rather than a reconstruction of it.
    //
    //  WHY THIS NODE. Ten cards remain in each declaring hand and spades are already established
    //  with NOTHING left to concede: declarer holds QS over the defenders' remaining spade, dummy
    //  holds AS 6S. A suit that costs nothing should be cashed from the hand that holds it, which is
    //  what the running-suit branch adds. Phase 1 could not see this - its short-side rule blocked
    //  the long hand from leading its own established suit.
    //
    //      PHASE 1 (2fc73b8) answers something else here.  PHASE 2 answers AS.
    //
    //  Run this same file against 2fc73b8 and the card assertion reddens while the information-
    //  contract guards stay green, which is what makes the red attributable to the planner.
    [TestClass]
    public class NtRunningSuitApiTests
    {
        private static WebApplication _app = null!;
        private static HttpClient _client = null!;

        //  thirteen unplayable placeholders, the form the application uses for a concealed hand
        private static readonly string UnknownHand = string.Concat(Enumerable.Repeat("0U", 13));

        //  seat indices follow the deck's own ordering: North 0, East 1, South 2, West 3
        private const int North = 0, East = 1, South = 2, West = 3;
        private static readonly int Contract1NT = new DeclareBid(1, Suit.Unknown);
        private const int DummyBid = -5;
        private const int DefendBid = 401;
        private const int Pass = -2;

        private static readonly string[] DummyCards =   //  South, on lead
            { "AS", "6S", "AH", "KD", "JD", "QC", "9C", "8C", "6C", "3C" };
        private static readonly string[] DeclarerCards = //  North
            { "9S", "8S", "KH", "8H", "TD", "9D", "8D", "4D", "KC", "4C" };
        private static readonly string[] Played =
        {
            "3H", "6H", "7H", "JH",   //  trick 1, South wins
            "2S", "3S", "QS", "5S",   //  trick 2, North wins
            "4S", "7S", "KS", "JS"    //  trick 3, South wins
        };
        private const string History = "33H06H17H2JH22S33S0QS15S04S17S2KS3JS";

        //  the defenders' real holdings, known only because the deck is fixed - used to PROVE they
        //  are absent from the request, never sent
        private static readonly string[] ConcealedMarkerStrings =
            { "T75", "T742", "A63", "AJ7", "J3", "Q953", "Q752", "T52" };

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
            ["rank"] = token[0] switch
            {
                'A' => 14, 'K' => 13, 'Q' => 12, 'J' => 11, 'T' => 10, _ => token[0] - '0'
            },
            ["suit"] = token[1] switch { 'C' => 1, 'D' => 2, 'S' => 3, 'H' => 4, _ => 0 },
        };

        private static Dictionary<string, object?> Seat(int seat, int bid, string hand, string taken) => new()
        {
            ["seat"] = seat, ["bid"] = bid,
            ["bidHistory"] = new List<int> { bid == Contract1NT ? bid : Pass },
            ["hand"] = hand, ["cardsTaken"] = taken,
            ["gameScore"] = 0, ["handScore"] = 0, ["folded"] = false, ["goodSuit"] = 0,
            ["playedCards"] = new List<object>(), ["voidSuits"] = new List<object>(),
        };

        //  built the way the play service builds it: acting seat first, its own cards real, the
        //  declarer's cards real because the actor is dummy on the declaring side, both defenders
        //  uniform placeholders
        private static Dictionary<string, object?> Request(string dummyHand, string declarerHand)
        {
            var players = new List<Dictionary<string, object?>>
            {
                Seat(South, DummyBid, dummyHand, "3H6H7HJH4S7SKSJS"),   //  actor, two tricks taken
                Seat(North, Contract1NT, declarerHand, "2S3SQS5S"),     //  declarer, one trick taken
                Seat(East, DefendBid, UnknownHand, ""),
                Seat(West, DefendBid, UnknownHand, ""),
            };
            return new Dictionary<string, object?>
            {
                ["options"] = new Dictionary<string, object?> { ["variation"] = 1, ["bidding"] = 0 },
                ["trumpSuit"] = 0,
                ["player"] = players[0],
                ["players"] = players,
                ["legalCards"] = DummyCards.Select(Card).ToList(),
                ["trick"] = new List<object?>(),
                ["cardsPlayed"] = Played.Select(Card).ToList(),
                ["cardsPlayedInOrder"] = History,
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
            var name = new Dictionary<int, string>
            {
                { 2, "2" }, { 3, "3" }, { 4, "4" }, { 5, "5" }, { 6, "6" }, { 7, "7" }, { 8, "8" },
                { 9, "9" }, { 10, "T" }, { 11, "J" }, { 12, "Q" }, { 13, "K" }, { 14, "A" }
            }[rank] + new Dictionary<int, string> { { 1, "C" }, { 2, "D" }, { 3, "S" }, { 4, "H" } }[suit];

            var legal = ((List<Dictionary<string, object?>>)request["legalCards"]!)
                .Select(c => ((int)c["rank"]!, (int)c["suit"]!)).ToHashSet();
            Assert.IsTrue(legal.Contains((rank, suit)), $"{name} is not among the offered legal cards");
            return name;
        }

        //  The firing decision itself: dummy cashes its established spade honour rather than doing
        //  anything that spends the suit's entry or concedes a trick elsewhere.
        [TestMethod]
        public async Task Board4_1NTByNorth_DummyCashesItsEstablishedSpade()
        {
            var card = await Ask(Request(Concat(DummyCards), Concat(DeclarerCards)));

            Assert.AreEqual("AS", card,
                "spades are established with nothing left to concede, so the hand holding the length " +
                $"cashes them; the engine answered {card}. On 2fc73b8 this assertion reddens - that is " +
                "the point of the test");
        }

        //  Contract guards. These hold on BOTH builds, so a red on the card above cannot be blamed on
        //  a request that hid public information or smuggled hidden information.
        [TestMethod]
        public void Request_Construction_ExposesDummyAndDeclarer_AndConcealsBothDefenders()
        {
            var request = Request(Concat(DummyCards), Concat(DeclarerCards));
            var json = JsonSerializer.Serialize(request);
            var players = (List<Dictionary<string, object?>>)request["players"]!;

            Assert.AreEqual(Concat(DummyCards), players[0]["hand"], "the acting dummy carries its own real cards");
            Assert.AreEqual(Concat(DeclarerCards), players[1]["hand"], "declarer is visible to the declaring side");
            Assert.AreEqual(UnknownHand, players[2]["hand"], "East is genuinely hidden");
            Assert.AreEqual(UnknownHand, players[3]["hand"], "West is genuinely hidden");
            foreach (var marker in ConcealedMarkerStrings)
                Assert.IsFalse(json.Contains(marker), $"defender holding {marker} leaked into the request");

            Assert.AreEqual(0, request["trumpSuit"], "notrump must be transmitted as trumpSuit 0");
            Assert.AreEqual(12, ((List<Dictionary<string, object?>>)request["cardsPlayed"]!).Count, "twelve cards are down");
            //  one seat digit plus a two-character card per played card: twelve cards, thirty-six chars
            Assert.AreEqual(Played.Length * 3, ((string)request["cardsPlayedInOrder"]!).Length,
                "seat digit plus two characters per trick");
            Assert.AreEqual(10, DummyCards.Length, "ten cards remain in dummy");
            Assert.AreEqual(0, ((string)players[0]["cardsTaken"]!).Length % 8, "cardsTaken must be whole tricks");
            Assert.AreEqual(0, ((string)players[1]["cardsTaken"]!).Length % 8, "cardsTaken must be whole tricks");
            //  eight characters per trick taken: dummy won two, declarer won one
            Assert.AreEqual(16, ((string)players[0]["cardsTaken"]!).Length, "dummy took two tricks");
            Assert.AreEqual(8, ((string)players[1]["cardsTaken"]!).Length, "declarer took one trick");
        }

        //  The two declaring-side regimes must differ in what they TRANSMIT. Whether the decision
        //  itself moves is a separate question, and at this node it does not: the running-suit branch
        //  keys on dummy's own established length, so hiding declarer's cards leaves the answer alone.
        //  That is asserted as a legality fact rather than dressed up as a differential, and the
        //  dependency that DOES exist - the defenders' concealed cards - is covered in-process by
        //  TestBridgeNtPlanner, because over HTTP a hidden seat cannot carry content at all.
        [TestMethod]
        public async Task DeclarerVisibility_RegimesDifferInPayload_AndBothStayLegal()
        {
            var exposed = Request(Concat(DummyCards), Concat(DeclarerCards));
            var hidden = Request(Concat(DummyCards), UnknownHand);
            Assert.AreNotEqual(JsonSerializer.Serialize(exposed), JsonSerializer.Serialize(hidden),
                "the two regimes transmit the same bytes, so they are not two regimes");

            var real = await Ask(exposed);
            var concealed = await Ask(hidden);

            //  deliberately no assertion on WHICH card: this guard must hold on every build so that a
            //  red on the card test above is attributable to the planner and not to the harness
            Assert.IsTrue(DummyCards.Contains(real), $"exposed-declarer answer {real} is not a card dummy holds");
            Assert.IsTrue(DummyCards.Contains(concealed),
                $"concealed-declarer answer {concealed} is not a card dummy holds");
        }

        //  The API builds a fresh BridgeBot per request, so nothing may persist between calls.
        [TestMethod]
        public async Task SameRequest_IsAnsweredIdenticallyEveryTime()
        {
            var first = await Ask(Request(Concat(DummyCards), Concat(DeclarerCards)));
            for (var i = 0; i < 4; i++)
                Assert.AreEqual(first, await Ask(Request(Concat(DummyCards), Concat(DeclarerCards))),
                    $"repeat {i + 2} of the same request returned a different card");
        }
    }
}
