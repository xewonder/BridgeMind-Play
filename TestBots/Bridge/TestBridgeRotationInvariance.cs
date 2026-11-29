using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  PERMANENT four-seat rotation-invariance guard for declarer play.
    //
    //  WHY THIS EXISTS
    //  The 2026-10-14 DD audit measured East/West notrump declarers as far weaker than North/South.
    //  That could have been (a) a seat-dependent defect in the engine, or (b) which CARDS each side
    //  happened to be dealt. Rotating a deal settles it, because bridge is rotation invariant: shift
    //  every hand one seat and shift dealer, declarer, dummy and the opening leader with it, and the
    //  logical position is unchanged. A correct engine must then choose the same cards, in the same
    //  order, for the declaring side.
    //
    //  MEASURED OUTCOME THIS PINS
    //  It does. All four rotations produce identical declaring-side decision sequences, and no
    //  absolute-seat branch exists anywhere under TricksterBots/Bots/Bridge. The seat gap is a
    //  deal-composition effect, NOT a seat defect, and this test keeps that claim true.
    //
    //  The assertions are RELATIONAL (rotation k must match rotation 0) rather than pinned to literal
    //  card names, so the guard documents the property without enshrining today's specific line.
    //  Board #220 supplies the deal verbatim; nothing here is reconstructed or substituted.
    [TestClass]
    public class TestBridgeRotationInvariance
    {
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U";

        //  #220 exactly as recorded: dealer East, declarer West, dummy East, opening lead North
        private const string BaseDeclarer = Board220.Declarer;
        private const string BaseDummy = Board220.Dummy;
        private const string BaseLeader = Board220.OpeningLeader;
        private const string BaseDealer = "East";

        private static string Shift(string seat, int k) => Board220.SeatAt(Board220.IndexOf(seat) + k);

        //  the next seat in turn order. This refuses an unknown seat instead of letting IndexOf
        //  return -1 and SeatAt(0) resolve it silently to North - the conflation that first broke
        //  this harness, when a CARD was passed where a SEAT was expected and the replay carried on
        //  with a plausible-looking but wrong order of play
        private static string NextSeat(string seat)
        {
            var index = Board220.IndexOf(seat);
            if (index < 0)
                throw new InvalidOperationException($"'{seat}' is not a seat; refusing to guess the next player");
            return Board220.SeatAt(index + 1);
        }

        //  under rotation the cards never move between hands - the hand sitting at `seat` simply
        //  belongs to seat+k - so a rotated deal is the original deal relabelled
        private static Dictionary<string, string[]> RotateDeal(int k) =>
            Board220.SeatOrder.ToDictionary(seat => Shift(seat, k), seat => Board220.Deal[seat]);

        private sealed class Line
        {
            public string Declarer;
            public int Tricks;
            public bool Completed;
            public List<string> Declaring = new List<string>();   // role:card, in play order
            public List<string> Other = new List<string>();
        }

        //  ONE replay, fully parameterised, autonomous: every seat asks the live BridgeBot, so each
        //  seat sees only the information the play service gives it. No solver is consulted here.
        //  `shiftLeader=false` exists solely for the negative control: it breaks the geometry while
        //  leaving every other input identical.
        private static Line Replay(int k, bool shiftLeader = true, string auctionShape = "fixture")
        {
            var deal = RotateDeal(k);
            var declarer = Shift(BaseDeclarer, k);
            var dummy = Shift(BaseDummy, k);
            var leader = shiftLeader ? Shift(BaseLeader, k) : BaseLeader;
            var dealer = Shift(BaseDealer, k);
            var declaringSeats = new[] { declarer, dummy };

            var held = Board220.SeatOrder.ToDictionary(s => s, s => deal[s].ToList());
            var taken = Board220.SeatOrder.ToDictionary(s => s, _ => "");
            var playedInOrder = new List<string>();
            var currentTrick = new List<string>();
            var currentTrickSeats = new List<string>();
            var currentLeader = leader;
            var trickLeader = leader;
            var bot = new BridgeBot(new BridgeOptions(), Suit.Unknown);
            var histories = Histories(declarer, dealer, auctionShape);
            var line = new Line { Declarer = declarer };

            while (line.Declaring.Count + line.Other.Count < 52)
            {
                var seat = currentTrickSeats.Count == 0
                    ? currentLeader
                    : NextSeat(currentTrickSeats[currentTrickSeats.Count - 1]);
                if (currentTrickSeats.Count == 0)
                    trickLeader = currentLeader;

                var state = StateFor(bot, seat, declarer, dummy, held, taken, currentTrick, playedInOrder, histories);
                var card = Notation(bot.SuggestNextCard(state));

                //  legality is checked here, not assumed: an illegal suggestion is a failure of the
                //  engine under test, and this file is where it would surface
                if (!LegalCards(held, currentTrick, seat).Contains(card))
                    throw new InvalidOperationException($"{seat} was offered illegal card {card}");

                held[seat].Remove(card);
                currentTrick.Add(card);
                currentTrickSeats.Add(seat);
                playedInOrder.Add($"{Board220.IndexOf(seat)}{card}");
                (declaringSeats.Contains(seat) ? line.Declaring : line.Other).Add(
                    $"{(seat == declarer ? "D" : seat == dummy ? "X" : seat[0])}:{card}");

                if (currentTrick.Count < 4)
                    continue;

                var winner = Board220.TrickWinner(trickLeader, currentTrick);
                taken[winner] += string.Join("", currentTrick);
                currentLeader = winner;
                currentTrick.Clear();
                currentTrickSeats.Clear();
            }

            line.Tricks = (taken[declarer].Length + taken[dummy].Length) / 8;
            line.Completed = Board220.SeatOrder.Sum(s => held[s].Count) == 0;
            return line;
        }

        //  the two auction representations the corrected audit compares.
        //  `prod` is what the play service really sends - one entry per seat
        //  (tricksterPlay.js:340), which makes BridgeBot.FindDealerSeat answer `dealer := declarer`
        //  for every board. `fixture` states the dealer the fixture declares, using Pass entries
        //  only: the declarer keeps the contract, and exactly `offset` of the remaining seats carry
        //  one extra Pass so the engine's own rule
        //      dealer = (4 + lastNonPassSeat - nMaxBids) % 4        (BridgeBot.cs:572)
        //  recovers it. No bid is ever invented - only the pass counts the rule actually consumes.
        private static Dictionary<string, List<int>> Histories(string declarer, string dealer, string shape)
        {
            var h = Board220.SeatOrder.ToDictionary(s => s, _ => new List<int> { BidBase.Pass });
            h[declarer] = new List<int> { Board220.ContractBid };
            if (shape != "fixture")
                return h;

            var offset = (4 + Board220.IndexOf(declarer) - Board220.IndexOf(dealer)) % 4;
            var others = Board220.SeatOrder.Where(s => s != declarer).ToList();
            for (var i = 0; i < offset; i++)
                h[others[i]] = new List<int> { BidBase.Pass, BidBase.Pass };
            return h;
        }

        private static List<string> LegalCards(Dictionary<string, List<string>> held, List<string> trick, string seat)
        {
            if (trick.Count == 0)
                return held[seat].ToList();
            var led = Board220.SuitOf(trick[0]);
            var following = held[seat].Where(c => Board220.SuitOf(c) == led).ToList();
            return following.Count > 0 ? following : held[seat].ToList();
        }

        //  same visibility contract as the play service: an actor always sees its own hand, dummy's
        //  hand is real once exposed, a seat on the declaring side also sees declarer's hand, and
        //  every other hand stays thirteen unknowns (26 characters, so CanSeeHand stays closed)
        private static SuggestCardState<BridgeOptions> StateFor(BridgeBot bot, string seat, string declarer,
            string dummy, Dictionary<string, List<string>> held, Dictionary<string, string> taken,
            List<string> currentTrick, List<string> playedInOrder, Dictionary<string, List<int>> histories)
        {
            var exposed = playedInOrder.Count >= 4 || currentTrick.Count > 0;
            var declaringSide = seat == declarer || seat == dummy;

            var players = Board220.SeatOrder.Select(lookedAt => new TestPlayer(
                bid: lookedAt == declarer ? Board220.ContractBid
                    : lookedAt == dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                hand: lookedAt == seat || (lookedAt == dummy && exposed) || (declaringSide && lookedAt == declarer)
                    ? string.Join("", held[lookedAt])
                    : UnknownHand,
                cardsTaken: taken[lookedAt],
                seat: Board220.IndexOf(lookedAt))
            {
                //  TestPlayer seeds BidHistory from the seat's own bid, and the Dummy/-5 and
                //  Defend/401 sentinels read as bids; the play service sends Pass for every
                //  non-declarer, so do that here rather than feed the auction garbage
                BidHistory = histories[lookedAt]
            }).OrderBy(p => (4 + p.Seat - Board220.IndexOf(seat)) % 4).ToList();

            return new TestCardState<BridgeOptions>(bot, players, string.Join("", currentTrick))
            {
                cardsPlayedInOrder = string.Join("", playedInOrder),
                trumpSuit = Suit.Unknown
            };
        }

        private static string Notation(Card card)
        {
            var rank = card.rank switch
            {
                Rank.Ten => "T", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A",
                _ => ((int)card.rank).ToString()
            };
            var suit = card.suit switch
            {
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Spades => "S", Suit.Hearts => "H",
                _ => $"?{card.suit}"
            };
            return $"{rank}{suit}";
        }

        //  ── the guard itself ────────────────────────────────────────────────────────────────
        [TestMethod]
        public void Board220_DeclaringSide_DecisionsAreInvariantUnderFourSeatRotation()
        {
            Assert.AreEqual(52, Board220.Deal.Values.SelectMany(v => v).Distinct().Count(),
                "the fixture must describe one complete 52-card deal for rotation to mean anything");

            var zero = Replay(0);
            Assert.IsTrue(zero.Completed, "the unrotated board must play out all fifty-two cards");
            Assert.AreEqual(26, zero.Declaring.Count,
                "the declaring side plays one card per trick, so 26 decisions - a guard over an empty " +
                "or truncated line would pass vacuously");
            Assert.AreEqual(26, zero.Other.Count, "and the defence plays the other twenty-six");

            for (var k = 1; k <= 3; k++)
            {
                var rotated = Replay(k);
                Assert.IsTrue(rotated.Completed, $"rotation {k} did not play out");
                Assert.AreNotEqual(zero.Declarer, rotated.Declarer,
                    $"rotation {k} must actually move the declarer, or nothing is being compared");

                CollectionAssert.AreEqual(zero.Declaring, rotated.Declaring,
                    $"rotation {k} is the same logical board with the declarer at " +
                    $"{rotated.Declarer} instead of {zero.Declarer}, so the declaring side must choose " +
                    $"the same cards in the same order.\n  k=0 : {string.Join(" ", zero.Declaring)}\n" +
                    $"  k={k}: {string.Join(" ", rotated.Declaring)}");
                Assert.AreEqual(zero.Tricks, rotated.Tricks,
                    $"rotation {k} declaring-side tricks: {rotated.Tricks} vs {zero.Tricks}");
            }
        }

        //  the corrected audit found the auction arm cannot reach the declaring side at all
        //  (every auction-derived helper is called only from defensive code). This pins that, so a
        //  future change that lets declarer play read the auction fails here rather than quietly
        //  moving the benchmark
        [TestMethod]
        public void Board220_DeclaringSide_ReadsNoAuctionInformation()
        {
            for (var k = 0; k < 4; k++)
            {
                var fixtureArm = Replay(k, auctionShape: "fixture");
                var prodArm = Replay(k, auctionShape: "prod");
                Assert.AreNotEqual(0, fixtureArm.Declaring.Count, "the line must be non-empty to compare");
                CollectionAssert.AreEqual(fixtureArm.Declaring, prodArm.Declaring,
                    $"rotation {k}: the two auction representations gave the declaring side different " +
                    "cards, so declarer play now depends on bid history and the audit's bidHistory " +
                    "fidelity is load-bearing for the declaring side as well as the defence");
            }
        }

        //  NEGATIVE CONTROL. A guard that cannot fail proves nothing, so this plants a broken
        //  geometry - the deal, declarer and dealer rotate but the opening leader does not - and
        //  requires the difference to be detected. If the plant were indistinguishable, the
        //  invariance assertion above would be vacuous rather than informative.
        [TestMethod]
        public void Board220_RotationGuard_CatchesAPlantedGeometryBreak()
        {
            var caught = new List<string>();
            for (var k = 1; k <= 3; k++)
            {
                var sound = Replay(k);
                var planted = Replay(k, shiftLeader: false);
                if (!planted.Declaring.SequenceEqual(sound.Declaring) || planted.Tricks != sound.Tricks)
                    caught.Add($"rotation {k}: {planted.Tricks} tricks vs {sound.Tricks}");
            }

            Assert.AreEqual(3, caught.Count,
                "the planted leader-not-rotated break must be detected at every rotation; detected at " +
                $"{caught.Count} of 3 ({string.Join("; ", caught)}) - anywhere it is missed the " +
                "invariance guard proves nothing");
        }
    }
}
