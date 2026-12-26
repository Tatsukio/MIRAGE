using ParaWorldStatus.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ParaWorldStatus.Services;

/// <summary>
/// The webhook message for a started match (Discord "Execute Webhook" JSON with one embed). It has the map, mode,
/// setting, add-ons and the players; never the server address or the lobby password (the state line has no password,
/// and <see cref="GameState.Server"/> is not used here).
/// </summary>
public static class MatchMessage
{
    public const string UserName = "ParaWorld Status";

    // Discord limits: embed title 256, field name 256, field value 1024, 25 fields, whole embed 6000 characters.
    private const int c_FieldValueMax = 1024;

    /// <summary>Discord custom emoji of the ParaWorld Tavern server, one per tribe (only the emoji, no tribe name).</summary>
    public static readonly IReadOnlyDictionary<string, string> TribeEmoji = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Ninigi"] = "<:pw_tribe_dc:1044992319427981463>",
        ["Aje"] = "<:pw_tribe_dr:1044992469047189566>",
        ["Hu"] = "<:pw_tribe_hu:1044992562617929828>",
        ["SEAS"] = "<:pw_tribe_seas:1044992470959783956>",
        ["Random"] = "\u2753",
    };

    /// <param name="p_ImageUrl">Map picture (<see cref="GetMapImageUrl"/>); null: no picture.</param>
    public static string BuildJson(GameState p_State, MapCatalog p_Maps, DateTime p_StartUtc, string p_Version, string? p_ImageUrl = null)
    {
        var map = MapInfo.FromState(p_State);
        List<object> fields =
        [
            Field("Map", Escape(p_Maps.GetDisplayName(map)), true),
            Field("Mode", Escape(p_State.GameMode), true),
            Field("Setting", Escape(SettingName(p_State.MapSetting)), true),
        ];
        int ai = p_State.Players.Count(static p_P => p_P.IsAi);
        //string count = string.Create(CultureInfo.InvariantCulture, $"{p_State.Players.Count} / {p_State.MaxPlayers} ({p_State.Humans} human");
        //count += (p_State.Humans == 1) ? string.Empty : "s";
        //count += (ai > 0) ? string.Create(CultureInfo.InvariantCulture, $", {ai} AI)") : ")";
        //fields.Add(Field("Players", count, false));
        foreach ((string name, string value) in PlayerFields(p_State.Players))
        {
            fields.Add(Field(name, value, false));
        }
        if (!string.IsNullOrWhiteSpace(p_State.Mods))
        {
            fields.Add(Field("Add-ons", Escape(FormatMods(p_State.Mods)), false));
        }
        var embed = new Dictionary<string, object>
        {
            ["title"] = "Multiplayer match started",
            ["color"] = 0xC8963C,
            ["timestamp"] = p_StartUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["fields"] = fields,
            ["footer"] = new Dictionary<string, object> { ["text"] = "ParaWorldStatus " + p_Version },
        };
        if (!string.IsNullOrEmpty(p_ImageUrl))
        {
            embed["image"] = new Dictionary<string, object> { ["url"] = p_ImageUrl };
        }

        var payload = new Dictionary<string, object>
        {
            ["username"] = UserName,
            // Player names are text, never mentions (a player called "@everyone" must not ping anybody).
            ["allowed_mentions"] = new Dictionary<string, object> { ["parse"] = Array.Empty<string>() },
            ["embeds"] = new object[] { embed },
        };
        return JsonSerializer.Serialize(payload);
    }

    /// <summary>
    /// The map picture from the application's pictures: "map_&lt;map&gt;", else the setting picture
    /// ("mapsetting_northland", ...); null if Discord has neither.
    /// </summary>
    public static string? GetMapImageUrl(IReadOnlyDictionary<string, string> p_Assets, MapCatalog p_Maps, GameState p_State)
    {
        var map = MapInfo.FromState(p_State);
        foreach (string? key in new[] { p_Maps.GetImageKey(map), MapCatalog.GetSettingImageKey(map.Setting) })
        {
            if ((key is not null) && p_Assets.TryGetValue(key, out string? id) && !string.IsNullOrEmpty(id))
            {
                return DiscordAppAssets.GetImageUrl(id);
            }
        }
        return null;
    }

    /// <summary>"BoosterPack3 MIRAGE" → "BoosterPack3, MIRAGE".</summary>
    public static string FormatMods(string p_Mods) => string.Join(", ", p_Mods.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Players grouped by team ("Team 1", ...; "No team" for team 0 or less), one line each:
    /// [HQ number] name tribe-emoji [(AI)].</summary>
    public static IEnumerable<(string Name, string Value)> PlayerFields(IReadOnlyList<PlayerInfo> p_Players)
    {
        foreach (IGrouping<int, PlayerInfo> team in p_Players.GroupBy(static p_P => (p_P.Team > 0) ? p_P.Team : 0).OrderBy(static p_G => (p_G.Key > 0) ? p_G.Key : int.MaxValue))
        {
            string title = (team.Key > 0) ? string.Create(CultureInfo.InvariantCulture, $"Team {team.Key}") : "No team";
            StringBuilder sb = new();
            foreach (PlayerInfo player in team)
            {
                string hq = HqEmoji(player.Hq);
                string line = ((hq.Length > 0) ? hq + " " : string.Empty) + Escape(string.IsNullOrWhiteSpace(player.Name) ? "?" : player.Name) + " " + TribeName(player.Tribe) + (player.IsAi ? " (AI)" : string.Empty);
                if ((sb.Length + line.Length + 1) > c_FieldValueMax)
                {
                    break;
                }
                _ = sb.Append(line).Append('\n');
            }
            yield return (title, sb.ToString().TrimEnd('\n'));
        }
    }

    /// <summary>The tribe as emoji only; a MIRAGE tribe mix ("Aje_Ninigi") gives one emoji per tribe. An unknown
    /// tribe is written as text.</summary>
    public static string TribeName(string p_Tribe)
    {
        if (string.IsNullOrWhiteSpace(p_Tribe))
        {
            return "?";
        }
        StringBuilder sb = new();
        foreach (string tribe in p_Tribe.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            _ = sb.Append(TribeEmoji.TryGetValue(tribe, out string? emoji) ? emoji : Escape(tribe));
        }
        return (sb.Length > 0) ? sb.ToString() : "?";
    }

    /// <summary>Keycap emoji 1️⃣..9️⃣, 🔟 for the headquarters number; empty for 0 (random headquarters).</summary>
    public static string HqEmoji(int p_Hq) => p_Hq switch
    {
        >= 1 and <= 9 => string.Create(CultureInfo.InvariantCulture, $"{p_Hq}\uFE0F\u20E3"),
        10 => "\U0001F51F",
        > 10 => "#" + p_Hq.ToString(CultureInfo.InvariantCulture),
        _ => string.Empty,
    };

    public static string SettingName(string p_Setting) => string.IsNullOrWhiteSpace(p_Setting) ? "-" : p_Setting;

    /// <summary>Discord markdown characters are escaped; '@' gets a zero-width space so nothing looks like a mention.</summary>
    public static string Escape(string? p_Text)
    {
        if (string.IsNullOrEmpty(p_Text))
        {
            return "-";
        }
        StringBuilder sb = new(p_Text.Length + 8);
        foreach (char c in p_Text)
        {
            if (c is '\\' or '*' or '_' or '~' or '`' or '|' or '>' or '#' or '[' or ']' or '(' or ')' or ':')
            {
                _ = sb.Append('\\');
            }
            _ = sb.Append(c);
            if (c == '@')
            {
                _ = sb.Append('\u200B');
            }
        }
        string text = sb.ToString();
        return (text.Length > c_FieldValueMax) ? text[..(c_FieldValueMax - 3)] + "..." : text;
    }

    private static Dictionary<string, object> Field(string p_Name, string p_Value, bool p_Inline) => new()
    {
        ["name"] = p_Name,
        ["value"] = string.IsNullOrEmpty(p_Value) ? "-" : p_Value,
        ["inline"] = p_Inline,
    };
}
