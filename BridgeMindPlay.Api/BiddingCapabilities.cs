using BridgeBidding;
using Trickster.Bots;

namespace BridgeMindPlay.Api
{
    /// <summary>
    /// What this service can actually be asked to play, published so a caller never has to guess - and
    /// never has to be told twice.
    ///
    /// EVERY value here is projected from <see cref="BiddingIdentifiers"/>, the same registry
    /// <c>POST /suggest-bid</c> validates against and the same one BridgeMind-Bidding publishes on
    /// <c>GET /bidding-options</c>.  There is no second list to drift.
    ///
    /// ══ "selectable" MEANS SOMETHING DIFFERENT HERE THAN ON /bidding-options ══════
    /// On BridgeMind-Bidding's <c>GET /bidding-options</c>, <c>selectable: true</c> answers "will the
    /// engine accept this token?" - and it must stay true for Precision and Cappelletti, because it
    /// does accept them and committed tests assert that.
    ///
    /// Here <c>selectable</c> answers a PRODUCT question: "may a user be offered this today?"  It is
    /// derived, not hand-set: <c>support == Full</c>.  Anything partially supported is therefore
    /// <c>selectable: false</c>, so a coach UI driven by this endpoint cannot contradict the engine by
    /// describing a treatment the engine only partly implements.  Both facts are published side by
    /// side - <c>support</c> and <c>selectable</c> - so the distinction is machine-readable rather than
    /// something a reader has to know.
    /// </summary>
    public sealed record BiddingCapabilitiesResponse(
        string Protocol,
        string RequestField,
        IReadOnlyList<SystemDescriptor> Systems,
        IReadOnlyList<ConventionDescriptor> Conventions,
        IReadOnlyList<string> CappellettiVariants,
        IReadOnlyList<string> PrecisionVariants,
        IReadOnlyList<RejectedTokenDescriptor> RejectedTokens,
        InterpretationDescriptor Interpretation,
        IReadOnlyList<string> Limitations,
        IReadOnlyList<WireContractDescriptor> WireContracts)
    {
        public const string ProtocolName = "bidding-config v1";

        /// <summary>
        /// The single opt-in signal a caller sends to ask for an EXTENDED response profile.
        ///
        /// It is a REQUEST-BODY field and not a header on purpose.  The production gateway in front of
        /// both services (BridgeMind-Greta <c>server/tricksterService.js</c>) forwards the browser's
        /// JSON body verbatim but attaches only <c>Content-Type</c> and <c>Accept</c>, so a body field
        /// reaches the service through the gateway that is already deployed, while a header would need
        /// the gateway changed first.  A field an older client does not send is simply absent, which is
        /// why the default profile below is the one production sees.
        /// </summary>
        public const string OptInFieldName = "explain";

        public static BiddingCapabilitiesResponse Build()
        {
            var systems = BiddingIdentifiers.SelectableSystems
                .Select(id => new SystemDescriptor(
                    id,
                    BiddingIdentifiers.AliasesForSystem(id),
                    Describe(BiddingIdentifiers.SupportForSystem(id)),
                    BiddingIdentifiers.SupportForSystem(id) == BiddingSupport.Full,
                    BiddingIdentifiers.UnsupportedContinuationsForSystem(id)))
                .ToList();

            //  One descriptor per DISTINCT convention.  Aliases collapse onto their canonical name in
            //  CanonicalConvention, so advertising them as separate entries would offer a user two
            //  checkboxes for one agreement.
            var conventions = BiddingIdentifiers.Conventions
                .Select(BiddingIdentifiers.CanonicalConvention)
                .Where(id => id is not null)
                .Distinct()
                .Select(id => new ConventionDescriptor(
                    id!,
                    BiddingIdentifiers.AliasesForConvention(id!),
                    Describe(BiddingIdentifiers.SupportForConvention(id!)),
                    BiddingIdentifiers.SupportForConvention(id!) == BiddingSupport.Full,
                    BiddingIdentifiers.IncompatibleWith(id!),
                    BiddingIdentifiers.UnsupportedContinuationsForConvention(id!),
                    //  THE FUNDAMENTALS CLAIM, PROJECTED NOT INVENTED.
                    //
                    //  Until now this response published `support` and the named gaps and nothing
                    //  else, and `support` is derived from the gap list.  A convention that honestly
                    //  declares legitimate SCOPE exclusions can never empty that list, so a consumer
                    //  reading this endpoint could not tell "every position this agreement can reach
                    //  is modelled, and two positions were never agreed" from "the engine cannot bid
                    //  this".  The one front end that asks had to keep its own pinned copy of the
                    //  answer - which is a fixture, not a capability response.
                    //
                    //  The claim now comes from the pinned engine itself, through the same
                    //  BiddingIdentifiers registry every other value on this wire comes from:
                    //  Cappelletti.FundamentalsReport replays Cappelletti.ReachablePositions through
                    //  the gate /suggest-bid actually bids through.  Nothing in this file computes,
                    //  defaults or infers it.  A build of the engine that has not measured the
                    //  claim - or that measured it and found positions unmodelled - publishes null
                    //  or `complete: false` here, and the consumer's gate stays shut.
                    FundamentalsOf(id!)))
                .ToList();

            var rejected = BiddingIdentifiers.RejectedTokens
                .Select(t => new RejectedTokenDescriptor(t.Token, t.Reason))
                .ToList();

            return new BiddingCapabilitiesResponse(
                ProtocolName,
                "biddingConfig",
                systems,
                conventions,
                BridgeBiddingConfiguration.CappellettiVariantTokens,
                //  Empty on purpose: this build implements exactly one Precision structure, and
                //  BridgeBiddingConfiguration.Resolve refuses a non-blank precisionVariant.  Publishing
                //  a variant name here would advertise a choice that is then rejected.
                Array.Empty<string>(),
                rejected,
                new InterpretationDescriptor(
                    SystemsInterpretedForCardPlay: new[]
                    {
                        BiddingIdentifiers.TwoOverOneGameForce, BiddingIdentifiers.PrecisionClub
                    },
                    ConventionsInterpretedForCardPlay: new[]
                    {
                        BiddingIdentifiers.Cappelletti, BiddingIdentifiers.ModifiedCappelletti
                    },
                    Note: "A configured system reaches both the authoritative bidding implementation " +
                          "(Game.BidSystemNS/EW, Game.ConventionsNS/EW) and the card-play interpretation " +
                          "layer. Positions the authoritative engine names as unsupported are left " +
                          "UNSET during interpretation rather than read as Standard American, so an " +
                          "unsupported auction reads fewer suits instead of inventing a length partner " +
                          "never promised."),
                new[]
                {
                    "The configuration is symmetric: one system and one Cappelletti variant for both " +
                    "partnerships. The play request carries no dealer field, so a call cannot be " +
                    "attributed to a partnership reliably and an asymmetric configuration is refused " +
                    "rather than guessed - including a biddingConfig that reuses the per-side " +
                    "vocabulary of POST /suggest-bid (systemNS/systemEW/conventionsNS/conventionsEW), " +
                    "which is collapsed when the two sides agree and answered with a 400 naming both " +
                    "values when they do not. POST /suggest-bid keeps full per-side support.",
                    "precisionVariant is reserved. This build implements exactly one Precision " +
                    "structure (BridgeMind Precision Club v1); a non-blank value is a 400.",
                    "Cappelletti is interpreted only where the authoritative BridgeMind-Bidding " +
                    "engine says the trigger is live - BridgeBidding.Cappelletti.AppliesAt is asked, " +
                    "not restated, so the scope published here always follows the pinned engine. At " +
                    "the current pin that is an unpassed hand's first call over an opponent's 1NT " +
                    "OPENING while 1NT is still the contract and it has not been doubled. Over a 1NT " +
                    "overcall, over 2NT or a strong club, on a passed hand, and after any opponent " +
                    "call other than a pass over our Cappelletti bid (including a double or a " +
                    "redouble), the position falls through to the same generic ladder the engine " +
                    "falls through to, so no Cappelletti-specific promise is invented.",
                    "Card-play interpretation does not depend on any concealed hand. It consumes only " +
                    "seat numbers and bid integers, so no inference can be drawn from a card the seat " +
                    "cannot legally see.",
                },
                BuildWireContracts());
        }

        // ── the wire contract, published rather than tribal ─────────────────────────────────
        //
        // WHY THIS EXISTS.  Production BridgeMind-Greta refuses a 200 whose top-level key set is not
        // EXACTLY the documented one, in two independent places: the gateway (`RESPONSE_SHAPES` in
        // server/tricksterService.js, which replaces an over-wide 200 with 502 trickster_unexpected_shape
        // for every request) and the browser (`parseTricksterBidResponse` in src/services/tricksterBid.js,
        // which throws unless the answer has exactly one key, "bid").  So growing a response
        // unconditionally is not a cosmetic change, it is an outage of system-AI bidding.
        //
        // The mechanism is therefore: one frozen DEFAULT profile per operation, and any richer answer
        // only for a caller that sends `explain: true`.  Publishing the profiles here - including the
        // one on the sibling bid service, marked servedHere:false so nobody thinks this process answers
        // POST /suggest-bid - gives the Greta agent and the Bidding agent one machine-readable source
        // instead of a paragraph in a report, and the gap vocabulary is projected from the same
        // registry everything else in this response is projected from, so it cannot drift.
        private static IReadOnlyList<WireContractDescriptor> BuildWireContracts() => new[]
        {
            new WireContractDescriptor(
                Service: "play",
                Path: "/suggest-card",
                ServedHere: true,
                OptInField: OptInFieldName,
                Profiles: new[]
                {
                    //  The only profile this service answers with today.  No opt-in extension exists,
                    //  so nothing a caller can send makes this response grow a key.
                    new ResponseProfileDescriptor(
                        Name: "card.v1",
                        RequiresOptIn: false,
                        Fields: new[] { "suit", "rank" },
                        GapVocabulary: Array.Empty<string>(),
                        Explain: null),
                }),
            new WireContractDescriptor(
                Service: "bid",
                Path: "/suggest-bid",
                ServedHere: false,
                OptInField: OptInFieldName,
                Profiles: new[]
                {
                    new ResponseProfileDescriptor(
                        Name: "bid.v1",
                        RequiresOptIn: false,
                        Fields: new[] { "bid" },
                        GapVocabulary: Array.Empty<string>(),
                        Explain: null),
                    new ResponseProfileDescriptor(
                        Name: "bid.v2",
                        RequiresOptIn: true,
                        //  Exactly ONE new top-level key, and everything the opt-in adds lives inside
                        //  it.  That keeps the gateway's allow-list a two-entry decision forever:
                        //  a later field added inside `explain` does not change the top-level key set.
                        Fields: new[] { "bid", "explain" },
                        GapVocabulary: PublishedGapVocabulary(),
                        Explain: new ExplainShapeDescriptor(
                            Profile: "explain.v1",
                            Fields: new[] { "profile", "gap", "supported", "system", "annotations", "languages" },
                            //  Exactly CallAnnotation.AnnotationType, lower-cased.  A kind outside
                            //  this set is a contract break, not a value to render.
                            AnnotationKinds: new[] { "alert", "announce", "convention" })),
                }),
        };

        /// <summary>
        /// Every continuation the registry names as unsupported, in registry order, deduplicated.  This
        /// is the closed vocabulary an opted-in <c>explain.gap</c> may take; a gap the engine reported
        /// that is not in this list is the drift the published list exists to prevent, and must be a 500
        /// rather than a silent drop.
        /// </summary>
        private static IReadOnlyList<string> PublishedGapVocabulary() =>
            BiddingIdentifiers.SelectableSystems
                .SelectMany(BiddingIdentifiers.UnsupportedContinuationsForSystem)
                .Where(name => name is not null)
                .Distinct(StringComparer.Ordinal)
                .ToList();

        private static string Describe(BiddingSupport support) =>
            support == BiddingSupport.Full ? "full" : "partial";

        /// <summary>
        /// Projects the pinned engine's own per-position fundamentals claim.  Returns null - and
        /// ONLY null - when the engine publishes no claim for the identifier.  This method contains
        /// no decision: it reads <see cref="BiddingIdentifiers.FundamentalsForConvention"/> and
        /// copies it.  If it ever grows a fallback, a default, or a value derived from
        /// <c>support</c>, it stops being a projection and a consumer can no longer trust the field.
        /// </summary>
        private static ConventionFundamentalsDescriptor? FundamentalsOf(string canonicalConventionId)
        {
            var claim = BiddingIdentifiers.FundamentalsForConvention(canonicalConventionId);
            return claim == null
                ? null
                : new ConventionFundamentalsDescriptor(
                    claim.Complete, claim.Modelled, claim.Unmodelled, claim.ScopeExclusions,
                    claim.ReachablePositionCount, claim.MeasuredBy);
        }
    }

