#nullable enable
namespace BazaarPlusPlus.ModApi;

internal sealed class ModApiRoutes
{
    private ModApiRoutes(Uri apiBaseUri)
    {
        ApiBaseUri = apiBaseUri;
        UploadBundle = BuildAbsolute("/bundles");
        QueryGhostBattles = BuildAbsolute("/ghost-battles");
        AttestationChallenge = BuildAbsolute("/attest/challenge");
        CreateGhostSession = BuildAbsolute("/ghost-battles/session");
        QueryGhostInbox = BuildAbsolute("/ghost-battles/inbox");
        ResolveGhostBattle = BuildAbsolute("/ghost-battles/resolve");
        PushRegister = BuildAbsolute("/push/register");
        Health = BuildAbsolute("/health");
        AccountBind = BuildAbsolute("/account/bind");
    }

    public Uri ApiBaseUri { get; }

    public string UploadBundle { get; }

    public string QueryGhostBattles { get; }

    public string AttestationChallenge { get; }
    public string CreateGhostSession { get; }

    public string QueryGhostInbox { get; }

    public string ResolveGhostBattle { get; }

    public string PushRegister { get; }

    public string Health { get; }

    public string AccountBind { get; }

    public static ModApiRoutes? TryCreate(string? apiBaseUrl)
    {
        if (
            string.IsNullOrWhiteSpace(apiBaseUrl)
            || !Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var apiBaseUri)
            || (apiBaseUri.Scheme != Uri.UriSchemeHttps && apiBaseUri.Scheme != Uri.UriSchemeHttp)
        )
        {
            return null;
        }

        return new ModApiRoutes(
            new UriBuilder(apiBaseUri) { Path = string.Empty, Query = string.Empty }.Uri
        );
    }

    private string BuildAbsolute(string path)
    {
        return new Uri(ApiBaseUri, path).ToString();
    }
}
