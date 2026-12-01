using System;
using BridgeBidding;

namespace Trickster.Bots
{
    /// <summary>
    /// The complete opening structure a partnership plays.  This is the play-side mirror of
    /// <see cref="BiddingIdentifiers"/>: the identifiers themselves are NOT redeclared here, they
    /// are read from the authoritative bidding library, so the two can never drift.
    ///
    /// <see cref="Unspecified"/> is the value every existing client resolves to.  It means "no
    /// system was configured", and it is deliberately distinct from
    /// <see cref="TwoOverOneGameForce"/>: an unspecified configuration reproduces this build's
    /// historical behaviour exactly, including leaving <c>Game.BidSystemNS/EW</c> null so the
    /// bidding library applies its own default.
    /// </summary>
    public enum BiddingSystemKind
    {
        /// <summary>No system configured.  Behave exactly as this build always has.</summary>
        Unspecified = 0,

        /// <summary>Standard American / 2-over-1 game force (<c>BiddingIdentifiers.TwoOverOneGameForce</c>).</summary>
        TwoOverOneGameForce = 1,

        /// <summary>Precision Club (<c>BiddingIdentifiers.PrecisionClub</c>, alias "Precision").</summary>
        PrecisionClub = 2,
    }

    /// <summary>
    /// Which Cappelletti treatment over an opponent's 1NT opening is active.  The two variants are
    /// DIFFERENT agreements, not a toggle on one agreement: they swap which denomination carries the
    /// one-suited hand and which carries the both-majors hand, so an interpretation built for one is
    /// a confident wrong reading of the other.
    /// </summary>
    public enum CappellettiVariant
    {
        /// <summary>The Cappelletti family is not active; a 2-level call over 1NT keeps its natural meaning.</summary>
        None = 0,

        /// <summary>Standard Cappelletti / Hamilton: 2C = one long suit, 2D = both majors.</summary>
        Standard = 1,

        /// <summary>Modified Cappelletti: 2C = both majors, 2D = one long suit.</summary>
        Modified = 2,
    }

    /// <summary>
    /// The resolved bidding configuration for one <c>/suggest-card</c> request.  Immutable, and
    /// produced only by <see cref="Resolve"/> so a malformed or self-contradictory request can never
    /// reach the interpretation layer half-applied.
    ///
    /// SCOPE LIMITATION, stated rather than hidden: the configuration is SYMMETRIC - one system and
    /// one Cappelletti variant for both partnerships.  The authoritative bidding library accepts a
    /// different system per side, and so does <c>POST /suggest-bid</c>, but the play request carries
    /// NO DEALER FIELD.  <c>BridgeBot.FindDealerSeat</c> infers the dealer from per-seat bid counts,
    /// which yields the DECLARER for a three-pass-closed auction, so a call cannot be attributed to a
    /// partnership reliably.  Reading "1C" as artificial for one pair and natural for the other
    /// therefore needs a dealer field this request does not have.  Rather than guess, the play-side
    /// contract refuses an asymmetric configuration; the bidding side keeps full per-side support.
    /// </summary>
    public sealed class BridgeBiddingConfiguration
    {
        /// <summary>
        /// What every client that sends no <c>biddingConfig</c> gets.  Frozen and shared: callers must
        /// compare against it rather than construct a second instance.
        /// </summary>
        public static readonly BridgeBiddingConfiguration Unconfigured =
            new BridgeBiddingConfiguration(BiddingSystemKind.Unspecified, CappellettiVariant.None);

        private BridgeBiddingConfiguration(
            BiddingSystemKind system, CappellettiVariant cappelletti, string conventionsSpecification = null)
        {
            System = system;
            Cappelletti = cappelletti;
            ConventionsOverride = conventionsSpecification;
        }

        /// <summary>
        /// The engine-canonical specification resolved from the wire, when one was carried.
        /// Null means "derive it from <see cref="Cappelletti"/>", which is the historical path
        /// and the one every configuration built without a conventions string still takes.
        /// </summary>
        private string ConventionsOverride { get; }

        /// <summary>The opening structure both partnerships play.</summary>
        public BiddingSystemKind System { get; }

        /// <summary>Which Cappelletti treatment is active, if any.</summary>
        public CappellettiVariant Cappelletti { get; }

        /// <summary>True when no axis was configured, i.e. reproduce historical behaviour exactly.</summary>
        public bool IsUnconfigured
        {
            get { return System == BiddingSystemKind.Unspecified && Cappelletti == CappellettiVariant.None; }
        }

