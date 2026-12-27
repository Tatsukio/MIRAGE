using MIRAGE.Shared.Logging;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ParaWorldStatus.Services;

/// <summary>
/// Posts and edits messages of a Discord webhook. Never throws: a failure is only logged (the game must not notice). On
/// "429 Too Many Requests" it waits the time Discord asks for (at most 10 s) and tries once more.
/// </summary>
public sealed class WebhookSender(HttpClient p_Http, Uri p_Address, ILog p_Log)
{
    /// <summary>Largest file attached to a webhook message (Discord's limit without server boosts).</summary>
    public const long MaxFileBytes = 10L * 1024 * 1024;

    private static readonly TimeSpan s_maxWait = TimeSpan.FromSeconds(10);

    private readonly HttpClient m_http = p_Http;
    private readonly Uri m_address = p_Address;
    private readonly ILog m_log = p_Log;

    /// <summary>Two minutes: a replay of up to 10 MB has to fit through slow connections.</summary>
    public static HttpClient CreateClient() => new() { Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>Posts a message; true if Discord took it.</summary>
    public async Task<bool> SendAsync(string p_Json, CancellationToken p_Cancel = default) =>
        await SendCoreAsync(HttpMethod.Post, m_address, p_Json, null, null, p_Cancel).ConfigureAwait(false) is not null;

    /// <summary>Posts a message and returns its id (for <see cref="EditAsync"/>); null on failure.</summary>
    public async Task<string?> PostAsync(string p_Json, string? p_File = null, string? p_FileName = null, CancellationToken p_Cancel = default)
    {
        string? body = await SendCoreAsync(HttpMethod.Post, WithQuery(m_address, "wait=true"), p_Json, p_File, p_FileName, p_Cancel).ConfigureAwait(false);
        return (body is null) ? null : GetMessageId(body);
    }

    /// <summary>Replaces the message <paramref name="p_MessageId"/> (content, embeds, attachments); true on success.</summary>
    public async Task<bool> EditAsync(string p_MessageId, string p_Json, string? p_File = null, string? p_FileName = null, CancellationToken p_Cancel = default) =>
        await SendCoreAsync(HttpMethod.Patch, MessageAddress(m_address, p_MessageId), p_Json, p_File, p_FileName, p_Cancel).ConfigureAwait(false) is not null;

    /// <summary>"{webhook}/messages/{id}", keeping a query (thread_id).</summary>
    public static Uri MessageAddress(Uri p_Webhook, string p_MessageId)
    {
        UriBuilder builder = new(p_Webhook);
        builder.Path = builder.Path.TrimEnd('/') + "/messages/" + Uri.EscapeDataString(p_MessageId);
        return builder.Uri;
    }

    public static Uri WithQuery(Uri p_Address, string p_Query)
    {
        UriBuilder builder = new(p_Address);
        string query = builder.Query.TrimStart('?');
        builder.Query = string.IsNullOrEmpty(query) ? p_Query : query + "&" + p_Query;
        return builder.Uri;
    }

    /// <summary>"id" of the message JSON Discord returns; null if there is none.</summary>
    public static string? GetMessageId(string p_Body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(p_Body);
            return (doc.RootElement.ValueKind == JsonValueKind.Object) && doc.RootElement.TryGetProperty("id", out JsonElement id) && (id.ValueKind == JsonValueKind.String)
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The response body on success, else null.</summary>
    private async Task<string?> SendCoreAsync(HttpMethod p_Method, Uri p_Address, string p_Json, string? p_File, string? p_FileName, CancellationToken p_Cancel)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using HttpRequestMessage request = new(p_Method, p_Address) { Content = CreateContent(p_Json, p_File, p_FileName) };
                using HttpResponseMessage response = await m_http.SendAsync(request, p_Cancel).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(p_Cancel).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    m_log.Info((p_Method == HttpMethod.Patch) ? "Match message changed." : "Match webhook sent.");
                    return body;
                }
                if ((response.StatusCode == HttpStatusCode.TooManyRequests) && (attempt == 1))
                {
                    TimeSpan wait = GetRetryAfter(response, body);
                    m_log.Warn($"Match webhook: rate limited, retry in {wait.TotalSeconds:0.#} s.");
                    await Task.Delay(wait, p_Cancel).ConfigureAwait(false);
                    continue;
                }
                m_log.Warn($"Match webhook failed: {(int)response.StatusCode} {Shorten(body)}");
                return null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                m_log.Warn($"Match webhook failed: {ex.Message}");
                return null;
            }
        }
        return null;
    }

    /// <summary>JSON alone, or multipart with "payload_json" and the file as "files[0]".</summary>
    private static HttpContent CreateContent(string p_Json, string? p_File, string? p_FileName)
    {
        if (string.IsNullOrEmpty(p_File))
        {
            return new StringContent(p_Json, Encoding.UTF8, "application/json");
        }
        MultipartFormDataContent form = [];
        StringContent json = new(p_Json, Encoding.UTF8, "application/json");
        form.Add(json, "payload_json");
        ByteArrayContent file = new(ReadShared(p_File));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "files[0]", p_FileName ?? Path.GetFileName(p_File));
        return form;
    }

    /// <summary>Reads a file the game may still have open (the replay it just saved).</summary>
    public static byte[] ReadShared(string p_File)
    {
        using FileStream stream = new(p_File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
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
