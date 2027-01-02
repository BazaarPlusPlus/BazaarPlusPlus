#nullable enable
namespace BazaarPlusPlus.ModApi.Bundle;

public sealed class BundleManifest
{
    public string BundleId { get; set; } = string.Empty;
    public int BundleVersion { get; set; } = BundleLimits.BundleVersion;
    public long CreatedAtMs { get; set; }
    public string? BundlerVersion { get; set; }
    public string? Platform { get; set; }
    public BundleEnvironmentIntegrity? EnvironmentIntegrity { get; set; }
    public BundleRunManifest Run { get; set; } = new();
    public BundleScreenshotManifest? Screenshot { get; set; }
}

public sealed class BundleEnvironmentIntegrity
{
    public int SchemaVersion { get; set; } = 1;
    public string Verdict { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public bool HasMinisignVerification { get; set; }
    public IReadOnlyList<BundleEnvironmentIntegrityFinding> Findings { get; set; } =
        Array.Empty<BundleEnvironmentIntegrityFinding>();
}

public sealed class BundleEnvironmentIntegrityFinding
{
    public string Code { get; set; } = string.Empty;
    public string? Detail { get; set; }
}

public sealed class BundleRunManifest
{
    public string RunId { get; set; } = string.Empty;
    public string PlayerAccountId { get; set; } = string.Empty;
    public int RunFormatVersion { get; set; } = BundleLimits.RunFormatVersion;
    public BundleProjection Projection { get; set; } = new();
    public BundleSegmentManifest Payload { get; set; } = new();
}

public sealed class BundleProjection
{
    public List<BundleBattleProjection> Battles { get; set; } = new();
}

public sealed class BundleBattleProjection
{
    public string BattleId { get; set; } = string.Empty;
    public long RecordedAtMs { get; set; }
    public long Day { get; set; }
    public long Hour { get; set; }
    public string? EncounterId { get; set; }
    public string CombatKind { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    public string WinnerCombatantId { get; set; } = string.Empty;
    public string LoserCombatantId { get; set; } = string.Empty;
    public bool IsFinalBattle { get; set; }
    public BundleCombatantProjection Player { get; set; } = new();
    public BundleCombatantProjection Opponent { get; set; } = new();
}

public sealed class BundleCombatantProjection
{
    public string AccountId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? HeroId { get; set; }
    public string? HeroName { get; set; }
    public string? Rank { get; set; }
    public long? Rating { get; set; }
    public long? Level { get; set; }
    public long? Prestige { get; set; }
    public long? Victories { get; set; }
}

public class BundleSegmentManifest
{
    public long Offset { get; set; }
    public long Length { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
}

public sealed class BundleScreenshotManifest : BundleSegmentManifest
{
    public long Width { get; set; }
    public long Height { get; set; }
    public long Quality { get; set; }
    public long CapturedAtMs { get; set; }
}

public sealed class BundleBuildInput
{
    public string BundleId { get; set; } = string.Empty;
    public long CreatedAtMs { get; set; }
    public string? BundlerVersion { get; set; }
    public string? Platform { get; set; }
    public BundleEnvironmentIntegrity? EnvironmentIntegrity { get; set; }
    public string RunId { get; set; } = string.Empty;
    public string PlayerAccountId { get; set; } = string.Empty;
    public RunFacts? RunFacts { get; set; }
    public IReadOnlyList<BundleBattleProjection> Battles { get; set; } =
        Array.Empty<BundleBattleProjection>();
    public ReadOnlyMemory<byte> RunPayload { get; set; }
    public BundleScreenshotBuildInput? Screenshot { get; set; }
}

public sealed class BundleScreenshotBuildInput
{
    public ReadOnlyMemory<byte> Bytes { get; set; }
    public string ContentType { get; set; } = BundleLimits.JpegContentType;
    public int Width { get; set; }
    public int Height { get; set; }
    public int Quality { get; set; }
    public long CapturedAtMs { get; set; }
}

public sealed class BundleBuildResult
{
    public BundleBuildResult(
        byte[] bytes,
        byte[] manifestBytes,
        BundleManifest manifest,
        string sha256Hex,
        string contentDigest
    )
    {
        Bytes = bytes;
        ManifestBytes = manifestBytes;
        Manifest = manifest;
        Sha256Hex = sha256Hex;
        ContentDigest = contentDigest;
    }

    public byte[] Bytes { get; }
    public byte[] ManifestBytes { get; }
    public BundleManifest Manifest { get; }
    public string Sha256Hex { get; }
    public string ContentDigest { get; }
}

public sealed class OpenedBundle
{
    public OpenedBundle(
        BundleManifest manifest,
        byte[] manifestBytes,
        byte[] runPayload,
        byte[]? screenshot,
        string sha256Hex,
        string contentDigest
    )
    {
        Manifest = manifest;
        ManifestBytes = manifestBytes;
        RunPayload = runPayload;
        Screenshot = screenshot;
        Sha256Hex = sha256Hex;
        ContentDigest = contentDigest;
    }

    public BundleManifest Manifest { get; }
    public byte[] ManifestBytes { get; }
    public byte[] RunPayload { get; }
    public byte[]? Screenshot { get; }
    public string Sha256Hex { get; }
    public string ContentDigest { get; }
}

public sealed class BundleException : Exception
{
    public BundleException(string code, string reason, string message)
        : base(message)
    {
        Code = code;
        Reason = reason;
    }

    public BundleException(string code, string reason, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
        Reason = reason;
    }

    public string Code { get; }
    public string Reason { get; }
}
