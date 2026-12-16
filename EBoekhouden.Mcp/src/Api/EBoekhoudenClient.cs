using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EBoekhouden.Mcp.Api;

/// <summary>
/// Thin client for the e-Boekhouden REST API v1 (https://api.e-boekhouden.nl/scalar/).
/// Auth flow: POST /v1/session with the long-lived API token -> short-lived session token,
/// which is sent as the raw "Authorization" header value (no "Bearer" prefix).
/// </summary>
public sealed class EBoekhoudenClient : IDisposable
{
    // Upper bound for one API request; reports that page through many mutations rely on single calls staying under it.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    // Revoking the session on shutdown is best effort and must not delay the exit.
    private static readonly TimeSpan EndSessionTimeout = TimeSpan.FromSeconds(5);

    // Session lifetime assumed when the API does not report "expiresIn".
    private const int DefaultSessionSeconds = 300;

    // The session is renewed this long before it expires, so a token is never used right at its expiry.
    private const int SessionRefreshMarginSeconds = 60;

    // Lower bound for how long a session is cached, for when "expiresIn" is shorter than the margin.
    private const int MinSessionCacheSeconds = 30;

    private readonly HttpClient _http;
    private readonly string _apiToken;
    private readonly string _source;
    private readonly SemaphoreSlim _sessionLock = new(1, 1);

    private string? _sessionToken;
    private DateTimeOffset _sessionExpires = DateTimeOffset.MinValue;

    public EBoekhoudenClient(string apiToken, string source, Uri baseUrl, HttpMessageHandler? handler = null)
    {
        _apiToken = apiToken;
        _source = source;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = baseUrl;
        _http.Timeout = RequestTimeout;
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("eboekhouden-mcp/0.3");
    }

    public Task<JsonNode?> GetAsync(string path, Query? query, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, path + (query?.ToString() ?? ""), null, ct);

    public Task<JsonNode?> PostAsync(string path, JsonNode body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, path, body, ct);

    public Task<JsonNode?> PatchAsync(string path, JsonNode body, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, path, body, ct);

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetSessionTokenAsync(forceNew: attempt > 0, ct);
            using var req = new HttpRequestMessage(method, path);
            req.Headers.TryAddWithoutValidation("Authorization", token);
            if (body is not null)
                req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);

            // Session expired or revoked: get a fresh one and retry once.
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue;

            if (!resp.IsSuccessStatusCode) throw EBoekhoudenApiException.From(resp.StatusCode, text);

            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
    }

    private async Task<string> GetSessionTokenAsync(bool forceNew, CancellationToken ct)
    {
        if (!forceNew && _sessionToken is not null && DateTimeOffset.UtcNow < _sessionExpires)
            return _sessionToken;

        await _sessionLock.WaitAsync(ct);
        try
        {
            if (!forceNew && _sessionToken is not null && DateTimeOffset.UtcNow < _sessionExpires)
                return _sessionToken;

            var payload = new JsonObject { ["accessToken"] = _apiToken, ["source"] = _source };
            using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/session")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw EBoekhoudenApiException.From(resp.StatusCode, text, "Inloggen bij e-Boekhouden mislukt");

            var json = JsonNode.Parse(text)!;
            _sessionToken = json["token"]?.GetValue<string>()
                            ?? throw new EBoekhoudenApiException("e-Boekhouden gaf geen sessietoken terug.");
            var expiresIn = json["expiresIn"]?.GetValue<int>() ?? DefaultSessionSeconds;
            _sessionExpires = DateTimeOffset.UtcNow.AddSeconds(
                Math.Max(MinSessionCacheSeconds, expiresIn - SessionRefreshMarginSeconds));
            return _sessionToken;
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>Revokes the current session (best effort).</summary>
    public async Task EndSessionAsync()
    {
        if (_sessionToken is null) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, "/v1/session");
            req.Headers.TryAddWithoutValidation("Authorization", _sessionToken);
            using var cts = new CancellationTokenSource(EndSessionTimeout);
            await _http.SendAsync(req, cts.Token);
        }
        catch
        {
            // ignore: the session expires on its own
        }
        _sessionToken = null;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Query string builder that skips empty values and supports e-Boekhouden filter suffixes like [gte].</summary>
public sealed class Query
{
    private readonly List<string> _parts = [];

    public Query Add(string name, object? value)
    {
        if (value is null) return this;
        var s = value switch
        {
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
        if (string.IsNullOrEmpty(s)) return this;
        _parts.Add($"{name}={Uri.EscapeDataString(s)}");
        return this;
    }

    /// <summary>Adds a [like] filter wrapped in % wildcards, e.g. name[like]=%25acme%25.</summary>
    public Query Contains(string name, string? value) => value is null ? this : Add($"{name}[like]", $"%{value}%");

    /// <summary>
    /// Adds an inclusive date filter. The API applies only one filter per parameter (sending both
    /// date[gte] and date[lte] silently drops the filter), so a closed period is sent as date[range]=from,to.
    /// </summary>
    public Query DateRange(string name, string? from, string? to) =>
        from is not null && to is not null ? Add($"{name}[range]", $"{from},{to}")
        : Add($"{name}[gte]", from).Add($"{name}[lte]", to);

    public override string ToString() => _parts.Count == 0 ? "" : "?" + string.Join("&", _parts);
}

public sealed class EBoekhoudenApiException(string message) : Exception(message)
{
    // A non-JSON error body (e.g. an HTML error page) is cut off at this many characters in the message.
    private const int MaxErrorBodyLength = 500;

    public static EBoekhoudenApiException From(HttpStatusCode status, string body, string prefix = "e-Boekhouden API-fout")
    {
        var sb = new StringBuilder($"{prefix} (HTTP {(int)status}).");
        try
        {
            var json = JsonNode.Parse(body) as JsonObject;
            if (json is not null)
            {
                var code = json["code"]?.ToString();
                var title = json["title"]?.ToString();
                var msg = json["message"]?.ToString();
                if (code is not null) sb.Append($" Code: {code}.");
                if (title is not null) sb.Append($" {title}");
                if (msg is not null && msg != title) sb.Append($" {msg}");

                if (json["errors"] is JsonArray errors)
                {
                    foreach (var e in errors)
                    {
                        sb.Append($"\n- {e?["propertyName"]}: {e?["code"]} {e?["message"] ?? e?["title"]}");
                    }
                }
                return new EBoekhoudenApiException(sb.ToString().Trim());
            }
        }
        catch (JsonException)
        {
            // body was not JSON
        }
        if (!string.IsNullOrWhiteSpace(body)) sb.Append(' ').Append(body.Length > MaxErrorBodyLength ? body[..MaxErrorBodyLength] : body);
        return new EBoekhoudenApiException(sb.ToString());
    }
}
