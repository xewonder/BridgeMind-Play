using System;
using System.Collections.Generic;
using System.Linq;
using Trickster.cloud;

namespace Trickster.Bots
{
    //  Conservative notrump suit-establishment planner.
    //
    //  WHY THIS EXISTS, AND WHY IT SAYS NO MOST OF THE TIME
    //  A first attempt (preserved at .qwen/tmp/b220/audit/REJECTED-PATCH-RECORD.md) developed any suit
    //  whose LENGTH alone covered the contract gap. Measured over 3,500 scenarios that cost 43 tricks on
    //  the double-dummy-defence arm, because length is not the same thing as cashable winners: the
    //  defenders keep their own top honours, take the lead repeatedly while we concede them, and our
    //  established cards then sit in a hand nobody can reach. Board #10 is the shape of that failure -
    //  nine diamonds combined, AKQ9 all in one defensive hand, one re-entry for a suit that needs four
    //  concessions - and it lost three tricks.
    //
    //  Each rule below closes one measured hole:
    //    netGain                 gain after the defenders' own top winners, not gross length  (board #10)
    //    concessions <= spare    the race we must not lose                                    (board #10)
    //    entry in the LONG hand  otherwise the established suit is stranded                   (board #10)
    //    never lead a sure winner  a concession must cost nothing we already owned            (board #3)
    //    short side leads         so the long hand keeps its entries                          (board #220)
    //
    //  It sees only what a real declaring pair sees - the two declaring hands and the cards already
    //  played. Nothing double-dummy, nothing from an opponent's hand. When the evidence falls short it
    //  returns null and today's play stands unchanged; the reject path is the default path.
    public partial class BridgeBot
    {
        private struct NtPlan
        {
            public Suit suit;
            public int netGain;
            public int concessions;
        }

        //  The card for `player` to lead, or null to leave the existing play exactly as it was.
        //  Which declaring seat is asking does not reach the plan: the only thing taken from the actor is
        //  its own legal cards, so declarer and dummy derive the same plan from the same position.
        private Card TryGetNtDevelopmentLead(PlayerBase player, PlayerBase partner,
            IReadOnlyList<Card> legalCards, IReadOnlyList<Card> cardsPlayed)
        {
            //  notrump only. Ducking is a technique in notrump and this plan is only about when to stop
            //  ducking; a suit contract is a different race entirely and is left untouched.
            if (trump != Suit.Unknown || options.variation == BridgeVariation.Mini)
                return null;

            var declarerBid = DeclareBid.Is(player.Bid) ? player.Bid : partner.Bid;
            if (!DeclareBid.Is(declarerBid))
                return null;

            var tricksTaken = player.CardsTaken.Length / 8 + partner.CardsTaken.Length / 8;
            var needed = 6 + new DeclareBid(declarerBid).level - tricksTaken;
            if (needed <= 0)
                return null;

            var leader = new Hand(player.Hand);
            var follower = new Hand(partner.Hand);
            var ourCards = leader.Concat(follower).ToList();
            var knownCards = cardsPlayed.Concat(ourCards).ToList();

            //  only develop while we are short. If the tricks already in hand make the contract, cashing
            //  them is right and no development may risk them.
            var sureBefore = ourCards.Count(c => IsCardHigh(c, knownCards));
            if (sureBefore >= needed)
                return null;

            //  tricks still to be played; `needed` is already net of tricksTaken, so the slack we may
            //  spend on concessions is measured against THIS, never against thirteen
            var remainingTricks = 13 - cardsPlayed.Count(IsOfValue) / 4;

            var plan = TryBuildNtPlan(leader, follower, ourCards, knownCards, needed, remainingTricks, legalCards);
            if (plan.suit == Suit.Unknown)
                return null;

            //  A running suit is CASHED from the top: it owes nothing, so the only thing to do with it
            //  is take the tricks while the lead is ours, and the hand that holds the length is the
            //  hand that should be playing it. A suit that still owes concessions is started with the
            //  cheapest card that is not already a winner, so beginning it never spends a trick we
            //  already owned. If this hand holds no winner in a running suit it simply returns null and
            //  the existing play stands, which is correct - partner is the hand that must run it.
            if (plan.concessions == 0)
                return legalCards
                    .Where(c => EffectiveSuit(c) == plan.suit && IsCardHigh(c, knownCards))
                    .OrderByDescending(RankSort)
                    .FirstOrDefault();

            return legalCards
                .Where(c => EffectiveSuit(c) == plan.suit && !IsCardHigh(c, knownCards))
                .OrderBy(RankSort)
                .FirstOrDefault();
        }

