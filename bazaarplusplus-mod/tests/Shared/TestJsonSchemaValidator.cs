using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BazaarPlusPlus.TestSupport;

// Draft 2020-12 subset for the analyzer builds and server manifest fixtures.
internal sealed class TestJsonSchemaValidator
{
    private readonly JsonElement root;

    internal TestJsonSchemaValidator(JsonElement schema)
    {
        root = schema.Clone();
        CheckSchema(root);
    }

    // Walk all schema positions up front, including unused definitions and absent properties.
    private void CheckSchema(JsonElement schema)
    {
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return;
        foreach (var property in schema.EnumerateObject())
        {
            var key = property.Name;
            var value = property.Value;
            switch (key)
            {
                case "$defs" or "properties":
                    foreach (var child in value.EnumerateObject())
                        CheckSchema(child.Value);
                    break;
                case "prefixItems":
                    foreach (var child in value.EnumerateArray())
                        CheckSchema(child);
                    break;
                case "items" or "additionalProperties":
                    CheckSchema(value);
                    break;
                case "$ref":
                    Resolve(value);
                    break;
                case "$schema"
                    when value.GetString() == "https://json-schema.org/draft/2020-12/schema":
                case "$id" or "title" or "description" or "type" or "const" or "enum":
                case "required" or "minItems" or "maxItems" or "uniqueItems":
                case "pattern" or "minLength" or "maxLength" or "minimum" or "maximum":
                    break;
                default:
                    throw new NotSupportedException(
                        $"Unsupported schema keyword or dialect: {key}"
                    );
            }
        }
    }

    private JsonElement Resolve(JsonElement reference)
    {
        var pointer = reference.GetString()!;
        if (!pointer.StartsWith("#/$defs/", StringComparison.Ordinal))
            throw new NotSupportedException($"Unsupported reference: {pointer}");
        var target = root;
        foreach (var part in Uri.UnescapeDataString(pointer[2..]).Split('/'))
            target =
                target.ValueKind == JsonValueKind.Array
                    ? target[int.Parse(part)]
                    : target.GetProperty(part.Replace("~1", "/").Replace("~0", "~"));
        return target;
    }

    internal string? Validate(JsonElement value) => Validate(root, value, "$");

