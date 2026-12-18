using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Deterministic replay fixture for board #641 (game 641).
    //
    //  Every card below is transcribed verbatim from the game export
    //  bridgemind-board-641-game-641.json (recorded 2026-12-18, exportSchemaVersion 2).
    //  Nothing is reconstructed or substituted. No solver is referenced; each pinned card is
    //  justified by plain card logic in the test that uses it.
    //
    //  The recorded game: East dealt, E/W vulnerable, auction 1H / Pass / 1NT / 2C / 2H / 3C /
    //  Pass / Pass / Pass, so North declared 3C with South the dummy. The human was South (dummy);
    //  the Trickster engine held East and West. Declarer took nine tricks, the defence four, i.e.
    //  3C just made. The defect this board pins is trick six: East on lead, holding a seven-card
    //  heart suit headed AH QH JH that it bid twice, led the unbid 5S instead of attacking hearts.
    public static class Board641
    {
        public static readonly string[] SeatOrder = { "North", "East", "South", "West" };

        public const string Declarer = "North";
        public const string Dummy = "South";
        public const string OpeningLeader = "East";   //  LHO of the declarer
        public const string Contract = "3C";
        public const int Level = 3;
        public const int RequiredTricks = 9;          //  6 book + level 3
        public const string TrumpLetter = "C";        //  clubs

        //  the export's own play block: thirteen tricks, each led by RecordedLeaders[i]
        public static readonly string[] RecordedLeaders =
        {
            "East", "North", "North", "West", "East", "East", "North", "South", "South", "North", "West", "North", "North"
        };

        public static readonly string[][] RecordedTricks =
        {
            new[] { "2D", "QD", "KD", "AD" },
            new[] { "JD", "6D", "3D", "7D" },
            new[] { "8H", "3H", "4H", "TH" },
            new[] { "9D", "4D", "6C", "5D" },
            new[] { "AS", "3S", "4S", "2S" },
            new[] { "5S", "6S", "TS", "KS" },
            new[] { "KH", "5H", "9C", "2H" },
            new[] { "QS", "JS", "7H", "9S" },
            new[] { "8S", "2C", "4C", "6H" },
            new[] { "5C", "9H", "QC", "AC" },
            new[] { "3C", "TC", "JH", "8D" },
            new[] { "JC", "QH", "TD", "7C" },
            new[] { "KC", "AH", "7S", "8C" }
        };

        public static readonly Dictionary<string, string[]> Deal = new Dictionary<string, string[]>
        {
            { "North", new[] { "KS", "2S", "KH", "8H", "7H", "AD", "JD", "4D", "KC", "JC", "TC", "5C", "4C" } },
            { "East", new[] { "AS", "9S", "5S", "AH", "QH", "JH", "9H", "6H", "5H", "3H", "6D", "2D", "6C" } },
            { "South", new[] { "QS", "8S", "7S", "6S", "3S", "4H", "QD", "TD", "8D", "5D", "3D", "QC", "9C" } },
            { "West", new[] { "JS", "TS", "4S", "TH", "2H", "KD", "9D", "7D", "AC", "8C", "7C", "3C", "2C" } }
        };

        public static int IndexOf(string seat) => Array.IndexOf(SeatOrder, seat);
        public static string SeatAt(int i) => SeatOrder[((i % 4) + 4) % 4];
        public static string PartnerOf(string seat) => SeatAt(IndexOf(seat) + 2);
        public static string SuitOf(string card) => card.Substring(1);
        public static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        //  trump-aware: clubs are trumps on this board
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
