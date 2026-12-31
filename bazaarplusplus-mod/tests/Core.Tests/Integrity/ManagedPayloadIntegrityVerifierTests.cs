using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.ManagedPayload;
using BazaarPlusPlus.TestSupport;
using Xunit;
using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;

namespace Integrity.Tests;

public sealed class ManagedPayloadIntegrityVerifierTests : IDisposable
{
    // Independent Node.js Ed25519 signature of the release fixture (BLAKE2b-512, ED mode).
    private const string Key = "RWQh+1FDl+3ElPbk26Fo7CRKbQZE9Xyd5iq2uynBukgaGxnyU/2gDTu8";
    private const string Signature = """
untrusted comment: test
RUQh+1FDl+3ElHzohTb+gfngrfykJpLnqDHdemJA9GDO9xDiLlli1gkERYmJBmihMDUAMoZMbJXL/HvCSFL1lQWP+y4myw7GHgQ=
trusted comment: fixture
S1rUiaY0NZbKaRppdDcj8HLhWHOOenq3jePum3yp8XEuE6PseBsEmrTVWuEUW7TH6B4hIs5x5KYYVxNLzC3VCQ==
""";
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private string Plugins => Path.Combine(_root, "BepInEx", "plugins");
    private string Manifest => Path.Combine(Plugins, "BazaarPlusPlus.managed-manifest.txt");
    private readonly ManagedPayloadIntegrityVerifier _verifier = new();

    public ManagedPayloadIntegrityVerifierTests()
    {
        Directory.CreateDirectory(Plugins);
        CopyFixture("Integrity.manifest.txt", Manifest);
        File.WriteAllText(Path.Combine(Plugins, "BazaarPlusPlus.Core.dll"), "core");
        File.WriteAllText(Path.Combine(Plugins, "BazaarPlusPlus.dll"), "dll");
    }

    private static void CopyFixture(string name, string path)
    {
        using var source =
            typeof(ManagedPayloadIntegrityVerifierTests).Assembly.GetManifestResourceStream(name)!;
        using var target = File.Create(path);
        source.CopyTo(target);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Unsigned_install_checks_each_file_and_reports_only_basenames()
    {
        var valid = _verifier.Verify(_root, "6.1.0");
        Assert.Empty(valid.Findings);
        Assert.False(valid.HasMinisignVerification);
        File.WriteAllText(Path.Combine(Plugins, "BazaarPlusPlus.dll"), "dlx");
        Assert.Equal(
            new EnvironmentIntegrityFinding(Code.ManifestFileHashMismatch, "BazaarPlusPlus.dll"),
            Assert.Single(_verifier.Verify(_root, "6.1.0").Findings)
        );
        File.Delete(Path.Combine(Plugins, "BazaarPlusPlus.Core.dll"));
        Assert.Equal(2, _verifier.Verify(_root, "6.1.0").Findings.Count);
    }

    [Fact]
    public void Distinguishes_wrong_release_corruption_and_absence()
    {
        Assert.Equal(
            Code.ManifestVersionMismatch,
            Assert.Single(_verifier.Verify(_root, "6.1.1").Findings).Code
        );
        File.WriteAllText(Manifest, "corrupt\n");
        Assert.Equal(
            Code.ManifestInvalid,
            Assert.Single(_verifier.Verify(_root, "6.1.0").Findings).Code
        );
        File.Delete(Manifest);
        Assert.Equal(
            Code.ManifestMissing,
            Assert.Single(_verifier.Verify(_root, "6.1.0").Findings).Code
        );
    }

    [Fact]
    public void Signature_must_match_key_comment_and_manifest_bytes()
    {
        var verifier = new ManagedPayloadIntegrityVerifier(MinisignPublicKey.Parse(Key));
        File.WriteAllText(Manifest + ".minisig", Signature);
        var valid = verifier.Verify(_root, "6.1.0");
        Assert.True(valid.HasMinisignVerification);
        Assert.Empty(valid.Findings);
        Assert.Equal(
            Code.ManifestSignatureInvalid,
            Assert.Single(_verifier.Verify(_root, "6.1.0").Findings).Code
        );
        File.WriteAllText(Manifest + ".minisig", Signature.Replace("fixture", "altered"));
        var invalid = verifier.Verify(_root, "6.1.0");
        Assert.False(invalid.HasMinisignVerification);
        Assert.Equal(Code.ManifestSignatureInvalid, Assert.Single(invalid.Findings).Code);
        File.WriteAllText(Manifest + ".minisig", Signature);
        File.WriteAllText(Manifest, TestInputs.Scratch(Manifest).Replace("darwin", "windows"));
        Assert.Equal(
            Code.ManifestSignatureInvalid,
            Assert.Single(verifier.Verify(_root, "6.1.0").Findings).Code
        );
    }

    [Fact]
    public void Android_requires_normal_record_for_this_process_and_release()
    {
        var mods = Path.Combine(_root, "MelonLoader", "Mods");
        Directory.CreateDirectory(Path.GetDirectoryName(mods)!);
        Directory.Move(Plugins, mods);
        var manifest = Path.Combine(mods, Path.GetFileName(Manifest));
        File.WriteAllText(
            manifest,
            TestInputs
                .Scratch(manifest)
                .Replace("BepInEx/plugins", "MelonLoader/Mods")
                .Replace("darwin-aarch64", "android-aarch64")
        );
        var path = Path.Combine(_root, "BazaarPlusPlus.launch.json");
        PayloadIntegrityCheckResult Read(int pid) =>
            _verifier.VerifyAndroid(_root, "6.1.0", path, pid);
        Assert.Equal(Code.LaunchRecordUntrusted, Assert.Single(Read(12345).Findings).Code);
        CopyFixture("Integrity.launch.json", path);
        Assert.Empty(Read(12345).Findings);
        Assert.Equal(Code.LaunchRecordUntrusted, Assert.Single(Read(54321).Findings).Code);
        File.WriteAllText(path, TestInputs.Scratch(path).Replace("6.1.0", "6.1.7"));
        Assert.Equal(Code.LaunchRecordUntrusted, Assert.Single(Read(12345).Findings).Code);
        File.WriteAllText(path, "{}");
        Assert.Equal(Code.LaunchRecordUntrusted, Assert.Single(Read(12345).Findings).Code);
    }
}