    /// <summary>
    /// The engine's measured completeness claim for one convention, copied out of the pinned
    /// engine.  Null means the engine says nothing about this identifier, which is a different
    /// statement from <c>complete: false</c> and must never be collapsed into it.
    /// </summary>
    public sealed record ConventionFundamentalsDescriptor(
        bool Complete,
        IReadOnlyList<string> Modelled,
        IReadOnlyList<string> Unmodelled,
        IReadOnlyList<string> ScopeExclusions,
        int ReachablePositionCount,
        string MeasuredBy);

    public sealed record SystemDescriptor(
        string Id,
        IReadOnlyList<string> Aliases,
        string Support,
        bool Selectable,
        IReadOnlyList<string> UnsupportedContinuations);

    public sealed record ConventionDescriptor(
        string Id,
        IReadOnlyList<string> Aliases,
        string Support,
        bool Selectable,
        IReadOnlyList<string> IncompatibleWith,
        IReadOnlyList<string> UnsupportedContinuations,
        ConventionFundamentalsDescriptor? Fundamentals);

    public sealed record RejectedTokenDescriptor(string Token, string Reason);

    public sealed record InterpretationDescriptor(
        IReadOnlyList<string> SystemsInterpretedForCardPlay,
        IReadOnlyList<string> ConventionsInterpretedForCardPlay,
        string Note);