        //  Returns a plan whose suit is Unknown when nothing is safe enough to develop.
        private NtPlan TryBuildNtPlan(Hand leader, Hand follower, IReadOnlyList<Card> ourCards,
            IReadOnlyList<Card> knownCards, int needed, int remainingTricks, IReadOnlyList<Card> legalCards)
        {
            var best = new NtPlan { suit = Suit.Unknown, netGain = 0, concessions = 0 };

            foreach (var suit in SuitRank.stdSuits)
            {
                var leaderLength = leader.Count(c => EffectiveSuit(c) == suit);
                var followerLength = follower.Count(c => EffectiveSuit(c) == suit);
                var ourLength = leaderLength + followerLength;
                if (ourLength == 0)
                    continue;

                //  knownCards is played + both declaring hands, so what is left of the thirteen is
                //  exactly the cards still held by the defence
                var theirLength = 13 - knownCards.Count(c => EffectiveSuit(c) == suit);
                if (theirLength < 0)
                    continue;

                var lengthGain = ourLength - theirLength;
                if (lengthGain <= 0)
                    continue;

                //  gross length is not spendable: every unseen card above our highest rank in the suit
                //  sits with the defence and wins a trick there whatever we do. The ceiling comes from
                //  the same RankSort that produced ourTopRank, never a literal, so the two cannot drift
                //  apart if the rank base ever changes.
                var ourTopRank = ourCards.Where(c => EffectiveSuit(c) == suit).Max(RankSort);
                var topRankInSuit = RankSort(new Card(suit, Rank.Ace));
                var defenderTopWinners = 0;
                for (var rank = ourTopRank + 1; rank <= topRankInSuit; rank++)
                    if (!knownCards.Any(c => EffectiveSuit(c) == suit && RankSort(c) == rank))
                        defenderTopWinners++;

                var netGain = lengthGain - defenderTopWinners;

                //  netGain > 0 is the whole requirement here; deliberately NOT also
                //  `sureBefore + netGain >= needed`. That extra test demanded one suit close the entire
                //  remaining gap by itself, and since a seven-card fit in notrump yields netGain 1 or 2
                //  while a 1NT contract is short by three or four, the conjunction can essentially never
                //  hold. Measured over the 56-board tournament deck it declined 1275 of 1286 notrump
                //  positions and fired 0 times, i.e. the planner was dead code. Being short is already
                //  established by the caller, so any affordable positive gain beats cashing out and
                //  gaining nothing - and the race below, not this test, is what protects the hand.
                //  Restoring it was measured: +2 tricks and 0 contracts made, against +12 and +3 without.
                if (netGain <= 0)
                    continue;

                //  rounds we must hand over before the suit is good: their length, less the rounds our
                //  own winners in that suit take off them
                var ourWinnersInSuit = ourCards.Count(c => EffectiveSuit(c) == suit && IsCardHigh(c, knownCards));
                var concessions = theirLength - ourWinnersInSuit;
                if (concessions < 0)
                    concessions = 0;

                //  the race. `needed` is already net of tricksTaken, so the tricks we may give away are
                //  the ones still unplayed that are not ours - compared against REMAINING tricks, never
                //  against thirteen, or a mid-hand plan reads as affordable when it is not.
                //
                //  and the concessions are not the whole bill: while we hand over the lead those times,
                //  the defence cashes whatever is already good in the suits we are NOT developing. The
                //  rejected patch counted only its own concessions and lost board #10 by three tricks,
                //  where the defence simply runs five club tricks (we hold four clubs, they hold nine).
                if (concessions + DefenceWinnersElsewhere(ourCards, knownCards, suit) > remainingTricks - needed)
                    continue;

                //  the established winners must be reachable: the hand that is LONG in the suit has to
                //  win a trick in a DIFFERENT suit after the last concession, or they never get in
                var longHand = leaderLength > followerLength ? leader : follower;
                if (!longHand.Any(c => EffectiveSuit(c) != suit && IsCardHigh(c, knownCards)))
                    continue;

                //  WHO can develop it, decided inside the comparison rather than after it. The original
                //  picked the single best suit first and only then asked whether the leader was on the
                //  short side; when it was not, the whole plan was thrown away instead of falling back
                //  to the next suit. Measured, twelve suit candidates passed every safety gate above and
                //  not one produced a lead, because nine were killed here and the rest had nothing
                //  leadable. A suit this hand cannot start must drop out of the comparison, not abort it.
                //
                //  The short-side rule protects an ENTRY: while a suit still owes concessions the long
                //  hand must not be the one on lead, or it wins the trick too early and its established
                //  cards are stranded behind a hand it can never reach. That reason disappears at
                //  concessions == 0. A suit costing nothing is already running - nothing is given up,
                //  so there is no entry to preserve and no tempo to lose; refusing to play it from the
                //  long hand then strands the winners instead of protecting them. That was the whole of
                //  the board #54 loss: the plan kept developing a second suit while winners that cost
                //  nothing to collect were never collected, and a makeable contract went one down.
                //  Dropping the rule for that case recovers the eighth trick. Which exact node moved is
                //  not claimed - the board-wide requirement in TestBridgeNtBenchmark is what guards it.
                var running = concessions == 0;
                if (!running && leaderLength >= followerLength)
                    continue;
                if (!legalCards.Any(c => EffectiveSuit(c) == suit && (running || !IsCardHigh(c, knownCards))))
                    continue;

                if (netGain > best.netGain || (netGain == best.netGain && concessions < best.concessions))
                    best = new NtPlan { suit = suit, netGain = netGain, concessions = concessions };
            }

            return best;
        }

