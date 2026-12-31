using System.Text.Json;
using BazaarPlusPlus.TestSupport;
using Xunit;

public sealed class TestJsonSchemaValidatorTests
{
    private static readonly TestJsonSchemaValidator Schema = new(
        JsonElement.Parse(
            """
            {
              "$defs": {"n": {"type": ["integer", "null"], "minimum": -1, "maximum": 2}},
              "type": "object", "required": ["row"], "additionalProperties": false,
              "properties": {
                "row": {
                  "type": "array", "minItems": 2,
                  "prefixItems": [{"type": "string", "pattern": "^[a-z]+$"}, {"$ref": "#/$defs/n"}],
                  "items": false
                },
                "tags": {"type": "array", "uniqueItems": true, "maxItems": 2}
              }
            }
            """
        )
    );

    [Theory]
    [InlineData("""{"row":["a",null]}""")]
    [InlineData("""{"row":["abc",-1.0],"tags":[1,2]}""")]
    [InlineData("""{"row":["abc",20e-1]}""")]
    public void AcceptsValidRows(string json) =>
        Assert.Null(Schema.Validate(JsonElement.Parse(json)));

    [Theory]
    [InlineData("{}", "missing row")]
    [InlineData("""{"row":["a",0],"extra":1}""", "$.extra")]
    [InlineData("""{"row":false}""", "$.row")]
    [InlineData("""{"row":["a",1.5]}""", "$.row[1]")]
    [InlineData("""{"row":["a",1.0000000000000000000000000000001]}""", "$.row[1]")]
    [InlineData("""{"row":["a",-2]}""", "below -1")]
    [InlineData("""{"row":["a",3]}""", "above 2")]
    [InlineData("""{"row":["A",1]}""", "does not match")]
    [InlineData("""{"row":[1,"a"]}""", "$.row[0]")]
    [InlineData("""{"row":["a"]}""", "minItems")]
    [InlineData("""{"row":["a",1,2]}""", "$.row[2]")]
    [InlineData("""{"row":["a",1],"tags":[1,2,3]}""", "maxItems")]
    [InlineData("""{"row":["a",1],"tags":[{"a":1,"b":[2]},{"b":[2.0],"a":1}]}""", "duplicate")]
    public void RejectsMutations(string json, string reason) =>
        Assert.Contains(reason, Schema.Validate(JsonElement.Parse(json)));

    [Theory]
    [InlineData(
        """{"additionalProperties":{"type":"number"}}""",
        """{"a":1.5}""",
        """{"a":true}"""
    )]
    [InlineData("""{"minLength":1,"maxLength":1}""", "\"🐈\"", "\"ab\"")]
    [InlineData("""{"enum":[true,null]}""", "true", "false")]
    [InlineData("""{"const":[1]}""", "[1.0]", "[2]")]
    [InlineData(
        """{"prefixItems":[{"const":1}],"items":{"type":"boolean"}}""",
        "[1,true]",
        "[1,2]"
    )]
    public void AppliesConstraints(string schema, string valid, string invalid)
    {
        var validator = new TestJsonSchemaValidator(JsonElement.Parse(schema));
        Assert.Null(validator.Validate(JsonElement.Parse(valid)));
        Assert.NotNull(validator.Validate(JsonElement.Parse(invalid)));
    }

    [Fact]
    public void RejectsUnsupportedKeywordsEvenInUnusedDefinitions()
    {
        var schema = JsonElement.Parse("""{"$defs":{"unused":{"anyOf":[]}}}""");
        Assert.Throws<NotSupportedException>(() => new TestJsonSchemaValidator(schema));
    }
}