    /// <summary>
    /// One HTTP operation whose response shape a caller must be able to predict.
    /// </summary>
    /// <param name="Service">"play" (this deployment) or "bid" (the sibling bidding deployment).</param>
    /// <param name="Path">The operation's path on that service.</param>
    /// <param name="ServedHere">
    /// False for the bid service: this process does NOT answer <c>POST /suggest-bid</c>, it only
    /// publishes the contract so the two deployments and the front end read one source.
    /// </param>
    /// <param name="OptInField">The request-body field that selects a non-default profile.</param>
    /// <param name="Profiles">Every profile the operation answers with, default first.</param>
    public sealed record WireContractDescriptor(
        string Service,
        string Path,
        bool ServedHere,
        string OptInField,
        IReadOnlyList<ResponseProfileDescriptor> Profiles);

    /// <summary>
    /// One response shape.  <see cref="Fields"/> is the EXACT top-level JSON key set - not a minimum -
    /// because that is what the production gateway and browser both compare against.
    /// </summary>
    /// <param name="Name">Stable profile name.</param>
    /// <param name="RequiresOptIn">True when the profile is only ever returned to a caller that opted in.</param>
    /// <param name="Fields">Exact top-level key set of a 200.</param>
    /// <param name="GapVocabulary">
    /// The closed set of values an explanation field may take, empty for profiles that carry none.
    /// Projected from <see cref="BiddingIdentifiers"/>, never hand-written.
    /// </param>
    /// <param name="Explain">
    /// The shape of the single nested <c>explain</c> object, or null for a profile that carries none.
    /// </param>
    public sealed record ResponseProfileDescriptor(
        string Name,
        bool RequiresOptIn,
        IReadOnlyList<string> Fields,
        IReadOnlyList<string> GapVocabulary,
        ExplainShapeDescriptor? Explain);

    /// <summary>
    /// The nested object an opted-in answer carries.  Published separately so a caller that has to
    /// allow-list nested keys - the production browser parser does - reads them from here instead of
    /// from prose, and so a future field inside it cannot be mistaken for a top-level contract change.
    /// </summary>
    /// <param name="Profile">Constant the server echoes, so a caller can detect a shape it does not know.</param>
    /// <param name="Fields">Exact nested key set. Closed for this profile version.</param>
    /// <param name="AnnotationKinds">Closed set of values <c>annotations[].kind</c> may take.</param>
    public sealed record ExplainShapeDescriptor(
        string Profile,
        IReadOnlyList<string> Fields,
        IReadOnlyList<string> AnnotationKinds);
}
