using System.Text.Json.Serialization;
using Trickster.cloud;

namespace BridgeMindPlay.Api
{
    //  explicit BridgeMind request shape for SuggestCardState<BridgeOptions>.
    //  cards use full "suit"/"rank" numeric members only; the Trickster "r"/"s" shorthand is NOT accepted.
    public sealed class SuggestCardRequest
    {
        [JsonPropertyName("options")]
        public BridgeOptions? Options { get; set; }

        [JsonPropertyName("trumpSuit")]
        public int? TrumpSuit { get; set; }

        [JsonPropertyName("player")]
        public PlayerRequest? Player { get; set; }

        [JsonPropertyName("players")]
        public List<PlayerRequest>? Players { get; set; }

        [JsonPropertyName("legalCards")]
        public List<CardRequest>? LegalCards { get; set; }

        [JsonPropertyName("trick")]
        public List<CardRequest>? Trick { get; set; }

        [JsonPropertyName("cardsPlayed")]
        public List<CardRequest>? CardsPlayed { get; set; }

        [JsonPropertyName("cardsPlayedInOrder")]
        public string? CardsPlayedInOrder { get; set; }

        [JsonPropertyName("cardTakingTrick")]
        public CardRequest? CardTakingTrick { get; set; }

        [JsonPropertyName("isPartnerTakingTrick")]
        public bool IsPartnerTakingTrick { get; set; }

        [JsonPropertyName("trickTaker")]
        public PlayerRequest? TrickTaker { get; set; }

        [JsonPropertyName("cloudCard")]
        public CardRequest? CloudCard { get; set; }

        /// <summary>
        /// OPTIONAL.  Absent or null means "no bidding configuration was supplied", and the request is
        /// then handled exactly as it was before this field existed: <c>options.bidding</c> selects the
        /// bidding engine as it always has, Cappelletti stays off unless <c>options.withCappelletti</c>
        /// says otherwise, and every call keeps its Standard American meaning.
        ///
        /// This is a SIBLING of <c>options</c> rather than a member of it because <c>options</c> binds to
        /// <c>Trickster.cloud.BridgeOptions</c>, which is supplied by the TricksterBotClasses NuGet
        /// package and cannot grow a field.  <c>bidding: 0</c> is therefore never overloaded with a
        /// second meaning.
        /// </summary>
        [JsonPropertyName("biddingConfig")]
        public BiddingConfigRequest? BiddingConfig { get; set; }
    }

    /// <summary>
    /// The explicit bidding configuration.  Every field is optional; see
    /// <see cref="Trickster.Bots.BridgeBiddingConfiguration.Resolve"/> for the precedence rules and for
    /// what each combination means.  Tokens are canonicalised by the authoritative bidding library, so
    /// a value this contract accepts is exactly a value <c>POST /suggest-bid</c> accepts.
    /// </summary>
    public sealed class BiddingConfigRequest
    {
        /// <summary>
        /// The complete opening structure BOTH partnerships play: "TwoOverOneGameForce",
        /// "PrecisionClub" (alias "Precision"), or null/absent for unspecified.  An unknown token -
        /// including "SAYC", which the bidding library deliberately refuses - is a 400, never a silent
        /// fallback to a different system.
        ///
        /// Symmetric by design.  The play request carries NO DEALER FIELD, so a call cannot be
        /// attributed to a partnership reliably, and reading "1C" as artificial for one pair and
        /// natural for the other would be a guess.  <c>POST /suggest-bid</c> keeps full per-side
        /// support because it does know the dealer.
        /// </summary>
        [JsonPropertyName("system")]
        public string? System { get; set; }

        /// <summary>
        /// Convention identifiers, e.g. ["Cappelletti"] or ["ModifiedCappelletti"].  Null, absent or
        /// empty means no optional conventions.  The two Cappelletti treatments describe the same
        /// calls with different meanings, so naming both is a 400.
        /// </summary>
        [JsonPropertyName("conventions")]
        public List<string>? Conventions { get; set; }

        /// <summary>
        /// "standard" or "modified".  Selects which Cappelletti treatment is active, and may also be
        /// used on its own instead of <see cref="Conventions"/>.  Contradicting the treatment named in
        /// <see cref="Conventions"/> is a 400 rather than a guess about which one was meant.
        /// </summary>
        [JsonPropertyName("cappellettiVariant")]
        public string? CappellettiVariant { get; set; }

