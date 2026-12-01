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

            return false;
        }

        /// <summary>
        /// True when the opponents said nothing but Pass between our Cappelletti overcall (at
        /// <paramref name="overcallIndex"/>) and the call now being interpreted.
        ///
        /// This is the play-side mirror of the authoritative engine's own <c>Uncontested</c> test,
        /// which offers the descriptive advances ONLY when the intervening call was a Pass and
        /// otherwise hands the position to the generic competitive ladder.  A double or a redouble of
        /// our overcall, or any real bid over it, therefore stops Play claiming an advance meaning -
        /// and the fall-through is the same one the engine takes, not a switch to "natural bidding
        /// while Cappelletti is configured".  Reading a contested advance with the uncontested table
        /// would publish a promise the partnership never made.
        ///
        /// Opponent calls sit at odd offsets from our overcall: overcall+1, overcall+3, ...
        /// </summary>
        private static bool Uncontested(InterpretedBid bid, int overcallIndex)
        {
            for (var i = overcallIndex + 1; i < bid.Index; i += 2)
                if (bid.History[i].bid != BidBase.Pass)
                    return false;

            return true;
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