using System.Text.RegularExpressions;
using Trickster.Bots;
using Trickster.cloud;

namespace BridgeMindPlay.Api
{
    //  validates an explicit BridgeMind request and maps it onto the real
    //  Trickster.cloud.SuggestCardState<BridgeOptions> consumed by BridgeBot.SuggestNextCard.
    //  Malformed state is rejected with a concise message; nothing is silently coerced to Unknown/0.
    public static class RequestBuilder
    {
        private static readonly Regex rxSeatCards = new(@"^(?:[0-3]\w{2})*$", RegexOptions.Compiled);

        //  Suit values usable in Bridge: Unknown (0, i.e. notrump) plus the four real suits; Joker (5) is not Bridge
        private const int MinBridgeSuit = 1;
        private const int MaxBridgeSuit = 4;
        private const int MinBridgeRank = 2;
        private const int MaxBridgeRank = 14;

        public sealed record Result(
            string? Error,
            SuggestCardState<BridgeOptions>? State,
            Trickster.Bots.BridgeBiddingConfiguration? Configuration = null);

        public static Result Build(SuggestCardRequest request)
        {
            if (request.Players is null)
                return new Result("players is required.", null);

            if (request.Players.Count != 4)
                return new Result("players must contain exactly 4 entries for Bridge.", null);

            var seats = new HashSet<int>();
            foreach (var player in request.Players)
            {
                if (player.Seat is null || player.Bid is null)
                    return new Result("every player requires seat and bid.", null);

                if (player.Seat < 0 || player.Seat > 3 || !seats.Add(player.Seat.Value))
                    return new Result($"player seat {player.Seat} is not a unique Bridge seat (0-3).", null);

                if (!IsValidBid(player.Bid.Value))
                    return new Result($"player bid {player.Bid} is not a known Bridge bid value.", null);

                if (player.BidHistory is not null && player.BidHistory.Any(b => !IsValidBid(b)))
                    return new Result($"player {player.Seat} bidHistory contains an unknown Bridge bid value.", null);

                if (player.GoodSuit < 0 || player.GoodSuit > MaxBridgeSuit)
                    return new Result($"player {player.Seat} goodSuit is not a valid Bridge suit.", null);

                if (player.VoidSuits is not null && player.VoidSuits.Any(s => s < MinBridgeSuit || s > MaxBridgeSuit))
                    return new Result($"player {player.Seat} voidSuits contains an invalid Bridge suit.", null);

                if (player.PlayedCards is not null)
                {
                    foreach (var played in player.PlayedCards)
                    {
                        var error = ValidateCardOrNull(played.CardPlayed, $"player {player.Seat} playedCards.cardPlayed")
                            ?? ValidateCardOrNull(played.HighInTrick, $"player {player.Seat} playedCards.highInTrick");
                        if (error is not null)
                            return new Result(error, null);
                    }
                }
            }

            if (request.Player is null)
                return new Result("player is required.", null);

            if (request.Player.Seat is null || request.Player.Seat < 0 || request.Player.Seat > 3)
                return new Result("player.seat must be a Bridge seat (0-3).", null);

            if (request.Player.Bid is null || !IsValidBid(request.Player.Bid.Value))
                return new Result("player.bid is missing or not a known Bridge bid value.", null);

            if (request.Options is null)
                return new Result("options is required.", null);

            //  Resolved before any state is built so a malformed configuration is a 400 rather than a
            //  request that silently plays with a different agreement than the one asked for.
            var configuration = ResolveConfiguration(request.BiddingConfig, out var configError);
            if (configError is not null)
                return new Result(configError, null);

            if (request.TrumpSuit is < 0 or > MaxBridgeSuit)
                return new Result($"trumpSuit {request.TrumpSuit} is not a valid Bridge suit (0-4).", null);

            if (request.LegalCards is null)
                return new Result("legalCards is required.", null);

            if (request.LegalCards.Count == 0)
                return new Result("legalCards must contain at least one card.", null);

            if (request.Trick is null)
                return new Result("trick is required (send an empty array when none has been played).", null);

            if (request.CardsPlayed is null)
                return new Result("cardsPlayed is required (send an empty array when none has been played).", null);

            if (request.CardsPlayedInOrder is null)
                return new Result("cardsPlayedInOrder is required (send an empty string for an opening lead).", null);

            if (!rxSeatCards.IsMatch(request.CardsPlayedInOrder))
                return new Result("cardsPlayedInOrder must be zero or more seat(0-3)+card-notation pairs.", null);

            var legal = new List<Card>(request.LegalCards.Count);
            var seen = new HashSet<(int, int)>();
            foreach (var card in request.LegalCards)
            {
                var mapped = MapCard(card, "legalCards", out var error);
                if (error is not null)
                    return new Result(error, null);

                if (!seen.Add((mapped!.suit.GetHashCode(), mapped.rank.GetHashCode())))
                    return new Result($"legalCards contains a duplicate card {mapped}.", null);

                legal.Add(mapped);
            }

            var trick = new List<Card>();
            foreach (var card in request.Trick)
            {
                var mapped = MapCard(card, "trick", out var error);
                if (error is not null)
                    return new Result(error, null);
                trick.Add(mapped!);
            }

            var cardsPlayed = new List<Card>();
            foreach (var card in request.CardsPlayed)
            {
                var mapped = MapCard(card, "cardsPlayed", out var error);
                if (error is not null)
                    return new Result(error, null);
                cardsPlayed.Add(mapped!);
            }

            var cardTakingTrick = MapCard(request.CardTakingTrick, "cardTakingTrick", out var takingError);
            if (takingError is not null)
                return new Result(takingError, null);

            var cloudCard = MapCard(request.CloudCard, "cloudCard", out var cloudError);
            if (cloudError is not null)
                return new Result(cloudError, null);

            if (request.TrickTaker is not null && (request.TrickTaker.Seat is null || !seats.Contains(request.TrickTaker.Seat.Value)))
                return new Result("trickTaker.seat does not match any player.", null);

            //  map the full players collection first so player/trickTaker reference the same instances
            var players = request.Players.Select(MapPlayer).ToList();

            var mappedPlayer = players.FirstOrDefault(p => p.Seat == request.Player!.Seat!.Value);
            if (mappedPlayer is null)
                return new Result("player does not correspond to any entry in players.", null);

            var mappedTrickTaker = request.TrickTaker?.Seat is null
                ? null
                : players.FirstOrDefault(p => p.Seat == request.TrickTaker.Seat!.Value);

            var state = new SuggestCardState<BridgeOptions>
            {
                options = request.Options,
                trumpSuit = (Suit)(request.TrumpSuit ?? 0),
                players = players,
                player = mappedPlayer,
                legalCards = legal,
                trick = trick,
                cardsPlayed = cardsPlayed,
                cardsPlayedInOrder = request.CardsPlayedInOrder,
                cardTakingTrick = cardTakingTrick,
                isPartnerTakingTrick = request.IsPartnerTakingTrick,
                trickTaker = mappedTrickTaker,
                cloudCard = cloudCard,
            };

            return new Result(null, state, configuration);
        }