    private string? Validate(JsonElement schema, JsonElement value, string path)
    {
        if (schema.ValueKind == JsonValueKind.True)
            return null;
        if (schema.ValueKind == JsonValueKind.False)
            return $"{path}: value is forbidden";
        if (
            schema.TryGetProperty("$ref", out var reference)
            && Validate(Resolve(reference), value, path) is { } error
        )
            return error;
        if (
            schema.TryGetProperty("type", out var type)
            && !(
                type.ValueKind == JsonValueKind.Array
                    ? type.EnumerateArray().Any(t => Matches(t, value))
                    : Matches(type, value)
            )
        )
            return $"{path}: expected {type}";
        if (
            schema.TryGetProperty("const", out var constant)
            && !JsonElement.DeepEquals(value, constant)
        )
            return $"{path}: expected {constant}";
        if (
            schema.TryGetProperty("enum", out var options)
            && !options.EnumerateArray().Any(item => JsonElement.DeepEquals(item, value))
        )
            return $"{path}: outside enum";

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                return ValidateObject(schema, value, path);
            case JsonValueKind.Array:
                return ValidateArray(schema, value, path);
            case JsonValueKind.String:
                var text = value.GetString()!;
                var length = text.EnumerateRunes().Count();
                if (
                    schema.TryGetProperty("minLength", out var minLength)
                    && length < minLength.GetInt32()
                )
                    return $"{path}: below minLength";
                if (
                    schema.TryGetProperty("maxLength", out var maxLength)
                    && length > maxLength.GetInt32()
                )
                    return $"{path}: above maxLength";
                if (
                    schema.TryGetProperty("pattern", out var pattern)
                    && !Regex.IsMatch(text, pattern.GetString()!, RegexOptions.ECMAScript)
                )
                    return $"{path}: does not match {pattern}";
                break;
            case JsonValueKind.Number:
                if (
                    schema.TryGetProperty("minimum", out var min)
                    && Number.Parse(value).CompareTo(Number.Parse(min)) < 0
                )
                    return $"{path}: below {min}";
                if (
                    schema.TryGetProperty("maximum", out var max)
                    && Number.Parse(value).CompareTo(Number.Parse(max)) > 0
                )
                    return $"{path}: above {max}";
                break;
        }
        return null;
    }

    private string? ValidateObject(JsonElement schema, JsonElement value, string path)
    {
        if (schema.TryGetProperty("required", out var required))
            foreach (var key in required.EnumerateArray())
                if (!value.TryGetProperty(key.GetString()!, out _))
                    return $"{path}: missing {key}";
        var hasProperties = schema.TryGetProperty("properties", out var properties);
        foreach (var property in value.EnumerateObject())
        {
            if (
                (!hasProperties || !properties.TryGetProperty(property.Name, out var child))
                && !schema.TryGetProperty("additionalProperties", out child)
            )
                continue;
            if (Validate(child, property.Value, $"{path}.{property.Name}") is { } error)
                return error;
        }
        return null;
    }

    private string? ValidateArray(JsonElement schema, JsonElement value, string path)
    {
        var count = value.GetArrayLength();
        if (schema.TryGetProperty("minItems", out var min) && count < min.GetInt32())
            return $"{path}: below minItems";
        if (schema.TryGetProperty("maxItems", out var max) && count > max.GetInt32())
            return $"{path}: above maxItems";
        var unique = schema.TryGetProperty("uniqueItems", out var flag) && flag.GetBoolean();
        var prefixCount = schema.TryGetProperty("prefixItems", out var prefix)
            ? prefix.GetArrayLength()
            : 0;
        schema.TryGetProperty("items", out var items);
        for (var i = 0; i < count; i++)
        {
            if (unique)
                for (var j = 0; j < i; j++)
                    if (JsonElement.DeepEquals(value[i], value[j]))
                        return $"{path}[{i}]: duplicate of item {j}";
            var child = i < prefixCount ? prefix[i] : items;
            if (
                child.ValueKind != JsonValueKind.Undefined
                && Validate(child, value[i], $"{path}[{i}]") is { } error
            )
                return error;
        }
        return null;
    }

    private static bool Matches(JsonElement type, JsonElement value) =>
        type.GetString() switch
        {
            "null" => value.ValueKind == JsonValueKind.Null,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => value.ValueKind == JsonValueKind.Number && Number.Parse(value).IsInteger,
            _ => throw new NotSupportedException($"Unsupported type: {type}"),
        };

    // Compare significant digits and decimal point positions without rounding JSON fractions.
    private readonly record struct Number(int Sign, string Digits, BigInteger Point)
    {
        internal bool IsInteger => Point >= Digits.Length;

        internal static Number Parse(JsonElement value)
        {
            var raw = value.GetRawText();
            var parts = raw.TrimStart('-').Split('e', 'E');
            var exponent = parts.Length == 2 ? BigInteger.Parse(parts[1]) : BigInteger.Zero;
            var dot = parts[0].IndexOf('.');
            var digits = parts[0].Replace(".", "");
            var significant = digits.TrimStart('0');
            if (significant.Length == 0)
                return new Number(0, "", 0);
            var point = (dot < 0 ? digits.Length : dot) - (digits.Length - significant.Length);
            return new Number(raw[0] == '-' ? -1 : 1, significant.TrimEnd('0'), point + exponent);
        }

        internal int CompareTo(Number other)
        {
            if (Sign != other.Sign)
                return Sign.CompareTo(other.Sign);
            return Sign
                * (
                    Point != other.Point
                        ? Point.CompareTo(other.Point)
                        : string.CompareOrdinal(Digits, other.Digits)
                );
        }
    }
}
