using System;
using System.Collections.Generic;
using TricksterBots.Bots.Bridge;

namespace Trickster.Bots
{
    /// <summary>
    /// What the AUTHORITATIVE bidding engine said when Play asked it whether the Cappelletti
    /// trigger position is live at one point in an auction.
    ///
    /// A third value exists on purpose.  "The engine said no" and "Play could not ask the engine"
    /// are different facts and must never be collapsed into one boolean: collapsing them would let
    /// a construction failure hide behind a legitimate out-of-scope answer, and the whole point of
    /// delegating the scope decision is that Play does not get to invent one.
    /// </summary>
    public enum CappellettiScopeAnswer
    {
        /// <summary>The engine was asked and says the trigger position IS live for this seat.</summary>
        Applies,

        /// <summary>The engine was asked and says the trigger position is NOT live for this seat.</summary>
        DoesNotApply,

        /// <summary>
        /// The engine could not be asked (it rejected the reconstructed auction, or the convention
        /// family is not configured at all).  Callers must not read this as "out of scope".
        /// </summary>
        CouldNotAsk,
    }

    /// <summary>
    /// WHERE THE CAPPELLETTI TRIGGER SCOPE COMES FROM.
    ///
    /// Play's own <see cref="Cappelletti"/> has always recognised the shape "a 2-level call (or a
    /// double) whose last non-pass predecessor is an opening 1NT".  That shape is necessary but it
    /// is NOT the whole agreement.  The authoritative treatment in BridgeMind-Bidding publishes one
    /// public predicate - <c>BridgeBidding.Cappelletti.AppliesAt(PositionState)</c> - which is the
    /// single source of truth for which positions the convention actually covers, and it is
    /// deliberately public for exactly this reason ("Kept public so a caller (or a test) can ask why
    /// the convention did or not fire without re-deriving the auction state").
    ///
    /// This class asks that predicate instead of restating it.  Concretely, at the pin this was
    /// written against, the predicate excludes positions Play's local shape test happily accepts:
    ///
    ///   * a PASSED HAND.  <c>RoleRound == 1</c> is only true for a seat that has not yet called,
    ///     so <c>P - 1NT - P - P - 2C</c> is not Cappelletti even though the last non-pass call
    ///     before the 2C really is an opening 1NT.  Play's own phase model reaches that call with
    ///     <c>BidPhase.Overcall</c> (via the "my rho is responding" rule) and would have claimed it.
    ///   * the overcaller's SECOND call, for the same <c>RoleRound == 1</c> reason.
    ///   * a 1NT that is not the OPENING bid - a 1NT overcall, or a balancing 1NT after a suit
    ///     opening that was passed around.
    ///   * any auction in which 1NT is no longer the contract (they raised or ran).
    ///   * a 1NT that has been doubled or redoubled.
    ///
    /// Because the scope is READ rather than copied, widening it on the bidding side - passed-hand
    /// Cappelletti, interference over our Cappelletti bid, an explicit doubled/redoubled rule -
    /// changes what Play does during card play with NO Play-side edit.  That is the entire design
    /// goal: the play engine must not carry a second, drifting definition of the agreement.
    ///
    /// CONCEALED-HAND SAFETY.  The reconstructed <see cref="BridgeBidding.Game"/> is given NO deal.
    /// <c>Game.Deal</c> pre-fills every direction with null, so every <c>PositionState</c> is built
    /// with a null private hand summary and <c>AppliesAt</c> reads only the auction, the roles and
    /// the contract.  No card any seat holds can influence the answer, because no card is supplied.
    ///
    /// COST.  Reconstructing a <see cref="BridgeBidding.BiddingState"/> replays the prefix through
    /// the full engine, so this is only ever called after Play's cheap structural test has already
    /// narrowed the call to "a 2-level call or double directly over an opening 1NT".
    /// </summary>
    public static class CappellettiScope
    {
        /// <summary>
        /// Asks the authoritative engine whether the Cappelletti trigger is live for the seat that
        /// is about to make <c>chronologicalAuction[callIndex]</c>.
        /// </summary>
        /// <param name="chronologicalAuction">
        /// The complete auction in chronological order starting with the dealer - exactly the order
        /// <see cref="BridgeBidHistory"/> produces and <see cref="InterpretedBid.History"/> carries.
        /// </param>
        /// <param name="callIndex">The index of the call being interpreted.  Calls at or after it are ignored.</param>
        /// <param name="options">Carries the resolved configuration and the legacy Cappelletti flag.</param>
        public static CappellettiScopeAnswer Ask(
            IReadOnlyList<int> chronologicalAuction, int callIndex, BridgeBotOptions options)
        {
            return AskCore(chronologicalAuction, callIndex, 0, null, options);
        }

