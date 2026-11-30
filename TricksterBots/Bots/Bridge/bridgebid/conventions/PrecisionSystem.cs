using Trickster.cloud;

namespace Trickster.Bots
{
    /// <summary>
    /// Interpretation of the Precision Club opening structure for CARD PLAY.
    ///
    /// This exists because Precision assigns meanings to calls that Standard American reads the
    /// other way round, and the card-play inference layer consumes those meanings to choose an
    /// opening lead.  Two misreadings are fatal rather than merely inaccurate:
    ///
    ///   1C  Precision: artificial, 16+ HCP, ANY SHAPE, promises NO CLUBS.
    ///       Standard:  natural, 3+ clubs.  <see cref="Opening"/> sets HandShape[Clubs].Min = 3,
    ///       which removes clubs from GetUnbidSuits and makes GetCardsInPartnersBestBidSuit offer
    ///       partner's "club suit".  Both are inventions.
    ///
    ///   2C  Precision: natural and LIMITED, 11-15 HCP, 6+ clubs.
    ///       Standard:  <see cref="StrongOpening"/> claims it as artificial 22+ forcing, and then
    ///       reads every response as a positive or a waiting relay.
    ///
    /// ══ SOURCE OF THE RANGES ════════════════════════════════════════════════
    /// Every range and shape below is taken from the authoritative implementation's documented
    /// baseline "BridgeMind Precision Club v1" (BridgeBidder/Precision/PrecisionOpen.cs and
    /// StrongClub.cs in BridgeMind-Bidding), not from a general Precision recollection.  Where that
    /// engine names a position as an EXPLICIT GAP, this interpreter claims the call and leaves it
    /// UNSET - points 0..37, every suit 0..13 - rather than falling through to the Standard
    /// American reading.  An unset bid contributes no constraint, so GetUnbidSuits reads MORE suits
    /// and GetCardsInPartnersBestBidSuit finds no 3-card minimum and offers nothing.  That is the
    /// conservative direction: reading fewer suits than partner holds is recoverable, confidently
    /// leading into a suit partner has denied is not.
    ///
    /// ══ WHAT IS DELIBERATELY NOT CLAIMED ════════════════════════════════════
    /// Overcalls, advances, and rebids by the opponents are left to the existing interpreters
    /// (this returns false for them).  Competitive calls are natural in essentially every system and
    /// the authoritative engine defines no Precision-specific overcall structure, so there is no
    /// Precision meaning to substitute.  Claiming them would suppress working inference for no gain.
    /// </summary>
    internal class PrecisionSystem
    {
        //  Point bands, mirrored from PrecisionOpen / StrongClub.  All are HIGH-CARD points:
        //  Precision defines its openings by HCP rather than by distribution-adjusted points.
        private const int StrongClubMin = 16;
        private const int LimitedMin = 11;
        private const int LimitedMax = 15;
        private const int NotrumpMin = 13;
        private const int WeakMin = 6;
        private const int WeakMax = 10;
        private const int NegativeMax = 7;
        private const int PositiveMin = 8;
        private const int RebidNotrump1Min = 16;
        private const int RebidNotrump1Max = 18;
        private const int RebidNotrump2Min = 19;

        public static bool Interpret(InterpretedBid bid)
        {
            if (!bid.Options.Configuration.IsPrecision)
                return false;

            switch (bid.BidPhase)
            {
                case BidPhase.Opening:
                    return InterpretOpening(bid);

                case BidPhase.Response:
                    return InterpretResponse(bid);

                case BidPhase.OpenerRebid:
                    return InterpretOpenerRebid(bid);

                default:
                    //  Overcall / Advance / ResponderRebid / AdvanceRebid / Unknown: natural in every
                    //  system, so the existing interpreters are the right authority.
                    return false;
            }
        }

        /// <summary>True when this call is the Precision strong artificial 1C opening.</summary>
        internal static bool IsStrongClubOpening(InterpretedBid bid)
        {
            return bid.bidIsDeclare
                   && bid.declareBid.level == 1
                   && bid.declareBid.suit == Suit.Clubs
                   && bid.BidConvention == BidConvention.StrongOpening;
        }

