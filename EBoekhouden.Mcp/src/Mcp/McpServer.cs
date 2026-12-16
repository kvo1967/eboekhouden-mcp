using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EBoekhouden.Mcp.Mcp;

/// <summary>
/// Single purpose: speak the MCP protocol with one client over stdio.
/// It reads newline-delimited JSON-RPC 2.0 messages, routes each request to the matching
/// protocol method (initialize, ping, tools/list, tools/call) and writes the reply.
/// Everything else returns "method not found".
/// </summary>
/// <remarks>
/// The class knows nothing about e-Boekhouden: the tools it exposes are handed in as
/// <see cref="McpTool"/> records. stdout is reserved for protocol messages; all logging
/// goes to stderr through <see cref="Log"/>.
/// </remarks>
public sealed class McpServer
{
    // Newest first: the first entry is the fallback when the client asks for a version we don't know.
    private static readonly string[] SupportedProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    // Value of the mandatory "jsonrpc" member in every message we send.
    private const string JsonRpcVersion = "2.0";

    private readonly string _name;
    private readonly string _version;
    private readonly string? _instructions;
    private readonly IReadOnlyDictionary<string, McpTool> _tools;

    // Messages are handled concurrently, so writes must be serialized to keep each JSON line intact.
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Stream _stdout;

    /// <summary>Creates a server that exposes the given tools under the given server name and version.</summary>
    /// <remarks>
    /// Tools are indexed by name once, so a tools/call lookup is a dictionary hit (a duplicate
    /// name throws here, at startup). <paramref name="stdout"/> defaults to the raw stdout
    /// stream rather than <c>Console.Out</c>, so the server controls encoding and flushing itself.
    /// </remarks>
    public McpServer(string name, string version, string? instructions, IEnumerable<McpTool> tools, Stream? stdout = null)
    {
        _name = name;
        _version = version;
        _instructions = instructions;
        _tools = tools.ToDictionary(t => t.Name);
        _stdout = stdout ?? Console.OpenStandardOutput();
    }

