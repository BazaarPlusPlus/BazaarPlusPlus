using System.Text;
using BazaarPlusPlus.ModApi;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class OptionalNativeAttestationSignerTests
{
    private const string Proof = """{"provider":"sample","nested":{"value":37}}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_file_is_unavailable(bool useDirectory)
    {
        var signer = useDirectory
            ? new OptionalNativeAttestationSigner(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())
            )
            : new OptionalNativeAttestationSigner();
        Assert.False(signer.IsAvailable);
        Assert.Null(
            await signer.TryCreateProofAsync(
                new("id", "nonce", 71, 42),
                "acct",
                "android-arm64",
                "7.3.1",
                default
            )
        );
    }

    [Theory]
    [InlineData(80, 1)]
    [InlineData(1607, 2)]
    [InlineData(16384, 2)]
    public async Task Preserves_utf8_bytes_with_at_most_one_resize(int size, int expectedCalls)
    {
        var calls = 0;
        var response = Encoding.UTF8.GetBytes(Proof.PadRight(size));
        int Sign(byte[] input, nuint count, byte[] output, nuint capacity, out nuint written)
        {
            calls++;
            Assert.Equal(
                """{"challenge_id":"id-7","nonce":"ß-9","account_id":"玩家","platform":"android-arm64","version":"2.9"}""",
                Encoding.UTF8.GetString(input, 0, (int)count)
            );
            Assert.Equal((nuint)output.Length, capacity);
            written = (nuint)response.Length;
            if (capacity < written)
                return -2;
            Assert.Equal((nuint)(calls == 1 ? 1024 : size), capacity);
            response.CopyTo(output, 0);
            return 0;
        }
        var proof = await new OptionalNativeAttestationSigner(Sign).TryCreateProofAsync(
            new("id-7", "ß-9", 87, 42),
            "玩家",
            "android-arm64",
            "2.9",
            default
        );
        Assert.True(JToken.DeepEquals(JObject.Parse(Proof), proof));
        Assert.Equal(expectedCalls, calls);
    }

    [Theory]
    [InlineData(-2, 16385, 1)]
    [InlineData(-2, 2048, 2)]
    [InlineData(-2, 1024, 1)]
    [InlineData(-3, 2, 1)]
    [InlineData(1, 2, 1)]
    [InlineData(0, 0, 1)]
    [InlineData(0, 1, 1)]
    [InlineData(0, 99999, 1)]
    public async Task Rejects_failed_or_malformed_proof(int status, int size, int expectedCalls)
    {
        var calls = 0;
        int Sign(byte[] input, nuint count, byte[] output, nuint capacity, out nuint written)
        {
            calls++;
            "{}"u8.CopyTo(output);
            written = (nuint)size;
            return status;
        }
        Assert.Null(
            await new OptionalNativeAttestationSigner(Sign).TryCreateProofAsync(
                new("id", "nonce", 71, 42),
                "acct",
                "android-arm64",
                "2.9",
                default
            )
        );
        Assert.Equal(expectedCalls, calls);
    }

    [Fact]
    public async Task Rejects_invalid_utf8_inside_a_json_string()
    {
        int Sign(byte[] input, nuint count, byte[] output, nuint capacity, out nuint written)
        {
            var response = Encoding.UTF8.GetBytes("""{"key":"x"}""");
            response[8] = 0xff;
            response.CopyTo(output, 0);
            written = (nuint)response.Length;
            return 0;
        }
        Assert.Null(
            await new OptionalNativeAttestationSigner(Sign).TryCreateProofAsync(
                new("id", "nonce", 71, 42),
                "acct",
                "android-arm64",
                "2.9",
                default
            )
        );
    }
}