        /// <summary>True when either Cappelletti treatment is active.</summary>
        public bool PlaysCappellettiFamily
        {
            get { return Cappelletti != CappellettiVariant.None; }
        }

        /// <summary>True when the MODIFIED treatment is active.  Never infer this from "Cappelletti is on".</summary>
        public bool UsesModifiedCappelletti
        {
            get { return Cappelletti == CappellettiVariant.Modified; }
        }

        /// <summary>
        /// True when the configured system is Precision Club, so a strong artificial 1C must not be
        /// read as promising clubs and a 2C opening must not be read as the standard strong artificial.
        /// </summary>
        public bool IsPrecision
        {
            get { return System == BiddingSystemKind.PrecisionClub; }
        }

        /// <summary>
        /// True when the resolved system is one the authoritative bidding library implements, so
        /// <c>BridgitAdapter</c> should route to it rather than to the internal engine.
        /// </summary>
        public bool UsesAuthoritativeBiddingEngine
        {
            get
            {
                return System == BiddingSystemKind.TwoOverOneGameForce
                       || System == BiddingSystemKind.PrecisionClub;
            }
        }

        /// <summary>
        /// The canonical identifier to place in <c>Game.BidSystemNS</c>/<c>EW</c>.  Null means "let the
        /// bidding library apply its own default", which is what an unconfigured request must do.
        /// </summary>
        public string BidSystemIdentifier
        {
            get
            {
                switch (System)
                {
                    case BiddingSystemKind.TwoOverOneGameForce:
                        return BiddingIdentifiers.TwoOverOneGameForce;
                    case BiddingSystemKind.PrecisionClub:
                        return BiddingIdentifiers.PrecisionClub;
                    default:
                        return null;
                }
            }
        }

        /// <summary>
        /// The specification string to place in <c>Game.ConventionsNS</c>/<c>EW</c>.  Null means
        /// <see cref="ConventionSet.None"/> - every call keeps its natural meaning.
        /// </summary>
        public string ConventionsSpecification
        {
            get
            {
                //  A carried specification wins: it is the authoritative ConventionSet's own
                //  canonical form, so a token this build does not model still reaches the engine
                //  that does.  Falls through to the variant switch when nothing was carried.
                if (!string.IsNullOrEmpty(ConventionsOverride)) return ConventionsOverride;
                switch (Cappelletti)
                {
                    case CappellettiVariant.Standard:
                        return BiddingIdentifiers.Cappelletti;
                    case CappellettiVariant.Modified:
                        return BiddingIdentifiers.ModifiedCappelletti;
                    default:
                        return null;
                }
            }
        }

