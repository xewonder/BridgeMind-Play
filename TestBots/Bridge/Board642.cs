using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Deterministic replay fixture for board #642 (game 642).
    //
    //  Every card below is transcribed verbatim from the game export
    //  bridgemind-board-642-game-642.json (recorded 2026-12-18, exportSchemaVersion 2).
    //  Nothing is reconstructed or substituted. No solver is referenced; each pinned card is
    //  justified by plain card logic in the test that uses it.
    //
    //  The recorded game: North dealt, E/W vulnerable, auction Pass / Pass / 2H / Pass / Pass /
    //  Pass, so South declared 2H with North the dummy. The human was South (declarer); the
    //  Trickster engine held East and West. The export records eleven tricks and then a verified
    //  South claim for the last two, so only eleven tricks are transcribed here. Declarer took
    //  eleven tricks, the defence two, i.e. 2H made with three overtricks. The defect this board
    //  pins is trick six: West, second hand with the entryless AD, ducked 6D and the ace died.
    public static class Board642
    {
        public static readonly string[] SeatOrder = { "North", "East", "South", "West" };

        public const string Declarer = "South";
        public const string Dummy = "North";
        public const string OpeningLeader = "West";   //  LHO of the declarer
        public const string Contract = "2H";
        public const int Level = 2;
        public const int RequiredTricks = 8;          //  6 book + level 2
        public const string TrumpLetter = "H";        //  hearts

        //  the export's own play block: eleven tricks (the last two were claimed), each led by
        //  RecordedLeaders[i]
        public static readonly string[] RecordedLeaders =
        {
            "West", "North", "South", "South", "North", "South", "North", "East", "South", "South", "East"
        };

        public static readonly string[][] RecordedTricks =
        {
            new[] { "QS", "AS", "3S", "JS" },
            new[] { "3C", "4C", "AC", "5C" },
            new[] { "KC", "6C", "7C", "TC" },
            new[] { "3H", "2H", "AH", "7H" },
            new[] { "JH", "QH", "KH", "4D" },
            new[] { "3D", "6D", "QD", "JD" },
            new[] { "2D", "9H", "KD", "7D" },
            new[] { "7S", "4H", "KS", "2S" },
            new[] { "TH", "9D", "5D", "4S" },
            new[] { "2C", "9C", "8C", "QC" },
            new[] { "5S", "5H", "TD", "6S" }
        };

        public static readonly Dictionary<string, string[]> Deal = new Dictionary<string, string[]>
        {
            { "North", new[] { "AS", "9S", "6S", "2S", "AH", "JH", "QD", "8D", "5D", "2D", "8C", "7C", "3C" } },
            { "East", new[] { "TS", "8S", "7S", "5S", "4S", "3S", "QH", "9H", "7H", "JD", "QC", "TC", "4C" } },
            { "South", new[] { "JS", "KH", "TH", "8H", "6H", "5H", "4H", "3H", "KD", "3D", "AC", "KC", "2C" } },
            { "West", new[] { "KS", "QS", "2H", "AD", "TD", "9D", "7D", "6D", "4D", "JC", "9C", "6C", "5C" } }
        };

        public static int IndexOf(string seat) => Array.IndexOf(SeatOrder, seat);
        public static string SeatAt(int i) => SeatOrder[((i % 4) + 4) % 4];
        public static string PartnerOf(string seat) => SeatAt(IndexOf(seat) + 2);
        public static string SuitOf(string card) => card.Substring(1);
        public static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        //  trump-aware: hearts are trumps on this board
        public static string TrickWinner(string leader, IReadOnlyList<string> cards)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            var bestIsTrump = SuitOf(cards[0]) == TrumpLetter;
            for (var i = 1; i < 4; i++)
            {
                var isTrump = SuitOf(cards[i]) == TrumpLetter;
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    || (isTrump && !bestIsTrump)
                    || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return SeatAt(IndexOf(leader) + best);
        }
    }
}
