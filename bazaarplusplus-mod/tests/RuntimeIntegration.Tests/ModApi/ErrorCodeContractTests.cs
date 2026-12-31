using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.ModApi.Http;
using Xunit;

public sealed class ErrorCodeContractTests
{
    [Fact]
    public void EveryComparedUploadErrorCodeIsDeclared()
    {
        using var stream =
            Assembly
                .GetExecutingAssembly()
                .GetManifestResourceStream("ModApi.Tests.mod-api-errors.json")
            ?? throw new InvalidOperationException("The server-owned error contract is missing.");
        using var contract = JsonDocument.Parse(stream);
        var declared = contract
            .RootElement.GetProperty("codes")
            .EnumerateArray()
            .Select(row => row.GetProperty("code").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        // Read error codes from the compiled upload classifier so the test has no duplicate list.
        // BazaarDbLinkClient uses the partner API and is outside this contract.
        var uploadClient = typeof(ModApiSession).Assembly.GetType(
            "BazaarPlusPlus.ModApi.Clients.BundleUploadClient",
            throwOnError: true
        )!;
        var classifier =
            uploadClient.GetMethod("Classify", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("The upload classifier is missing.");
        var instructions = ReadInstructions(classifier)
            .Where(item => item.Code != OpCodes.Nop)
            .ToArray();
        var comparisons = 0;
        for (var index = 0; index < instructions.Length; index++)
        {
            if (
                instructions[index].Operand is not MethodInfo getter
                || getter.DeclaringType != typeof(ModApiErrorEnvelope)
                || getter.Name != "get_Code"
            )
                continue;

            // Fail closed if the compiler or classifier changes its comparison shape: a new
            // code read must never silently escape this contract check.
            if (
                index + 2 >= instructions.Length
                || instructions[index + 1].Code != OpCodes.Ldstr
                || instructions[index + 1].Operand is not string code
                || instructions[index + 2].Operand is not MethodInfo comparison
                || comparison.DeclaringType != typeof(string)
                || comparison.Name != "op_Equality"
            )
                throw new InvalidOperationException(
                    "Unrecognized server error-code comparison in Classify."
                );

            if (!declared.Contains(code))
                throw new InvalidOperationException(
                    $"Mod branches on undeclared server error code '{code}'."
                );
            comparisons++;
        }
        if (comparisons == 0)
            throw new InvalidOperationException(
                "No compiled server error-code comparisons were checked."
            );
        Console.WriteLine($"ErrorCodeContractTests passed ({comparisons} compiled comparisons).");
    }

    [Theory]
    [InlineData(409, false, "run_already_bundled", false, BundleUploadDisposition.Transient)]
    [InlineData(409, true, "run_already_bundled", false, BundleUploadDisposition.Equivalent)]
    [InlineData(409, false, "bundle_id_conflict", false, BundleUploadDisposition.Transient)]
    [InlineData(409, true, "bundle_id_conflict", true, BundleUploadDisposition.Permanent)]
    [InlineData(409, true, "unknown", false, BundleUploadDisposition.Transient)]
    [InlineData(200, true, "duplicate", false, BundleUploadDisposition.Transient)]
    [InlineData(201, true, "stored", false, BundleUploadDisposition.Transient)]
    [InlineData(400, true, "unknown", true, BundleUploadDisposition.Permanent)]
    [InlineData(411, true, "unknown", true, BundleUploadDisposition.Permanent)]
    [InlineData(413, true, "unknown", true, BundleUploadDisposition.Permanent)]
    [InlineData(415, true, "unknown", true, BundleUploadDisposition.Permanent)]
    [InlineData(422, true, "unknown", true, BundleUploadDisposition.Permanent)]
    [InlineData(408, true, "unknown", false, BundleUploadDisposition.EndpointUnavailable)]
    [InlineData(429, true, "unknown", false, BundleUploadDisposition.EndpointUnavailable)]
    [InlineData(500, true, "unknown", false, BundleUploadDisposition.EndpointUnavailable)]
    [InlineData(503, true, "unknown", false, BundleUploadDisposition.EndpointUnavailable)]
    [InlineData(403, true, "unknown", true, BundleUploadDisposition.Transient)]
    public async Task ClassifiesParsedReceiptsAndErrors(
        int status,
        bool nested,
        string code,
        bool retryable,
        BundleUploadDisposition expected
    )
    {
        var body =
            status is 200 or 201
                ? JsonSerializer.Serialize(
                    new
                    {
                        bundle_id = "wrong",
                        run_id = "run",
                        outcome = code,
                    }
                )
            : nested ? JsonSerializer.Serialize(new { error = new { code, retryable } })
            : JsonSerializer.Serialize(new { error = code, retryable });
        using var message = new HttpResponseMessage((System.Net.HttpStatusCode)status)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        var response = await ModApiResponse.ReadAsync(message, ModApiBodyReadPolicy.Json);
        var result = (BundleUploadResponse)
            typeof(BundleUploadClient)
                .GetMethod("Classify", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [response, "bundle", "run"])!;
        Assert.Equal(expected, result.Disposition);
    }

    private static IEnumerable<(OpCode Code, object? Operand)> ReadInstructions(MethodInfo method)
    {
        var opcodes = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode))
            .Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(code => unchecked((ushort)code.Value));
        var bytes =
            method.GetMethodBody()?.GetILAsByteArray()
            ?? throw new InvalidOperationException("The upload classifier has no IL body.");
        for (var offset = 0; offset < bytes.Length; )
        {
            var value = (ushort)bytes[offset++];
            if (value == 0xfe)
                value = (ushort)(0xfe00 | bytes[offset++]);
            var opcode = opcodes[value];
            object? operand = opcode.OperandType switch
            {
                OperandType.InlineString => method.Module.ResolveString(
                    BitConverter.ToInt32(bytes, offset)
                ),
                OperandType.InlineMethod => method.Module.ResolveMethod(
                    BitConverter.ToInt32(bytes, offset)
                ),
                _ => null,
            };
            offset += opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget
                or OperandType.ShortInlineI
                or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, offset),
                _ => 4,
            };
            yield return (opcode, operand);
        }
    }
}
