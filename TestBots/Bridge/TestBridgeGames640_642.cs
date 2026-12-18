using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots
{
    //  Guards for the three defensive rules added for the recorded games 640 / 641 / 642
    //  (TricksterBots/Bots/Bridge/BridgeBot.cs):
    //    640  SuggestDefensiveLeadAfterFirstTrick  - cash established winners on lead when the
    //         contract is already dead (more tricks needed to set than remain), not only when they set.
    //    641  SuggestDefensiveLeadInSuit           - after trick one, attack our own six-plus card suit
    //         headed by two top honours instead of falling through to an unbid suit.
    //    642  TryCashEntrylessBossInLedSuit        - second hand, cash a master winner in the led suit
    //         when it is our only winner (no re-entry) and dummy must follow, instead of ducking it to die.
    //
    //  WHY THESE POSITIONS ARE REAL
    //  Every deal and every played card is transcribed VERBATIM from the three game exports
    //  (bridgemind-board-64{0,1,2}-game-64{0,1,2}.json, recorded 2026-12-18, exportSchemaVersion 2)
    //  through the Board640 / Board641 / Board642 fixtures. Nothing is an invented deal; a made-up
    //  position would prove the rule on a board that never occurs, and FixturesAreWellFormed refuses a
    //  malformed one.
    //
    //  NO SOLVER IS QUOTED
    //  DDS cannot run on this host, so each pinned card is justified by plain card logic, not a
    //  double-dummy number: established winners with every higher card gone (640), a long strong suit
    //  the defender bid (641), and an entryless master winner (642).
    //
    //  HOW THE SENTINELS WORK
    //  Every assertion is on the card the engine RETURNS, never on an internal call. Technique guards
    //  are asserted first and the firing assertion LAST, because a guard on its own passes just as
    //  happily if the new rule is dead code. Each firing assertion fails on the pre-fix build (640 led
    //  JD, 641 led 5S, 642 ducked 6D), so it doubles as the sentinel that the rule is live. The
    //  ExistingTechnique test re-pins the untouched sibling rules and discards on board 556 so a widening
    //  that leaks out of the three shapes is caught.
    [TestClass]
    public class TestBridgeGames640_642
    {
        private const string UnknownHand = "0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U0U";
        private static readonly string[] Seats = { "North", "East", "South", "West" };

        private static int IndexOf(string seat) => Array.IndexOf(Seats, seat);
        private static string At(int i) => Seats[((i % 4) + 4) % 4];
        private static string SuitOf(string card) => card.Substring(1);
        private static int RankOf(string card) => "23456789TJQKA".IndexOf(card[0], StringComparison.Ordinal);

        [TestInitialize]
        public void FixturesAreWellFormed()
        {
            foreach (var deal in new[] { Board640.Deal, Board641.Deal, Board642.Deal })
            {
                Assert.AreEqual(4, deal.Count, "four seats");
                foreach (var h in deal.Values)
                    Assert.AreEqual(13, h.Length, $"thirteen cards per hand, got {string.Join(" ", h)}");
                Assert.AreEqual(52, deal.Values.Sum(h => h.Length), "fifty-two cards in a deal");
                Assert.AreEqual(52, deal.Values.SelectMany(h => h).Distinct().Count(),
                    "no card may appear twice in a deal");
            }
        }

        private sealed class Position
        {
            public Dictionary<string, List<string>> Held;
            public Dictionary<string, string> Taken;
            public List<KeyValuePair<string, string>> Played;
            public string NextLeader;
        }

        private static Suit TrumpOf(string s) => s switch
        {
            "C" => Suit.Clubs, "D" => Suit.Diamonds, "H" => Suit.Hearts, "S" => Suit.Spades,
            _ => Suit.Unknown
        };

        //  replay completed tricks, trump-aware, to reach the start of the next trick
        private static Position Through(string openingLeader, Dictionary<string, string[]> deal,
            List<string[]> tricks, string trump)
        {
            var held = deal.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            var taken = Seats.ToDictionary(s => s, _ => "");
            var played = new List<KeyValuePair<string, string>>();
            var leader = openingLeader;

            foreach (var trick in tricks)
            {
                Assert.AreEqual(4, trick.Length, "a completed trick has four cards");
                var order = Enumerable.Range(0, 4).Select(j => At(IndexOf(leader) + j)).ToList();
                for (var j = 0; j < 4; j++)
                {
                    if (!held[order[j]].Remove(trick[j]))
                        throw new InvalidOperationException($"{order[j]} never held {trick[j]} in trick {string.Join(" ", trick)}");
                    played.Add(new KeyValuePair<string, string>(order[j], trick[j]));
                }
                leader = At(IndexOf(order[0]) + TrickWinnerIndex(trick, trump));
                taken[leader] += string.Join("", trick);
            }
            return new Position { Held = held, Taken = taken, Played = played, NextLeader = leader };
        }

        private static int TrickWinnerIndex(IReadOnlyList<string> cards, string trump)
        {
            var led = SuitOf(cards[0]);
            var best = 0;
            var bestIsTrump = led == trump;
            for (var i = 1; i < 4; i++)
            {
                var isTrump = SuitOf(cards[i]) == trump;
                var beats = (!isTrump && !bestIsTrump && SuitOf(cards[i]) == led && RankOf(cards[i]) > RankOf(cards[best]))
                    || (isTrump && !bestIsTrump)
                    || (isTrump && bestIsTrump && RankOf(cards[i]) > RankOf(cards[best]));
                if (beats) { best = i; bestIsTrump = isTrump; }
            }
            return best;
        }

        //  Ask the engine what one seat plays. `inTrick` is the current trick so far, in play order from
        //  the leader; those cards are taken out of every hand first. Mirrors TestBridgeDefensivePlay.Ask.
        private static string Ask(Position pos, string askSeat, string declarer, int level, string trump,
            params string[] inTrick)
        {
            var dummy = At(IndexOf(declarer) + 2);
            var expected = At(IndexOf(pos.NextLeader) + inTrick.Length);
            if (askSeat != expected)
                throw new InvalidOperationException(
                    $"{askSeat} cannot play card number {inTrick.Length + 1} of a trick led by {pos.NextLeader}; that seat is {expected}");

            var held = pos.Held.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            var flat = pos.Played.ToList();
            for (var j = 0; j < inTrick.Length; j++)
            {
                var playedBy = At(IndexOf(pos.NextLeader) + j);
                if (!held[playedBy].Remove(inTrick[j]))
                    throw new InvalidOperationException($"{playedBy} never held {inTrick[j]}");
                flat.Add(new KeyValuePair<string, string>(playedBy, inTrick[j]));
            }

            var bot = new BridgeBot(new BridgeOptions(), TrumpOf(trump));
            var declaring = new[] { declarer, dummy };
            var exposed = flat.Count >= 4;   //  dummy is face up once the opening lead has been made

            var players = Seats.Select(lookedAt => new TestPlayer(
                bid: lookedAt == declarer ? new DeclareBid(level, TrumpOf(trump))
                    : lookedAt == dummy ? BidBase.Dummy
                    : BridgeBid.Defend,
                hand: lookedAt == askSeat || (declaring.Contains(lookedAt) && exposed)
                    ? string.Join("", held[lookedAt])
                    : UnknownHand,
                cardsTaken: pos.Taken[lookedAt],
                seat: IndexOf(lookedAt))
            {
                BidHistory = new List<int>
                    { lookedAt == declarer ? new DeclareBid(level, TrumpOf(trump)) : BidBase.Pass }
            }).OrderBy(p => (4 + p.Seat - IndexOf(askSeat)) % 4).ToList();

            var state = new TestCardState<BridgeOptions>(bot, players, string.Join("", inTrick))
            {
                cardsPlayedInOrder = string.Join("", flat.Select(p => $"{IndexOf(p.Key)}{p.Value}")),
                trumpSuit = TrumpOf(trump)
            };

            var card = bot.SuggestNextCard(state);
            Assert.IsNotNull(card, $"the engine returned no card for {askSeat}");
            var notation = Notation(card);

            var legal = inTrick.Length == 0
                ? held[askSeat]
                : held[askSeat].Any(c => SuitOf(c) == SuitOf(inTrick[0]))
                    ? held[askSeat].Where(c => SuitOf(c) == SuitOf(inTrick[0])).ToList()
                    : held[askSeat].ToList();
            Assert.IsTrue(legal.Contains(notation),
                $"{askSeat} was answered {notation}, which is not legal in this position (legal: {string.Join(" ", legal)})");
            return notation;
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
                Suit.Clubs => "C", Suit.Diamonds => "D", Suit.Hearts => "H", Suit.Spades => "S",
                _ => $"?{card.suit}"
            };
            return $"{rank}{suit}";
        }

        //  ── 640: a dead contract still banks its established winners ─────────────────────────────
        //  Game 640 trick ten, 1NT by South. East on lead holds QS TS JD 9D; AS KS JS are all gone, so
        //  QS and TS are established. Five tricks are needed to set but only four remain, so the old
        //  "must be enough to set" gate fell through to partner's JD and stranded both spade winners.
        //  Cashing them banks two tricks the defence otherwise loses.
        [TestMethod]
        public void Game640_DeadContract_CashesEstablishedSpadeWinners()
        {
            var pos = Through(Board640.OpeningLeader, Board640.Deal,
                Board640.RecordedTricks.Take(9).ToList(), Board640.TrumpLetter);
            Assert.AreEqual("East", pos.NextLeader, "East won trick nine with the KS and leads ten");
            CollectionAssert.AreEqual(new List<string> { "9D", "JD", "QS", "TS" },
                pos.Held["East"].OrderBy(c => c).ToList(), "East's four remaining cards");
            foreach (var gone in new[] { "AS", "KS", "JS" })
                Assert.IsTrue(pos.Played.Any(p => p.Value == gone), $"{gone} is already played, so QS/TS are established");

            var card = Ask(pos, "East", Board640.Declarer, Board640.Level, Board640.TrumpLetter);

            Assert.AreEqual("QS", card,
                "the contract is dead (five needed to set, four remain), so the established spade winners " +
                "are cashed on lead instead of being stranded; the pre-fix build led partner's JD");
            Assert.AreNotEqual("JD", card, "the card the patch replaced, named so a silent revert is visible");
        }

        //  ── 641: attack our own long strong bid suit, not an unbid suit ──────────────────────────
        //  Game 641 trick six, 3C by North. East on lead holds 9S 5S AH QH JH 9H 6H 5H - a six-card heart
        //  suit headed AH QH JH that it opened 1H and rebid 2H. The old code fell through to the unbid
        //  spades and led 5S, never attacking the long heart suit.
        [TestMethod]
        public void Game641_OwnLongStrongSuit_IsLed()
        {
            var pos = Through(Board641.OpeningLeader, Board641.Deal,
                Board641.RecordedTricks.Take(5).ToList(), Board641.TrumpLetter);
            Assert.AreEqual("East", pos.NextLeader, "East won trick five with the AS and leads six");
            var hearts = pos.Held["East"].Where(c => SuitOf(c) == "H").ToList();
            Assert.AreEqual(6, hearts.Count, "East still holds six hearts");
            foreach (var top in new[] { "AH", "QH", "JH" })
                Assert.IsTrue(hearts.Contains(top), $"East holds {top}");

            var card = Ask(pos, "East", Board641.Declarer, Board641.Level, Board641.TrumpLetter);

            Assert.AreEqual("H", SuitOf(card),
                "a six-card suit headed by two top honours is attacked on lead, not the unbid spades; " +
                "the pre-fix build led 5S");
            Assert.AreEqual("AH", card, "the top of the long strong suit is led");
            Assert.AreNotEqual("5S", card, "the card the patch replaced, named so a silent revert is visible");
        }

        //  ── 642: an entryless master winner is cashed, not ducked to die ─────────────────────────
        //  Game 642 trick six, 2H by South. Declarer leads the 3D, West second hand holds AD TD 9D 7D 6D
        //  (4D discarded trick five) and dummy North plays after West with QD 8D 5D 2D. West's only winner
        //  is the AD - no re-entry in any other suit - so ducking lets dummy's QD win and the ace dies.
        [TestMethod]
        public void Game642_EntrylessBoss_IsCashedSecondHand()
        {
            var pos = Through(Board642.OpeningLeader, Board642.Deal,
                Board642.RecordedTricks.Take(5).ToList(), Board642.TrumpLetter);
            Assert.AreEqual("South", pos.NextLeader, "declarer's KH won trick five and leads six");
            CollectionAssert.AreEqual(new List<string> { "6D", "7D", "9D", "AD", "TD" },
                pos.Held["West"].Where(c => SuitOf(c) == "D").OrderBy(c => c).ToList(),
                "West's five diamonds, the led suit");
            Assert.IsTrue(pos.Held["North"].Any(c => SuitOf(c) == "D"), "dummy still holds diamonds and must follow");

            var card = Ask(pos, "West", Board642.Declarer, Board642.Level, Board642.TrumpLetter, "3D");

            Assert.AreEqual("AD", card,
                "the AD is West's only winner and has no re-entry, so it is cashed now rather than ducked " +
                "to die under dummy's QD; the pre-fix build played 6D");
            Assert.AreNotEqual("6D", card, "the card the patch replaced, named so a silent revert is visible");
        }

        //  ── scope + neighbouring technique: the three shapes must not widen ──────────────────────
        //  Re-pins the untouched sibling rules and discards on board 556, and the six-card floor of the
        //  own-long-suit rule, so a later widening that leaks out of the three recorded shapes is caught.
        [TestMethod]
        public void ExistingTechnique_AndScope_AreUnchanged()
        {
            //  the cheap-dummy-trick sibling still fires (game 556 trick four): only AC is sufficient.
            var four = Through(Board556.OpeningLeader, Board556.Deal,
                Board556.RecordedTricks.Take(3).ToList(), "S");
            Assert.AreEqual("AC", Ask(four, "East", Board556.Declarer, 3, "S", "4C"),
                "sentinel: the pre-existing second-seat rule is live in this build");

            //  the cheapest-sufficient winner still spends the king, not the ace (game 556 trick six).
            var six = Through(Board556.OpeningLeader, Board556.Deal,
                Board556.RecordedTricks.Take(5).ToList(), "S");
            Assert.AreEqual("KD", Ask(six, "East", Board556.Declarer, 3, "S", "5D"),
                "sentinel: the sibling rule's cheapest-sufficient answer is unchanged");

            //  a five-card suit must NOT trigger the own-long-suit lead (game 556 trick two, East's
            //  AC QC TC 5C 3C): the DD-neutral switch to 4H stands, proving the six-card floor.
            var two = Through(Board556.OpeningLeader, Board556.Deal,
                Board556.RecordedTricks.Take(1).ToList(), "S");
            Assert.AreEqual("4H", Ask(two, "East", Board556.Declarer, 3, "S"),
                "a mere five-card holding is below the own-long-suit floor; the neutral switch is not 'fixed'");

            //  a side-suit discard is still decided by SuggestDefensiveDiscard (game 556 trick eleven).
            var eleven = Through(Board556.OpeningLeader, Board556.Deal,
                Board556.RecordedTricks.Take(10).ToList(), "S");
            Assert.AreEqual("QC", Ask(eleven, "East", Board556.Declarer, 3, "S", "7H", "TS", "KS"),
                "the established discard path is untouched by the entryless-boss rule");
        }
    }
}
