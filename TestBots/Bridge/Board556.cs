using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Deterministic replay fixture for tournament board #556 (game 556).
    //
    //  Every card below is transcribed verbatim from the game export
    //  bridgemind-board-556-game-556.json (recorded 2026-11-28, exportSchemaVersion 1).
    //  Nothing is reconstructed or substituted. The double-dummy checkpoints arrive as DATA in
    //  Board556Oracle.cs, produced offline by the same @bridge-tools/dd engine BridgeMind's review
    //  screen uses; this fixture references no solver.
    //
    //  The recorded game: West dealt, neither side vulnerable, auction Pass / 1S / 2C / 3S /
    //  Pass / Pass / Pass, so North declared 3S with South the dummy. The human was the
    //  declaring pair; the Trickster engine held East and West. The defence took three tricks
    //  (AD, QH, QS) and declarer took the remaining ten, i.e. 3S made with one overtrick.
    public static class Board556
    {
        public static readonly string[] SeatOrder = { "North", "East", "South", "West" };

        public const string Declarer = "North";
        public const string Dummy = "South";
        public const string OpeningLeader = "East";   //  LHO of the declarer
        public const string Contract = "3S";
        public const int Level = 3;
        public const int RequiredTricks = 9;          //  6 book + level 3

        //  the export's own play block: thirteen tricks, each led by RecordedLeaders[i]
        public static readonly string[] RecordedLeaders =
        {
            "East", "East", "North", "North", "South", "North", "South", "North", "South", "East", "South", "North", "South"
        };

        public static readonly string[][] RecordedTricks =
        {
            new[] { "AD", "2D", "6D", "4D" },
            new[] { "4H", "3H", "JH", "AH" },
            new[] { "KH", "TH", "5H", "2H" },
            new[] { "4C", "3C", "KC", "2C" },
            new[] { "JC", "6C", "3S", "5C" },
            new[] { "5D", "3D", "QD", "9D" },
            new[] { "7C", "8C", "9S", "TC" },
            new[] { "8D", "7D", "2S", "TD" },
            new[] { "6H", "9H", "8H", "QH" },
            new[] { "AC", "4S", "9C", "JD" },
            new[] { "7H", "TS", "KS", "QC" },
            new[] { "5S", "8S", "AS", "JS" },
            new[] { "6S", "QS", "7S", "KD" }
        };

        public static readonly Dictionary<string, string[]> Deal = new Dictionary<string, string[]>
        {
            { "North", new[] { "KS", "9S", "7S", "5S", "3S", "AH", "KH", "8H", "JD", "8D", "5D", "4D", "4C" } },
            { "East", new[] { "8S", "QH", "TH", "4H", "AD", "KD", "7D", "3D", "AC", "QC", "TC", "5C", "3C" } },
            { "South", new[] { "AS", "6S", "4S", "2S", "7H", "6H", "5H", "3H", "QD", "2D", "KC", "JC", "7C" } },
            { "West", new[] { "QS", "JS", "TS", "JH", "9H", "2H", "TD", "9D", "6D", "9C", "8C", "6C", "2C" } }
        };

        public static int IndexOf(string seat) => Array.IndexOf(SeatOrder, seat);
        public static string SeatAt(int i) => SeatOrder[((i % 4) + 4) % 4];
        public static string PartnerOf(string seat) => SeatAt(IndexOf(seat) + 2);
        public static string SuitOf(string card) => card.Substring(1);
        public static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        //  Trump-aware: spades are trumps on this board, which the NT-only helper in
        //  TestBridgeNtPlanner.cs deliberately does not model.
        public static string TrickWinner(string leader, IReadOnlyList<string> cards)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            var bestIsTrump = SuitOf(cards[0]) == "S";
            for (var i = 1; i < 4; i++)
            {
                var isTrump = SuitOf(cards[i]) == "S";
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    || (isTrump && !bestIsTrump)
                    || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return SeatAt(IndexOf(leader) + best);
        }
    }
}
