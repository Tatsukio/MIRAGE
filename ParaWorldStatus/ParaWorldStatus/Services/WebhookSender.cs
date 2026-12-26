using MIRAGE.Shared.Logging;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ParaWorldStatus.Services;

/// <summary>
/// Posts a message to a Discord webhook. Never throws: a failure is only logged (the game must not notice). On
/// "429 Too Many Requests" it waits the time Discord asks for (at most 10 s) and tries once more.
/// </summary>
public sealed class WebhookSender(HttpClient p_Http, Uri p_Address, ILog p_Log)
{
    private static readonly TimeSpan s_maxWait = TimeSpan.FromSeconds(10);

    private readonly HttpClient m_http = p_Http;
    private readonly Uri m_address = p_Address;
    private readonly ILog m_log = p_Log;

    public static HttpClient CreateClient() => new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<bool> SendAsync(string p_Json, CancellationToken p_Cancel = default)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using StringContent content = new(p_Json, Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await m_http.PostAsync(m_address, content, p_Cancel).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    m_log.Info("Match webhook sent.");
                    return true;
                }
                string body = await response.Content.ReadAsStringAsync(p_Cancel).ConfigureAwait(false);
                if ((response.StatusCode == HttpStatusCode.TooManyRequests) && (attempt == 1))
                {
                    TimeSpan wait = GetRetryAfter(response, body);
                    m_log.Warn($"Match webhook: rate limited, retry in {wait.TotalSeconds:0.#} s.");
                    await Task.Delay(wait, p_Cancel).ConfigureAwait(false);
                    continue;
                }
                m_log.Warn($"Match webhook failed: {(int)response.StatusCode} {Shorten(body)}");
                return false;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                m_log.Warn($"Match webhook failed: {ex.Message}");
                return false;
            }
        }
        return false;
    }

    /// <summary>Retry-After header, else "retry_after" (seconds) in the JSON body; 2 s if neither; at most 10 s.</summary>
    public static TimeSpan GetRetryAfter(HttpResponseMessage p_Response, string p_Body)
    {
        TimeSpan? wait = p_Response.Headers.RetryAfter?.Delta;
        if (wait is null)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(p_Body);
                if (doc.RootElement.TryGetProperty("retry_after", out JsonElement value) && value.TryGetDouble(out double seconds))
                {
                    wait = TimeSpan.FromSeconds(seconds);
                }
            }
            catch (JsonException)
            {
            }
        }
        TimeSpan result = wait ?? TimeSpan.FromSeconds(2);
        return (result > s_maxWait) ? s_maxWait : ((result < TimeSpan.Zero) ? TimeSpan.Zero : result);
    }

    private static string Shorten(string p_Text) => (p_Text.Length > 200) ? p_Text[..200] + "..." : p_Text;
}
