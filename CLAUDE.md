# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A stdio MCP server for the [e-Boekhouden REST API v1](https://api.e-boekhouden.nl/scalar/) (Dutch bookkeeping SaaS), written in C# / .NET 8. The whole project lives in `EBoekhouden.Mcp/`; all paths below are relative to that folder.

Two deliberate constraints:

- **No NuGet packages.** Only the BCL (`HttpClient`, `System.Text.Json.Nodes`). The MCP protocol layer is hand-written (`src/Mcp/`), not the official `ModelContextProtocol` SDK. Don't add dependencies without asking.
- **User-facing text is Dutch** (tool titles, descriptions, schema descriptions, error messages, stderr logs, README). Code identifiers and code comments are English. Keep that split.

## Commands

Run from `EBoekhouden.Mcp/`. There is no solution file, linter config or unit test project.

```bash
dotnet build src -c Release                                         # build
python3 tests/e2e_test.py src/bin/Release/net8.0/eboekhouden-mcp.dll  # end-to-end test (needs the Release build)
dotnet publish src -c Release -o ~/tools/eboekhouden-mcp            # install location used in the README (repo root)
```

The e2e test is a single Python script (stdlib only) that starts a mock e-Boekhouden HTTP API on a random port, runs the server as a subprocess over stdio with `EBOEKHOUDEN_BASE_URL` pointed at the mock, and prints `PASS`/`FAIL` per check. There is no way to run a single check; it is one `main()`. It also accepts a native executable path instead of a `.dll`.

Note: `dotnet` is not installed in the WSL environment this repo is usually opened from (the checkout is on `/mnt/c`), but the Windows SDK is reachable. From WSL, build and test like this:

```bash
(cd src && "/mnt/c/Program Files/dotnet/dotnet.exe" build -c Release)
WSLENV=EBOEKHOUDEN_API_TOKEN:EBOEKHOUDEN_BASE_URL:EBOEKHOUDEN_ALLOW_WRITES:NO_PROXY \
  python3 tests/e2e_test.py src/bin/Release/net8.0/eboekhouden-mcp.exe
```

`WSLENV` is required because WSL does not pass environment variables to a Windows process unless they are listed there. The installed copy that Claude Code runs is `C:\Tools\eboekhouden-mcp\` (publish with `-o 'C:\Tools\eboekhouden-mcp'`); the same `WSLENV` trick is in the `eboekhouden` entry in `~/.claude.json`.

`GET /v1/administration` (tool `list_administrations`) only works for accountant accounts; a normal token gets `EP_001`. Don't use it as a smoke test.

## Configuration (environment variables)

| Variable | Default | Meaning |
|---|---|---|
| `EBOEKHOUDEN_API_TOKEN` | required | Long-lived API token; process exits with code 1 if missing |
| `EBOEKHOUDEN_ALLOW_WRITES` | `false` | `true` registers the write tools |
| `EBOEKHOUDEN_SOURCE` | `eboekhouden-mcp` | Integration name sent when starting a session |
| `EBOEKHOUDEN_BASE_URL` | `https://api.e-boekhouden.nl` | Override for testing |

## Architecture

`Program.cs` reads the env vars, builds one `EBoekhoudenClient`, collects `McpTool` records from `ReadTools.Create(api)` and `ReportTools.Create(api)` (plus `WriteTools.Create(api)` only when writes are allowed), and hands them to `McpServer.RunAsync`. On shutdown it revokes the API session.

**`src/Mcp/` — protocol layer, knows nothing about e-Boekhouden**