        /// <summary>
        /// Asks the authoritative engine whether the Cappelletti trigger is live for ONE NAMED SEAT at
        /// the end of a whole auction, rather than for whoever happens to be next to call.
        ///
        /// This is the form the engine's own published trigger truth table is written in: a dealer, an
        /// auction and a seat, plus the answer the engine gives for that seat.  Play's production path
        /// never needs it - it always interprets the call about to be made, which is <see cref="Ask"/> -
        /// but a cross-check that restated each table row as "the auction truncated to the point where
        /// this seat is next" would compare a paraphrase of the engine's question instead of the
        /// question itself, and several published rows cannot be restated that way without changing
        /// WHICH gate condition decides them.  Asking about the named seat removes the paraphrase.
        /// </summary>
        /// <param name="chronologicalAuction">The complete auction, in order, starting with the dealer.</param>
        /// <param name="dealerSeatOrdinal">The dealer as 0=North, 1=East, 2=South, 3=West - the ordinals <c>BridgeBidding.Direction</c> uses.</param>
        /// <param name="probedSeatOrdinal">The seat to ask about, on the same ordinals.</param>
        public static CappellettiScopeAnswer AskForSeat(
            IReadOnlyList<int> chronologicalAuction,
            int dealerSeatOrdinal,
            int probedSeatOrdinal,
            BridgeBotOptions options)
        {
            return AskCore(chronologicalAuction,
                chronologicalAuction == null ? 0 : chronologicalAuction.Count,
                dealerSeatOrdinal, probedSeatOrdinal, options);
        }

        private static CappellettiScopeAnswer AskCore(
            IReadOnlyList<int> chronologicalAuction, int callIndex, int dealerSeatOrdinal,
            int? probedSeatOrdinal, BridgeBotOptions options)
        {
            if (chronologicalAuction == null || options == null)
                return CappellettiScopeAnswer.CouldNotAsk;

            if (callIndex < 0 || callIndex > chronologicalAuction.Count)
                return CappellettiScopeAnswer.CouldNotAsk;

            if (dealerSeatOrdinal < 0 || dealerSeatOrdinal > 3)
                return CappellettiScopeAnswer.CouldNotAsk;

            if (probedSeatOrdinal.HasValue && (probedSeatOrdinal.Value < 0 || probedSeatOrdinal.Value > 3))
                return CappellettiScopeAnswer.CouldNotAsk;

            //  Which convention string to probe with.  The trigger position is VARIANT-INDEPENDENT -
            //  both treatments fire in the same place and differ only in which denomination carries
            //  which hand type - so when only the legacy boolean flag is set, and no explicit
            //  variant was configured, the probe still has something true to ask with.  When the
            //  family is off entirely there is nothing to ask and the answer is not "out of scope",
            //  it is "the question does not arise".
            var probeConventions = ProbeConventions(options);
            if (probeConventions == null)
                return CappellettiScopeAnswer.CouldNotAsk;

            try
            {
                var game = new BridgeBidding.Game
                {
                    //  On the production path the prefix is already chronological from the dealer, so
                    //  the absolute direction of the dealer is irrelevant: everything AppliesAt reads
                    //  (opening bid, roles, contract, whose turn it is) is relative to it.  AskForSeat
                    //  passes the real dealer because it names the probed seat absolutely.
                    Dealer = (BridgeBidding.Direction)dealerSeatOrdinal,
                    Vulnerable = BridgeBidding.Vulnerable.None,
                    BidSystemNS = options.Configuration.BidSystemIdentifier,
                    BidSystemEW = options.Configuration.BidSystemIdentifier,
                    ConventionsNS = probeConventions,
                    ConventionsEW = probeConventions,
                    //  Deal is deliberately left empty - see the CONCEALED-HAND SAFETY note above.
                };

                for (var i = 0; i < callIndex; i++)
                    game.Auction.Add(BridgitAdapter.ToBridgitBid(chronologicalAuction[i]));

                var state = new BridgeBidding.BiddingState(game);

                //  After replaying callIndex calls, NextToAct is the seat that makes call[callIndex].
                var position = probedSeatOrdinal.HasValue
                    ? state.Positions[(BridgeBidding.Direction)probedSeatOrdinal.Value]
                    : state.NextToAct;

                return global::BridgeBidding.Cappelletti.AppliesAt(position)
                    ? CappellettiScopeAnswer.Applies
                    : CappellettiScopeAnswer.DoesNotApply;
            }
            catch (Exception)
            {
                //  The engine refused the reconstructed auction.  Reported as its own answer rather
                //  than silently folded into DoesNotApply, so a caller (or a test) can tell "the
                //  agreement does not cover this" from "Play failed to ask".
                return CappellettiScopeAnswer.CouldNotAsk;
            }
        }

        /// <summary>
        /// The gate <see cref="Cappelletti"/> actually applies: the trigger is live unless the
        /// authoritative engine said it is not.  A <see cref="CappellettiScopeAnswer.CouldNotAsk"/>
        /// deliberately does NOT veto the claim - falling back to "no convention" there would
        /// silently substitute natural bidding while the caller's configuration says Cappelletti is
        /// on, which is the one substitution this feature must never make quietly.  Every fixture in
        /// the test suites asserts the answer was one of the two real ones, so the fallback cannot
        /// hide behind a green run.
        /// </summary>
        public static bool TriggerIsLive(
            IReadOnlyList<int> chronologicalAuction, int callIndex, BridgeBotOptions options)
        {
            return Ask(chronologicalAuction, callIndex, options) != CappellettiScopeAnswer.DoesNotApply;
        }

        private static string ProbeConventions(BridgeBotOptions options)
        {
            if (options.Configuration.PlaysCappellettiFamily)
                return options.Configuration.ConventionsSpecification;

            //  Legacy channel: options.withCappelletti with no explicit variant.  Ask the scope
            //  question with the standard identifier; the answer is the same for both variants.
            return options.withCappelletti ? BridgeBidding.BiddingIdentifiers.Cappelletti : null;
        }
    }
}