        //  What the defence can take in the three suits we are not touching, from visible cards only.
        //  Two different things, and the original summed a per-suit max() of them, which charged the
        //  same trick budget up to three times over:
        //    sumHonours   - every unseen rank above our highest in a suit. Forced losers: they win
        //                   whenever that suit is touched, in any of the three suits.
        //    maxOverflow  - the bare-length tricks beyond their honours in ONE suit. Length only runs if
        //                   the defence keeps leading that suit, and it can only be handed the lead long
        //                   enough to run ONE suit, so the largest single suit is charged and the others
        //  are not. Charging all three made the race unsatisfiable and the planner inert.
        //  Board #10 stays refused: nine clubs against our four, none covered above our ace, is an
        //  overflow of 5, and 5 plus the plan's own 4 concessions exceeds the 6 tricks we may lose -
        //  which is the outcome the recorded replay says is right.
        private int DefenceWinnersElsewhere(IReadOnlyList<Card> ourCards, IReadOnlyList<Card> knownCards, Suit developing)
        {
            var sumHonours = 0;
            var maxOverflow = 0;

            foreach (var suit in SuitRank.stdSuits)
            {
                if (suit == developing)
                    continue;

                var ourLength = ourCards.Count(c => EffectiveSuit(c) == suit);
                if (ourLength == 0)
                {
                    //  nothing of ours in the suit: they hold all of it and it all runs. Their honours
                    //  are part of that length, so the whole suit is charged once, here, and cannot also
                    //  contribute to maxOverflow.
                    sumHonours += 13 - knownCards.Count(c => EffectiveSuit(c) == suit);
                    continue;
                }

                var theirLength = 13 - knownCards.Count(c => EffectiveSuit(c) == suit);
                if (theirLength <= 0)
                    continue;

                var ourTopRank = ourCards.Where(c => EffectiveSuit(c) == suit).Max(RankSort);
                var topRankInSuit = RankSort(new Card(suit, Rank.Ace));
                var theirHonours = 0;
                for (var rank = ourTopRank + 1; rank <= topRankInSuit; rank++)
                    if (!knownCards.Any(c => EffectiveSuit(c) == suit && RankSort(c) == rank))
                        theirHonours++;

                sumHonours += theirHonours;
                maxOverflow = Math.Max(maxOverflow, Math.Max(0, theirLength - ourLength - theirHonours));
            }

            return sumHonours + maxOverflow;
        }
    }
}
