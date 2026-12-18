using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Deterministic replay fixture for board #640 (game 640).
    //
    //  Every card below is transcribed verbatim from the game export
    //  bridgemind-board-640-game-640.json (recorded 2026-12-18, exportSchemaVersion 2).
    //  Nothing is reconstructed or substituted. No solver is referenced; each pinned card is
    //  justified by plain card logic in the test that uses it.
    //
    //  The recorded game: North dealt, both vulnerable, auction 1H / 1S / 1NT / Pass / Pass / Pass,
    //  so South declared 1NT with North the dummy. The human was South (declarer); the Trickster
    //  engine held East and West. The defence took four tricks and declarer nine, i.e. 1NT made
    //  with two overtricks. The defect this board pins is trick ten: East on lead failed to cash
    //  the established QS TS and led partner's JD instead.
    public static class Board640
    {
        public static readonly string[] SeatOrder = { "North", "East", "South", "West" };

        public const string Declarer = "South";
        public const string Dummy = "North";
        public const string OpeningLeader = "West";   //  LHO of the declarer
        public const string Contract = "1NT";
        public const int Level = 1;
        public const int RequiredTricks = 7;          //  6 book + level 1
        public const string TrumpLetter = "N";        //  notrump

        //  the export's own play block: thirteen tricks, each led by RecordedLeaders[i]
        public static readonly string[] RecordedLeaders =
        {
            "West", "North", "South", "South", "North", "North", "South", "North", "East", "East", "West", "North", "West"
        };

        public static readonly string[][] RecordedTricks =
        {
            new[] { "5D", "KD", "8D", "2D" },
            new[] { "3C", "2C", "AC", "5C" },
            new[] { "KC", "8C", "TC", "6C" },
            new[] { "4C", "4D", "JC", "7C" },
            new[] { "QC", "9C", "3S", "7D" },
            new[] { "5S", "2S", "JS", "4S" },
            new[] { "6S", "8S", "AS", "7S" },
            new[] { "2H", "QH", "6H", "3H" },
            new[] { "KS", "9S", "TD", "4H" },
            new[] { "JD", "QD", "AD", "5H" },
            new[] { "8H", "JH", "TS", "7H" },
            new[] { "KH", "QS", "3D", "AH" },
            new[] { "9H", "TH", "9D", "6D" }
        };

        public static readonly Dictionary<string, string[]> Deal = new Dictionary<string, string[]>
        {
            { "North", new[] { "AS", "5S", "KH", "JH", "TH", "5H", "4H", "2H", "KD", "QC", "JC", "TC", "3C" } },
            { "East", new[] { "KS", "QS", "TS", "7S", "2S", "QH", "JD", "9D", "8D", "9C", "7C", "6C", "2C" } },
            { "South", new[] { "JS", "9S", "6S", "3S", "7H", "6H", "QD", "6D", "3D", "2D", "AC", "KC", "4C" } },
            { "West", new[] { "8S", "4S", "AH", "9H", "8H", "3H", "AD", "TD", "7D", "5D", "4D", "8C", "5C" } }
        };

        public static int IndexOf(string seat) => Array.IndexOf(SeatOrder, seat);
        public static string SeatAt(int i) => SeatOrder[((i % 4) + 4) % 4];
        public static string PartnerOf(string seat) => SeatAt(IndexOf(seat) + 2);
        public static string SuitOf(string card) => card.Substring(1);
        public static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        //  notrump on this board: the highest card of the led suit wins
        public static string TrickWinner(string leader, IReadOnlyList<string> cards)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            for (var i = 1; i < 4; i++)
                if (SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    best = i;
            return SeatAt(IndexOf(leader) + best);
        }
    }
}
