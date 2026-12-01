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
                "with the CappellettiAfterPass agreement OFF - which is the default and what a bare " +
                "variant token means - the engine's own answer for a passed hand is PassedHandAgreementOff" +
                "NaturalLadder, i.e. a modelled natural answer and NOT a Cappelletti trigger");

            Assert.IsFalse(PlayClaimsCappelletti(auction, 4, options),
                "Play must not read a passed-hand 2C as Cappelletti while the authoritative engine " +
                "leaves it on the natural overcall ladder");

            //  And the fresh hand one seat earlier IS inside the scope, so this is not the gate
            //  simply switching the convention off.
            Assert.IsTrue(PlayClaimsCappelletti(new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs) }, 3, options),
                "the same 2C by an unpassed hand must still be read as Cappelletti");
        }

        /// <summary>
        /// THE POSITION 9aaa17d ADDED: the same seat, the same auction, the same 2C, with the
        /// CappellettiAfterPass sub-agreement agreed.  This is a MINIMAL PAIR with the arm above - one
        /// token on the wire is the only difference - and it proves three things at once: Play's
        /// resolver carries the token instead of deleting it, the scope probe follows the engine to the
        /// newly modelled position, and the interpreter's claim moves with the scope answer rather than
        /// with the shape of the auction.
        /// </summary>
        [TestMethod]
        public void TheSamePassedHandIsInsideTheScopeOnceTheAfterPassAgreementIsAgreed()
        {
            var agreed = Options(BridgeBiddingConfiguration.Resolve(
                null, "Cappelletti,CappellettiAfterPass", null, null, out var error));
            Assert.IsNull(error, $"Play's resolver refused the after-pass token: {error}");
            Assert.IsTrue((agreed.Configuration.ConventionsSpecification ?? "").Contains("CappellettiAfterPass"),
                "Play's resolver must carry the engine's canonical spec, not rebuild it from its own " +
                "variant enum - dropping this token is the defect fixed at Play f4ae425");

            var auction = new[] { Pass, NT(1), Pass, Pass, Bid(2, Suit.Clubs) };

            Assert.AreEqual(CappellettiScopeAnswer.Applies,
                Scope(new[] { Pass, NT(1), Pass, Pass }, 4, agreed),
                "the engine's Published reason for this seat with the agreement on is " +
                "PassedHandOverTheirOneNotrump, so Play must hear the same answer");

            Assert.IsTrue(PlayClaimsCappelletti(auction, 4, agreed),
                "Play's card-play interpretation must read the passed-hand 2C as the convention call " +
                "once the pair agreed it");

            //  The unpassed hand is unaffected by the token: it was already in scope.
            Assert.IsTrue(PlayClaimsCappelletti(new[] { NT(1), Pass, Pass, Bid(2, Suit.Clubs) }, 3, agreed),
                "the token must not narrow the scope for a hand that never passed");
        }

        /// <summary>
        /// A token that is illegal on its own must not be accepted by Play's resolver either - the
        /// sub-agreement has no meaning without one of the two variants (engine:
        /// <c>ConventionSet</c> refuses it, BiddingIdentifiers.SubAgreementDependencies).
        /// </summary>
        [TestMethod]
        public void TheAfterPassTokenAloneIsRefusedByPlaysResolver()
        {
            var config = BridgeBiddingConfiguration.Resolve(null, "CappellettiAfterPass", null, null, out var error);
            Assert.IsTrue(error != null || config == null,
                "Play accepted the sub-agreement without a Cappelletti variant, which the authoritative " +
                "engine refuses; Play would then bid a variant the pair never agreed");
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

            //  UPDATED for the Bidding pin at 9aaa17d, disclosed old->new.  OLD justification: this was
            //  the published 'interference over our Cappelletti bid' GAP, so Play fell through to the
            //  generic competitive ladder.  NEW: the position is MODELLED (export modelledPosition
            //  AdvancerOverTheirInterference) and the engine's interference ladder answers it - but the
            //  rung for PASS is "no fit and nothing to describe now", which publishes no length, so the
            //  asserted outcome is unchanged while its reason is not: the silence is now an AGREED
            //  answer, not an unimplemented one.  The rungs that do publish a promise over interference
            //  (a new suit, 2NT, the takeout double) have their own arms below.
            var contested = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Double, Pass }, options)[3];
            Assert.AreEqual(0, contested.HandShape[Suit.Clubs].Min,
                "over their double the interference ladder's pass is 'nothing to describe now', so it " +
                "must not be read as the uncontested '6+ clubs in the denomination partner bid'");

            var uncontested = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Pass, Pass }, options)[3];
            Assert.AreEqual(6, uncontested.HandShape[Suit.Clubs].Min,
                "the same pass, uncontested, still shows six clubs - the gate is about interference, " +
                "not about switching the convention off");
        }

        [TestMethod]
        public void ANewSuitByTheAdvancerOverTheirInterferenceIsNaturalFiveCardAndTheDoubleIsTakeout()
        {
            //  THE POSITIONS 9aaa17d ADDED TO THE AGREEMENT, asserted at the interpretation layer.
            //  The engine publishes both of them (BridgeBidder/Conventions/Cappelletti.cs
            //  InterferenceLadder: Shows(bid, Shape(suit,5,13)) and the takeout double with
            //  Shape(theirSuit,0,2) + Shape(each other,3,13)), so Play must publish the same - a
            //  leader drawing the wrong inference about partner's suit is the failure this prevents.
            var options = Options(Config(null, "Cappelletti"));

            //  (1NT)-2C-(2H)-2S: natural, 5+ spades, non-forcing, capped at ten.
            var suit = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Bid(2, Suit.Hearts), Bid(2, Suit.Spades) }, options)[3];
            Assert.AreEqual(5, suit.HandShape[Suit.Spades].Min,
                "the ladder's new suit is natural 5+, so the lead must be able to find spades");
            Assert.AreEqual(0, suit.HandShape[Suit.Hearts].Min, "it promises nothing about their suit");

            //  (1NT)-2C-(2H)-X: takeout of the unbid suits, NOT the penalty double Play's generic
            //  advance reading gives it.  This one was a real disagreement before the fix: Play
            //  published "Penalty double" for a call the agreement defines as shortness.
            var takeout = Interpret(new[] { NT(1), Bid(2, Suit.Clubs), Bid(2, Suit.Hearts), Double }, options)[3];
            Assert.AreEqual(BidConvention.TakeoutDouble, takeout.BidConvention,
                $"a double of their interfering suit is takeout, got '{takeout.Description}'");
            Assert.IsTrue(takeout.HandShape[Suit.Hearts].Max <= 2,
                "a takeout double must publish shortness in their suit");
            Assert.IsTrue(takeout.HandShape[Suit.Diamonds].Min >= 3 && takeout.HandShape[Suit.Spades].Min >= 3,
                "and length in the suits partner may play");
        }

        [TestMethod]
        public void ARebidByTheOvercallerOverTheirInterferenceKeepsItsNaturalLengthPromise()
        {
            //  (1NT)-2C-(P)-2D-(3C)-3D: partner relayed, they interfered at the 3-level, and the
            //  overcaller bids its own suit.  Engine: PositionOvercallerRebidOverTheirInterference,
            //  `naming && rung == Rung.OneSuited ? 6 : 5` - six clubs/diamonds for a one-suited
            //  overcall, five otherwise.  Play published nothing here before 9aaa17d was mirrored, so
            //  the partner's suit was invisible to the opening leader; this arm holds the two together.
            var options = Options(Config(null, "Cappelletti"));

            var rebid = Interpret(new[]
            {
                NT(1), Bid(2, Suit.Clubs), Pass, Bid(2, Suit.Diamonds), Bid(3, Suit.Clubs), Bid(3, Suit.Diamonds)
            }, options)[5];

            Assert.AreEqual(6, rebid.HandShape[Suit.Diamonds].Min,
                $"a one-suited overcaller's own suit over their interference is 6+, got '{rebid.Description}'");

            //  The advancer's own new suit over their interference is five, not six - the length
            //  follows the engine's rule that only the one-suited OVERCALLER names six.
            var advancer = Interpret(new[]
            {
                NT(1), Bid(2, Suit.Clubs), Bid(2, Suit.Diamonds), Bid(2, Suit.Hearts)
            }, options)[3];
            Assert.AreEqual(5, advancer.HandShape[Suit.Hearts].Min,
                $"the advancer's natural suit over their interference is 5+, got '{advancer.Description}'");
            Assert.IsTrue(advancer.Points.Max <= 10,
                "and it is non-forcing, capped at the engine's ten points");
        }

        [TestMethod]
        public void AWeakRunOutOverTheirRedoubleOfOurPenaltyDoubleIsTheAgreedNaturalSuit()
        {
            //  RENAMED AND RE-AIMED for the Bidding pin at 9aaa17d, disclosed old->new.  OLD (this was
            //  `AnAdvanceAfterARedoubleOfOurPenaltyDoubleIsNotReadAsAWeakRunOut`): 'doubled or redoubled
            //  1NT' was a published GAP, so Play claimed nothing and the arm asserted HandShape 0.  NEW:
            //  AdvanceOverTheirRedouble is a modelled position and publishes Shape(suit,5,13) +
            //  Points((0,9)) for the run-out, so Play must publish the SAME promise - the old assertion
            //  was a genuine disagreement with the engine, not a conservative choice.
            var options = Options(Config(null, "Cappelletti"));

            //  (1NT)-X-(XX)-2C: the natural weak run-out, 5+ clubs.
            var contested = Interpret(new[] { NT(1), Double, Redouble, Bid(2, Suit.Clubs) }, options)[3];
            Assert.AreEqual(5, contested.HandShape[Suit.Clubs].Min,
                $"a run-out over their redouble is the agreed natural suit, got '{contested.Description}'");
            Assert.IsTrue(contested.Points.Max <= 9,
                "and it is weak, which is what makes it a run-out rather than a competitive bid");

            //  (1NT)-X-(XX)-2NT: both minors, run-out.
            var bothMinors = Interpret(new[] { NT(1), Double, Redouble, Bid(2, Suit.Unknown) }, options)[3];
            Assert.IsTrue(bothMinors.HandShape[Suit.Clubs].Min >= 4 && bothMinors.HandShape[Suit.Diamonds].Min >= 4,
                $"2NT over their redouble is both minors, got '{bothMinors.Description}'");

            //  (1NT)-X-(XX)-X: values for penalty, so partner must NOT read it as a run-out.
            var values = Interpret(new[] { NT(1), Double, Redouble, Double }, options)[3];
            Assert.IsTrue(values.Points.Min >= 15,
                $"a double of their redouble shows penalty values, got '{values.Description}'");

            //  The uncontested run-out is unchanged - the redouble is the only difference.
            var uncontested = Interpret(new[] { NT(1), Double, Pass, Bid(2, Suit.Clubs) }, options)[3];
            Assert.AreEqual(5, uncontested.HandShape[Suit.Clubs].Min,
                "uncontested, the same 2C is still the weak run-out with 5+ clubs");
        }

        [TestMethod]
        public void TheRunOutPromiseIsGatedOnTheFamilyBeingConfiguredAtAll()
        {
            //  Negative control for the arm above: with no Cappelletti configured, the same auction
            //  must publish nothing, so the promise above is demonstrably the AGREEMENT's and not a
            //  general rule about suits that Play would have applied anyway.
            var plain = Interpret(new[] { NT(1), Double, Redouble, Bid(2, Suit.Clubs) },
                Options(Config(null, null)))[3];
            Assert.AreEqual(0, plain.HandShape[Suit.Clubs].Min,
                $"without the family, Play must not claim the Cappelletti run-out; got '{plain.Description}'");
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

            //  UPDATED for the Bidding pin at 9aaa17d, disclosed old->new.  OLD: their double three
            //  calls earlier killed the whole chain (a chain-wide interference test), so the pass was
            //  asserted silent.  NEW: the engine decides each seat by what immediately precedes it and
            //  says plainly that a double does not delete the agreement, so partner's relay-pass here
            //  IS the agreed six-heart meaning.  The interference that does stop it - their BID in
            //  front of this seat - is the next fixture.
            var contested = Interpret(
                new[] { NT(1), Bid(2, Suit.Diamonds), Double, Bid(2, Suit.Hearts), Pass, Pass }, options);
            Assert.AreEqual(6, contested[5].HandShape[Suit.Hearts].Min,
                "their double of our convention call does not delete the relay-pass meaning: the engine " +
                "reaches this seat over a pass, so Play must show the six hearts it now publishes");

            var bidInFront = Interpret(
                new[] { NT(1), Bid(2, Suit.Diamonds), Double, Bid(2, Suit.Hearts), Bid(2, Suit.Spades), Pass }, options);
            Assert.AreEqual(0, bidInFront[5].HandShape[Suit.Hearts].Min,
                "but over their 2S the pass is the interference ladder's 'nothing to describe', not the relay-pass");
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