        //  The Precision opening structure is fully defined, so every opening call is claimed -
        //  including the ones this variant has no meaning for, which are claimed and left unset
        //  rather than handed to Opening.Interpret for a Standard American reading.
        private static bool InterpretOpening(InterpretedBid opening)
        {
            if (opening.bid == BidBase.Pass)
            {
                opening.BidPointType = BidPointType.Hcp;
                opening.Points.Min = 0;
                opening.Points.Max = 10;
                opening.Description = "Precision: 0-10 HCP, no qualifying shape";
                return true;
            }

            if (!opening.bidIsDeclare)
                return false;

            var db = opening.declareBid;
            opening.BidPointType = BidPointType.Hcp;

            if (db.level == 1 && db.suit == Suit.Clubs)
            {
                //  1C: artificial, strong, forcing one round, ANY SHAPE.  No suit minimum is set,
                //  which is the entire point - clubs stay an unbid suit for lead purposes.
                opening.BidConvention = BidConvention.StrongOpening;
                opening.BidMessage = BidMessage.Forcing;
                opening.Points.Min = StrongClubMin;
                opening.Points.Max = 40;
                opening.Description = "artificial, 16+ HCP, any shape; promises no clubs";
                return true;
            }

            if (db.level == 1 && db.suit == Suit.Diamonds)
            {
                //  1D: 11-15, TWO or more diamonds (may be a prepared short diamond), no 5-card major.
                //  Standard reads four, so claiming this stops a diamond length being invented.
                opening.Points.Min = LimitedMin;
                opening.Points.Max = LimitedMax;
                opening.HandShape[Suit.Diamonds].Min = 2;
                opening.HandShape[Suit.Hearts].Max = 4;
                opening.HandShape[Suit.Spades].Max = 4;
                opening.Description = "2+ Diamonds; no 5-card major";
                return true;
            }

            if (db.level == 1 && (db.suit == Suit.Hearts || db.suit == Suit.Spades))
            {
                var otherMajor = db.suit == Suit.Hearts ? Suit.Spades : Suit.Hearts;
                opening.Points.Min = LimitedMin;
                opening.Points.Max = LimitedMax;
                opening.HandShape[db.suit].Min = 5;
                opening.HandShape[otherMajor].Max = 4;
                opening.Description = $"5+ {db.suit}";
                return true;
            }

            if (db.level == 1 && db.suit == Suit.Unknown)
            {
                //  1NT: the NARROW 13-15, not the Standard American 15-17, and no five-card major.
                opening.Points.Min = NotrumpMin;
                opening.Points.Max = LimitedMax;
                opening.IsBalanced = true;
                opening.HandShape[Suit.Hearts].Max = 4;
                opening.HandShape[Suit.Spades].Max = 4;
                opening.Description = string.Empty;
                return true;
            }

            if (db.level == 2 && db.suit == Suit.Clubs)
            {
                //  2C: NATURAL and LIMITED - six or more clubs, 11-15.  This is the call
                //  StrongOpening would otherwise claim as an artificial 22+ force.
                opening.Points.Min = LimitedMin;
                opening.Points.Max = LimitedMax;
                opening.HandShape[Suit.Clubs].Min = 6;
                opening.HandShape[Suit.Hearts].Max = 4;
                opening.HandShape[Suit.Spades].Max = 4;
                opening.Description = "6+ Clubs; no 5-card major";
                return true;
            }

            if (db.level == 2 && db.suit == Suit.Diamonds)
            {
                //  2D: three-suited with a singleton or void in diamonds - 4+ in each of clubs,
                //  hearts and spades.  Standard reads a weak two in diamonds, i.e. the exact opposite.
                opening.Points.Min = LimitedMin;
                opening.Points.Max = LimitedMax;
                opening.HandShape[Suit.Diamonds].Min = 0;
                opening.HandShape[Suit.Diamonds].Max = 1;
                opening.HandShape[Suit.Clubs].Min = 4;
                opening.HandShape[Suit.Hearts].Min = 4;
                opening.HandShape[Suit.Spades].Min = 4;
                opening.Description = "three-suited, short Diamonds";
                return true;
            }

            if (db.level == 2 && (db.suit == Suit.Hearts || db.suit == Suit.Spades))
            {
                var otherMajor = db.suit == Suit.Hearts ? Suit.Spades : Suit.Hearts;
                opening.Points.Min = WeakMin;
                opening.Points.Max = WeakMax;
                opening.IsGood = true;
                opening.IsPreemptive = true;
                opening.HandShape[db.suit].Min = 6;
                opening.HandShape[otherMajor].Max = 4;
                opening.Description = $"weak two, 6+ {db.suit}";
                return true;
            }

            if (db.level == 3 && db.suit != Suit.Unknown)
            {
                opening.Points.Min = WeakMin;
                opening.Points.Max = WeakMax;
                opening.IsGood = true;
                opening.IsPreemptive = true;
                opening.HandShape[db.suit].Min = 7;
                opening.Description = $"preempt, 7+ {db.suit}";
                return true;
            }

            //  2NT, 3NT and any four-level-or-higher opening: explicitly NOT part of this variant
            //  (balanced 16+ opens 1C by design, and there is no gambling 3NT).  Claimed and left
            //  unset so no Standard American meaning is invented for them.
            opening.Description = "Precision: no defined meaning for this opening";
            return true;
        }