        /// <summary>
        /// Resolves the optional <c>biddingConfig</c> into the immutable configuration the bot and the
        /// interpretation layer consume.
        ///
        /// An absent or null <c>biddingConfig</c> yields
        /// <see cref="Trickster.Bots.BridgeBiddingConfiguration.Unconfigured"/> - the same instance
        /// every pre-existing caller already got - so the absent-field behaviour is today's behaviour by
        /// construction, not by intention.
        ///
        /// Validation is delegated to the authoritative library rather than duplicated: the system token
        /// goes through <c>BiddingIdentifiers.CanonicalSystem</c> and the convention list through
        /// <c>ConventionSet.Parse</c>, which is the same code <c>POST /suggest-bid</c> runs.  A token
        /// this endpoint accepts therefore cannot be one the bidding engine refuses, and mutual
        /// exclusion between the two Cappelletti treatments is enforced here and not only server-side.
        /// </summary>
        private static Trickster.Bots.BridgeBiddingConfiguration ResolveConfiguration(
            BiddingConfigRequest? config, out string? error)
        {
            if (config is null)
            {
                error = null;
                return Trickster.Bots.BridgeBiddingConfiguration.Unconfigured;
            }

            //  One agreement governs all four seats.  A caller that sends the per-side vocabulary the
            //  bid wire uses is ANSWERED here - collapsed when the two sides agree, refused when they
            //  do not - rather than having those members silently dropped by the deserialiser.
            if (!TryCollapsePerSideConfiguration(config, out var system, out var conventionList, out error))
                return Trickster.Bots.BridgeBiddingConfiguration.Unconfigured;

            //  An empty list and an absent list mean the same thing: no optional conventions.  Joining
            //  with "," matches the separator ConventionSet.Parse splits on.
            var conventions = conventionList is null || conventionList.Count == 0
                ? null
                : string.Join(",", conventionList);

            var resolved = Trickster.Bots.BridgeBiddingConfiguration.Resolve(
                system, conventions, config.CappellettiVariant, config.PrecisionVariant, out var resolveError);

            error = resolveError is null ? null : $"biddingConfig: {resolveError}";
            return resolved ?? Trickster.Bots.BridgeBiddingConfiguration.Unconfigured;
        }

