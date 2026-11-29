using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Deterministic replay harness for tournament board #220 (game 220).
    //
    //  Every card below is transcribed verbatim from the game export
    //  bridgemind-board-220-game-220.json; nothing is reconstructed or substituted.
    //  The replay itself uses NO solver: the double-dummy checkpoints arrive as data in
    //  Board220Oracle.cs, produced offline by the @bridge-tools/dd engine BridgeMind's
    //  review screen already uses, and cross-checked against the fixture at run time.
    public static class Board220
    {
        public static readonly string[] SeatOrder = { "North", "East", "South", "West" };

        //  dealer East, vulnerability N/S, contract 2NT by West with East the dummy
        public const string Declarer = "West";
        public const string Dummy = "East";
        public const string OpeningLeader = "North";
        public const string Contract = "2NT";
        public const int RequiredTricks = 8;     // 6 book + level 2

        //  the export's own result block, transcribed verbatim
        public static class Recorded
        {
            public const int DeclarerTricks = 7;
            public const int DefenderTricks = 6;
            public const int RequiredTricks = 8;
            public const int OverTricks = 0;
            public const int UnderTricks = 1;
            public const int Score = -50;
        }

        public static int ContractBid => new DeclareBid(2, Suit.Unknown);

        public static readonly Dictionary<string, string[]> Deal = new Dictionary<string, string[]>
        {
            { "North", new[] { "JS", "8S", "7S", "4S", "2S", "TH", "7H", "2H", "TD", "5D", "3D", "QC", "3C" } },
            { "East", new[] { "AS", "6S", "3S", "8H", "AD", "7D", "6D", "4D", "AC", "TC", "7C", "6C", "4C" } },
            { "South", new[] { "TS", "5S", "KH", "JH", "9H", "3H", "KD", "QD", "JD", "2D", "KC", "JC", "2C" } },
            { "West", new[] { "KS", "QS", "9S", "AH", "QH", "6H", "5H", "4H", "9D", "8D", "9C", "8C", "5C" } }
        };

        //  the recorded play, trick by trick, each entry led by RecordedLeaders[i]
        public static readonly string[] RecordedLeaders =
        {
            "North", "West", "East", "West", "East", "West", "East",
            "South", "South", "South", "South", "South", "South"
        };

        public static readonly string[][] RecordedTricks =
        {
            new[] { "4S", "3S", "TS", "QS" },
            new[] { "5C", "3C", "AC", "2C" },
            new[] { "6S", "5S", "KS", "2S" },
            new[] { "8D", "3D", "AD", "2D" },
            new[] { "8H", "JH", "AH", "2H" },
            new[] { "9S", "7S", "AS", "3H" },
            new[] { "4C", "KC", "8C", "QC" },
            new[] { "JC", "9C", "7H", "6C" },
            new[] { "KD", "9D", "5D", "4D" },
            new[] { "QD", "4H", "TD", "6D" },
            new[] { "JD", "5H", "TH", "7D" },
            new[] { "KH", "6H", "8S", "7C" },
            new[] { "9H", "QH", "JS", "TC" }
        };

        //  the recorded actor per seat, straight from the export's plays
        public static string ActorOf(string seat) => seat == "South" ? "human" : "trickster";

        public static string SeatAt(int index) => SeatOrder[((index % 4) + 4) % 4];

        public static int IndexOf(string seat) => Array.IndexOf(SeatOrder, seat);

        public static string PartnerOf(string seat) => SeatAt(IndexOf(seat) + 2);

        public static int Rank(string card) => "23456789TJQKA".IndexOf(card[0]);

        public static char SuitOf(string card) => card[1];

        public static bool IsEastWest(string seat) => seat == "East" || seat == "West";

        //  no trump: the highest card of the led suit wins; `cards` is in play order
        public static string TrickWinner(string leader, IReadOnlyList<string> cards)
        {
            if (cards.Count != 4)
                throw new ArgumentException($"a trick needs four cards, got {cards.Count}");

            var led = SuitOf(cards[0]);
            var best = 0;
            for (var i = 1; i < 4; ++i)
                if (SuitOf(cards[i]) == led && Rank(cards[i]) > Rank(cards[best]))
                    best = i;

            return SeatAt(IndexOf(leader) + best);
        }
    }

    //  One board, advanced card by card. Carries only what the play service carries:
    //  each seat's remaining cards, the cards it has taken, and the trick in play.
    public sealed class Replay
    {
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U";

        private readonly Dictionary<string, List<string>> held = new Dictionary<string, List<string>>();
        private readonly Dictionary<string, string> cardsTaken = new Dictionary<string, string>();
        private readonly List<string> playedInOrder = new List<string>();

        public Replay()
        {
            foreach (var seat in Board220.SeatOrder)
            {
                held[seat] = Board220.Deal[seat].ToList();
                cardsTaken[seat] = "";
            }
        }

        public string Leader { get; private set; } = Board220.OpeningLeader;

        public List<string> CurrentTrick { get; } = new List<string>();

        public List<string> CurrentTrickSeats { get; } = new List<string>();

        public int TricksCompleted { get; private set; }

        public bool IsComplete => TricksCompleted == 13;

        public string Turn
        {
            get
            {
                if (IsComplete)
                    return null;
                return CurrentTrickSeats.Count == 0
                    ? Leader
                    : Board220.SeatAt(Board220.IndexOf(CurrentTrickSeats[CurrentTrickSeats.Count - 1]) + 1);
            }
        }

        //  tricks taken by a partnership; each taken trick stores four two-character cards
        public int TricksWonBy(string seat) =>
            (cardsTaken[seat].Length + cardsTaken[Board220.PartnerOf(seat)].Length) / 8;

        public IReadOnlyList<string> HeldCards(string seat) => held[seat];

        public IReadOnlyList<string> LegalCards(string seat)
        {
            if (CurrentTrick.Count == 0)
                return held[seat].ToList();

            var led = Board220.SuitOf(CurrentTrick[0]);
            var following = held[seat].Where(c => Board220.SuitOf(c) == led).ToList();
            return following.Count > 0 ? following : held[seat].ToList();
        }

        //  records `card` for `seat`; returns the trick's winner once the trick is full
        public string Play(string seat, string card)
        {
            if (IsComplete)
                throw new InvalidOperationException("the board is already finished");
            if (seat != Turn)
                throw new InvalidOperationException($"not {seat}'s turn to play ({Turn} is)");
            if (!held[seat].Contains(card))
                throw new InvalidOperationException($"{seat} does not hold {card}");

            if (CurrentTrick.Count > 0)
            {
                var led = Board220.SuitOf(CurrentTrick[0]);
                if (Board220.SuitOf(card) != led && held[seat].Any(c => Board220.SuitOf(c) == led))
                    throw new InvalidOperationException($"{seat} revoked with {card} while holding {led}");
            }

            held[seat].Remove(card);
            CurrentTrick.Add(card);
            CurrentTrickSeats.Add(seat);
            playedInOrder.Add($"{Board220.IndexOf(seat)}{card}");

            if (CurrentTrick.Count < 4)
                return null;

            var winner = Board220.TrickWinner(Leader, CurrentTrick);
            cardsTaken[winner] += string.Join("", CurrentTrick);
            Leader = winner;
            CurrentTrick.Clear();
            CurrentTrickSeats.Clear();
            TricksCompleted++;
            return winner;
        }

        //  Same hidden information the play service receives: an actor always sees its own
        //  hand, dummy's hand is real once exposed, and a seat on the DECLARER side also sees
        //  declarer's hand; every other hand stays thirteen unknowns.
        public SuggestCardState<BridgeOptions> StateFor(IBaseBot bot, string seat, Suit trump)
        {
            var exposed = TricksCompleted > 0 || CurrentTrick.Count > 0;
            var declaringSide = seat == Board220.Declarer || seat == Board220.Dummy;

            var players = Board220.SeatOrder.Select(seatToLookAt => new TestPlayer(
                seatToLookAt == Board220.Declarer ? Board220.ContractBid
                    : seatToLookAt == Board220.Dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                seatToLookAt == seat
                    || (seatToLookAt == Board220.Dummy && exposed)
                    || (declaringSide && seatToLookAt == Board220.Declarer)
                    ? string.Join("", held[seatToLookAt])
                    : UnknownHand,
                0,
                0,
                cardsTaken[seatToLookAt],
                Board220.IndexOf(seatToLookAt))).ToList();

            //  TestPlayer seeds BidHistory from the seat's own bid, which for dummy and the
            //  defenders is Dummy/-5 and Defend/401; the play service sends Pass/-2 for every
            //  non-declarer. Left as seeded, the defensive auction interpretation reads those
            //  sentinels as bids and dereferences a null.
            foreach (var entry in players)
                entry.BidHistory = new List<int> { entry.Seat == Board220.IndexOf(Board220.Declarer) ? Board220.ContractBid : BidBase.Pass };

            //  TestCardState treats the first entry as the player being asked
            var ordered = players.OrderBy(p => (4 + p.Seat - Board220.IndexOf(seat)) % 4).ToList();

            return new TestCardState<BridgeOptions>(bot, ordered, string.Join("", CurrentTrick)) {
                cardsPlayedInOrder = string.Join("", playedInOrder),
                trumpSuit = trump
            };
        }
    }
}
