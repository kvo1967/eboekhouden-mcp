# e-Boekhouden MCP server

*Nederlandse versie: [README.md](README.md)*

MCP server (stdio) for the [e-Boekhouden REST API v1](https://api.e-boekhouden.nl/scalar/), written in C# / .NET 8.
No external NuGet packages: only the .NET BCL (`HttpClient`, `System.Text.Json`) and a small hand-written MCP layer.

e-Boekhouden is a Dutch online bookkeeping service. With this server an AI assistant such as Claude can read your
bookkeeping in e-Boekhouden and, if you turn that on, create bookings, invoices and relations. This is an unofficial
project and is not affiliated with e-Boekhouden.nl.

**Want to start right away?** Go to [Getting started](#getting-started): from an empty computer to a working
connection in Claude Desktop in six steps.

**About language:** the server targets Dutch users, so its tool titles, tool descriptions, error messages and log
lines are in Dutch. Tool names and parameters are English. Messages quoted in this document are shown as the server
prints them, with a translation.

## Tools

**Read (always available)**

| Tool | What |
|---|---|
| `list_administrations` | Your own (and linked) administrations. Accountant accounts only |
| `list_ledgers`, `get_ledger` | Find / fetch ledger accounts (by code or category) |
| `get_ledger_balance` | Balance on a date, or movement over a period (`from` + `to`) |
| `list_relations`, `get_relation` | Customers/suppliers, including search on part of the name |
| `list_mutations`, `get_mutation` | Bookings, filtered by type, date range, invoice number, description |
| `list_outstanding_invoices` | Outstanding debtors (`D`) or creditors (`C`) |
| `list_invoices`, `get_invoice` | Sales invoices from the invoicing module (with PDF link) |
| `list_products`, `list_cost_centers` | Products, cost centers |
| `list_templates` | Invoice templates, email templates, units |
| `totals_by_relation` | Costs per creditor or revenue per debtor over a period, high to low, excl./incl. VAT |
| `ledger_breakdown` | What is booked on each ledger account, per relation, checked against the balance |

**Write (only with `EBOEKHOUDEN_ALLOW_WRITES=true`)**

| Tool | What |
|---|---|
| `create_relation`, `update_relation` | Create / update a relation |
| `create_mutation` | Create a booking (purchase invoice, sales invoice, payment, memorial) |
| `create_invoice` | Create a sales invoice (optionally book it right away; it is **not** emailed) |
| `create_ledger`, `update_ledger` | Create / update a ledger account (code, name, category, group) |
| `create_cost_center`, `update_cost_center` | Create / update a cost center (also sub cost centers, active/inactive) |

Not possible through the API: changing or deleting bookings, and creating groups (rubrieken). Transfers between
accounts are done with a memorial booking (`create_mutation` type 7).

All write tools have `dryRun: true`: you then get the exact request body back and nothing is sent.
Fields that are not in the schema are filtered out of the body.

## Getting started

The steps below take you from nothing to a working connection. Allow about fifteen minutes.

| Step | What | Where |
|---|---|---|
| [1](#step-1-what-you-need) | Check what you need | your computer |
| [2](#step-2-create-an-api-token-in-e-boekhouden) | Create an API token | e-Boekhouden |
| [3](#step-3-get-the-code) | Get the code | terminal |
| [4](#step-4-build-and-install) | Build and install | terminal |
| [5](#step-5-register-in-claude-desktop) | Register in Claude Desktop (or Claude Code) | Claude |
| [6](#step-6-check-that-it-works) | Check that it works | Claude |

Optional afterwards: [turning on writes](#turning-on-writes).

### Step 1: what you need

- **An e-Boekhouden account** with access to **Beheer** (management), because that is where you create the API token.
- **Git**, to get the code. Check with `git --version`. No Git? Download the code as a zip instead (see step 3).
- **.NET SDK 8 or newer**, to build. Check with:

  ```bash
  dotnet --version
  ```

  If this gives an error or a version below 8, install the SDK from <https://dotnet.microsoft.com/download>
  and open a new terminal window afterwards.
- **An MCP client.** This guide uses [Claude Desktop](https://claude.ai/download) (Windows or macOS).
  [Claude Code](#alternative-claude-code) works too, as does any other client that supports MCP over stdio.
- Optional: **Python 3**, only for the end-to-end test.

### Step 2: create an API token in e-Boekhouden

The server logs in with an API token of your administration. You create that token once, in e-Boekhouden itself.
The e-Boekhouden menu labels below are Dutch, as they appear on screen.

1. Log in at <https://www.e-boekhouden.nl> and go to **Beheer → Inrichting → Koppelingen**
   (management → setup → integrations).
2. Choose **e-Boekhouden API** and click **Toevoegen** (add).
   Note: choose the *e-Boekhouden API* (REST), not *API/SOAP (oud)*. A SOAP token does not work with this server.
3. Copy the token right away and keep it somewhere safe (a password manager, for example).
   The token is shown only once. If you lose it, create a new one.

Good to know:

- The token gives access to your whole administration. Treat it like a password and keep it out of git.
- A token belongs to one administration: the one you created it in.
- The server uses the token only to start a short-lived session (see [How it works](#how-it-works)).
  The token itself is therefore not sent with every request.
- The token will go into the configuration of your MCP client as an environment variable (step 5), not into the code.

### Step 3: get the code

```bash
git clone https://github.com/kvo1967/eboekhouden-mcp.git
cd eboekhouden-mcp
```

Without Git: on the GitHub page choose **Code → Download ZIP**, extract the file and open a terminal in the
extracted folder.

Run all commands below from this folder (the folder that contains this README).

### Step 4: build and install

You build the server once and put the result in a fixed folder. Your MCP client then starts the program from there.

**Windows (PowerShell):**

```powershell
dotnet publish EBoekhouden.Mcp/src -c Release -o C:\tools\eboekhouden-mcp
```

**macOS / Linux:**

```bash
dotnet publish EBoekhouden.Mcp/src -c Release -o ~/tools/eboekhouden-mcp
```

What this does:

- `-c Release` builds the optimized version.
- `-o <folder>` sets where the result goes. You may pick another folder; use the same path in step 5.
- That folder gets the executable `eboekhouden-mcp` (Windows: `eboekhouden-mcp.exe`) with
  `eboekhouden-mcp.dll` next to it. Keep those files together.

The program needs a .NET runtime (version 8 or newer) on the computer it runs on. The computer you just built on
already has one, because the SDK includes the runtime.

**Quick check (optional).** You can start the server without a client and send it one MCP message. No real token
is needed for this, because the server only logs in on the first tool call.

Windows (PowerShell):

```powershell
$env:EBOEKHOUDEN_API_TOKEN = "test"
'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}' | C:\tools\eboekhouden-mcp\eboekhouden-mcp.exe
```

macOS / Linux:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}' \
  | EBOEKHOUDEN_API_TOKEN=test ~/tools/eboekhouden-mcp/eboekhouden-mcp
```

You should see the line `[eboekhouden-mcp] Gestart met 16 tools (schrijven uit)` (started with 16 tools, writes
off), followed by a JSON response containing `"serverInfo":{"name":"eboekhouden",...}`. The program then exits by
itself.

**End-to-end test (optional).** Publishing also produced a build in `EBoekhouden.Mcp/src/bin/Release/net8.0/`.
You can run the full test against it (requires `python3`). The test uses a mock API and does not touch your real
administration:

```bash
python3 EBoekhouden.Mcp/tests/e2e_test.py EBoekhouden.Mcp/src/bin/Release/net8.0/eboekhouden-mcp.dll
```

Each check prints `PASS` or `FAIL`; the number of failures is at the bottom.

### Step 5: register in Claude Desktop

On startup, Claude Desktop reads a JSON file listing the MCP servers it should start. You add this server to it.

1. Open Claude Desktop and go to **Settings → Developer**.
2. Click **Edit Config**. A folder opens containing the file `claude_desktop_config.json`; if it does not exist
   yet, it is created. Open it in a text editor.
   The file is normally here:
   - Windows: `%APPDATA%\Claude\claude_desktop_config.json`
   - macOS: `~/Library/Application Support/Claude/claude_desktop_config.json`
3. Add the `eboekhouden` block under `mcpServers` and replace `xxxxx` with your token from step 2.

   Windows:

   ```json
   {
     "mcpServers": {
       "eboekhouden": {
         "command": "C:\\tools\\eboekhouden-mcp\\eboekhouden-mcp.exe",
         "env": {
           "EBOEKHOUDEN_API_TOKEN": "xxxxx",
           "EBOEKHOUDEN_ALLOW_WRITES": "false"
         }
       }
     }
   }
   ```

   macOS (replace `yourname` with your user name):

   ```json
   {
     "mcpServers": {
       "eboekhouden": {
         "command": "/Users/yourname/tools/eboekhouden-mcp/eboekhouden-mcp",
         "env": {
           "EBOEKHOUDEN_API_TOKEN": "xxxxx",
           "EBOEKHOUDEN_ALLOW_WRITES": "false"
         }
       }
     }
   }
   ```

4. Save the file and quit Claude Desktop **completely**: on Windows also through the icon in the system tray
   (right-click → quit), on macOS with Cmd+Q. Closing the window is not enough, because the configuration is only
   read on startup.
5. Start Claude Desktop again. Under **Settings → Developer** you now see `eboekhouden` with the status
   *running*. If there is an error, see [Troubleshooting](#troubleshooting).

Note:

- `command` is the full path to the executable from step 4. A `~` does not work here.
- In JSON you write every backslash twice (`\\`).
- If `mcpServers` already contains other servers, add only the `eboekhouden` block and mind the commas.
  A JSON error in this file stops every server from starting.
- The token is readable in this file. Do not share the file and keep it out of git.

#### Alternative: Claude Code

In Claude Code you register the server with one command.

macOS / Linux:

```bash
claude mcp add eboekhouden --scope user \
  -e EBOEKHOUDEN_API_TOKEN=xxxxx \
  -- ~/tools/eboekhouden-mcp/eboekhouden-mcp
```

Windows (PowerShell):

```powershell
claude mcp add eboekhouden --scope user -e EBOEKHOUDEN_API_TOKEN=xxxxx -- C:\tools\eboekhouden-mcp\eboekhouden-mcp.exe
```

What this does:

- `eboekhouden` is the name under which the server appears in Claude Code.
- `--scope user` makes the server available in all your projects, not only in the current folder.
- `-e NAME=value` sets an environment variable. Replace `xxxxx` with your token. Repeat `-e` for more variables.
- Everything after `--` is the command that starts the server: the path from step 4.

Then check with `claude mcp list` that the server is connected. Inside Claude Code, `/mcp` shows the server
and its tools.

### Step 6: check that it works

Start a new conversation and ask a simple read question, for example: *"Show my ledger accounts in e-Boekhouden."*
The first time, Claude asks permission to use the tool, then calls `list_ledgers` and returns your chart of
accounts. If you see your own ledger accounts, everything works: token, server and registration.

Do not use `list_administrations` for this. e-Boekhouden only gives that overview to accountant accounts;
with a token of a normal administration you get `EP_001 This endpoint is only available to accountants`.

Other questions to start with:

- *"Which sales invoices are still outstanding?"*
- *"What were my costs per supplier in the third quarter?"*
- *"What is booked on ledger account 4000 this year?"*

## Turning on writes

Start with writes off. Only turn them on once the read tools do what you expect.

1. Set `EBOEKHOUDEN_ALLOW_WRITES` to `true`.
   - Claude Desktop: change the value in `claude_desktop_config.json` and restart the app completely.
   - Claude Code: remove the server with `claude mcp remove eboekhouden` and add it again with an extra
     `-e EBOEKHOUDEN_ALLOW_WRITES=true`.
2. Check that there are now 24 tools instead of 16.
3. Have the model run every write action with `dryRun: true` first. You then see the exact request body, and
   nothing goes to e-Boekhouden. The real call only follows after your approval.

A booking or invoice that has been created cannot be deleted or undone with this server.
You make corrections in e-Boekhouden itself.

## Configuration

The server has no configuration file. All settings are environment variables that you put in the configuration
of your MCP client (step 5). The client passes them on when it starts the server.

| Variable | Required | Default | Meaning |
|---|---|---|---|
| `EBOEKHOUDEN_API_TOKEN` | yes | | Your API token |
| `EBOEKHOUDEN_ALLOW_WRITES` | no | `false` | `true` = turn on the write tools |
| `EBOEKHOUDEN_SOURCE` | no | `eboekhouden-mcp` | Name of your integration (visible to e-Boekhouden support) |
| `EBOEKHOUDEN_BASE_URL` | no | `https://api.e-boekhouden.nl` | For testing only |

Per variable:

- **`EBOEKHOUDEN_API_TOKEN`**: the token from step 2. Without a token the server stops right away with a message.
- **`EBOEKHOUDEN_ALLOW_WRITES`**: unless this is `true`, the write tools do not exist for the model at all.
  The model can then only read. Only the value `true` turns writes on (case does not matter).
- **`EBOEKHOUDEN_SOURCE`**: a free-form name for your integration. It is sent when logging in, so e-Boekhouden
  support can see which integration made a request. You do not need to change it.
- **`EBOEKHOUDEN_BASE_URL`**: leave this out. It is meant for the test with the mock API.

## Troubleshooting

There are two places to look:

- **The server log.** Startup messages go to stderr, prefixed with `[eboekhouden-mcp]`.
  Claude Desktop keeps them in `mcp-server-eboekhouden.log`:
  - Windows: `%APPDATA%\Claude\logs\`
  - macOS: `~/Library/Logs/Claude/`

  In Claude Code you see the status with `claude mcp list` and `/mcp`.
- **The tool response.** Errors during a call (login, connection, validation) come back as a tool error in the
  conversation. The server only logs in on the first tool call, so that is where you notice a wrong token.

| Message | Where | Cause and fix |
|---|---|---|
| `Gestart met 16 tools (schrijven uit)` (started with 16 tools, writes off) | log | All good, read-only. With writes on there are 24 tools. |
| `EBOEKHOUDEN_API_TOKEN is niet ingesteld` (is not set) | log | The variable is missing or empty in your client's configuration (step 5). |
| `Inloggen bij e-Boekhouden mislukt (HTTP 401)` (login failed) | tool | The token is wrong, expired or of the wrong type (SOAP). Create a new token (step 2). |
| `EP_001 This endpoint is only available to accountants` | tool | You asked for the list of administrations without an accountant account. Token and server do work; use another tool. |
| `Kon e-Boekhouden niet bereiken` (could not reach e-Boekhouden) | tool | No connection to `api.e-boekhouden.nl`. Check your internet connection or proxy. |
| The server does not start or does not appear | client | The path in the configuration is wrong, the JSON file contains an error, or no .NET runtime (version 8+) is installed. Try the quick check from step 4. |
| Publishing fails: file in use | terminal | The server is still running. Quit your MCP client completely and publish again. |

## Updating

Pull the latest code, publish again to the same folder and restart your MCP client:

```bash
git pull
dotnet publish EBoekhouden.Mcp/src -c Release -o ~/tools/eboekhouden-mcp
```

On Windows use `-o C:\tools\eboekhouden-mcp`. Quit the client first, otherwise the file is in use.
Do the same after changing the code yourself.

## How it works

New to MCP, or want to follow the code step by step? Read [How an MCP server works, and how this one works](mcp-explained.md).

- **Auth**: `POST /v1/session` with `{ accessToken, source }` returns a short-lived session token. It is sent as a
  bare `Authorization` header (without `Bearer`). The token is cached until just before `expiresIn`; on a `401`
  a new session is started once and the request is repeated. On shutdown the session is revoked.
- **Filters**: e-Boekhouden uses `field[operator]=value`. The API applies only one filter per parameter, so
  `dateFrom` and `dateTo` together become `date[range]=from,to`; `dateFrom` alone becomes `date[gte]`,
  `dateTo` alone becomes `date[lte]`. `...Contains` becomes `field[like]=%value%`.
- **Paging**: `limit` (1–2000, default 100) and `offset`. The API does not report a total: the `count` field in a
  response is the number of results on the page. A full page (as many results as `limit`) therefore gets a hint
  that there may be more, with the next offset; a shorter page is the last one.
- **Errors**: API errors come back as a tool error with HTTP status, error code (e.g. `MUT_005 Period is closed`)
  and the validation errors per field, so the model can correct itself.

## Project structure

Everything is in the `EBoekhouden.Mcp/` folder:

```
src/
  Program.cs                 configuration + startup
  Mcp/McpServer.cs           MCP over stdio (initialize, ping, tools/list, tools/call)
  Mcp/McpTool.cs, Schema.cs  tool definition, arguments, JSON Schema helpers
  Api/EBoekhoudenClient.cs   HTTP client, session handling, query filters, error handling
  Tools/ReadTools.cs         read tools
  Tools/ReportTools.cs       report tools (aggregate many API calls server-side)
  Tools/WriteTools.cs        write tools (with dryRun)
tests/e2e_test.py            end-to-end test with a mock API (python3, no dependencies)
```

Testing: `python3 EBoekhouden.Mcp/tests/e2e_test.py EBoekhouden.Mcp/src/bin/Release/net8.0/eboekhouden-mcp.dll`

### Moving to the official MCP C# SDK

The hand-written MCP layer is deliberately small (about 200 lines). If you want the official SDK
(`ModelContextProtocol` on NuGet), you only replace `McpServer.cs`: every `McpTool` already has a name,
description, JSON Schema and an async handler, which you can register through `McpServerTool.Create(...)` or
`[McpServerTool]` methods. The API client and the tools stay the same.

## Not supported (yet)

Members (`/v1/member`), deleting products, cost centers and ledger accounts, creating or updating products, and
emailing invoices. The API client can do this; it is a matter of adding a tool.

## License

[MIT](LICENSE)
