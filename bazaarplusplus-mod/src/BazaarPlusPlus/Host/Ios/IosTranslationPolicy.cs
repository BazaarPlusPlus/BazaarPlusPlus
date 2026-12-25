#pragma warning disable CS0436
#nullable enable
using Networking;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.DataManagement;
using TheBazaar.Localization;
using UnityEngine;

namespace BazaarPlusPlus.Host.Ios;

/// <summary>
/// Shared helper for iOS translation optimizations: active-locale-only boot download,
/// on-demand download on language switch, and bundled <c>StreamingAssets/translations/*.bytes</c>
/// fallback when the writable CDN cache file is absent.
/// </summary>
internal static class IosTranslationPolicy
{
    private static readonly object Sync = new();
    private static readonly HashSet<string> CheckedLocales = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BootAttemptedLocales = new(
        StringComparer.OrdinalIgnoreCase
    );

    internal static Func<string?> StreamingAssetsPathProvider { get; set; } =
        static () => Application.streamingAssetsPath;

    internal static Func<string?> TranslationCachePathProvider { get; set; } =
        static () => DataManifestActions.Translations.GetCachePath();

    internal static string ResolveTranslationPath(
        string cdnCachePath,
        string? locale,
        string? streamingAssetsPath = null
    )
    {
        if (!string.IsNullOrEmpty(cdnCachePath) && File.Exists(cdnCachePath))
            return cdnCachePath;

        if (string.IsNullOrWhiteSpace(locale))
            return cdnCachePath;

        var root = streamingAssetsPath ?? TryGetStreamingAssetsPath();
        if (string.IsNullOrWhiteSpace(root))
            return cdnCachePath;

        var bundledPath = Path.Combine(root, "translations", locale + ".bytes");
        return File.Exists(bundledPath) ? bundledPath : cdnCachePath;
    }

    internal static bool HasLocalTranslationFile(
        string? locale,
        string? cdnCacheDirectory = null,
        string? streamingAssetsPath = null
    )
    {
        if (string.IsNullOrWhiteSpace(locale))
            return false;

        var cacheDir = cdnCacheDirectory ?? TryGetTranslationCachePath();
        if (
            !string.IsNullOrWhiteSpace(cacheDir)
            && File.Exists(Path.Combine(cacheDir, locale + ".bytes"))
        )
            return true;

        var streamingRoot = streamingAssetsPath ?? TryGetStreamingAssetsPath();
        return !string.IsNullOrWhiteSpace(streamingRoot)
            && File.Exists(Path.Combine(streamingRoot, "translations", locale + ".bytes"));
    }

    internal static string? SelectLocaleToDownload(
        string? activeLocale,
        IReadOnlyList<LocaleInfo>? supportedLocales
    ) =>
        supportedLocales == null
            ? null
            : SelectLocaleIdToDownload(activeLocale, supportedLocales.Select(locale => locale?.Id));

    internal static string? SelectLocaleIdToDownload(
        string? activeLocale,
        IEnumerable<string?>? supportedLocaleIds
    )
    {
        if (string.IsNullOrWhiteSpace(activeLocale) || supportedLocaleIds == null)
            return null;

        foreach (var id in supportedLocaleIds)
        {
            if (
                !string.IsNullOrWhiteSpace(id)
                && string.Equals(id, activeLocale, StringComparison.OrdinalIgnoreCase)
            )
                return id;
        }

        return null;
    }

    internal static bool IsCheckedInSession(string locale)
    {
        lock (Sync)
            return CheckedLocales.Contains(locale);
    }

    internal static void MarkCheckedInSession(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return;
        lock (Sync)
            CheckedLocales.Add(locale);
    }

    internal static bool IsBootAttempted(string locale)
    {
        lock (Sync)
            return BootAttemptedLocales.Contains(locale);
    }

    internal static void MarkBootAttempted(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return;
        lock (Sync)
            BootAttemptedLocales.Add(locale);
    }

