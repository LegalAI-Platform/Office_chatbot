using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Office.Application.CaseStatus;

namespace Office.Infrastructure.CaseStatus;

/// <summary>
/// v1.121 (B-04.1): Watheq's API for Hazem. Every call carries X-Hazem-Key (WATHEQ_API_KEY); the client has no loggers (the key and
/// the token ride in its headers). Its error codes become <see cref="WatheqAnswer"/> cases; anything else is «unavailable».
/// </summary>
public sealed class WatheqClient(HttpClient http, IOptions<HazemOptions> options, ILogger<WatheqClient> log) : IWatheqClient
{
    public const string HttpClientName = "watheq";

    private sealed record VerifyBody(
        [property: JsonPropertyName("wa_id")] string WaId,
        [property: JsonPropertyName("national_id_last4")] string Last4,
        [property: JsonPropertyName("phone"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Phone);

    private sealed record CasesBody(
        [property: JsonPropertyName("token")] string? Token,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn,
        [property: JsonPropertyName("cases")] List<WatheqCase>? Cases);

    public Task<WatheqAnswer> VerifyAsync(string waId, string last4, string? phone, CancellationToken ct) =>
        CallAsync(HttpMethod.Post, "verify", null, new VerifyBody(waId, last4, phone), ct);

    public Task<WatheqAnswer> CasesAsync(string token, CancellationToken ct) =>
        CallAsync(HttpMethod.Get, "cases", token, null, ct);

    /// <summary>
    /// Before the client is asked for his digits: GET /cases with a token that cannot be valid. Watheq answering it at all is ready,
    /// short of 404 (no HAZEM_API_KEY there, or a wrong base URL), 401 «bad_key», or a server error. Not set, not reachable or
    /// too slow (the client's 8 seconds): not ready. A wrong key Watheq only checks after the token may still pass here: then the
    /// verify fails and B-04 follows, as before.
    /// </summary>
    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.WatheqBaseUrl) || string.IsNullOrWhiteSpace(o.WatheqApiKey))
        {
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, o.WatheqBaseUrl.TrimEnd('/') + "/cases");
            request.Headers.Add("X-Hazem-Key", o.WatheqApiKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "readiness-check");
            using var response = await http.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            var badKey = response.StatusCode == HttpStatusCode.Unauthorized && await DetailAsync(response, ct) is { } detail
                         && detail.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() == "bad_key";
            if (status == 404 || status >= 500 || badKey)
            {
                log.LogWarning("Watheq not ready: {Status} {Reason}", status, badKey ? "bad_key" : "-");
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("Watheq not ready: {Error}", ex.GetType().Name); // never the key
            return false;
        }
    }

    private async Task<WatheqAnswer> CallAsync(HttpMethod method, string path, string? token, object? body, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.WatheqBaseUrl) || string.IsNullOrWhiteSpace(o.WatheqApiKey))
        {
            return new WatheqAnswer.Unavailable("not_set");
        }

        try
        {
            using var request = new HttpRequestMessage(method, o.WatheqBaseUrl.TrimEnd('/') + "/" + path);
            request.Headers.Add("X-Hazem-Key", o.WatheqApiKey);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType());
            }

            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                var ok = await response.Content.ReadFromJsonAsync<CasesBody>(ct);
                return ok?.Cases is { } cases
                    ? new WatheqAnswer.Cases(ok.Token, ok.ExpiresIn ?? 0, cases)
                    : new WatheqAnswer.Unavailable("bad_body");
            }

            var detail = await DetailAsync(response, ct);
            var code = detail?.TryGetProperty("code", out var c) == true && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            int Int(string name) => detail?.TryGetProperty(name, out var v) == true && v.TryGetInt32(out var n) ? n : 0;
            WatheqAnswer answer = (response.StatusCode, code) switch
            {
                (HttpStatusCode.Forbidden, "no_match") => new WatheqAnswer.NoMatch(Int("attempts_left")),
                (HttpStatusCode.Locked, _) => new WatheqAnswer.Locked(Int("retry_after_minutes")),
                (HttpStatusCode.Conflict, "ambiguous") => new WatheqAnswer.Ambiguous(),
                (HttpStatusCode.Unauthorized, "expired") => new WatheqAnswer.Expired(),
                _ => new WatheqAnswer.Unavailable($"{(int)response.StatusCode} {code ?? "-"}"),
            };
            if (answer is WatheqAnswer.Unavailable u)
            {
                log.LogWarning("Watheq {Path} answered {Reason}", path, u.Reason); // never the key, the token or the client's digits
            }

            return answer;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException
                                       or OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Watheq {Path} not reachable: {Error}", path, ex.GetType().Name);
            return new WatheqAnswer.Unavailable("unreachable");
        }
    }

    /// <summary>FastAPI's {"detail": {...}}; null when the body is anything else.</summary>
    private static async Task<JsonElement?> DetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.Object ? d.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
