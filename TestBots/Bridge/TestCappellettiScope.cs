using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Trickster.Bots;
using Trickster.cloud;

namespace TestBots.Bridge
{
    /// <summary>
    /// WHERE THE CAPPELLETTI TRIGGER SCOPE COMES FROM, and proof that Play does not invent one.
    ///
    /// EXECUTION LAYER: in-process library calls against <c>TricksterBots.dll</c>.  Every assertion
    /// here reads a value the engine computed; nothing is a source-text scan.
    ///
    /// The point of this file is narrow and deliberate.  <c>Trickster.Bots.Cappelletti</c> has a cheap
    /// structural shape test - "a 2-level call or a double in the overcall phase whose last non-pass
    /// predecessor is an opening 1NT".  That test is NECESSARY BUT NOT SUFFICIENT: it also fires on a
    /// passed hand and on the overcaller's second call, which the authoritative BridgeMind-Bidding
    /// treatment explicitly excludes and publishes as gaps.  Claiming Cappelletti there would read a
    /// natural club overcall as "one long suit, denomination unknown", which sends the opening lead
    /// away from the suit partner actually promised.
    ///
    /// So Play now asks <c>BridgeBidding.Cappelletti.AppliesAt</c> through
    /// <see cref="CappellettiScope"/>.  These tests pin the answers that predicate gives at the
    /// coordinated Bidding pin, and - more importantly - pin the COUPLING: whatever the predicate
    /// says, Play's interpretation must agree with it.  When the bidding side widens the scope
    /// (passed-hand Cappelletti, interference, doubled/redoubled 1NT), the coupling arms keep passing
    /// with no Play-side edit and only the situation-recording arms need a new expected value.
    /// </summary>
    [TestClass]
    public class TestCappellettiScope
    {
        private const int Pass = BidBase.Pass;
        private const int Double = BridgeBid.Double;
        private const int Redouble = BridgeBid.Redouble;

        private static int Bid(int level, Suit suit) => new DeclareBid(level, suit);

        private static int NT(int level) => new DeclareBid(level, Suit.Unknown);

        private static BridgeBiddingConfiguration Config(
            string system = null, string conventions = null, string variant = null)
        {
            var config = BridgeBiddingConfiguration.Resolve(system, conventions, variant, null, out var error);
            Assert.IsNull(error, $"Resolve should have succeeded but reported: {error}");
            Assert.IsNotNull(config);
            return config;
        }

        private static BridgeBotOptions Options(
            BridgeBiddingConfiguration config = null, BridgeOptions bridgeOptions = null)
        {
            return new BridgeBotOptions(bridgeOptions ?? new BridgeOptions(), config);
        }

        private static CappellettiScopeAnswer Scope(
            IEnumerable<int> auction, int callIndex, BridgeBotOptions options)
        {
            return CappellettiScope.Ask(auction.ToList(), callIndex, options);
        }

        private static List<InterpretedBid> Interpret(IEnumerable<int> auction, BridgeBotOptions options)
        {
            return InterpretedBid.InterpretHistory(new BridgeBidHistory(auction.ToList()), options);
        }

        private static bool PlayClaimsCappelletti(IEnumerable<int> auction, int callIndex, BridgeBotOptions options)
        {
            return Interpret(auction, options)[callIndex].BidConvention == BidConvention.Cappelletti;
        }

        //  ── the position the convention exists for ───────────────────────────────────────────────

        [TestMethod]
        public void TheDirectSeatOvercallOfAOneNotrumpOpeningIsInsideTheAuthoritativeScope()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  1NT - (2D about to be bid by the opener's LHO, first call, uncontested, undoubled)
            Assert.AreEqual(CappellettiScopeAnswer.Applies, Scope(new[] { NT(1) }, 1, options));

            //  and the balancing seat is inside it too: 1NT - P - P - (2C)
            Assert.AreEqual(CappellettiScopeAnswer.Applies,
                Scope(new[] { NT(1), Pass, Pass }, 3, options),
                "the balancing seat has not yet called, so it is still the seat's first non-pass call");
        }