        private static bool InterpretResponse(InterpretedBid response)
        {
            //  BidPhase.Response means partner opened with a non-pass call.
            var partner = response.History[response.Index - 2];

            if (!IsPrecisionOpening(partner))
                return false;

            if (IsStrongClubOpening(partner))
                return InterpretResponseToStrongClub(response);

            //  Responses to the limited openings (1D, 1H, 1S, 1NT, 2C, 2D) and to the weak openings
            //  are a NAMED GAP in the authoritative engine.  Claimed and left unset rather than read
            //  as Standard American responses, which would promise lengths partner never showed.
            response.Description = "Precision: responses to the limited openings are not defined";
            return true;
        }

        private static bool InterpretResponseToStrongClub(InterpretedBid response)
        {
            var contested = response.Index >= 1 && response.History[response.Index - 1].bid != BidBase.Pass;
            response.BidPointType = BidPointType.Hcp;

            if (response.bid == BidBase.Pass)
            {
                //  Only reachable when an opponent intervened: the one-round force is released.
                response.Points.Min = 0;
                response.Points.Max = NegativeMax;
                response.Description = "Precision: 0-7 HCP";
                return true;
            }

            if (response.bid == BridgeBid.Double)
            {
                if (!contested)
                {
                    response.Description = "Precision: no defined meaning for this response";
                    return true;
                }

                //  Over interference the negative 1D is unavailable, so the double takes its place.
                response.Points.Min = 0;
                response.Points.Max = NegativeMax;
                response.Description = "Precision negative: 0-7 HCP; promises no suit";
                return true;
            }

            if (response.bid == BridgeBid.Redouble)
            {
                //  A redouble by responder is an explicitly unsupported continuation.
                response.Description = "Precision: no defined meaning for this response";
                return true;
            }

            if (!response.bidIsDeclare)
                return true;

            var db = response.declareBid;

            if (!contested && db.level == 1 && db.suit == Suit.Diamonds)
            {
                //  1D negative: 0-7 HCP, ANY SHAPE.  Artificial - promises no diamonds at all, so no
                //  suit minimum is set.  This is the "artificial response must not mislead the opening
                //  lead" case: reading it as natural diamonds would take diamonds out of GetUnbidSuits.
                response.BidConvention = BidConvention.Waiting;
                response.Points.Min = 0;
                response.Points.Max = NegativeMax;
                response.Description = "Precision negative: 0-7 HCP, any shape; promises no diamonds";
                return true;
            }

            if (db.suit == Suit.Unknown)
            {
                //  Positive notrump bands: 8+ HCP and NO five-card suit, game forcing.
                if (db.level == 1) SetPositiveNotrump(response, PositiveMin, 13);
                else if (db.level == 2) SetPositiveNotrump(response, 14, 15);
                else if (db.level == 3) SetPositiveNotrump(response, StrongClubMin, 40);
                else response.Description = "Precision: no defined meaning for this response";
                return true;
            }

            //  Positive suit responses: 8+ HCP and five cards in the suit ACTUALLY BID.  These are the
            //  one Precision response that is natural, so the length promise is real.
            if (db.level <= 2)
            {
                response.BidMessage = BidMessage.GameForcing;
                response.Points.Min = PositiveMin;
                response.Points.Max = 40;
                response.IsGood = true;
                response.HandShape[db.suit].Min = 5;
                response.Description = $"Precision positive: 8+ HCP, 5+ {db.suit}";
                return true;
            }

            response.Description = "Precision: no defined meaning for this response";
            return true;
        }

