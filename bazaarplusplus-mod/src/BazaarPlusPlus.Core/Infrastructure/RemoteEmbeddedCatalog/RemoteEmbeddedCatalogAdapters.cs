#nullable enable
using System.Net;
using System.Reflection;
using System.Text;

namespace BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;

public sealed class FileCatalogCache : IETagLocalCatalogCache
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly string _filePath;
    private readonly string _eTagPath;

    public FileCatalogCache(string filePath)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("A cache file path is required.", nameof(filePath))
            : filePath;
        _eTagPath = _filePath + ".etag";
    }

    public string FilePath => _filePath;

    public string ETagFilePath => _eTagPath;

    public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken) =>
        new(
            Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!File.Exists(_filePath))
                        return (CatalogCacheDocument?)null;

                    var document = File.ReadAllText(_filePath, Utf8NoBom);
                    var lastWriteUtc = File.GetLastWriteTimeUtc(_filePath);
                    var eTag = TryReadETag();
                    cancellationToken.ThrowIfCancellationRequested();
                    return new CatalogCacheDocument(document, lastWriteUtc, eTag);
                },
                cancellationToken
            )
        );

    public ValueTask<bool> ExistsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<bool>(File.Exists(_filePath));
    }

    public ValueTask WriteAsync(string document, CancellationToken cancellationToken) =>
        WriteAsync(document, eTag: null, cancellationToken);

    public ValueTask WriteAsync(
        string document,
        string? eTag,
        CancellationToken cancellationToken
    ) =>
        new(
            Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AtomicFileWriter.Write(
                        _filePath,
                        tempPath => File.WriteAllText(tempPath, document, Utf8NoBom)
                    );
                    PersistETag(eTag);
                    cancellationToken.ThrowIfCancellationRequested();
                },
                cancellationToken
            )
        );

    public ValueTask TouchAsync(
        string? eTag,
        DateTime utcNow,
        CancellationToken cancellationToken
    ) =>
        new(
            Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!File.Exists(_filePath))
                        throw new FileNotFoundException(
                            "Catalog cache file was removed before touch.",
                            _filePath
                        );
                    File.SetLastWriteTimeUtc(_filePath, utcNow);
                    if (!string.IsNullOrWhiteSpace(eTag))
                        PersistETag(eTag);
                    cancellationToken.ThrowIfCancellationRequested();
                },
                cancellationToken
            )
        );

    private string? TryReadETag()
    {
        try
        {
            if (!File.Exists(_eTagPath))
                return null;
            var raw = File.ReadAllText(_eTagPath, Utf8NoBom).Trim();
            return string.IsNullOrEmpty(raw) ? null : raw;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void PersistETag(string? eTag)
    {
        var normalized = string.IsNullOrWhiteSpace(eTag) ? null : eTag!.Trim();
        if (normalized != null)
        {
            AtomicFileWriter.Write(
                _eTagPath,
                tempPath => File.WriteAllText(tempPath, normalized, Utf8NoBom)
            );
            return;
        }

        if (!File.Exists(_eTagPath))
            return;
        try
        {
            File.Delete(_eTagPath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
    }
}

public sealed class AssemblyResourceCatalogSource : IEmbeddedCatalogSource
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly Assembly _assembly;
    private readonly string _resourceName;

    public AssemblyResourceCatalogSource(Assembly assembly, string resourceName)
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _resourceName = string.IsNullOrWhiteSpace(resourceName)
            ? throw new ArgumentException("A resource name is required.", nameof(resourceName))
            : resourceName;
    }

    public ValueTask<string?> ReadAsync(CancellationToken cancellationToken) =>
        new(
            Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var stream = _assembly.GetManifestResourceStream(_resourceName);
                    if (stream == null)
                        return null;

                    using var reader = new StreamReader(
                        stream,
                        Utf8NoBom,
                        detectEncodingFromByteOrderMarks: false
                    );
                    var document = reader.ReadToEnd();
                    cancellationToken.ThrowIfCancellationRequested();
                    return document;
                },
                cancellationToken
            )
        );
}

public sealed class HttpRemoteCatalogSource : IConditionalRemoteCatalogSource
{
    private readonly HttpClient _client;
    private readonly string _url;

    public HttpRemoteCatalogSource(HttpClient client, string url)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _url = string.IsNullOrWhiteSpace(url)
            ? throw new ArgumentException("A remote URL is required.", nameof(url))
            : url;
    }

    public async ValueTask<string?> DownloadAsync(CancellationToken cancellationToken)
    {
        var result = await DownloadAsync(ifNoneMatch: null, cancellationToken)
            .ConfigureAwait(false);
        return result.Document;
    }

    public async ValueTask<RemoteCatalogDownloadResult> DownloadAsync(
        string? ifNoneMatch,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _url);
        var normalizedIfNoneMatch = string.IsNullOrWhiteSpace(ifNoneMatch)
            ? null
            : ifNoneMatch!.Trim();
        if (normalizedIfNoneMatch != null)
            request.Headers.TryAddWithoutValidation("If-None-Match", normalizedIfNoneMatch);

        using var response = await _client
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        var responseETag = ReadETag(response);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RemoteCatalogDownloadResult.Unchanged(responseETag ?? normalizedIfNoneMatch);
        }

        response.EnsureSuccessStatusCode();
        var document = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return RemoteCatalogDownloadResult.Modified(document, responseETag);
    }

    private static string? ReadETag(HttpResponseMessage response)
    {
        var parsed = response.Headers.ETag?.ToString();
        if (!string.IsNullOrWhiteSpace(parsed))
            return parsed!.Trim();
        if (response.Headers.TryGetValues("ETag", out var values))
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
        }
        return null;
    }
}

public sealed class SystemCatalogClock : ICatalogClock
{
    public static readonly SystemCatalogClock Instance = new();

    private SystemCatalogClock() { }

    public DateTime UtcNow => DateTime.UtcNow;
}

public sealed class ThreadPoolCatalogRefreshScheduler : ICatalogRefreshScheduler
{
    public static readonly ThreadPoolCatalogRefreshScheduler Instance = new();

    private ThreadPoolCatalogRefreshScheduler() { }

    public void Queue(Func<Task> refresh)
    {
        if (refresh == null)
            throw new ArgumentNullException(nameof(refresh));
        _ = Task.Run(refresh);
    }
}