    /// <summary>Runs the server until the input closes or cancellation is requested.</summary>
    /// <remarks>
    /// How: a single read loop takes one line (= one JSON-RPC message) at a time and only parses it.
    /// The actual handling is pushed to the thread pool and tracked in <see cref="_pending"/>, so the
    /// loop is immediately free to read the next message. When the input ends, the method waits for
    /// all tracked tasks, so no reply is lost on shutdown.
    /// </remarks>
    public async Task RunAsync(TextReader input, CancellationToken ct)
    {
        string? line;
        // ReadLineAsync returns null at end of input: the client closed stdin, which is the normal way to stop.
        while (!ct.IsCancellationRequested && (line = await input.ReadLineAsync(ct)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonObject? msg;
            try
            {
                msg = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                // Not JSON at all. The id is unknown, so JSON-RPC prescribes an error with id null.
                await SendErrorAsync(null, JsonRpcErrorCodes.ParseError, "Parse error");
                continue;
            }

            if (msg is null)
            {
                // Valid JSON but not an object (an array, a number, ...). Batches are not supported.
                await SendErrorAsync(null, JsonRpcErrorCodes.InvalidRequest, "Invalid Request");
                continue;
            }

            // Handle each message without blocking the read loop, so long tool calls don't stall pings.
            var task = Task.Run(() => HandleAsync(msg, ct), ct);
            lock (_pending) _pending.Add(task);
            // Untrack the task when it completes, so the set only ever holds in-flight work.
            _ = task.ContinueWith(t => { lock (_pending) _pending.Remove(t); }, TaskScheduler.Default);
        }

        // stdin closed: let in-flight requests finish before returning.
        // Snapshot under the lock, because the continuations above still mutate the set.
        Task[] remaining;
        lock (_pending) remaining = [.. _pending];
        await Task.WhenAll(remaining);
    }

    // Messages that are still being handled. Guarded by lock (_pending): the read loop adds,
    // thread-pool continuations remove.
    private readonly HashSet<Task> _pending = [];

    /// <summary>Handles one incoming message and sends the reply, if the message needs one.</summary>
    /// <remarks>
    /// How: only a message with both an id and a method is a request; anything else is dropped
    /// without a reply. The method name is dispatched through a switch to its handler and the result
    /// is wrapped in a JSON-RPC response. Failures become a JSON-RPC error: a
    /// <see cref="JsonRpcException"/> keeps its own code, any other exception is logged to stderr
    /// and reported as a generic <see cref="JsonRpcErrorCodes.InternalError"/> so no internals leak to the client.
    /// </remarks>
    private async Task HandleAsync(JsonObject msg, CancellationToken ct)
    {
        // Clone: the id node belongs to the request and a JsonNode can only have one parent,
        // so it cannot be attached to the response as-is.
        var id = msg["id"]?.DeepClone();
        var method = msg["method"]?.GetValue<string>();
        var isRequest = id is not null && method is not null;

        if (method is null) return;        // a response to something we never sent; ignore
        if (!isRequest) return;            // notifications (initialized, cancelled, ...) need no reply

        try
        {
            JsonNode result = method switch
            {
                "initialize" => Initialize(msg["params"] as JsonObject),
                "ping" => new JsonObject(),
                "tools/list" => ListTools(),
                "tools/call" => await CallToolAsync(msg["params"] as JsonObject, ct),
                _ => throw new JsonRpcException(JsonRpcErrorCodes.MethodNotFound, $"Method not found: {method}")
            };
            await SendAsync(new JsonObject { ["jsonrpc"] = JsonRpcVersion, ["id"] = id, ["result"] = result });
        }
        catch (JsonRpcException ex)
        {
            await SendErrorAsync(id, ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            Log($"Unhandled error in {method}: {ex}");
            await SendErrorAsync(id, JsonRpcErrorCodes.InternalError, "Internal error");
        }
    }

    /// <summary>Builds the reply to "initialize": protocol version, capabilities and server info.</summary>
    /// <remarks>
    /// How: version negotiation echoes the client's requested version when it is one we support,
    /// and otherwise answers with our newest; the client then decides whether it can work with that.
    /// The only advertised capability is a static tool list (listChanged: false).
    /// </remarks>
    private JsonObject Initialize(JsonObject? p)
    {
        var requested = p?["protocolVersion"]?.GetValue<string>();
        var version = requested is not null && SupportedProtocolVersions.Contains(requested)
            ? requested
            : SupportedProtocolVersions[0];

        var result = new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = _name, ["version"] = _version }
        };
        if (_instructions is not null) result["instructions"] = _instructions;
        return result;
    }

    /// <summary>Builds the reply to "tools/list": every registered tool with its schema and annotations.</summary>
    /// <remarks>
    /// How: each <see cref="McpTool"/> is projected to the MCP tool shape. The whole list is returned
    /// in one response (no paging cursor), and the annotations are derived from the tool's
    /// <c>ReadOnly</c>/<c>Destructive</c> flags.
    /// </remarks>
    private JsonObject ListTools()
    {
        var arr = new JsonArray();
        foreach (var t in _tools.Values)
        {
            arr.Add(new JsonObject
            {
                ["name"] = t.Name,
                ["title"] = t.Title,
                ["description"] = t.Description,
                // Clone: the schema stays owned by the tool, and tools/list can be called more than once.
                ["inputSchema"] = t.InputSchema.DeepClone(),
                ["annotations"] = new JsonObject
                {
                    ["title"] = t.Title,
                    ["readOnlyHint"] = t.ReadOnly,
                    ["destructiveHint"] = t.Destructive,
                    // Reads can be repeated safely; a write tool is assumed not to be idempotent.
                    ["idempotentHint"] = t.ReadOnly,
                    // Every tool talks to an external system (the e-Boekhouden API).
                    ["openWorldHint"] = true
                }
            });
        }
        return new JsonObject { ["tools"] = arr };
    }

