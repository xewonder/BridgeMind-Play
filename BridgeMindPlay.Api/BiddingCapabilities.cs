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
        IReadOnlyList<string> Limitations)
    {
        public const string ProtocolName = "bidding-config v1";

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
                    BiddingIdentifiers.UnsupportedContinuationsForConvention(id!)))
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
                    "rather than guessed. POST /suggest-bid keeps full per-side support.",
                    "precisionVariant is reserved. This build implements exactly one Precision " +
                    "structure (BridgeMind Precision Club v1); a non-blank value is a 400.",
                    "Cappelletti is interpreted only over an opponent's 1NT OPENING by an unpassed " +
                    "hand. Over a 1NT overcall, over 2NT or a strong club, or after any interference " +
                    "other than a pass, the call is read naturally or left unset.",
                    "Card-play interpretation does not depend on any concealed hand. It consumes only " +
                    "seat numbers and bid integers, so no inference can be drawn from a card the seat " +
                    "cannot legally see.",
                });
        }

        private static string Describe(BiddingSupport support) =>
            support == BiddingSupport.Full ? "full" : "partial";
    }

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
        IReadOnlyList<string> UnsupportedContinuations);

    public sealed record RejectedTokenDescriptor(string Token, string Reason);

    public sealed record InterpretationDescriptor(
        IReadOnlyList<string> SystemsInterpretedForCardPlay,
        IReadOnlyList<string> ConventionsInterpretedForCardPlay,
        string Note);
}
