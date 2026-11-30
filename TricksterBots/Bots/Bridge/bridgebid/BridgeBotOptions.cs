using Trickster.cloud;

namespace Trickster.Bots
{
    /// <summary>
    /// The subset of configuration the auction-interpretation layer needs.
    ///
    /// <see cref="noTransfers"/> and <see cref="withCappelletti"/> come from
    /// <c>Trickster.cloud.BridgeOptions</c>, which is supplied by the TricksterBotClasses NuGet
    /// package and therefore cannot grow a field.  Everything the package cannot express - which
    /// complete system is configured, and WHICH Cappelletti variant - travels on
    /// <see cref="Configuration"/> instead.  That is the whole reason this type exists: it is the
    /// extensible channel beside an unextendable one.
    /// </summary>
    public class BridgeBotOptions
    {
        /// <summary>
        /// Legacy constructor.  Passing no configuration resolves to
        /// <see cref="BridgeBiddingConfiguration.Unconfigured"/>, which reproduces this build's
        /// historical interpretation exactly, so every pre-existing call site is unaffected.
        /// </summary>
        public BridgeBotOptions(BridgeOptions options)
            : this(options, null)
        {
        }

        public BridgeBotOptions(BridgeOptions options, BridgeBiddingConfiguration configuration)
        {
            noTransfers = options.noTransfers;

            //  An explicit configuration is authoritative for the Cappelletti family.  Falling back to
            //  options.withCappelletti keeps the pre-existing flag meaningful for callers that still
            //  set it and send no biddingConfig; a caller that sends both gets the explicit variant,
            //  because "Cappelletti is on" alone cannot say WHICH of the two treatments is on.
            Configuration = configuration ?? BridgeBiddingConfiguration.Unconfigured;
            withCappelletti = Configuration.PlaysCappellettiFamily || options.withCappelletti;
        }

        public readonly bool noTransfers;

        public readonly bool withCappelletti;

        /// <summary>The resolved system / convention configuration.  Never null.</summary>
        public readonly BridgeBiddingConfiguration Configuration;
    }
}
