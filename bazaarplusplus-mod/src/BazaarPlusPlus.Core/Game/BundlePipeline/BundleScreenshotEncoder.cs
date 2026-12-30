#nullable enable
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.ModApi.Bundle;

namespace BazaarPlusPlus.Game.BundlePipeline;

public sealed class BundleScreenshotEncoder : IBundleScreenshotEncoder
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly int[] LongestEdges = [1920, 1600, 1280, 1024, 768];
    private static readonly int[] Qualities = [90, 82, 74, 66, 58, 50];

    public async Task<BundleScreenshotBuildInputV6?> EncodeAsync(
        string absolutePath,
        long capturedAtMs,
        CancellationToken cancellationToken
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var task = Task.Run(() => Encode(absolutePath, capturedAtMs, timeout.Token), timeout.Token);
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static BundleScreenshotBuildInputV6? Encode(
        string absolutePath,
        long capturedAtMs,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = ScreenshotPng.Read(absolutePath, cancellationToken);
        var sourceEdge = Math.Max(source.Width, source.Height);
        foreach (var edge in EnumerateEdges(sourceEdge))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = BicubicResize.Fit(source, edge, cancellationToken);
            foreach (var quality in Qualities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var output = new MemoryStream();
                BaselineJpeg.Write(output, image, quality, cancellationToken);
                if (output.Length is <= 0 or > BundleLimitsV6.MaxScreenshotBytes)
                    continue;
                return new BundleScreenshotBuildInputV6
                {
                    Bytes = output.ToArray(),
                    Width = image.Width,
                    Height = image.Height,
                    Quality = quality,
                    CapturedAtMs = capturedAtMs,
                };
            }
        }
        return null;
    }

    private static IEnumerable<int> EnumerateEdges(int sourceEdge)
    {
        if (sourceEdge <= LongestEdges[0])
            yield return sourceEdge;
        foreach (var edge in LongestEdges)
        {
            if (edge < sourceEdge)
                yield return edge;
        }
    }
}
