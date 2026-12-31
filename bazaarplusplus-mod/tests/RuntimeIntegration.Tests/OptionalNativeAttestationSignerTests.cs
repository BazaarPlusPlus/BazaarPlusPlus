using System.Text;
using BazaarPlusPlus.Host;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class OptionalNativeAttestationSignerTests
{
    private const string Proof = """{"provider":"sample","nested":{"value":37}}""";

    [Fact]
    public async Task Missing_file_is_unavailable()
    {
        var signer = new OptionalNativeAttestationSigner(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())
        );
        Assert.False(signer.IsAvailable);
        Assert.Null(
            await signer.TryCreateProofAsync(
                new("id", "nonce", 71, 42),
                "acct",
                "darwin-aarch64",
                "7.3.1",
                default
            )
        );
    }

    [Fact]
    public void Resizes_once_and_preserves_utf8_bytes()
    {
        var calls = 0;
        var response = Encoding.UTF8.GetBytes(Proof.PadRight(1607));
        int Sign(byte[] input, nuint count, byte[] output, nuint capacity, out nuint written)
        {
            calls++;
            Assert.Equal(
                """{"challenge_id":"id-7","nonce":"ß-9","account_id":"玩家","platform":"windows-x86_64","version":"2.9"}""",
                Encoding.UTF8.GetString(input, 0, (int)count)
            );
            Assert.Equal((nuint)output.Length, capacity);
            written = (nuint)response.Length;
            if (capacity < written)
                return -2;
            Assert.Equal(written, capacity);
            response.CopyTo(output, 0);
            return 0;
        }
        var proof = OptionalNativeAttestationSigner.CreateProof(
            Sign,
            new("id-7", "ß-9", 87, 42),
            "玩家",
            "windows-x86_64",
            "2.9"
        );
        Assert.True(JToken.DeepEquals(JObject.Parse(Proof), proof));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(-2, 16385, 1)]
    [InlineData(-2, 2048, 2)]
    [InlineData(-1, 44, 1)]
    [InlineData(0, 7, 1)]
    [InlineData(0, 99999, 1)]
    public void Rejects_failed_or_malformed_proof(int status, int size, int expectedCalls)
    {
        var calls = 0;
        int Sign(byte[] input, nuint count, byte[] output, nuint capacity, out nuint written)
        {
            calls++;
            written = (nuint)size;
            return status;
        }
        Assert.Null(
            OptionalNativeAttestationSigner.CreateProof(
                Sign,
                new("id", "nonce", 71, 42),
                "acct",
                "darwin-aarch64",
                "2.9"
            )
        );
        Assert.Equal(expectedCalls, calls);
    }
}
