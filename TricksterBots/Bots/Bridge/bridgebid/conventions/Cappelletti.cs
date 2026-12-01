using System.Linq;
using Trickster.cloud;

namespace Trickster.Bots
{
    /// <summary>
    /// Interpretation of the Cappelletti defence to an opponent's 1NT opening.
    ///
    /// TWO DISTINCT TREATMENTS, never interchangeable.  Standard Cappelletti shows the one-suited
    /// hand with 2C and both majors with 2D; MODIFIED Cappelletti swaps exactly those two
    /// denominations so the one-suited hand can be described one step lower and its relay ask is
    /// cheaper.  Every other call (the penalty double, 2H/2S as a major plus a minor, 2NT as both
    /// minors) is the same in both.
    ///
    /// Reading a Modified auction with the standard mapping is not a small error: it inverts which
    /// suit partner has promised, so an opening lead would be directed INTO the denomination the
    /// overcall actually denies.  The variant therefore travels on
    /// <see cref="BridgeBiddingConfiguration.Cappelletti"/> and every dispatch below keys on the
    /// ROLE a call plays, not on the denomination it happens to be bid in.
    ///
    /// The authoritative treatment is BridgeBidder/Conventions/Cappelletti.cs in BridgeMind-Bidding;
    /// the ranges here mirror its documented summary.  The standard path is deliberately left
    /// structurally untouched so that existing assertions over standard Cappelletti keep passing.
    /// </summary>
    internal class Cappelletti
    {
        public static bool Interpret(InterpretedBid bid)
        {
            var modified = bid.Options.Configuration.UsesModifiedCappelletti;

            if (IsCappelletti(bid))
            {
                InterpretOvercall(bid, modified);
                return true;
            }

            if (bid.BidPhase == BidPhase.Advance
                && bid.History[bid.Index - 2].BidConvention == BidConvention.Cappelletti
                && Uncontested(bid, bid.Index - 2))
            {
                InterpretAdvance(bid.History[bid.Index - 2], bid, modified);
                return true;
            }

            if (bid.Index >= 4
                && bid.History[bid.Index - 4].BidConvention == BidConvention.Cappelletti
                && Uncontested(bid, bid.Index - 4))
            {
                InterpretRebid(bid.History[bid.Index - 4], bid.History[bid.Index - 2], bid, modified);
                return true;
            }

            if (bid.Index >= 6
                && bid.History[bid.Index - 6].BidConvention == BidConvention.Cappelletti
                && bid.History[bid.Index - 4].BidConvention == BidConvention.AskingForMinor
                && Uncontested(bid, bid.Index - 6))
                return InterpretAdvanceRebid(bid.History[bid.Index - 6], bid);

            //  ── THE FUNDAMENTAL CONTESTED POSITIONS (added with the Bidding pin at 9aaa17d) ──────
            //
            //  OLD (at 5421cbc): these seats were published GAPS, so Play deliberately claimed
            //  nothing and the arm `AnAdvanceAfterARedoubleOfOurPenaltyDoubleIsNotReadAsAWeakRunOut`
            //  asserted the silence.  NEW (owner order 2026-12-01, implemented in the engine at
            //  9aaa17d): they are fundamentals the pair is taken to have agreed, and the engine
            //  PUBLISHES a promise at each of them, so Play must publish the same one - otherwise
            //  the tutor tells the leader "partner promised 5+ clubs" while the lead engine leads
            //  away from them.  The two branches below mirror `AdvanceOverTheirRedouble` and
            //  `InterferenceLadder` (BridgeBidder/Conventions/Cappelletti.cs); every number quoted
            //  here is the engine's own range, not a paraphrase.
            //
            //  (a) 1NT-(X)-(XX)-<our call>: the artificial rungs are OFF and the defensive
            //  run-or-leave-it agreement governs.  Detected on the redouble itself, which is the
            //  only thing that makes this position different from the uncontested run-out the
            //  `AdvanceDouble` rung table already covers.
            if (bid.Index >= 3
                && bid.History[bid.Index - 1].bid == BridgeBid.Redouble
                && bid.History[bid.Index - 2].BidConvention == BidConvention.Cappelletti
                && bid.History[bid.Index - 2].bid == BridgeBid.Double)
            {
                InterpretOverTheirRedouble(bid);
                return true;
            }

            //  (b) their interference over one of our convention calls, in either direction (the
            //  advancer answering it, or the overcaller's rebid with their interference in the
            //  chain).  Reached only when the seat's own convention call is in the history and the
            //  call immediately before this seat was theirs, i.e. exactly the engine's `Uncontested`
            //  being false at a seat this family reaches.
            if (bid.Index >= 2 && bid.History[bid.Index - 1].bid != BidBase.Pass)
            {
                var overcall = ConventionCallOf(bid);
                if (overcall != null && InterpretInterferenceLadder(overcall, bid, modified))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// The Cappelletti call this seat is answering or rebidding, i.e. the most recent call by
        /// this seat's side that the interpreter tagged as the family's, at the offset the engine
        /// probes (<c>index-2</c> for the advancer, <c>index-4</c> for the overcaller's rebid).
        /// Null when this seat's agreement is not the family's, so the caller falls through to the
        /// generic ladder exactly as it did before this branch existed.
        /// </summary>
        private static InterpretedBid ConventionCallOf(InterpretedBid bid)
        {
            foreach (var offset in new[] { 2, 4 })
            {
                if (bid.Index - offset < 0) continue;
                var prior = bid.History[bid.Index - offset];
                if (prior.BidConvention == BidConvention.Cappelletti) return prior;
            }

            return null;
        }

        /// <summary>
        /// <c>1NT-(X)-(XX)-P / -2C / -2NT / -X</c>.  Mirrors <c>AdvanceOverTheirRedouble</c>: pass is
        /// to play (they chose to redouble, and so may we), a new suit at the 2-level is the natural
        /// weak run-out promising five, 2NT is both minors, and a double is values for penalty.
        /// No artificial meaning is forced here, and the rungs that would answer an ask are exactly
        /// what their redouble removed, so no ask is registered.
        /// </summary>
        private static void InterpretOverTheirRedouble(InterpretedBid bid)
        {
            if (bid.bid == BidBase.Pass)
            {
                //  1NT-(X)-(XX)-P
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Min = 5;
                bid.Description = "To play; 5+ points";
                return;
            }

            if (bid.bid == BridgeBid.Double)
            {
                //  1NT-(X)-(XX)-X - values, we still want to defend
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Min = 15;
                bid.Description = "Values for penalty";
                return;
            }

            if (!bid.bidIsDeclare)
                return;

            if (bid.declareBid.level > 2)
                return;

            if (bid.declareBid.suit == Suit.Unknown)
            {
                //  1NT-(X)-(XX)-2NT - both minors, run-out
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Max = 4;
                bid.IsBalanced = false;
                bid.HandShape[Suit.Clubs].Min = 4;
                bid.HandShape[Suit.Diamonds].Min = 4;
                bid.Description = "Both minors, run-out";
                return;
            }

            //  1NT-(X)-(XX)-2C/2D/2H/2S - the natural run-out, five cards and weak.
            bid.BidPointType = BidPointType.Hcp;
            bid.Points.Max = 9;
            bid.HandShape[bid.declareBid.suit].Min = 5;
            bid.Description = $"Weak hand; 5+ {bid.declareBid.suit}";
        }

        /// <summary>
        /// The fundamental interference ladder, in both directions.  Mirrors
        /// <c>InterferenceLadder</c>: their call does not delete the agreement, so a new suit stays
        /// natural and non-forcing, 2NT becomes the natural competitive invitation instead of the
        /// artificial ask, a double of their suit is TAKEOUT of the unbid suits (shortness in theirs)
        /// and never a values double, and redouble over their double is the 10+ announcement.  The
        /// pass deliberately publishes nothing: the engine's own rung is "no fit and nothing to
        /// describe now", which is the absence of a promise, not the uncontested one.
        /// </summary>
        private static bool InterpretInterferenceLadder(InterpretedBid overcall, InterpretedBid bid, bool modified)
        {
            //  Which denomination they named, if any.  A double names none, which is what lets the
            //  uncontested ask keep its meaning (engine: UncontestedAsk when TheirSuit is null).
            var theirSuit = bid.History[bid.Index - 1].bidIsDeclare
                ? bid.History[bid.Index - 1].declareBid.suit
                : (Suit?)null;
            var doubled = bid.History[bid.Index - 1].bid == BridgeBid.Double;

            //  The ladder's pass is "no fit and nothing to describe now" - the ABSENCE of a promise -
            //  so this interpreter publishes nothing for it and leaves the call to the generic path,
            //  which is what the engine's own annotation agrees with.
            if (bid.bid == BidBase.Pass)
                return false;

            //  The ladder answers interference over one of the ARTIFICIAL rungs.  When the family call
            //  in this auction was our penalty DOUBLE there is no ladder to apply - the engine says so
            //  by not offering one - and `declareBid` is null on such a call, so claiming here would
            //  both invent a meaning and crash.  Fall through to the generic reading instead.
            if (!overcall.bidIsDeclare)
                return false;

            if (bid.bid == BridgeBid.Redouble && doubled)
            {
                //  1NT-2C-(X)-XX - the values announcement.
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Min = 10;
                bid.Description = "10+ values";
                return true;
            }

            //  Their call was a DOUBLE of our convention call and ours is a described bid: the
            //  agreement STAYS ON, so the rung means what it means uncontested (engine: "pass keeps
            //  its uncontested meaning, the named suits keep theirs, and redouble is the 10+
            //  announcement").  Delegating to the uncontested table is the literal mirror of that
            //  sentence, and it is also what keeps the modified relay tagged as a relay so the
            //  pass-out chain after it still resolves.  Pass is handled above, and stays silent: the
            //  ladder's own pass rung is "no fit and nothing to describe now".
            if (doubled && bid.bidIsDeclare && overcall.bidIsDeclare)
            {
                InterpretAdvance(overcall, bid, modified);
                return true;
            }

            if (bid.bid == BridgeBid.Double)
            {
                //  A double of their SUIT is takeout, not penalty.  Play's generic reading of any
                //  advance double is penalty, which is the opposite promise, so this branch has to
                //  claim it: the engine publishes shortness in theirs and length in the rest.
                if (!theirSuit.HasValue) return false;
                bid.BidConvention = BidConvention.TakeoutDouble;
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Min = 7;
                bid.Points.Max = 17;
                bid.HandShape[theirSuit.Value].Max = 2;
                foreach (Suit s in new[] { Suit.Clubs, Suit.Diamonds, Suit.Hearts, Suit.Spades })
                {
                    if (s == theirSuit.Value || s == overcall.declareBid.suit) continue;
                    bid.HandShape[s].Min = 3;
                }
                bid.Description = "Takeout of the unbid suits";
                return true;
            }

            if (!bid.bidIsDeclare)
                return false;

            if (bid.declareBid.level > 3)
                return false;

            if (bid.declareBid.suit == Suit.Unknown)
            {
                if (bid.declareBid.level == 2)
                {
                    //  1NT-2C-(2H)-2NT - natural and competitive, not the artificial ask.
                    bid.BidPointType = BidPointType.Hcp;
                    bid.Points.Min = 11;
                    bid.Points.Max = 12;
                    bid.IsBalanced = true;
                    bid.Description = "Natural invite (11-12)";
                    return true;
                }
                return false;
            }

            if (theirSuit.HasValue && bid.declareBid.suit == theirSuit.Value)
            {
                //  The cue-bid of their suit is the relay the uncontested rung already defines, now
                //  made in their denomination.  It is forcing one round and promises no suit of its
                //  own, so nothing is published for it - claiming a length here would be invented.
                bid.BidMessage = BidMessage.Forcing;
                bid.Description = "Cue-bid: the Cappelletti ask in their suit";
                return true;
            }

            //  A new suit is natural, 5+ (6+ for a one-suited overcaller answering partner), and
            //  non-forcing.  This is the overcaller's own denomination promise, so the lead must be
            //  allowed to find it.
            var oneSuitedOvercall = (modified
                    ? overcall.declareBid.suit == Suit.Diamonds
                    : overcall.declareBid.suit == Suit.Clubs)
                && overcall.declareBid.level == 2;
            var minLength = bid.Index % 4 == overcall.Index % 4 && oneSuitedOvercall ? 6 : 5;
            bid.IsGood = true;
            bid.HandShape[bid.declareBid.suit].Min = minLength;
            if (bid.Index % 4 != overcall.Index % 4)
            {
                //  the advancer's competitive suit, capped at ten (engine NonForcingSuitRange)
                bid.BidPointType = BidPointType.Hcp;
                bid.Points.Max = 10;
            }
            bid.Description = $"{minLength}+ {bid.declareBid.suit}";
            return true;
        }

        /// <summary>
        /// True when THIS seat was reached without interference, i.e. the call immediately before it
        /// was a Pass.
        ///
        /// UPDATED with the Bidding pin at 9aaa17d, disclosed old-&gt;new.  OLD: a chain-wide test -
        /// every opponent call between our convention call and this seat had to be a Pass.  NEW: the
        /// per-seat rule the authoritative engine actually uses
        /// (<c>Cappelletti.Uncontested(PositionState)</c> reads
        /// <c>ps.RightHandOpponent.LastCall</c>), because the two differ on a real auction: in
        /// <c>1NT-2D-(X)-2H-(P)-P</c> the modified relay-pass meaning is LIVE for the engine (their
        /// double was three calls ago and partner's relay arrived over a pass), while the chain-wide
        /// test killed the whole chain and Play published nothing.  The engine's own words: over
        /// their double the convention STAYS ON, and each seat is decided by what preceded it.
        /// </summary>
        private static bool Uncontested(InterpretedBid bid, int overcallIndex)
        {
            return bid.History[bid.Index - 1].bid == BidBase.Pass;
        }

        private static void Advance2C(InterpretedBid advance)
        {
            if (advance.bid == BidBase.Pass)
            {
                //  (1N)-2C-(P)-P
                advance.HandShape[Suit.Clubs].Min = 6;
                advance.Description = "Good 6+ Clubs";
                advance.Validate = hand => BasicBidding.IsGoodSuit(hand, Suit.Clubs);
            }

            if (advance.bid == BridgeBid.Redouble)
            {
                //  (1N)-2C-(X)-XX
                advance.BidPointType = BidPointType.Hcp;
                advance.Points.Min = 7;
                advance.IsBalanced = true;
                advance.Description = "support for any suit";
            }

            if (!advance.bidIsDeclare)
                return;

            if (advance.declareBid.level > 2)
                return;

            switch (advance.declareBid.suit)
            {
                case Suit.Diamonds:
                    //  (1N)-2C-(P)-2D
                    advance.BidConvention = BidConvention.Waiting;
                    advance.Description = string.Empty;
                    advance.AlternateMatches = hand => true;
                    break;

                case Suit.Hearts:
                case Suit.Spades:
                    //  (1N)-2C-(P)-2H
                    //  (1N)-2C-(P)-2S
                    advance.IsGood = true;
                    advance.HandShape[advance.declareBid.suit].Min = 5;
                    advance.Description = $"5+ {advance.declareBid.suit}";
                    break;

                case Suit.Unknown:
                    //  (1N)-2C-(P)-2N
                    advance.BidPointType = BidPointType.Hcp;
                    advance.Points.Min = 11;
                    advance.IsBalanced = true;
                    advance.Description = string.Empty;
                    break;
            }
        }

        private static void Advance2D(InterpretedBid advance)
        {
            if (advance.bid == BidBase.Pass)
            {
                //  (1N)-2D-(P)-P
                advance.HandShape[Suit.Diamonds].Min = 6;
                advance.Description = "Good 6+ Diamonds";
                advance.Validate = hand => BasicBidding.IsGoodSuit(hand, Suit.Diamonds);
            }

            if (!advance.bidIsDeclare)
                return;

            if (advance.declareBid.level > 3)
                return;

            switch (advance.declareBid.suit)
            {
                case Suit.Clubs:
                    //  (1N)-2D-(P)-3C
                    advance.IsGood = true;
                    advance.HandShape[Suit.Clubs].Min = 6;
                    advance.Description = "6+ Clubs";
                    break;

                //  Diamonds are not expected here; we would pass our partner's 2D call instead

                case Suit.Hearts:
                case Suit.Spades:
                    if (advance.declareBid.level == 2)
                    {
                        //  (1N)-2D-(P)-2H
                        //  (1N)-2D-(P)-2S
                        advance.HandShape[advance.declareBid.suit].Min = 3;
                        advance.Description = string.Empty;
                        advance.Validate = hand =>
                        {
                            //  give preference to our longer major
                            var major = advance.declareBid.suit;
                            var otherMajor = major == Suit.Hearts ? Suit.Spades : Suit.Hearts;
                            var counts = BasicBidding.CountsBySuit(hand);
                            return counts[major] >= counts[otherMajor];
                        };
                    }
                    else
                    {
                        //  (1N)-2D-(P)-3H
                        //  (1N)-2D-(P)-3S
                        advance.HandShape[advance.declareBid.suit].Min = 4;
                        advance.Description = "Inviting game";
                        advance.Validate = hand =>
                        {
                            //  give preference to our longer major
                            var major = advance.declareBid.suit;
                            var otherMajor = major == Suit.Hearts ? Suit.Spades : Suit.Hearts;
                            var counts = BasicBidding.CountsBySuit(hand);
                            return counts[major] >= counts[otherMajor];
                        };
                    }

                    break;

                case Suit.Unknown:
                    if (advance.declareBid.level == 2)
                    {
                        //  (1N)-2D-(P)-2N
                        advance.BidConvention = BidConvention.AskingForMinor;
                        advance.BidMessage = BidMessage.Forcing;
                        advance.Description = string.Empty;
                        advance.AlternateMatches = hand => true;
                        //  TODO: some length in both minors should be required - how much?
                    }

                    break;
            }
        }

        private static void Advance2N(InterpretedBid advance)
        {
            if (!advance.bidIsDeclare)
                return;

            if (BridgeBot.IsMinor(advance.declareBid.suit))
            {
                if (advance.declareBid.level == 3)
                {
                    //  (1N)-2N-(P)-3C
                    //  (1N)-2N-(P)-3D
                    advance.BidMessage = BidMessage.Signoff;
                    advance.Description = "Weak preference; no game interest";
                    advance.AlternateMatches = hand =>
                    {
                        var counts = BasicBidding.CountsBySuit(hand);
                        var minor = advance.declareBid.suit;
                        var other = minor == Suit.Clubs ? Suit.Diamonds : Suit.Clubs;
                        return counts[minor] >= counts[other];
                    };
                }
                else if (advance.declareBid.level == 4)
                {
                    //  (1N)-2N-(P)-4C
                    //  (1N)-2N-(P)-4D
                    advance.HandShape[advance.declareBid.suit].Min = 3;
                    advance.Description = $"Inviting game; 3+ {advance.declareBid.suit}";
                }
            }
            else if (BridgeBot.IsMajor(advance.declareBid.suit))
            {
                if (advance.declareBid.level == 3)
                {
                    //  (1N)-2N-(P)-3H
                    //  (1N)-2N-(P)-3S
                    advance.HandShape[advance.declareBid.suit].Min = 6;
                    advance.Description = $"6+ {advance.declareBid.suit}";
                }
            }
        }

        private static void AdvanceDouble(InterpretedBid advance)
        {
            if (!advance.bidIsDeclare)
                return;

            if (advance.declareBid.level > 2)
                return;

            if (advance.declareBid.suit == Suit.Unknown)
                return;

            //  pull to a suit contract if weak
            //  (1N)-X-(P)-2C
            //  (1N)-X-(P)-2D
            //  (1N)-X-(P)-2H
            //  (1N)-X-(P)-2S
            advance.BidPointType = BidPointType.Hcp;
            advance.Points.Max = 4;
            advance.HandShape[advance.declareBid.suit].Min = 5;
            advance.Description = $"Weak hand; 5+ {advance.declareBid.suit}";
        }

        private static void AdvanceMajor(InterpretedBid overcall, InterpretedBid advance)
        {
            if (advance.bid == BidBase.Pass)
            {
                //  (1N)-2H-(P)-P
                //  (1N)-2S-(P)-P
                advance.HandShape[overcall.declareBid.suit].Min = 3;
                advance.Description = $"3+ {overcall.declareBid.suit}";
            }

            if (!advance.bidIsDeclare)
                return;

            if (advance.declareBid.suit == overcall.declareBid.suit)
            {
                if (advance.declareBid.level == 3)
                {
                    //  (1N)-2H-(P)-3H
                    //  (1N)-2S-(P)-3S
                    advance.BidPointType = BidPointType.Dummy;
                    advance.Points.Min = 7;
                    advance.Points.Max = 10;
                    advance.HandShape[advance.declareBid.suit].Min = 3;
                    advance.Description = $"3+ {advance.declareBid.suit}";
                }
            }
            else if (advance.declareBid.suit == Suit.Unknown)
            {
                if (advance.declareBid.level == 2)
                {
                    //  (1N)-2H-(P)-2N
                    //  (1N)-2S-(P)-2N
                    advance.BidConvention = BidConvention.AskingForMinor;
                    advance.BidMessage = BidMessage.Forcing;
                    advance.Description = string.Empty;
                    advance.AlternateMatches = hand => true;
                }
            }
            else if (advance.declareBid.level == advance.LowestAvailableLevel(advance.declareBid.suit))
            {
                //  a new suit is natural and non-forcing
                //  (1N)-2H-(P)-3C
                //  (1N)-2H-(P)-3D
                //  (1N)-2H-(P)-2S
                //  (1N)-2S-(P)-3C
                //  (1N)-2S-(P)-3D
                //  (1N)-2S-(P)-3H
                advance.IsGood = true;
                advance.HandShape[advance.declareBid.suit].Min = 5;
                advance.Description = $"5+ {advance.declareBid.suit}";
            }
        }

        private static void InterpretAdvance(InterpretedBid overcall, InterpretedBid advance, bool modified)
        {
            if (overcall.bid == BridgeBid.Double)
            {
                AdvanceDouble(advance);
                return;
            }

            //  Modified swaps which denomination carries which hand type, so the dispatch is on the
            //  ROLE the overcall played.  Reusing the standard switch here would send a Modified
            //  both-majors 2C down the one-suited path and promise partner six clubs.
            if (modified)
            {
                switch (overcall.declareBid.suit)
                {
                    case Suit.Clubs:
                        AdvanceBothMajorsModified(advance);
                        return;

                    case Suit.Diamonds:
                        AdvanceOneSuitedModified(advance);
                        return;

                    case Suit.Hearts:
                    case Suit.Spades:
                        AdvanceMajor(overcall, advance);
                        return;

                    case Suit.Unknown:
                        Advance2N(advance);
                        return;
                }
            }

            switch (overcall.declareBid.suit)
            {
                case Suit.Clubs:
                    Advance2C(advance);
                    break;

                case Suit.Diamonds:
                    Advance2D(advance);
                    break;

                case Suit.Hearts:
                case Suit.Spades:
                    AdvanceMajor(overcall, advance);
                    break;

                case Suit.Unknown:
                    Advance2N(advance);
                    break;
            }
        }

        //  Advances after the MODIFIED one-suited overcall, which is 2D.  The relay ask is 2H - one
        //  step higher than the standard 2D ask, because the one-suited hand was described a step
        //  higher.  That is the single structural difference in the continuations.
        private static void AdvanceOneSuitedModified(InterpretedBid advance)
        {
            if (advance.bid == BidBase.Pass)
            {
                //  (1N)-2D-(P)-P
                advance.HandShape[Suit.Diamonds].Min = 6;
                advance.Description = "Good 6+ Diamonds";
                advance.Validate = hand => BasicBidding.IsGoodSuit(hand, Suit.Diamonds);
                return;
            }

            if (advance.bid == BridgeBid.Redouble)
            {
                //  (1N)-2D-(X)-XX
                advance.BidPointType = BidPointType.Hcp;
                advance.Points.Min = 7;
                advance.IsBalanced = true;
                advance.Description = "support for any suit";
                return;
            }

            if (!advance.bidIsDeclare)
                return;

            if (advance.declareBid.level > 2)
                return;

            switch (advance.declareBid.suit)
            {
                case Suit.Hearts:
                    //  (1N)-2D-(P)-2H  -  the relay ask, forcing one round.  Promises NOTHING about
                    //  hearts: it only asks partner to name the long suit.  Reading it as natural
                    //  hearts is exactly the misreading that would direct an opening lead.
                    advance.BidConvention = BidConvention.Waiting;
                    advance.BidMessage = BidMessage.Forcing;
                    advance.Description = "relay; asks partner to name the long suit";
                    advance.AlternateMatches = hand => true;
                    break;

                case Suit.Spades:
                    //  (1N)-2D-(P)-2S  -  our own five-card suit, non-forcing
                    advance.IsGood = true;
                    advance.HandShape[Suit.Spades].Min = 5;
                    advance.Description = "5+ Spades";
                    break;

                case Suit.Unknown:
                    //  (1N)-2D-(P)-2N  -  balanced invite
                    advance.BidPointType = BidPointType.Hcp;
                    advance.Points.Min = 11;
                    advance.IsBalanced = true;
                    advance.Description = string.Empty;
                    break;
            }
        }

        //  Advances after the MODIFIED both-majors overcall, which is 2C.  Passing it promises six
        //  CLUBS - the denomination actually bid - which is neither of the two majors the overcall
        //  describes.  Under the standard treatment the same pass promises six diamonds.
        private static void AdvanceBothMajorsModified(InterpretedBid advance)
        {
            if (advance.bid == BidBase.Pass)
            {
                //  (1N)-2C-(P)-P
                advance.HandShape[Suit.Clubs].Min = 6;
                advance.Description = "Good 6+ Clubs";
                advance.Validate = hand => BasicBidding.IsGoodSuit(hand, Suit.Clubs);
                return;
            }

            if (!advance.bidIsDeclare)
                return;

            if (BridgeBot.IsMajor(advance.declareBid.suit))
            {
                if (advance.declareBid.level == 2)
                {
                    //  (1N)-2C-(P)-2H
                    //  (1N)-2C-(P)-2S   -  preference with three or more
                    advance.HandShape[advance.declareBid.suit].Min = 3;
                    advance.Description = string.Empty;
                    advance.Validate = hand => PrefersLongerMajor(hand, advance.declareBid.suit);
                }
                else if (advance.declareBid.level == 3)
                {
                    //  (1N)-2C-(P)-3H
                    //  (1N)-2C-(P)-3S   -  invitational with four or more
                    advance.HandShape[advance.declareBid.suit].Min = 4;
                    advance.Description = "Inviting game";
                    advance.Validate = hand => PrefersLongerMajor(hand, advance.declareBid.suit);
                }
                else if (advance.declareBid.level == 4)
                {
                    //  (1N)-2C-(P)-4H
                    //  (1N)-2C-(P)-4S   -  game with three or more; partner already promised five
                    advance.HandShape[advance.declareBid.suit].Min = 3;
                    advance.Description = "Game values";
                }

                return;
            }

            if (advance.declareBid.suit == Suit.Unknown && advance.declareBid.level == 2)
            {
                //  (1N)-2C-(P)-2N  -  balanced invite asking partner to choose a major.  NOT an ask
                //  for a minor: the overcall promised both majors, so there is no minor to ask about.
                advance.BidPointType = BidPointType.Hcp;
                advance.Points.Min = 11;
                advance.Points.Max = 12;
                advance.IsBalanced = true;
                advance.BidMessage = BidMessage.Forcing;
                advance.Description = "Balanced invite; partner chooses a major";
                advance.AlternateMatches = hand => true;
            }

            //  2D and every minor call above the two level are not part of the documented agreement
            //  for this variant, so they are deliberately left unset rather than read as natural.
        }

        private static bool PrefersLongerMajor(Hand hand, Suit major)
        {
            //  give preference to our longer major
            var otherMajor = major == Suit.Hearts ? Suit.Spades : Suit.Hearts;
            var counts = BasicBidding.CountsBySuit(hand);
            return counts[major] >= counts[otherMajor];
        }

        private static bool InterpretAdvanceRebid(InterpretedBid overcall, InterpretedBid rebid)
        {
            if (!rebid.bidIsDeclare)
                return false;

            if (!BridgeBot.IsMajor(rebid.declareBid.suit))
                return false;

            if (overcall.declareBid.suit != rebid.declareBid.suit)
                return false;

            if (rebid.declareBid.level != 3)
                return false;

            //  (1N)-2H-(P)-2N-(P)-3C-(P)-3H
            //  (1N)-2H-(P)-2N-(P)-3D-(P)-3H
            //  (1N)-2S-(P)-2N-(P)-3C-(P)-3S
            //  (1N)-2S-(P)-2N-(P)-3D-(P)-3S
            rebid.BidPointType = BidPointType.Dummy;
            rebid.Points.Min = 10;
            rebid.Points.Max = 12;
            rebid.HandShape[rebid.declareBid.suit].Min = 3;
            rebid.Description = $"Inviting game; 3+ {rebid.declareBid.suit}";

            return true;
        }

        private static void InterpretOvercall(InterpretedBid overcall, bool modified)
        {
            if (overcall.bid == BridgeBid.Double)
            {
                //  (1N)-X
                //  (1N)-P-(P)-X
                overcall.BidConvention = BidConvention.Cappelletti;
                overcall.BidPointType = BidPointType.Hcp;
                overcall.Points.Min = 15;
                overcall.IsBalanced = true;
                overcall.Description = "equivalent to 1NT opening bid";
            }
            else if (overcall.bidIsDeclare)
            {
                //  (1N)-2?
                //  (1N)-P-(P)-2?
                overcall.BidConvention = BidConvention.Cappelletti;
                overcall.BidPointType = BidPointType.Hcp;
                overcall.Points.Max = 14;

                //  The two ambiguous denominations.  Standard: 2C one-suited, 2D both majors.
                //  Modified swaps them, so the mapping below is keyed on the ROLE each call plays
                //  rather than on the suit it was bid in.
                var oneSuitedSuit = modified ? Suit.Diamonds : Suit.Clubs;
                var bothMajorsSuit = modified ? Suit.Clubs : Suit.Diamonds;

                if (overcall.declareBid.suit == oneSuitedSuit)
                {
                    //  one long suit, any denomination, 6+ cards
                    //  (1N)-2C            standard
                    //  (1N)-2D            modified
                    overcall.IsGood = true;
                    overcall.Description = "6+ card suit";
                    overcall.Validate = hand =>
                    {
                        var counts = BasicBidding.CountsBySuit(hand);
                        return SuitRank.stdSuits.Any(suit => counts[suit] >= 6 && BasicBidding.IsGoodSuit(hand, suit));
                    };
                }
                else if (overcall.declareBid.suit == bothMajorsSuit)
                {
                    //  both majors, 5-5 or better - promises NO length in the denomination bid
                    //  (1N)-2D            standard
                    //  (1N)-2C            modified
                    overcall.HandShape[Suit.Hearts].Min = 5;
                    overcall.HandShape[Suit.Spades].Min = 5;
                    overcall.Description = "5-5 in Hearts and Spades";
                }
                else
                {
                    switch (overcall.declareBid.suit)
                    {
                        case Suit.Hearts:
                            //  (1N)-2H
                            //  (1N)-P-(P)-2H
                            overcall.HandShape[Suit.Hearts].Min = 5;
                            overcall.Description = "5-5 in Hearts and a minor";
                            overcall.Validate = hand =>
                            {
                                var counts = BasicBidding.CountsBySuit(hand);
                                return counts[Suit.Clubs] >= 5 || counts[Suit.Diamonds] >= 5;
                            };
                            break;

                        case Suit.Spades:
                            //  (1N)-2S
                            //  (1N)-P-(P)-2S
                            overcall.HandShape[Suit.Spades].Min = 5;
                            overcall.Description = "5-5 in Spades and a minor";
                            overcall.Validate = hand =>
                            {
                                var counts = BasicBidding.CountsBySuit(hand);
                                return counts[Suit.Clubs] >= 5 || counts[Suit.Diamonds] >= 5;
                            };
                            break;

                        case Suit.Unknown:
                            //  (1N)-2N
                            //  (1N)-P-(P)-2N
                            overcall.HandShape[Suit.Clubs].Min = 5;
                            overcall.HandShape[Suit.Diamonds].Min = 5;
                            overcall.Description = "5-5 in Clubs and Diamonds";
                            break;
                    }
                }
            }
        }

        private static void InterpretRebid(InterpretedBid overcall, InterpretedBid advance, InterpretedBid rebid, bool modified)
        {
            //  MODIFIED ONLY: the relay ask is 2H, which is ABOVE hearts, so there is no room for the
            //  overcaller to name a heart suit.  Passing the relay therefore SHOWS six or more hearts.
            //  This is the defining continuation detail of the modified variant, and it has no
            //  counterpart in the standard treatment, where the 2D relay leaves every suit biddable.
            if (modified && advance.BidConvention == BidConvention.Waiting && rebid.bid == BidBase.Pass)
            {
                //  (1N)-2D-(P)-2H-(P)-P
                rebid.HandShape[Suit.Hearts].Min = 6;
                rebid.Description = "6+ Hearts";
                rebid.Validate = hand => BasicBidding.IsGoodSuit(hand, Suit.Hearts);
                return;
            }

            if (!rebid.bidIsDeclare)
                return;

            if (advance.BidConvention == BidConvention.Waiting)
                if (rebid.declareBid.suit != Suit.Unknown && rebid.declareBid.level == rebid.LowestAvailableLevel(rebid.declareBid.suit))
                {
                    //  (1N)-2C-(P)-2D-(P)-2H
                    //  (1N)-2C-(P)-2D-(P)-2S
                    //  (1N)-2C-(P)-2D-(P)-3C
                    //  (1N)-2C-(P)-2D-(P)-3D
                    rebid.IsGood = true;
                    rebid.HandShape[rebid.declareBid.suit].Min = 6;
                    rebid.Description = $"6+ {rebid.declareBid.suit}";
                }

            if (advance.BidConvention == BidConvention.AskingForMinor && rebid.declareBid.level == 3)
                if (BridgeBot.IsMinor(rebid.declareBid.suit))
                {
                    if (overcall.declareBid.suit == Suit.Diamonds)
                    {
                        //  (1N)-2D-(P)-2N-(P)-3C
                        //  (1N)-2D-(P)-2N-(P)-3D
                        rebid.Description = "Better minor";
                        rebid.AlternateMatches = hand =>
                        {
                            var counts = BasicBidding.CountsBySuit(hand);
                            var minor = rebid.declareBid.suit;
                            var other = minor == Suit.Clubs ? Suit.Diamonds : Suit.Clubs;
                            return counts[minor] >= counts[other];
                        };
                    }
                    else
                    {
                        //  (1N)-2H-(P)-2N-(P)-3C
                        //  (1N)-2S-(P)-2N-(P)-3C
                        //  (1N)-2H-(P)-2N-(P)-3D
                        //  (1N)-2S-(P)-2N-(P)-3D
                        rebid.HandShape[rebid.declareBid.suit].Min = 5;
                        rebid.Description = $"5+ {rebid.declareBid.suit}";
                    }
                }
        }

        //  Cappelletti is used only for overcalling 1NT at the 2-level.
        //
        //  This is the CHEAP SHAPE TEST: a 2-level call (or a double) in the overcall phase whose
        //  last non-pass predecessor is an opening 1NT.  It is necessary but it is not the whole
        //  trigger scope - it also fires on a passed hand and on the overcaller's second call, both
        //  of which the authoritative engine excludes.  So the shape test is used only as a
        //  pre-filter that keeps the expensive question rare, and the binding answer comes from
        //  CappellettiScope, which asks BridgeBidding.Cappelletti.AppliesAt.  When the bidding side
        //  widens or narrows that predicate, Play's card-play reading follows with no edit here.
        private static bool IsCappelletti(InterpretedBid bid)
        {
            if (bid.BidPhase != BidPhase.Overcall || bid.bidIsDeclare && bid.declareBid.level > 2)
                return false;

            var last = bid.History.Take(bid.Index).Last(b => b.bid != BidBase.Pass);

            if (last.BidPhase != BidPhase.Opening)
                return false;

            if (!last.bidIsDeclare || last.declareBid.suit != Suit.Unknown || last.declareBid.level != 1)
                return false;

            return CappellettiScope.TriggerIsLive(bid.History.Select(b => b.bid).ToList(), bid.Index, bid.Options);
        }
    }
}