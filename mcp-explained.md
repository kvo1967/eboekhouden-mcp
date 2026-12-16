# How an MCP server works, and how this one works

*Nederlandse versie: [mcp-explained.nl.md](mcp-explained.nl.md)*

An MCP server is a small program that an AI client (Claude Desktop, Claude Code) starts and talks to over a fixed
message protocol, so the model can call functions it does not have itself. This server is that protocol loop plus
a set of functions that each make HTTP calls to e-Boekhouden.

The general part below is written from knowledge of the protocol and has not been checked against the current
specification; see <https://modelcontextprotocol.io> for the authoritative text. The part about this server is
traced from the source. File references are relative to `EBoekhouden.Mcp/`, and line numbers refer to the code
as of commit `44ff2c9`.

## MCP in general

There are three parties:

- **Host/client:** the app the user talks to. It starts the servers listed in its configuration and keeps one
  connection to each.
- **Server:** a program that offers capabilities. The main one is *tools* (functions the model may call); the
  protocol also has *resources* and *prompts*.
- **Model:** it never talks to the server directly. The client shows it the tool list, and when the model decides
  to use a tool, the client makes the call and feeds the result back.

The messages are JSON-RPC 2.0: a request has an `id`, a `method` and `params`, and the reply carries the same `id`
with either a `result` or an `error`. With the stdio transport the client launches the server as a child process,
writes one JSON message per line to its stdin and reads replies from its stdout. Stderr is free for logging.

A session goes through these steps:

1. **`initialize`:** client and server agree on a protocol version, and the server says what it supports.
2. **`tools/list`:** the server returns each tool's name, description and a JSON Schema of its arguments. The
   description and schema are what the model reads to decide when and how to call the tool.
3. **`tools/call`:** the client sends a tool name plus arguments; the server runs it and returns content (usually
   text) with an `isError` flag.
4. **Shutdown:** the client closes stdin and the server exits.

## This server

### Startup

`Program.cs` does the wiring:

1. **Environment:** it reads the environment variables and exits with code 1 if the token is missing
   (`src/Program.cs:6-17`).
2. **API client:** it builds one `EBoekhoudenClient` (`src/Program.cs:19`).
3. **Tools:** it collects the read and report tools, and adds the write tools only when `EBOEKHOUDEN_ALLOW_WRITES`
   is `true` (`src/Program.cs:21-22`). With writes off, those tools are never registered, so the client cannot
   list or call them.
4. **Run:** it hands the list to `McpServer.RunAsync` and revokes the API session when that returns
   (`src/Program.cs:34-45`).

No network call happens at startup. The first login to e-Boekhouden happens on the first tool call.

### The protocol layer (`src/Mcp/McpServer.cs`)

This class knows nothing about bookkeeping; it only receives a list of `McpTool` records.

- **Read loop:** it reads one line at a time and parses it as JSON. Each message is handed to the thread pool, so
  a slow tool call does not block a `ping` (`McpServer.cs:61-89`). When stdin closes, it waits for in-flight calls
  to finish before returning (`McpServer.cs:93-95`).
- **Dispatch:** only `initialize`, `ping`, `tools/list` and `tools/call` are handled; any other method gets
  "Method not found" (`McpServer.cs:123-130`). Messages without an `id` (notifications) are dropped without a
  reply (`McpServer.cs:118-119`).
- **Version negotiation:** it echoes the client's requested version if it is one of three it knows, otherwise
  answers with its newest (`McpServer.cs:21`, `152-155`). The only capability it advertises is a static tool list
  (`McpServer.cs:160`).
- **Writing:** each reply is one line of UTF-8 written under a lock, so concurrent replies never interleave
  (`McpServer.cs:271-281`). Logging goes to stderr only (`McpServer.cs:286`), because anything else on stdout
  would corrupt the protocol stream.

### What a tool is

An `McpTool` is a record with a name, a Dutch title and description, a JSON Schema, an async handler that returns
text, and two flags (`src/Mcp/McpTool.cs:18-25`). `tools/list` projects each record to the MCP shape and derives
the annotations (`readOnlyHint`, `destructiveHint`) from the flags (`McpServer.cs:176-195`).

The tools are defined inline. `list_ledgers`, for example, is a schema plus a handler that builds a query string,
calls `GET /v1/ledger` and formats the response (`src/Tools/ReadTools.cs:25-39`).

### One tool call, start to finish

Take the question "show my ledger accounts":

1. The model picks `list_ledgers`; the client sends `tools/call` with that name and arguments.
2. `CallToolAsync` looks the tool up by name and runs its handler with the arguments wrapped in `ToolArgs`
   (`McpServer.cs:212-219`).
3. `ToolArgs` reads the arguments leniently: a number sent as a string is accepted, and a bad value throws a
   `ToolInputException` with a Dutch message (`src/Mcp/McpTool.cs:54-76`).
4. The handler calls the API client, which first makes sure there is a session:
   - It posts the long-lived token to `/v1/session` and caches the short-lived session token until a minute
     before it expires (`src/Api/EBoekhoudenClient.cs:92-107`).
   - It sends the session token as a bare `Authorization` header (`EBoekhoudenClient.cs:65`).
   - On a 401 it retries once with a fresh session (`EBoekhoudenClient.cs:73`).
5. `ToolText.Format` turns the JSON response into text, and the server wraps it as one text block with
   `isError: false` (`McpServer.cs:243-247`).

Errors are split in two on purpose (`McpServer.cs:222-238`):

- **Tool failures** (bad input, an API error, no connection, a timeout) come back as a normal result with
  `isError: true`. The model can read the message and correct its call.
- **Protocol failures** (an unknown tool name, a missing name) are JSON-RPC errors, which the client handles
  rather than the model.

### Writes and reports

- **Writes:** all eight write tools go through one `SendAsync`. It builds the request body only from that tool's
  whitelisted fields, so unknown arguments and `dryRun` never reach the API. With `dryRun: true` it returns the
  would-be request instead of sending it (`src/Tools/WriteTools.cs:184-201`).
- **Reports:** `totals_by_relation` and `ledger_breakdown` do the aggregation inside the server. They page through
  `/v1/mutation` until a short page (`src/Tools/ReportTools.cs:59-72`), fetch each mutation with at most five
  requests in parallel (`ReportTools.cs:18`, `107`), and return one table. The model gets one result instead of
  making hundreds of calls.

## Limits visible in the source

- **No schema validation in the server:** the JSON Schema is sent to the client, but the server does not check
  arguments against it. Only the `ToolArgs` accessors and the e-Boekhouden API itself reject bad values.
- **Cancellation is ignored:** because notifications are dropped, a client's cancel message does not stop a
  running tool call; it runs to completion or to the 60-second HTTP timeout per request
  (`EBoekhoudenClient.cs:17`).
- **Tools only:** resources and prompts are not implemented.