        private static void SetPositiveNotrump(InterpretedBid response, int min, int max)
        {
            response.BidMessage = BidMessage.GameForcing;
            response.Points.Min = min;
            response.Points.Max = max;
            response.IsBalanced = true;
            //  The authoritative constraint is NoFiveCardSuit: every suit is capped at four.  Setting
            //  only IsBalanced would leave the generic balanced cap of five, which would claim a
            //  five-card suit the response explicitly denies.
            DenyFiveCardSuit(response);
            response.Description = "Precision positive; no five-card suit";
        }

        private static void DenyFiveCardSuit(InterpretedBid bid)
        {
            foreach (var suit in SuitRank.stdSuits)
                bid.HandShape[suit].Max = System.Math.Min(bid.HandShape[suit].Max, 4);
        }

        private static bool InterpretOpenerRebid(InterpretedBid rebid)
        {
            var opening = rebid.History[rebid.Index - 4];
            var response = rebid.History[rebid.Index - 2];

            if (!IsStrongClubOpening(opening))
            {
                //  Any rebid by opener after a limited or weak Precision opening is a named gap.
                rebid.Description = "Precision: no defined meaning for this rebid";
                return true;
            }

            rebid.BidPointType = BidPointType.Hcp;

            if (IsNegativeResponse(response))
            {
                if (!rebid.bidIsDeclare)
                {
                    rebid.Description = "Precision: no defined meaning for this rebid";
                    return true;
                }

                var db = rebid.declareBid;

                if (db.level == 1 && (db.suit == Suit.Hearts || db.suit == Suit.Spades))
                {
                    rebid.HandShape[db.suit].Min = 5;
                    rebid.Description = $"5+ {db.suit}";
                    return true;
                }

                if (db.level == 1 && db.suit == Suit.Unknown)
                {
                    rebid.Points.Min = RebidNotrump1Min;
                    rebid.Points.Max = RebidNotrump1Max;
                    rebid.IsBalanced = true;
                    rebid.Description = string.Empty;
                    return true;
                }

                if (db.level == 2 && db.suit == Suit.Unknown)
                {
                    rebid.Points.Min = RebidNotrump2Min;
                    rebid.Points.Max = 40;
                    rebid.IsBalanced = true;
                    rebid.Description = string.Empty;
                    return true;
                }

                if (db.level == 2 && db.suit == Suit.Clubs)
                {
                    //  Five clubs, with four as the honest floor for the 4-4-4-1 type: the 1C opening
                    //  promised strength, not length.
                    rebid.HandShape[Suit.Clubs].Min = 4;
                    rebid.Description = "4+ Clubs";
                    return true;
                }

                if (db.level == 2 && db.suit == Suit.Diamonds)
                {
                    rebid.HandShape[Suit.Diamonds].Min = 4;
                    rebid.Description = "4+ Diamonds";
                    return true;
                }

                //  Opener's rebid at the three level other than 3NT, and any responder rebid after it,
                //  are explicitly unsupported.
                rebid.Description = "Precision: no defined meaning for this rebid";
                return true;
            }

            //  After a POSITIVE response the partnership is game forced and the only continuation is
            //  "raise partner's suit to game with an eight-card fit, otherwise 3NT".  Partner promised
            //  five, so a game raise promises three.  Slam exploration after 1C is a named gap.
            if (rebid.bidIsDeclare
                && response.bidIsDeclare
                && rebid.declareBid.suit == response.declareBid.suit
                && rebid.declareBid.level == rebid.GameLevel)
            {
                rebid.BidMessage = BidMessage.GameForcing;
                rebid.HandShape[rebid.declareBid.suit].Min = 3;
                rebid.Description = $"3+ {rebid.declareBid.suit}; eight-card fit";
                return true;
            }

            rebid.Description = "Precision: no defined meaning for this rebid";
            return true;
        }

        /// <summary>
        /// True when the call is a Precision opening, i.e. a non-pass opening bid.  Used to decide
        /// whether a Response-phase call sits in a Precision-defined position at all.
        /// </summary>
        private static bool IsPrecisionOpening(InterpretedBid bid)
        {
            return bid.BidPhase == BidPhase.Opening && bid.bid != BidBase.Pass;
        }

        /// <summary>
        /// True when the response to 1C was the negative - 1D uncontested, or a double over
        /// interference.  Both are tagged <see cref="BidConvention.Waiting"/> and deny values.
        /// </summary>
        private static bool IsNegativeResponse(InterpretedBid response)
        {
            return response.BidConvention == BidConvention.Waiting
                   && response.Points.Max <= NegativeMax;
        }
    }
}