        /// <summary>
        /// Collapses the optional per-side members onto the single symmetric agreement this endpoint
        /// can honour, or reports why it cannot.
        ///
        /// WHY THIS EXISTS.  The play request carries no dealer field, so a call cannot be attributed
        /// to a partnership and an asymmetric configuration cannot be applied.  Declaring the members
        /// and refusing a disagreement is the difference between REPORTING a mismatch and silently
        /// assuming there is none: before they were declared, <c>conventionsNS: ["Cappelletti"]</c>
        /// with <c>conventionsEW: ["ModifiedCappelletti"]</c> was dropped by the deserialiser and the
        /// request was answered as unconfigured, telling nobody.
        ///
        /// Equality is compared on the raw tokens (trimmed, case-insensitive) rather than on
        /// canonicalised ones on purpose: token validation stays in exactly one place,
        /// <see cref="Trickster.Bots.BridgeBiddingConfiguration.Resolve"/>, so this cannot accept a
        /// token the authoritative library refuses or refuse one it accepts.
        /// </summary>
        private static bool TryCollapsePerSideConfiguration(
            BiddingConfigRequest config,
            out string? system,
            out List<string>? conventions,
            out string? error)
        {
            error = null;

            if (!TryCollapseText("system", config.SystemNS, config.SystemEW, config.System, out system, out error))
            {
                conventions = null;
                return false;
            }

            if (!TryCollapseList("conventions", config.ConventionsNS, config.ConventionsEW, config.Conventions,
                    out conventions, out error))
                return false;

            return true;
        }