    /// <summary>Executes "tools/call": runs the named tool and returns its text as a tool result.</summary>
    /// <remarks>
    /// How: the tool is looked up by name and its handler is invoked with the arguments wrapped in
    /// <see cref="ToolArgs"/>. Errors are split in two kinds on purpose:
    /// a malformed call (no name, unknown tool) is a protocol error and throws
    /// <see cref="JsonRpcException"/>; a failure while running the tool (bad input, API error,
    /// network error, timeout) is returned as a normal result with <c>isError: true</c>, because
    /// that is the form the model gets to read and can correct itself from.
    /// Any other exception falls through to <see cref="HandleAsync"/> and becomes "Internal error".
    /// </remarks>
    private async Task<JsonNode> CallToolAsync(JsonObject? p, CancellationToken ct)
    {
        var name = p?["name"]?.GetValue<string>() ?? throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "Missing tool name");
        if (!_tools.TryGetValue(name, out var tool)) throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, $"Unknown tool: {name}");

        // "arguments" is optional in the protocol; a tool without parameters gets an empty object.
        var args = p?["arguments"] as JsonObject ?? new JsonObject();
        try
        {
            var text = await tool.Handler(new ToolArgs(args), ct);
            return ToolResult(text, isError: false);
        }
        catch (ToolInputException ex)
        {
            return ToolResult($"Ongeldige invoer: {ex.Message}", isError: true);
        }
        catch (Api.EBoekhoudenApiException ex)
        {
            return ToolResult(ex.Message, isError: true);
        }
        catch (HttpRequestException ex)
        {
            return ToolResult($"Kon e-Boekhouden niet bereiken: {ex.Message}", isError: true);
        }
        catch (TaskCanceledException)
        {
            // HttpClient reports its own timeout as a TaskCanceledException.
            return ToolResult("De aanvraag naar e-Boekhouden duurde te lang (timeout).", isError: true);
        }
    }

    /// <summary>Wraps a text in the MCP tool-result shape.</summary>
    /// <remarks>How: the result always holds exactly one "text" content block, plus the isError flag.</remarks>
    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError
    };

    /// <summary>Sends a JSON-RPC error response for the request with the given id.</summary>
    /// <remarks>
    /// How: builds the standard error envelope and hands it to <see cref="SendAsync"/>.
    /// A null <paramref name="id"/> is written as JSON null, as required when the request id could not be read.
    /// </remarks>
    private Task SendErrorAsync(JsonNode? id, int code, string message) =>
        SendAsync(new JsonObject
        {
            ["jsonrpc"] = JsonRpcVersion,
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
        });

    /// <summary>Writes one protocol message to stdout.</summary>
    /// <remarks>
    /// How: the message is serialized to a single line of UTF-8 (compact JSON never contains a raw
    /// newline, so "\n" is a safe delimiter) before the lock is taken. The write and flush then
    /// happen under <see cref="_writeLock"/>, so replies from concurrent handlers never interleave,
    /// and the flush makes sure the client sees the reply right away.
    /// </remarks>
    private async Task SendAsync(JsonObject message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await _writeLock.WaitAsync();
        try
        {
            await _stdout.WriteAsync(bytes);
            await _stdout.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Writes a diagnostic line for the person running the server.</summary>
    /// <remarks>How: it goes to stderr with a fixed prefix, never to stdout, which would corrupt the protocol stream.</remarks>
    public static void Log(string message) => Console.Error.WriteLine($"[eboekhouden-mcp] {message}");
}

/// <summary>
/// Single purpose: signal a protocol-level failure that must reach the client as a JSON-RPC error.
/// It carries the JSON-RPC error code (one of <see cref="JsonRpcErrorCodes"/>)
/// next to the message; <see cref="McpServer"/> turns it into the error response.
/// </summary>
public sealed class JsonRpcException(int code, string message) : Exception(message)
{
    /// <summary>The JSON-RPC error code sent in the "error.code" field of the response.</summary>
    public int Code { get; } = code;
}

/// <summary>
/// Single purpose: name the standard JSON-RPC 2.0 error codes this server sends.
/// The values are fixed by the JSON-RPC specification (the -32700..-32600 range is reserved for them).
/// </summary>
public static class JsonRpcErrorCodes
{
    /// <summary>The received text is not valid JSON.</summary>
    public const int ParseError = -32700;

    /// <summary>The JSON is valid, but it is not a request object.</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The requested method does not exist on this server.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>The method exists, but its parameters are missing or wrong (e.g. an unknown tool name).</summary>
    public const int InvalidParams = -32602;

    /// <summary>An unexpected failure inside the server while handling the request.</summary>
    public const int InternalError = -32603;
}
