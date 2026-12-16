using EBoekhouden.Mcp.Api;
using EBoekhouden.Mcp.Mcp;
using EBoekhouden.Mcp.Tools;

// Configuration via environment variables (set them in your MCP client config).
var apiToken = Environment.GetEnvironmentVariable("EBOEKHOUDEN_API_TOKEN");
var source = Environment.GetEnvironmentVariable("EBOEKHOUDEN_SOURCE") ?? "eboekhouden-mcp";
var baseUrl = new Uri(Environment.GetEnvironmentVariable("EBOEKHOUDEN_BASE_URL") ?? "https://api.e-boekhouden.nl");
var allowWrites = string.Equals(Environment.GetEnvironmentVariable("EBOEKHOUDEN_ALLOW_WRITES"), "true",
    StringComparison.OrdinalIgnoreCase);

if (string.IsNullOrWhiteSpace(apiToken))
{
    McpServer.Log("EBOEKHOUDEN_API_TOKEN is niet ingesteld. Maak een token aan in e-Boekhouden: " +
                  "Beheer > Inrichting > Koppelingen > e-Boekhouden API.");
    return 1;
}

using var api = new EBoekhoudenClient(apiToken, source, baseUrl);

var tools = ReadTools.Create(api).Concat(ReportTools.Create(api)).ToList();
if (allowWrites) tools.AddRange(WriteTools.Create(api));

const string instructions =
    "MCP server voor e-Boekhouden.nl (Nederlandse boekhouding). Bedragen zijn in euro. " +
    "Zoek ID's van grootboekrekeningen en relaties eerst op met list_ledgers en list_relations. " +
    "Bij schrijfacties: gebruik altijd eerst dryRun=true en laat de gebruiker de boeking bevestigen.";

McpServer.Log($"Gestart met {tools.Count} tools (schrijven {(allowWrites ? "AAN" : "uit")}), API: {baseUrl}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var server = new McpServer("eboekhouden", "0.3.0", instructions, tools);
try
{
    await server.RunAsync(Console.In, cts.Token);
}
catch (OperationCanceledException)
{
    // normal shutdown
}

await api.EndSessionAsync();
return 0;