- `McpServer`: newline-delimited JSON-RPC 2.0 over stdin/stdout. Implements only `initialize`, `ping`, `tools/list`, `tools/call`; anything else is `-32601`. Each message is handled on its own task so a slow tool call doesn't block pings; writes are serialized with a semaphore. **stdout is protocol-only — all logging goes through `McpServer.Log` (stderr).**
- Error mapping in `CallToolAsync`: `ToolInputException`, `EBoekhoudenApiException`, `HttpRequestException` and timeouts become a tool result with `isError: true` (so the model can read and correct them). An unknown tool name or anything else is a JSON-RPC error.
- `McpTool`: a record of name, Dutch title, description, JSON Schema, and an async handler `(ToolArgs, CancellationToken) -> string`. `ReadOnly`/`Destructive` flags feed the tool annotations.
- `ToolArgs`: lenient typed accessors (`Str`, `Int`, `Bool`, `Date`, `Required*`) that throw `ToolInputException` with a Dutch message. `Date` enforces `yyyy-MM-dd`.
- `Schema`: helpers for building input schemas (`Object`, `Str`, `Int`, `IntEnum`, `Date`, `Array`, shared `Limit`/`Offset`). `Object` deep-clones property schemas that already have a parent, because a `JsonNode` can only have one parent and field definitions are shared between tools.

**`src/Api/EBoekhoudenClient.cs` — HTTP client**

- Auth: `POST /v1/session` with `{ accessToken, source }` returns a short-lived session token, sent as the **raw** `Authorization` header (no `Bearer`). It is cached until a minute before `expiresIn`; on a `401` the request is retried once with a fresh session.
- `Query`: query-string builder that skips null/empty values. e-Boekhouden filters use `field[operator]=value`; the API applies **only one filter per parameter** (sending both `date[gte]` and `date[lte]` silently drops the date filter, verified against the live API), so tools map `dateFrom`/`dateTo` through `Query.DateRange`: both become `date[range]=from,to`, one alone becomes `date[gte]` or `date[lte]`. `...Contains` arguments become `field[like]=%value%` via `Query.Contains`.
- `EBoekhoudenApiException.From` turns an error body into one message with HTTP status, API error code (e.g. `MUT_005`) and per-field validation errors.

**`src/Tools/` — the tool definitions**

- `ReadTools` (14 tools), `ReportTools` (2 tools) and `WriteTools` (8 tools) are iterator methods that `yield return new McpTool(...)`; the read and write handlers are inline.
- `ReportTools` (`totals_by_relation`, `ledger_breakdown`) are read-only reports that aggregate many API calls server-side: they page through `/v1/mutation` (page size 2000, stopping only on a short page because `count` is not a total), fetch each mutation with bounded parallelism, and return one Markdown table.
- `ToolText.Format` renders API responses; for list responses (`{ items, count }`) it prepends a "Resultaten x-y" header. The API's `count` is the number of items on the page, **not** the total (verified against the live API), so paged tools pass their `ToolArgs` and a next-`offset` hint is shown only when the page is full (items == limit). `ToolText` also holds the shared mutation-type and VAT-code help text.
- Write tools go through one `WriteTools.SendAsync`, which builds the request body **only from the whitelisted top-level fields** in that tool's field array (so unknown arguments and `dryRun` never reach the API) and, with `dryRun: true`, returns the would-be request instead of sending it. The same field array is used for both the schema and the whitelist, so adding a field means adding it in one place.

## Adding or changing a tool

- Add a `yield return new McpTool(...)` in `ReadTools`, `ReportTools` or `WriteTools`. Write tools must pass `ReadOnly: false`, include `DryRunParam`, and send via `SendAsync` with a field whitelist.
- The e2e test asserts exact tool counts (16 read-only, 24 with writes) and exact query strings; update `tests/e2e_test.py` (and add a mock route in `Mock._handle` if the tool hits a new endpoint).
- Update the tool tables in `README.md` and its English translation `README.en.md` (both in the repo root, one level above `EBoekhouden.Mcp/`). Keep the two READMEs in sync.
- The server version appears in three places: `<Version>` in the csproj, the `McpServer` constructor call in `Program.cs`, and the User-Agent in `EBoekhoudenClient`.
