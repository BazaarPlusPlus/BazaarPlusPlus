#nullable enable
namespace BazaarPlusPlus.Game.NetworkLatency;

public enum PlayTheBazaarRequestOutcome
{
    Ignore,
    Succeeded,
    HttpServerError,
    Timeout,
    Offline,
    Transport,
}

public static class PlayTheBazaarEndpoint
{
    // Unauthenticated 2-byte ("Ok") health root on the game server; runs over the game's
    // own UnityWebRequest stack/proxy and returns Cloudflare's cf-ray edge POP header.
    public const string PingUrl = "https://game.playthebazaar.com/";

    // UnityEngine.Networking.UnityWebRequest.Result enum numeric values (stable across Unity 2020-6000).
    public const int UnityResultSuccess = 1;
    public const int UnityResultConnectionError = 2;
    public const int UnityResultProtocolError = 3;
    public const int UnityResultDataProcessingError = 4;

    public static PlayTheBazaarRequestOutcome ClassifyOutcome(
        int unityResult,
        long responseCode,
        string? error,
        bool networkReachable
    )
    {
        if (unityResult == UnityResultSuccess)
            return PlayTheBazaarRequestOutcome.Succeeded;

        if (unityResult == UnityResultDataProcessingError)
            return PlayTheBazaarRequestOutcome.Ignore;

        if (unityResult == UnityResultProtocolError)
        {
            return responseCode is >= 500 and < 600
                ? PlayTheBazaarRequestOutcome.HttpServerError
                : PlayTheBazaarRequestOutcome.Transport;
        }

        if (unityResult != UnityResultConnectionError)
            return PlayTheBazaarRequestOutcome.Ignore;

        if (IsAbortedError(error))
            return PlayTheBazaarRequestOutcome.Ignore;

        if (IsTimeoutError(error))
            return PlayTheBazaarRequestOutcome.Timeout;

        return networkReachable
            ? PlayTheBazaarRequestOutcome.Transport
            : PlayTheBazaarRequestOutcome.Offline;
    }

    private static bool IsAbortedError(string? error) =>
        !string.IsNullOrEmpty(error)
        && (
            error.IndexOf("request aborted", StringComparison.OrdinalIgnoreCase) >= 0
            || string.Equals(error.Trim(), "aborted", StringComparison.OrdinalIgnoreCase)
        );

    private static bool IsTimeoutError(string? error) =>
        !string.IsNullOrEmpty(error)
        && (
            error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
            || error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
        );

    public static string? ParseCfRayPop(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
            return null;

        var start = 0;
        while (start < headerValue.Length)
        {
            var comma = headerValue.IndexOf(',', start);
            var end = comma >= 0 ? comma : headerValue.Length;
            var pop = ParseSingleCfRayToken(headerValue, start, end);
            if (pop != null)
                return pop;
            if (comma < 0)
                break;
            start = comma + 1;
        }

        return null;
    }

    private static string? ParseSingleCfRayToken(string value, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(value[start]))
            start++;
        while (end > start && char.IsWhiteSpace(value[end - 1]))
            end--;
        if (end <= start)
            return null;

        var dash = value.LastIndexOf('-', end - 1, end - start);
        if (dash < start || dash + 1 >= end)
            return null;

        var popStart = dash + 1;
        var length = end - popStart;
        if (length < 3 || length > 5)
            return null;

        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            var c = value[popStart + i];
            if (c >= 'a' && c <= 'z')
                c = (char)(c - ('a' - 'A'));
            if (c < 'A' || c > 'Z')
                return null;
            chars[i] = c;
        }

        return new string(chars);
    }
}
