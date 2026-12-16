using System.Text.Json.Nodes;

namespace EBoekhouden.Mcp.Mcp;

/// <summary>
/// Single purpose: describe one tool that the server exposes.
/// It bundles what the client is told about the tool (name, title, description, input schema,
/// annotation flags) with the handler that does the work, so <see cref="McpServer"/> can list
/// and call tools without knowing what they do.
/// </summary>
/// <param name="Name">Unique tool name used in tools/call, e.g. <c>list_mutations</c>.</param>
/// <param name="Title">Short human-readable title (Dutch).</param>
/// <param name="Description">Explanation for the model of what the tool does and when to use it (Dutch).</param>
/// <param name="InputSchema">JSON Schema of the arguments, built with <see cref="Schema"/>.</param>
/// <param name="Handler">Runs the tool: receives the arguments and returns the result text shown to the model.</param>
/// <param name="ReadOnly">True when the tool changes nothing; feeds readOnlyHint and idempotentHint.</param>
/// <param name="Destructive">True when the tool deletes or overwrites data; feeds destructiveHint.</param>
public sealed record McpTool(
    string Name,
    string Title,
    string Description,
    JsonObject InputSchema,
    Func<ToolArgs, CancellationToken, Task<string>> Handler,
    bool ReadOnly = true,
    bool Destructive = false);

/// <summary>
/// Single purpose: signal that the arguments of a tool call are missing or invalid.
/// The (Dutch) message is returned to the model as a tool result with <c>isError: true</c>,
/// so it can correct the call and try again.
/// </summary>
public sealed class ToolInputException(string message) : Exception(message);

/// <summary>
/// Single purpose: give tool handlers typed, validated access to the arguments of one tool call.
/// It wraps the raw JSON arguments and offers one accessor per type, which either returns the
/// value, returns null when the argument is absent, or throws <see cref="ToolInputException"/>.
/// </summary>
/// <remarks>
/// The accessors are lenient on purpose: models regularly send a number as a string or the
/// other way around, and converting is more useful than rejecting the call.
/// </remarks>
public sealed class ToolArgs(JsonObject raw)
{
    /// <summary>The untouched arguments object, for handlers that need more than the typed accessors (e.g. nested arrays).</summary>
    public JsonObject Raw { get; } = raw;

    /// <summary>Reads an optional text argument; null when absent or blank.</summary>
    /// <remarks>
    /// How: a pattern match on the JSON node. A real string is returned as-is (blank counts as
    /// absent), any other scalar (number, boolean) is converted to its JSON text, and an object
    /// or array is rejected.
    /// </remarks>
    public string? Str(string name) => Raw[name] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => string.IsNullOrWhiteSpace(s) ? null : s,
        // A number or boolean where text was expected: use its JSON representation (12 -> "12").
        JsonValue v => v.ToJsonString().Trim('"'),
        _ => throw new ToolInputException($"'{name}' moet een tekst zijn.")
    };

    /// <summary>Reads an optional whole-number argument; null when absent.</summary>
    /// <remarks>
    /// How: tries the representations in order of strictness: a JSON integer, then a JSON number
    /// without a fraction (12.0), then a string holding an integer ("12"). Anything else,
    /// such as 12.5 or "abc", is rejected.
    /// </remarks>
    public int? Int(string name) => Raw[name] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<int>(out var i) => i,
        JsonValue v when v.TryGetValue<double>(out var d) && d == Math.Floor(d) => (int)d,
        JsonValue v when v.TryGetValue<string>(out var s) && int.TryParse(s, out var i) => i,
        _ => throw new ToolInputException($"'{name}' moet een geheel getal zijn.")
    };

    /// <summary>Reads an optional true/false argument; null when absent.</summary>
    /// <remarks>How: accepts a JSON boolean, or a string that parses as one ("true"/"false", case-insensitive).</remarks>
    public bool? Bool(string name) => Raw[name] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) && bool.TryParse(s, out var b) => b,
        _ => throw new ToolInputException($"'{name}' moet true of false zijn.")
    };

    /// <summary>Reads a mandatory text argument.</summary>
    /// <remarks>How: delegates to <see cref="Str"/> and throws when that yields null, so a blank string also counts as missing.</remarks>
    public string RequiredStr(string name) => Str(name) ?? throw new ToolInputException($"'{name}' is verplicht.");

    /// <summary>Reads a mandatory whole-number argument.</summary>
    /// <remarks>How: delegates to <see cref="Int"/> and throws when that yields null.</remarks>
    public int RequiredInt(string name) => Int(name) ?? throw new ToolInputException($"'{name}' is verplicht.");

    /// <summary>Reads an optional date argument in the format yyyy-MM-dd; null when absent.</summary>
    /// <remarks>
    /// How: reads the value as text and checks it with an exact-format parse, which also rejects
    /// impossible dates such as 2024-02-30. The original string is returned, not a date object,
    /// because it is passed on unchanged in the API query string.
    /// </remarks>
    public string? Date(string name)
    {
        var s = Str(name);
        if (s is null) return null;
        if (!DateOnly.TryParseExact(s, "yyyy-MM-dd", out _))
            throw new ToolInputException($"'{name}' moet een datum zijn in het formaat JJJJ-MM-DD.");
        return s;
    }
}