        [TestMethod]
        public void TheModifiedTreatmentHasExactlyTheSameTriggerScopeAsTheStandardOne()
        {
            //  The two variants differ in which denomination carries which hand type, never in WHERE
            //  the convention fires.  Pinning that keeps a future pin advance from having to change
            //  the scope probe, which asks the question with whichever variant is configured.
            var standard = Options(Config(null, "Cappelletti"));
            var modified = Options(Config(null, "ModifiedCappelletti"));

            var auctions = new List<(string name, int[] auction, int index)>
            {
                ("direct seat", new[] { NT(1) }, 1),
                ("balancing seat", new[] { NT(1), Pass, Pass }, 3),
                ("passed hand", new[] { Pass, NT(1), Pass, Pass }, 4),
                ("1NT overcall", new[] { Bid(1, Suit.Diamonds), NT(1) }, 2),
                ("2NT opening", new[] { NT(2) }, 1),
                ("strong club opening", new[] { Bid(1, Suit.Clubs) }, 1),
                ("they raised to 2NT", new[] { NT(1), NT(2) }, 2),
                ("their 1NT was doubled", new[] { NT(1), Double }, 2),
                ("their 1NT was redoubled", new[] { NT(1), Double, Redouble }, 3),
            };

            foreach (var (name, auction, index) in auctions)
            {
                Assert.AreEqual(Scope(auction, index, standard), Scope(auction, index, modified),
                    $"{name}: the two Cappelletti treatments must not disagree about where they apply");
            }
        }

        //  ── the three situations the bidding side is completing ──────────────────────────────────

        /// <summary>
        /// PASSED HAND.  <c>P - 1NT - P - P - 2C</c>: the 2C bidder passed first, so this is not the
        /// seat's first non-pass call.  Play's own phase model reaches this call with
        /// <c>BidPhase.Overcall</c> (through the "my rho is responding" rule) and its structural shape
        /// test passes - the last non-pass call really is an opening 1NT.  Without the authoritative
        /// scope check Play claims Cappelletti here; the published treatment says a passed hand falls
        /// through to the natural overcall ladder.  This is the concrete over-claim the scope gate
        /// removes.
        /// </summary>
        [TestMethod]
        public void APassedHandIsOutsideTheAuthoritativeTriggerScopeAndPlayDoesNotClaimIt()
        {
            var options = Options(Config(null, "Cappelletti"));
            var auction = new[] { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs) };

            //  The seat that bids 2C has already passed, so the trigger is not live for it.
            var passedHand = Scope(new[] { Pass, NT(1), Pass, Pass }, 4, options);
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, passedHand,
                "the authoritative treatment publishes a passed hand as a Cappelletti gap");

            Assert.IsFalse(PlayClaimsCappelletti(auction, 4, options),
                "Play must not read a passed-hand 2C as Cappelletti while the authoritative engine " +
                "leaves it on the natural overcall ladder");