        private static bool TryCollapseText(
            string axis, string? ns, string? ew, string? symmetric, out string? value, out string? error)
        {
            error = null;
            value = symmetric;

            var hasNs = !string.IsNullOrWhiteSpace(ns);
            var hasEw = !string.IsNullOrWhiteSpace(ew);
            if (!hasNs && !hasEw)
                return true;

            if (hasNs != hasEw)
            {
                error = AsymmetricMessage(axis, hasNs ? $"{axis}NS" : null, hasNs ? null : $"{axis}EW");
                return false;
            }

            if (!string.Equals(ns!.Trim(), ew!.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                error = MismatchMessage(axis, ns, ew);
                return false;
            }

            if (!string.IsNullOrWhiteSpace(symmetric)
                && !string.Equals(symmetric.Trim(), ns.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                error = ContradictionMessage(axis, ns, symmetric);
                return false;
            }

            value = ns;
            return true;
        }

        private static bool TryCollapseList(
            string axis, List<string>? ns, List<string>? ew, List<string>? symmetric,
            out List<string>? value, out string? error)
        {
            error = null;
            value = symmetric;

            if (ns is null && ew is null)
                return true;

            if ((ns is null) != (ew is null))
            {
                error = AsymmetricMessage(axis, ns is not null ? $"{axis}NS" : null, ns is not null ? null : $"{axis}EW");
                return false;
            }

            if (!SameTokens(ns!, ew!))
            {
                error = MismatchMessage(axis, Join(ns), Join(ew));
                return false;
            }

            if (symmetric is not null && !SameTokens(symmetric, ns!))
            {
                error = ContradictionMessage(axis, Join(ns), Join(symmetric));
                return false;
            }

            value = ns;
            return true;
        }

        private static bool SameTokens(List<string> a, List<string> b) =>
            a.Count == b.Count
            && a.Select(t => t?.Trim() ?? string.Empty).OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(b.Select(t => t?.Trim() ?? string.Empty).OrderBy(t => t, StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase);

        private static string? Join(List<string>? tokens) =>
            tokens is null || tokens.Count == 0 ? null : string.Join(",", tokens);

        private static string AsymmetricMessage(string axis, string? present, string? missing) =>
            $"biddingConfig: the play request honours ONE agreement for all four seats, so {axis}NS and " +
            $"{axis}EW must both be present. {present} was sent without {missing}. Send '{axis}' instead.";

        private static string MismatchMessage(string axis, string? ns, string? ew) =>
            $"biddingConfig: the play request honours ONE agreement for all four seats, but {axis}NS " +
            $"({Quote(ns)}) and {axis}EW ({Quote(ew)}) disagree. This endpoint cannot apply a different " +
            $"agreement to each partnership because the play request carries no dealer field. " +
            $"Send '{axis}' instead, or use POST /suggest-bid, which is per-side.";

        private static string ContradictionMessage(string axis, string? perSide, string? symmetric) =>
            $"biddingConfig: {axis}NS/{axis}EW ({Quote(perSide)}) contradict '{axis}' ({Quote(symmetric)}). " +
            "Send one agreement, not two spellings of two different ones.";

        private static string Quote(string? value) => value is null ? "absent" : $"'{value}'";

        //  known-good bid integers come from existing Trickster/BridgeBid source; no bidding arithmetic is invented here
        private static bool IsValidBid(int bid)
        {
            return bid is BidBase.NoBid or BidBase.Pass or BidBase.NotPlaying or BidBase.PartnerOfBidWinner or BidBase.Dummy or BidBase.HideBid
                || bid is BridgeBid.Defend or BridgeBid.Double or BridgeBid.Redouble
                || DeclareBid.Is(bid)
                || (bid >= BridgeBid.HCP && bid <= BridgeBid.HCP + 39);
        }

        private static string? ValidateCardOrNull(CardRequest? card, string field)
        {
            if (card is null)
                return null;

            if (card.Suit is null || card.Rank is null)
                return $"{field} must include numeric suit and rank.";

            if (card.Suit < MinBridgeSuit || card.Suit > MaxBridgeSuit)
                return $"{field} contains suit {card.Suit}, which is not a Bridge suit (1-4).";

            if (card.Rank < MinBridgeRank || card.Rank > MaxBridgeRank)
                return $"{field} contains rank {card.Rank}, which is not a Bridge rank (2-14).";

            return null;
        }

        private static Card? MapCard(CardRequest? card, string field, out string? error)
        {
            error = ValidateCardOrNull(card, field);
            if (error is not null || card is null)
                return null;

            return new Card
            {
                suit = (Suit)card.Suit!.Value,
                rank = (Rank)card.Rank!.Value,
                isTrump = card.IsTrump,
            };
        }

        private static PlayerBase MapPlayer(PlayerRequest p)
        {
            return new PlayerBase
            {
                Seat = p.Seat!.Value,
                Bid = p.Bid!.Value,
                BidHistory = p.BidHistory ?? new List<int>(),
                Hand = p.Hand ?? "",
                CardsTaken = p.CardsTaken ?? "",
                GameScore = p.GameScore,
                HandScore = p.HandScore,
                Folded = p.Folded,
                GoodSuit = (Suit)p.GoodSuit,
                PlayedCards = (p.PlayedCards ?? new List<PlayedCardRequest>()).Select(MapPlayedCard).ToList(),
                VoidSuits = p.VoidSuits?.Select(s => (Suit)s).ToList() ?? new List<Suit>(),
            };
        }

        private static PlayedCard MapPlayedCard(PlayedCardRequest p)
        {
            return new PlayedCard
            {
                CardPlayed = MapPlayed(p.CardPlayed),
                HighInTrick = MapPlayed(p.HighInTrick),
            };

            static Card? MapPlayed(CardRequest? c) =>
                c is null || c.Suit is null || c.Rank is null
                    ? null
                    : new Card { suit = (Suit)c.Suit.Value, rank = (Rank)c.Rank.Value, isTrump = c.IsTrump };
        }
    }
}
