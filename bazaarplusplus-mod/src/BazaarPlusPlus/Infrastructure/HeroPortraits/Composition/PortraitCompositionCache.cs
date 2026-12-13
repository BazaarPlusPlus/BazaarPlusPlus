#nullable enable
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;

internal sealed class PortraitCompositionCache
{
    // Bump when capture conventions, feature descriptors, or fitting rules change.
    internal const int AlgorithmVersion = 3;
    private readonly string _directory;

    internal PortraitCompositionCache(string directory) => _directory = directory;

    internal PortraitComposition? FindCached(
        PortraitCompositionInput input,
        CancellationToken cancellation,
        out string key
    )
    {
        key = Fingerprint(input, cancellation);
        var path = Path.Combine(_directory, key + ".json");
        try
        {
            if (File.Exists(path))
            {
                var fit = JsonConvert.DeserializeObject<PortraitComposition>(
                    File.ReadAllText(path)
                );
                if (fit != null && PortraitCompositionMatcher.IsApplicable(input, fit))
                    return fit;
            }
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged cache entry can be recomputed.
        }
        cancellation.ThrowIfCancellationRequested();
        return null;
    }

    internal PortraitComposition? Compute(
        PortraitCompositionInput input,
        string key,
        CancellationToken cancellation
    )
    {
        var fit = PortraitCompositionMatcher.Match(input, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (fit != null)
            Write(Path.Combine(_directory, key + ".json"), fit);
        return fit;
    }

    private static void Write(string path, PortraitComposition fit)
    {
        try
        {
            // Only numeric results are written; no game artwork or skeletons leave memory.
            AtomicFileWriter.Write(
                path,
                temp => File.WriteAllText(temp, JsonConvert.SerializeObject(fit))
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only cache still permits this session's in-memory result.
        }
    }

    internal static string Fingerprint(
        PortraitCompositionInput input,
        CancellationToken cancellation
    )
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(AlgorithmVersion);
            writer.Write(input.Pages.Length);
            foreach (var image in new[] { input.Reference }.Concat(input.Pages))
            {
                writer.Write(image.Width);
                writer.Write(image.Height);
                writer.Write(image.Rgba.Length);
                writer.Write(image.Rgba);
            }
            writer.Write(input.Poses.Length);
            foreach (var pose in input.Poses)
            {
                cancellation.ThrowIfCancellationRequested();
                writer.Write(pose.Time);
                writer.Write(pose.Triangles.Length);
                foreach (var t in pose.Triangles)
                {
                    writer.Write(t.Page);
                    writer.Write(t.A.X);
                    writer.Write(t.A.Y);
                    writer.Write(t.B.X);
                    writer.Write(t.B.Y);
                    writer.Write(t.C.X);
                    writer.Write(t.C.Y);
                    writer.Write(t.UvA.X);
                    writer.Write(t.UvA.Y);
                    writer.Write(t.UvB.X);
                    writer.Write(t.UvB.Y);
                    writer.Write(t.UvC.X);
                    writer.Write(t.UvC.Y);
                }
            }
        }
        stream.Position = 0;
        using var hash = SHA256.Create();
        var text = new StringBuilder(64);
        foreach (var value in hash.ComputeHash(stream))
            text.Append(value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return text.ToString();
    }
}