        /// <summary>
        /// Resolves a wire configuration.  Every token is canonicalised through the authoritative
        /// <see cref="BiddingIdentifiers"/> rather than a local list, so a token this build accepts is
        /// exactly a token the bidding engine accepts.
        /// </summary>
        /// <param name="system">A system identifier or alias; null/blank means unspecified.</param>
        /// <param name="conventions">A convention specification string; null/blank means none.</param>
        /// <param name="cappellettiVariant">"standard" or "modified"; null/blank defers to <paramref name="conventions"/>.</param>
        /// <param name="precisionVariant">Reserved.  Must be null/blank - see <see cref="PrecisionVariantRejection"/>.</param>
        /// <param name="error">A caller-facing reason when resolution fails; null on success.</param>
        /// <returns>The resolved configuration, or null when <paramref name="error"/> is set.</returns>
        public static BridgeBiddingConfiguration Resolve(
            string system,
            string conventions,
            string cappellettiVariant,
            string precisionVariant,
            out string error)
        {
            error = null;

            //  A non-blank precisionVariant would let a caller believe it selected a treatment this
            //  build does not have.  Refusing is the only honest answer.
            if (!string.IsNullOrWhiteSpace(precisionVariant))
            {
                error = PrecisionVariantRejection;
                return null;
            }

            var kind = BiddingSystemKind.Unspecified;
            if (!string.IsNullOrWhiteSpace(system))
            {
                var canonicalSystem = BiddingIdentifiers.CanonicalSystem(system);
                if (canonicalSystem == null)
                {
                    error = UnknownTokenMessage("system", system, BiddingIdentifiers.Systems);
                    return null;
                }

                kind = canonicalSystem == BiddingIdentifiers.PrecisionClub
                    ? BiddingSystemKind.PrecisionClub
                    : BiddingSystemKind.TwoOverOneGameForce;
            }

            //  ConventionSet.Parse already enforces mutual exclusion and unknown-token rejection, so
            //  delegating to it means this layer cannot accept a pair the engine refuses.
            ConventionSet set;
            try
            {
                set = ConventionSet.Parse(conventions);
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return null;
            }

            var variant = CappellettiVariant.None;
            if (set.Cappelletti) variant = CappellettiVariant.Standard;
            else if (set.ModifiedCappelletti) variant = CappellettiVariant.Modified;

            if (!string.IsNullOrWhiteSpace(cappellettiVariant))
            {
                var explicitVariant = CanonicalCappellettiVariant(cappellettiVariant);
                if (explicitVariant == null)
                {
                    error = UnknownTokenMessage(
                        "cappellettiVariant", cappellettiVariant, CappellettiVariantTokens);
                    return null;
                }

                //  An explicit variant both selects the treatment and must not contradict the
                //  conventions list: "conventions: [Cappelletti], cappellettiVariant: modified"
                //  describes two different agreements and is refused rather than guessed between.
                if (variant != CappellettiVariant.None && variant != explicitVariant.Value)
                {
                    error = "cappellettiVariant '" + cappellettiVariant.Trim() +
                            "' contradicts the Cappelletti treatment named in conventions. Choose one.";
                    return null;
                }

                variant = explicitVariant.Value;
            }

            //  THE SPECIFICATION SENT ONWARD IS THE ENGINE'S OWN, NOT A RECONSTRUCTION.
            //  Until here this layer rebuilt the conventions string from its three-value variant
            //  enum, which silently deleted every token the authoritative ConventionSet had just
            //  accepted.  That is not cosmetic: the passed-hand agreement (CappellettiAfterPass)
            //  travels as one of those tokens, so a pair that agreed it had it stripped in Play's
            //  resolver and the bidding engine answered the auction as if the agreement were off -
            //  Play then defended a natural overcall the table had actually bid as artificial.
            //  Gated on the family being active so a configuration with no Cappelletti variant keeps
            //  its historical null (natural bidding) exactly as before.
            var carried = variant != CappellettiVariant.None ? set.ToSpecificationString() : null;
            if (variant != CappellettiVariant.None && carried.IndexOf(
                    VariantToken(variant), StringComparison.OrdinalIgnoreCase) < 0)
            {
                carried = string.IsNullOrEmpty(carried)
                    ? VariantToken(variant)
                    : carried + "," + VariantToken(variant);
            }

            return new BridgeBiddingConfiguration(kind, variant, carried);
        }

        /// <summary>The canonical identifier for a variant, from the authoritative identifiers.</summary>
        private static string VariantToken(CappellettiVariant variant)
        {
            return variant == CappellettiVariant.Modified
                ? BiddingIdentifiers.ModifiedCappelletti
                : BiddingIdentifiers.Cappelletti;
        }

        /// <summary>The two accepted spellings of <see cref="CappellettiVariant"/>.</summary>
        public static readonly string[] CappellettiVariantTokens = { "standard", "modified" };

        /// <summary>
        /// Why a non-blank precisionVariant is refused.  Published verbatim by the capabilities
        /// endpoint so a UI can show the reason instead of discovering the 400.
        /// </summary>
        public const string PrecisionVariantRejection =
            "precisionVariant is reserved: this build implements exactly one Precision structure " +
            "(BridgeMind Precision Club v1). Omit the field or send null.";

        private static CappellettiVariant? CanonicalCappellettiVariant(string token)
        {
            var trimmed = token.Trim();
            if (string.Equals(trimmed, "standard", StringComparison.OrdinalIgnoreCase))
                return CappellettiVariant.Standard;
            if (string.Equals(trimmed, "modified", StringComparison.OrdinalIgnoreCase))
                return CappellettiVariant.Modified;
            return null;
        }

        private static string UnknownTokenMessage(string field, string token, string[] accepted)
        {
            return "Unknown " + field + " '" + token + "'. Accepted values: " + string.Join(", ", accepted) + ".";
        }

        public override string ToString()
        {
            return "system=" + (BidSystemIdentifier ?? "(unspecified)") +
                   ", conventions=" + (ConventionsSpecification ?? "(none)");
        }
    }
}
