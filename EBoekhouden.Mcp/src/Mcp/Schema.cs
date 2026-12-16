using System.Text.Json.Nodes;

namespace EBoekhouden.Mcp.Mcp;

/// <summary>
/// Single purpose: build the JSON Schemas that describe tool inputs.
/// It offers one small factory per schema type (object, string, integer, number, boolean, date,
/// array), so tool definitions read as a list of named fields instead of hand-written JSON.
/// </summary>
/// <remarks>
/// The descriptions passed in are Dutch: they are shown to the model as part of tools/list.
/// The schemas only inform the client; the server does not validate against them. The actual
/// checks happen in <see cref="ToolArgs"/>.
/// </remarks>
public static class Schema
{
    /// <summary>Builds an object schema from named property schemas, with an optional list of required names.</summary>
    /// <remarks>
    /// How: the properties are added in the given order and the object is closed with
    /// <c>additionalProperties: false</c>, so the model is told not to invent arguments.
    /// The "required" keyword is left out entirely when nothing is required.
    /// </remarks>
    public static JsonObject Object(IEnumerable<(string Name, JsonObject Schema)> props, params string[] required)
    {
        var properties = new JsonObject();
        // Clone: the same field schema may be shared by several tools, and a JsonNode can only have one parent.
        foreach (var (name, schema) in props) properties[name] = schema.Parent is null ? schema : schema.DeepClone();
        var obj = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        };
        if (required.Length > 0) obj["required"] = new JsonArray(required.Select(r => (JsonNode)r!).ToArray());
        return obj;
    }

    /// <summary>Builds an object schema in which no property is required.</summary>
    /// <remarks>How: forwards to the overload above with an empty required list; exists so callers can pass the fields as plain arguments.</remarks>
    public static JsonObject Object(params (string Name, JsonObject Schema)[] props) => Object(props, []);

    /// <summary>Builds a string schema, optionally limited to a fixed set of values.</summary>
    /// <remarks>How: the "enum" keyword is added only when at least one value is given.</remarks>
    public static JsonObject Str(string description, params string[] enumValues)
    {
        var s = new JsonObject { ["type"] = "string", ["description"] = description };
        if (enumValues.Length > 0) s["enum"] = new JsonArray(enumValues.Select(e => (JsonNode)e!).ToArray());
        return s;
    }

    /// <summary>Builds a schema for a date argument.</summary>
    /// <remarks>
    /// How: JSON Schema has no date type, so this is a string with <c>format: date</c>. The expected
    /// format is also appended to the description, because models follow the description more
    /// reliably than the format keyword.
    /// </remarks>
    public static JsonObject Date(string description) =>
        new() { ["type"] = "string", ["format"] = "date", ["description"] = description + " (JJJJ-MM-DD)" };

    /// <summary>Builds an integer schema with optional lower and upper bounds.</summary>
    /// <remarks>How: "minimum" and "maximum" are added only for the bounds that are given.</remarks>
    public static JsonObject Int(string description, int? min = null, int? max = null)
    {
        var s = new JsonObject { ["type"] = "integer", ["description"] = description };
        if (min is not null) s["minimum"] = min;
        if (max is not null) s["maximum"] = max;
        return s;
    }

    /// <summary>Builds an integer schema that only allows the listed values (e.g. mutation type codes).</summary>
    /// <remarks>How: an integer type combined with an "enum" of the given numbers.</remarks>
    public static JsonObject IntEnum(string description, params int[] values) =>
        new()
        {
            ["type"] = "integer",
            ["description"] = description,
            ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray())
        };

    /// <summary>Builds a schema for a number that may have decimals (e.g. an amount).</summary>
    public static JsonObject Num(string description) => new() { ["type"] = "number", ["description"] = description };

    /// <summary>Builds a schema for a true/false argument.</summary>
    public static JsonObject Bool(string description) => new() { ["type"] = "boolean", ["description"] = description };

    /// <summary>Builds an array schema whose elements all follow one item schema.</summary>
    /// <remarks>
    /// How: <paramref name="items"/> is attached directly as the "items" keyword, so it becomes a
    /// child of this array schema. Pass <paramref name="minItems"/> 1 to require a non-empty list.
    /// </remarks>
    public static JsonObject Array(JsonObject items, string description, int minItems = 0) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = items,
        ["minItems"] = minItems
    };

    /// <summary>Smallest page size the API accepts.</summary>
    public const int MinLimit = 1;

    /// <summary>Largest page size the API accepts.</summary>
    public const int MaxLimit = 2000;

    /// <summary>Page size the API uses when no limit is sent.</summary>
    public const int DefaultLimit = 100;

    // Common paging parameters, bounded by the API limits above.
    // These are properties, not fields: each access builds a fresh schema node, so every tool gets its own copy.
    public static (string, JsonObject) Limit => ("limit", Int($"Aantal resultaten ({MinLimit}-{MaxLimit}, standaard {DefaultLimit}).", MinLimit, MaxLimit));
    public static (string, JsonObject) Offset => ("offset", Int("Aantal resultaten om over te slaan (voor paginering).", 0));
}