            //  And the fresh hand one seat earlier IS inside the scope, so this is not the gate
            //  simply switching the convention off.
            Assert.IsTrue(PlayClaimsCappelletti(new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs) }, 3, options),
                "the same 2C by an unpassed hand must still be read as Cappelletti");
        }

        [TestMethod]
        public void TheOvercallersSecondCallIsOutsideTheAuthoritativeTriggerScope()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  1NT - 2C - P - P - 2NT: the 2C bidder is asked again.  Whatever it means the second
            //  time, it is not a fresh Cappelletti overcall.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                Scope(new[] { NT(1), Bid(2, Suit.Clubs), Pass, Pass, NT(2) }, 4, options));
        }

        //  ── positions that are never Cappelletti, whatever the pin says ──────────────────────────

        [TestMethod]
        public void AOneNotrumpOvercallIsNotAnOpeningSoItNeverTriggersCappelletti()
        {
            var options = Options(Config(null, "ModifiedCappelletti"));

            //  1D - 1NT: the 1NT is an overcall, so a 2C over it is not Cappelletti.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                Scope(new[] { Bid(1, Suit.Diamonds), NT(1) }, 2, options));
            Assert.IsFalse(PlayClaimsCappelletti(
                new[] { Bid(1, Suit.Diamonds), NT(1), Bid(2, Suit.Clubs) }, 2, options));
        }

        [TestMethod]
        public void ATwoNotrumpOpeningNeverTriggersCappelletti()
        {
            var options = Options(Config(null, "Cappelletti"));

            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, Scope(new[] { NT(2) }, 1, options));
            Assert.IsFalse(PlayClaimsCappelletti(new[] { NT(2), Bid(3, Suit.Clubs) }, 1, options));
        }

        [TestMethod]
        public void AStrongClubAuctionNeverTriggersCappelletti()
        {
            //  Both a natural 1C and a Precision strong 1C: neither is a 1NT opening, so a 2-level
            //  call over them belongs to whatever agreement genuinely applies, never to Cappelletti.
            var standard = Options(Config(null, "Cappelletti"));
            var precision = Options(Config("PrecisionClub", "ModifiedCappelletti"));

            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, Scope(new[] { Bid(1, Suit.Clubs) }, 1, standard));
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, Scope(new[] { Bid(1, Suit.Clubs) }, 1, precision));
            Assert.IsFalse(PlayClaimsCappelletti(new[] { Bid(1, Suit.Clubs), Bid(2, Suit.Diamonds) }, 1, standard));
            Assert.IsFalse(PlayClaimsCappelletti(new[] { Bid(1, Suit.Clubs), Bid(2, Suit.Diamonds) }, 1, precision));
        }

        [TestMethod]
        public void AOneNotrumpThatIsNoLongerTheContractNeverTriggersCappelletti()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  1NT - 2NT: they raised, so the 2-level structure no longer describes the auction.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, Scope(new[] { NT(1), NT(2) }, 2, options));

            //  1D - P - P - 1NT: a balancing 1NT after a suit opening is not the opening bid either,
            //  even though it is the first notrump call in the auction.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                Scope(new[] { Bid(1, Suit.Diamonds), Pass, Pass, NT(1) }, 4, options));
        }

        [TestMethod]
        public void ADoubleOrRedoubleOfTheirOneNotrumpTakesThePositionOutsideTheScope()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  After 1NT - X the fourth seat is the DOUBLER'S PARTNER, i.e. an advancer, so the
            //  overcall trigger is not live for it; the same holds after the redouble.  The place the
            //  doubled/redoubled gap binds in Play is the ADVANCE chain, covered by the uncontested
            //  arms below and by the card-level fixtures - and, since the pin moved to the build that
            //  reads Contract.Risk instead of the unreachable RightHandOpponent.Doubled test, also by
            //  the named-seat arm that follows.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, Scope(new[] { NT(1), Double }, 2, options));
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                Scope(new[] { NT(1), Double, Redouble }, 3, options));
        }

        /// <summary>
        /// The doubled/redoubled guard became REACHABLE when the engine moved it from
        /// <c>!RightHandOpponent.Doubled</c> - which no RoleRound-1 overcaller could ever trip, since
        /// only our own side may double the opponents' contract - to <c>Contract.Risk == Undoubled</c>.
        /// These three positions are the ones that arm now decides, asked about the NAMED seat rather
        /// than about whoever is next to call, which is how the engine's own published truth table
        /// phrases them.
        /// </summary>
        [TestMethod]
        public void TheRedoubledOneNotrumpGuardIsReachableForANamedSeatAndPlayHonoursIt()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  1NT - X - P - P - XX, asking about East, who doubled.  1NT is still the contract and
            //  East is still the overcaller; what excludes it now is the redouble itself.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                CappellettiScope.AskForSeat(
                    new[] { NT(1), Double, Pass, Pass, Redouble }, 0, 1, options),
                "a redouble of their 1NT takes the position outside the agreement");

            //  The same auction BEFORE the redouble: East's double is the Cappelletti penalty double
            //  and the trigger is live.  Without this control the arm above would pass on a gate that
            //  simply answers "no" to everything.
            Assert.AreEqual(CappellettiScopeAnswer.Applies,
                CappellettiScope.AskForSeat(new[] { NT(1) }, 0, 1, options),
                "the direct-seat overcaller is inside the trigger, so the arm above is not vacuous");

            //  1NT - X - XX, asking about West: not the overcaller, so the trigger cannot be live.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                CappellettiScope.AskForSeat(new[] { NT(1), Double, Redouble }, 0, 3, options));

            //  1NT - 2C - 2D, asking about West: an opponent bid over our artificial overcall, and
            //  West is the advancer.  Play's uncontested gate handles the advance side; this pins that
            //  the scope probe agrees about the seat.
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                CappellettiScope.AskForSeat(
                    new[] { NT(1), Bid(2, Suit.Clubs), Bid(2, Suit.Diamonds) }, 0, 3, options));
        }

        [TestMethod]
        public void TheTriggerScopeAnswerDependsOnlyOnTheAuctionDealerAndConfiguration()
        {
            //  AskForSeat takes three integers and an options object: there is no hand parameter to
            //  pass, and the reconstructed Game is given no deal, so every PositionState it builds has
            //  a null private hand summary.  This pins the observable consequence - the answer varies
            //  with the configuration and with nothing else that a caller could vary - and confirms the
            //  trigger scope is variant-independent, which is why the probe can ask with either token.
            var auction = new[] { NT(1), Double, Pass, Pass, Redouble };

            var standard = CappellettiScope.AskForSeat(auction, 0, 1, Options(Config(null, "Cappelletti")));
            var modified = CappellettiScope.AskForSeat(auction, 0, 1, Options(Config(null, "ModifiedCappelletti")));
            var withSystem = CappellettiScope.AskForSeat(auction, 0, 1, Options(Config("PrecisionClub", "ModifiedCappelletti")));

            Assert.AreEqual(standard, modified, "the trigger scope is variant-independent");
            Assert.AreEqual(standard, withSystem, "the trigger scope does not depend on the system either");
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply, standard);

            //  A different SEAT in the same auction gets a different answer, so the seat argument is
            //  genuinely consulted and not folded into the auction.
            Assert.AreNotEqual(standard, CappellettiScope.AskForSeat(new[] { NT(1) }, 0, 1,
                Options(Config(null, "Cappelletti"))));
        }

        //  ── the advance chain: only a Pass in between ────────────────────────────────────────────

        [TestMethod]
        public void AnAdvanceAfterInterferenceIsNotReadWithTheUncontestedCappellettiTable()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  (1NT) - 2C - (X) - P.  Uncontested, passing the one-suited 2C shows six clubs.  Over a
            //  double the authoritative engine hands the position to the generic competitive ladder,
            //  so Play must not publish the six-club promise either.
            var contested = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Double, Pass }, options)[3];
            Assert.AreEqual(0, contested.HandShape[Suit.Clubs].Min,
                "a pass over interference must not be read as '6+ clubs in the denomination partner bid'");

            var uncontested = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Pass, Pass }, options)[3];
            Assert.AreEqual(6, uncontested.HandShape[Suit.Clubs].Min,
                "the same pass, uncontested, still shows six clubs - the gate is about interference, " +
                "not about switching the convention off");
        }

        [TestMethod]
        public void AnAdvanceAfterARedoubleOfOurPenaltyDoubleIsNotReadAsAWeakRunOut()
        {
            var options = Options(Config(null, "Cappelletti"));

            //  (1NT) - X - (XX) - 2C.  Uncontested, 2C over the penalty double is a weak run-out
            //  promising five clubs.  Over the redouble the engine falls through, so Play must too.
            var contested = Interpret(new[] { NT(1), Double, Redouble, Bid(2, Suit.Clubs) }, options)[3];
            Assert.AreEqual(0, contested.HandShape[Suit.Clubs].Min,
                "a run-out over a redouble is not part of the published agreement");

            var uncontested = Interpret(new[] { NT(1), Double, Pass, Bid(2, Suit.Clubs) }, options)[3];
            Assert.AreEqual(5, uncontested.HandShape[Suit.Clubs].Min,
                "uncontested, the same 2C is still the weak run-out with 5+ clubs");
        }

        [TestMethod]
        public void ARebidChainWithInterferenceAnywhereInItIsNotReadWithTheCappellettiTable()
        {
            var options = Options(Config(null, "ModifiedCappelletti"));

            //  Modified: (1NT) - 2D - (P) - 2H relay - (P) - P shows six hearts, because 2H is above
            //  hearts and there is no room to name it.  That continuation is the defining detail of
            //  the modified variant and must survive.
            var clean = Interpret(
                new[] { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Pass }, options);
            Assert.AreEqual(BidConvention.Waiting, clean[3].BidConvention, "2H is the modified relay ask");
            Assert.AreEqual(0, clean[3].HandShape[Suit.Hearts].Min, "the relay promises nothing about hearts");
            Assert.AreEqual(6, clean[5].HandShape[Suit.Hearts].Min, "passing the modified relay shows six hearts");

            //  The same six calls with a double substituted for the opener's pass over our 2D: the
            //  relay-pass meaning must NOT be claimed, because the chain is contested.
            var contested = Interpret(
                new[] { NT(1), Bid(2, Suit.Diamonds), Double, Bid(2, Suit.Hearts), Pass, Pass }, options);
            Assert.AreEqual(0, contested[5].HandShape[Suit.Hearts].Min,
                "with interference over our Cappelletti bid the modified relay-pass meaning is off");
        }

        //  ── the coupling: Play's claim follows the authoritative answer, wherever it moves ───────

        [TestMethod]
        public void PlayClaimsTheOvercallExactlyWhenTheAuthoritativeScopeSaysItApplies()
        {
            //  This is the arm that survives a pin advance unchanged.  It does not hard-code which
            //  side of the line each situation is on; it asserts the two never disagree.  If the
            //  bidding side starts covering passed hands, AppliesAt flips, Play's claim flips with it,
            //  and this arm stays green while the situation-recording arms above are the ones a
            //  coordinator has to re-read.
            var fixtures = new List<(string name, int[] auction, int index)>
            {
                ("direct seat", new[] { NT(1), Bid(2, Suit.Diamonds) }, 1),
                ("balancing seat", new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs) }, 3),
                ("passed hand", new[] { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs) }, 4),
                ("penalty double", new[] { NT(1), Double }, 1),
                ("balancing penalty double", new[] { NT(1), Pass, Pass, Double }, 3),
                ("passed-hand penalty double", new[] { Pass, NT(1), Pass, Pass, Double }, 4),
            };

            foreach (var variant in new[] { "Cappelletti", "ModifiedCappelletti" })
            {
                var options = Options(Config(null, variant));
                foreach (var (name, auction, index) in fixtures)
                {
                    var answer = Scope(auction.Take(index).ToList(), index, options);
                    Assert.AreNotEqual(CappellettiScopeAnswer.CouldNotAsk, answer,
                        $"{variant} / {name}: Play failed to ask the authoritative engine, so this " +
                        $"fixture proves nothing about the coupling");

                    var claimed = PlayClaimsCappelletti(auction, index, options);
                    Assert.AreEqual(answer == CappellettiScopeAnswer.Applies, claimed,
                        $"{variant} / {name}: Play's card-play interpretation claims Cappelletti={claimed} " +
                        $"while the authoritative trigger scope says {answer}");
                }
            }
        }

        //  ── the probe must never silently fail open or closed ────────────────────────────────────

        [TestMethod]
        public void TheScopeProbeIsAnsweredByTheEngineForEveryFixtureInTheseSuites()
        {
            //  CappellettiScope.TriggerIsLive deliberately treats CouldNotAsk as "do not veto", so a
            //  reconstruction failure would fall back to Play's structural shape test rather than
            //  silently substituting natural bidding.  That fallback must never be exercised: this
            //  arm walks every auction prefix these suites use and requires a real answer.
            var options = Options(Config(null, "Cappelletti"));
            var auctions = new List<int[]>
            {
                new[] { NT(1), Bid(2, Suit.Diamonds) },
                new[] { NT(1), Bid(2, Suit.Clubs) },
                new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs) },
                new[] { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs) },
                new[] { NT(1), Bid(2, Suit.Diamonds), Pass, Bid(2, Suit.Hearts), Pass, Pass },
                new[] { NT(1), Bid(2, Suit.Clubs), Pass, Pass },
                new[] { NT(1), Bid(2, Suit.Clubs), Double, Pass },
                new[] { NT(1), Double, Pass, Bid(2, Suit.Clubs) },
                new[] { NT(1), Double, Redouble, Bid(2, Suit.Clubs) },
                new[] { NT(1), Bid(2, Suit.Clubs), Pass, Bid(2, Suit.Diamonds), NT(3), Pass, Pass, Pass },
                new[] { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass },
                new[] { NT(1), Bid(2, Suit.Clubs), Double, Pass, NT(3), Pass, Pass, Pass },
                new[] { NT(1), Double, Redouble, Bid(2, Suit.Clubs), NT(3), Pass, Pass, Pass },
                new[] { Bid(1, Suit.Diamonds), NT(1), Bid(2, Suit.Clubs) },
                new[] { NT(2), Bid(3, Suit.Clubs) },
                new[] { Bid(1, Suit.Clubs), Bid(2, Suit.Diamonds) },
            };

            var asked = 0;
            foreach (var auction in auctions)
            {
                for (var index = 0; index < auction.Length; index++)
                {
                    var answer = Scope(auction, index, options);
                    Assert.AreNotEqual(CappellettiScopeAnswer.CouldNotAsk, answer,
                        $"the engine could not be asked about index {index} of " +
                        $"{string.Join(" ", auction.Select(Describe))}; the fallback would have hidden that");
                    asked++;
                }
            }

            Assert.IsTrue(asked > 40, $"expected to probe every call of every fixture, probed {asked}");
        }

        [TestMethod]
        public void WithNoCappellettiConfiguredThereIsNoScopeQuestionToAsk()
        {
            //  CouldNotAsk here is the honest answer, not a failure: the family is off, so the
            //  convention interpreter is never reached in the first place (InterpretedBid guards it
            //  with options.withCappelletti) and no claim can be made either way.
            Assert.AreEqual(CappellettiScopeAnswer.CouldNotAsk,
                Scope(new[] { NT(1) }, 1, Options(Config())));
            Assert.IsFalse(PlayClaimsCappelletti(new[] { NT(1), Bid(2, Suit.Diamonds) }, 1, Options(Config())));
        }

        [TestMethod]
        public void TheLegacyWithCappellettiFlagStillReachesTheAuthoritativeScope()
        {
            //  The pre-configuration channel carries no variant, and the trigger position is
            //  variant-independent, so the scope probe must still be asked - and still exclude a
            //  passed hand - for callers that only set the legacy boolean.
            var legacy = Options(Config(), new BridgeOptions { withCappelletti = true });

            Assert.AreEqual(CappellettiScopeAnswer.Applies, Scope(new[] { NT(1) }, 1, legacy));
            Assert.AreEqual(CappellettiScopeAnswer.DoesNotApply,
                Scope(new[] { Pass, NT(1), Pass, Pass }, 4, legacy));
            Assert.IsTrue(PlayClaimsCappelletti(new[] { NT(1), Bid(2, Suit.Diamonds) }, 1, legacy),
                "the legacy flag must keep working exactly as it did before the scope gate existed");
        }

        private static string Describe(int bidValue)
        {
            switch (bidValue)
            {
                case BidBase.Pass: return "P";
                case BridgeBid.Double: return "X";
                case BridgeBid.Redouble: return "XX";
                default:
                    var db = new DeclareBid(bidValue);
                    return $"{db.level}{(db.suit == Suit.Unknown ? "NT" : db.suit.ToString().Substring(0, 1))}";
            }
        }
    }
}
