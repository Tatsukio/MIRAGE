using MIRAGE.Shared.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ParaWorldStatus.Services;

/// <summary>
/// The Rich Presence pictures of the Discord application (name → asset id), read at runtime from Discord's public
/// assets list, so new pictures work without a new ParaWorldStatus. The list is kept for an hour; if it can't be read,
/// the match message is sent without a picture and the next match tries again.
/// </summary>
public sealed class DiscordAppAssets(HttpClient p_Http, ILog p_Log)
{
    /// <summary>The ParaWorld Discord application (Rich Presence).</summary>
    public const string ApplicationId = "723292670327390248";

    public const string AssetsUrl = "https://discord.com/api/v9/oauth2/applications/" + ApplicationId + "/assets";

    private static readonly TimeSpan s_keepTime = TimeSpan.FromHours(1);

    private readonly HttpClient m_http = p_Http;
    private readonly ILog m_log = p_Log;
    private readonly SemaphoreSlim m_lock = new(1, 1);
    private IReadOnlyDictionary<string, string>? m_assets;
    private DateTime m_loadedUtc;

    /// <summary>The picture address on Discord's CDN.</summary>
    public static string GetImageUrl(string p_AssetId) => string.Create(CultureInfo.InvariantCulture, $"https://cdn.discordapp.com/app-assets/{ApplicationId}/{p_AssetId}.png?size=1024");

    /// <summary>Name → id; empty if the list can't be read. Never throws.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetAsync(CancellationToken p_Cancel = default)
    {
        await m_lock.WaitAsync(p_Cancel).ConfigureAwait(false);
        try
        {
            if ((m_assets is not null) && ((DateTime.UtcNow - m_loadedUtc) < s_keepTime))
            {
                return m_assets;
            }
            try
            {
                string json = await m_http.GetStringAsync(new Uri(AssetsUrl), p_Cancel).ConfigureAwait(false);
                Dictionary<string, string> assets = Parse(json);
                if (assets.Count > 0)
                {
                    m_assets = assets;
                    m_loadedUtc = DateTime.UtcNow;
                }
                m_log.Info($"Discord pictures: {assets.Count} read.");
                return assets;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                m_log.Warn($"Discord pictures could not be read: {ex.Message}");
                return m_assets ?? new Dictionary<string, string>();
            }
        }
        finally
        {
            _ = m_lock.Release();
        }
    }

    /// <summary>Discord's list: <c>[{"id":"723879389087137792","type":1,"name":"map_single_11"}, ...]</c>.</summary>
    public static Dictionary<string, string> Parse(string p_Json)
    {
        Dictionary<string, string> assets = new(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(p_Json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return assets;
        }
        foreach (JsonElement entry in doc.RootElement.EnumerateArray())
        {
            if ((entry.ValueKind == JsonValueKind.Object)
                && entry.TryGetProperty("id", out JsonElement id) && (id.ValueKind == JsonValueKind.String)
                && entry.TryGetProperty("name", out JsonElement name) && (name.ValueKind == JsonValueKind.String))
            {
                assets[name.GetString()!] = id.GetString()!;
            }
        }
        return assets;
    }
}