    /// <summary>
    /// Decides whether <see cref="LocalizationService.SetLocaleAsync"/> should perform an on-demand
    /// CDN download before loading <paramref name="effectiveLocale"/>. Skips re-downloading when
    /// the locale already succeeded this session OR when boot already attempted it and a local
    /// cached/bundled translation file exists (preventing a redundant 110s retry on cold start).
    /// </summary>
    internal static bool ShouldDownloadOnLocaleSwitch(
        string? effectiveLocale,
        IEnumerable<string?>? supportedLocaleIds,
        out string? targetLocale,
        string? cdnCacheDirectory = null,
        string? streamingAssetsPath = null
    )
    {
        targetLocale = null;
        if (string.IsNullOrWhiteSpace(effectiveLocale))
            return false;

        if (IsCheckedInSession(effectiveLocale!))
            return false;

        if (
            IsBootAttempted(effectiveLocale!)
            && HasLocalTranslationFile(effectiveLocale, cdnCacheDirectory, streamingAssetsPath)
        )
            return false;

        targetLocale = SelectLocaleIdToDownload(effectiveLocale, supportedLocaleIds);
        return targetLocale != null;
    }

    internal static void ResetForTests()
    {
        lock (Sync)
        {
            CheckedLocales.Clear();
            BootAttemptedLocales.Clear();
        }
        StreamingAssetsPathProvider = static () => Application.streamingAssetsPath;
        TranslationCachePathProvider = static () => DataManifestActions.Translations.GetCachePath();
    }

    internal static async Task<bool> DownloadSingleLocaleAsync(
        string localeId,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        DataManifestActions.Translations.EnsureCacheDirectory();
        var manifest = await DataManifestActions.Translations.LoadAsync();
        var entries = manifest.Entries;
        var basePath = DataManifestActions.Translations.GetCachePath();
        var etag = entries.TryGetValue(localeId, out var existing) ? existing.ETag : string.Empty;
        var destination = Path.Combine(basePath, localeId + ".bytes");
        var uri = Config.DataURL + "/translations/" + localeId + ".bytes";

        var info = await DataDownloader.DownloadFileWithRetryAsync(
            uri,
            localeId,
            etag,
            destination,
            cancellationToken
        );

        if (info.IsSuccess)
        {
            manifest.Entries[info.Type] = new DataManifestEntry(info.Etag);
            DataManifestActions.Translations.Save(manifest);
            MarkCheckedInSession(localeId);
        }

        return info.IsModified;
    }

    internal static async Task<bool> DownloadActiveLocaleAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var supportedLocales = Services.TryGet<ServersHealthService>(out _)?.SupportedLocales;
        var activeLocale = LocalizationService.ResolveEffectiveLocale(
            PlayerPreferences.Data?.LanguageCode
        );
        var targetLocale = SelectLocaleToDownload(activeLocale, supportedLocales);
        if (targetLocale == null)
            return false;

        // Record the boot attempt before awaiting so a timeout or network failure on cold start
        // does not trigger a second 110s RetryBudget download when SetLocaleAsync runs immediately
        // afterward with bundled StreamingAssets/translations/<locale>.bytes available.
        MarkBootAttempted(targetLocale);
        return await DownloadSingleLocaleAsync(targetLocale, token);
    }

    internal static async Task DownloadThenSetLocaleAsync(
        LocalizationService service,
        string code,
        string targetLocale,
        CancellationToken token,
        AsyncLocal<bool> bypass
    )
    {
        try
        {
            await DownloadSingleLocaleAsync(targetLocale, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Offline or transient CDN error: proceed so bundled StreamingAssets or Resources can load.
        }

        bypass.Value = true;
        try
        {
            await service.SetLocaleAsync(code, token);
        }
        finally
        {
            bypass.Value = false;
        }
    }

    private static string? TryGetStreamingAssetsPath()
    {
        try
        {
            return StreamingAssetsPathProvider();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TryGetTranslationCachePath()
    {
        try
        {
            return TranslationCachePathProvider();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