        /// <summary>
        /// RESERVED.  Must be absent or null.  This build implements exactly one Precision structure
        /// ("BridgeMind Precision Club v1"), so accepting a variant name here would let a caller
        /// believe it had selected a treatment that does not exist.  A non-blank value is a 400.
        /// </summary>
        [JsonPropertyName("precisionVariant")]
        public string? PrecisionVariant { get; set; }

        //  ── the PER-SIDE vocabulary, accepted only so that a mismatch can be REPORTED ──────────
        //
        //  POST /suggest-bid takes the configuration per partnership (bidSystemNS / bidSystemEW /
        //  conventionsNS / conventionsEW) because that endpoint knows the dealer.  The play request
        //  does NOT: BridgeBot.FindDealerSeat infers the dealer from per-seat call counts, which
        //  yields the declarer for a three-pass-closed auction, so a call cannot be attributed to a
        //  partnership reliably and one agreement for all four seats is all this endpoint can honour.
        //
        //  These four members exist so a caller that reuses the bid-wire vocabulary on the play wire
        //  is ANSWERED rather than silently downgraded to unconfigured.  Before they were declared,
        //  System.Text.Json dropped them and the request was answered as if nothing had been
        //  configured - a mismatch reported to nobody.  The rule is in
        //  RequestBuilder.CollapsePerSideConfiguration:
        //
        //    * both sides present and equal            -> that value is used, symmetrically;
        //    * both sides present and different        -> 400, naming both values;
        //    * one side present without the other      -> 400, naming the axis;
        //    * contradicting the symmetric member too  -> 400, naming both.
        //
        //  Asymmetric support is deliberately NOT implemented here.  Absent members leave every
        //  existing caller on exactly today's behaviour.

        /// <summary>Per-side system for NS.  Must equal <see cref="SystemEW"/>; see the note above.</summary>
        [JsonPropertyName("systemNS")]
        public string? SystemNS { get; set; }

        /// <summary>Per-side system for EW.  Must equal <see cref="SystemNS"/>; see the note above.</summary>
        [JsonPropertyName("systemEW")]
        public string? SystemEW { get; set; }

        /// <summary>Per-side conventions for NS.  Must equal <see cref="ConventionsEW"/>; see the note above.</summary>
        [JsonPropertyName("conventionsNS")]
        public List<string>? ConventionsNS { get; set; }

        /// <summary>Per-side conventions for EW.  Must equal <see cref="ConventionsNS"/>; see the note above.</summary>
        [JsonPropertyName("conventionsEW")]
        public List<string>? ConventionsEW { get; set; }
    }

    public sealed class CardRequest
    {
        [JsonPropertyName("rank")]
        public int? Rank { get; set; }

        [JsonPropertyName("suit")]
        public int? Suit { get; set; }

        [JsonPropertyName("isTrump")]
        public bool IsTrump { get; set; }
    }

    public sealed class PlayedCardRequest
    {
        [JsonPropertyName("cardPlayed")]
        public CardRequest? CardPlayed { get; set; }

        [JsonPropertyName("highInTrick")]
        public CardRequest? HighInTrick { get; set; }
    }

    public sealed class PlayerRequest
    {
        [JsonPropertyName("seat")]
        public int? Seat { get; set; }

        [JsonPropertyName("bid")]
        public int? Bid { get; set; }

        [JsonPropertyName("bidHistory")]
        public List<int>? BidHistory { get; set; }

        [JsonPropertyName("hand")]
        public string? Hand { get; set; }

        [JsonPropertyName("cardsTaken")]
        public string? CardsTaken { get; set; }

        [JsonPropertyName("gameScore")]
        public long GameScore { get; set; }

        [JsonPropertyName("handScore")]
        public int HandScore { get; set; }

        [JsonPropertyName("folded")]
        public bool Folded { get; set; }

        [JsonPropertyName("goodSuit")]
        public int GoodSuit { get; set; }

        [JsonPropertyName("playedCards")]
        public List<PlayedCardRequest>? PlayedCards { get; set; }

        [JsonPropertyName("voidSuits")]
        public List<int>? VoidSuits { get; set; }
    }
}
