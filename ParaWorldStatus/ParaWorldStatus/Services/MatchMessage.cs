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
/// and <see cref="GameState.Server"/> is not used here). <see cref="BuildEndedJson"/> is the same message after the
/// match: duration, winner and the main statistics of every player.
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
    /// "Multiplayer match ended": map, mode, setting, duration, winner, and per team the players with kills, lost units,
    /// razed buildings and gathered resources. <paramref name="p_Result"/> is the host's end screen state (null: the
    /// host left without one, then the duration is the time since the start). <paramref name="p_ReplayName"/>: the
    /// attached replay's file name (null: none).
    /// </summary>
    public static string BuildEndedJson(GameState p_Start, GameState? p_Result, MapCatalog p_Maps, DateTime p_StartUtc, DateTime p_EndUtc, string p_Version, string? p_ImageUrl = null, string? p_ReplayName = null)
    {
        var map = MapInfo.FromState(p_Start);
        int clock = (int)Math.Max(0, (p_EndUtc - p_StartUtc).TotalSeconds);
        int seconds = ((p_Result?.Duration is int duration) && (duration >= 0)) ? duration : clock;
        if ((p_Result?.Final == true) && (clock > seconds))
        {
            // The statistics are those of the host's end screen; a match decided later lasted at least until now.
            seconds = clock;
        }
        IReadOnlyList<PlayerResult> results = p_Result?.Results ?? [];
        List<object> fields =
        [
            Field("Map", Escape(p_Maps.GetDisplayName(map)), true),
            Field("Mode", Escape(p_Start.GameMode), true),
            Field("Setting", Escape(SettingName(p_Start.MapSetting)), true),
            Field("Duration", FormatDuration(seconds), true),
            Field("Winner", WinnerText(p_Start.Players, p_Result), true),
        ];
        foreach ((string name, string value) in PlayerFields(p_Start.Players, results))
        {
            fields.Add(Field(name, value, false));
        }
        if (!string.IsNullOrWhiteSpace(p_Start.Mods))
        {
            fields.Add(Field("Add-ons", Escape(FormatMods(p_Start.Mods)), false));
        }
        var embed = new Dictionary<string, object>
        {
            ["title"] = "Multiplayer match ended",
            ["color"] = 0x4A90C8,
            ["timestamp"] = p_EndUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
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
            ["allowed_mentions"] = new Dictionary<string, object> { ["parse"] = Array.Empty<string>() },
            ["embeds"] = new object[] { embed },
            ["attachments"] = string.IsNullOrEmpty(p_ReplayName)
                ? Array.Empty<object>()
                : new object[] { new Dictionary<string, object> { ["id"] = 0, ["filename"] = p_ReplayName } },
        };
        return JsonSerializer.Serialize(payload);
    }

    /// <summary>"Team 2 (Kim, Bo)", the winners' names, "No winner", or "Unknown" without a result.</summary>
    public static string WinnerText(IReadOnlyList<PlayerInfo> p_Players, GameState? p_Result)
    {
        if (p_Result is null)
        {
            return "Unknown (the host left before the end)";
        }
        List<string> winners = p_Result.Results.Where(static p_R => p_R.Winner).Select(static p_R => p_R.Name).ToList();
        if (winners.Count == 0)
        {
            // Without statistics the winners come only from announced wins: none yet means not decided.
            return (p_Result.Results.Count > 0) && !p_Result.Results[0].HasStats && !p_Result.Final ? "Unknown (not decided when the host left)" : "No winner";
        }
        string names = Escape(string.Join(", ", winners.Select(static p_N => string.IsNullOrWhiteSpace(p_N) ? "?" : p_N)));
        List<int> teams = winners.Select(p_N => FindPlayer(p_Players, p_N)?.Team ?? 0).Distinct().ToList();
        return ((teams.Count == 1) && (teams[0] > 0)) ? string.Create(CultureInfo.InvariantCulture, $"Team {teams[0]} ({names})") : names;
    }

    /// <summary>The players with their result: a trophy for winners and "12 kills � 3 lost � 2 razed � 4,500 res".</summary>
    public static IEnumerable<(string Name, string Value)> PlayerFields(IReadOnlyList<PlayerInfo> p_Players, IReadOnlyList<PlayerResult> p_Results)
    {
        foreach (IGrouping<int, PlayerInfo> team in p_Players.GroupBy(static p_P => (p_P.Team > 0) ? p_P.Team : 0).OrderBy(static p_G => (p_G.Key > 0) ? p_G.Key : int.MaxValue))
        {
            // The trophy goes on the team's title ("Team 2 <trophy>"); players without a team get it on their own line.
            bool teamWon = (team.Key > 0) && team.Any(p_P => FindResult(p_Results, p_P.Name)?.Winner == true);
            string title = (team.Key > 0) ? string.Create(CultureInfo.InvariantCulture, $"Team {team.Key}") + (teamWon ? " \U0001F3C6" : string.Empty) : "No team";
            StringBuilder sb = new();
            foreach (PlayerInfo player in team)
            {
                PlayerResult? result = FindResult(p_Results, player.Name);
                string line = PlayerLine(player);
                if (result is not null)
                {
                    line += (result.Winner && (team.Key <= 0)) ? " \U0001F3C6" : string.Empty;
                    if (result.HasStats)
                    {
                        line += "\n\u2003" + string.Create(CultureInfo.InvariantCulture, $"{result.Kills:N0} kills \u00B7 {result.Lost:N0} lost \u00B7 {result.Razed:N0} razed \u00B7 {result.Resources:N0} res");
                    }
                }
                if ((sb.Length + line.Length + 1) > c_FieldValueMax)
                {
                    break;
                }
                _ = sb.Append(line).Append('\n');
            }
            yield return (title, sb.ToString().TrimEnd('\n'));
        }
    }

    /// <summary>"1 h 02 min", "25 min 10 s", "45 s".</summary>
    public static string FormatDuration(int p_Seconds)
    {
        int s = Math.Max(p_Seconds, 0);
        return (s >= 3600)
            ? string.Create(CultureInfo.InvariantCulture, $"{s / 3600} h {s % 3600 / 60:00} min")
            : (s >= 60) ? string.Create(CultureInfo.InvariantCulture, $"{s / 60} min {s % 60:00} s") : string.Create(CultureInfo.InvariantCulture, $"{s} s");
    }

    /// <summary>
    /// "game version ~ game type ~ description ~ match date.rpl": the host's MIRAGE version, the mode, the lobby name
    /// (the map name if the host gave none) and the local start time; characters Windows doesn't allow in file names are
    /// left out.
    /// </summary>
    public static string ReplayName(GameState p_Start, GameState? p_Result, MapCatalog p_Maps, DateTime p_StartLocal)
    {
        string version = FirstText(p_Result?.Version, p_Start.Version, "MIRAGE");
        string description = FirstText(p_Result?.GameName, p_Start.GameName, p_Maps.GetDisplayName(MapInfo.FromState(p_Start)));
        // The game's own pattern (end screen "Save replay"), when the game wrote it; else the older one.
        string name = !string.IsNullOrWhiteSpace(p_Result?.ReplayName) ? p_Result!.ReplayName.Trim()
            : string.Join(" ~ ", version, FirstText(p_Start.GameMode, "-"), description, p_StartLocal.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture));
        StringBuilder sb = new(name.Length);
        foreach (char c in name)
        {
            if ((c >= ' ') && (c is not ('<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')))
            {
                _ = sb.Append(c);
            }
        }
        string clean = sb.ToString().Trim().TrimEnd('.');
        if (clean.Length > 150)
        {
            clean = clean[..150].TrimEnd();
        }
        return clean + ".rpl";
    }

    private static string FirstText(params string?[] p_Texts)
    {
        foreach (string? text in p_Texts)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text.Trim();
            }
        }
        return string.Empty;
    }

    private static PlayerInfo? FindPlayer(IReadOnlyList<PlayerInfo> p_Players, string p_Name) =>
        p_Players.FirstOrDefault(p_P => p_P.Name == p_Name) ?? p_Players.FirstOrDefault(p_P => string.Equals(p_P.Name, p_Name, StringComparison.OrdinalIgnoreCase));

    private static PlayerResult? FindResult(IReadOnlyList<PlayerResult> p_Results, string p_Name) =>
        p_Results.FirstOrDefault(p_R => p_R.Name == p_Name) ?? p_Results.FirstOrDefault(p_R => string.Equals(p_R.Name, p_Name, StringComparison.OrdinalIgnoreCase));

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
                string line = PlayerLine(player);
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

    /// <summary>[colour] [HQ number] name tribe-emoji [(AI)].</summary>
    public static string PlayerLine(PlayerInfo p_Player)
    {
        string color = ColorEmoji(p_Player.Color);
        string hq = HqEmoji(p_Player.Hq);
        return ((color.Length > 0) ? color + " " : string.Empty) + ((hq.Length > 0) ? hq + " " : string.Empty) + Escape(string.IsNullOrWhiteSpace(p_Player.Name) ? "?" : p_Player.Name) + " " + TribeName(p_Player.Tribe) + (p_Player.IsAi ? " (AI)" : string.Empty);
    }

    /// <summary>
    /// Player colour ids 0-7 (PlayerColor0..7: orange-yellow, red, teal, blue, green, purple, pink, orange) as coloured
    /// hearts, the only standard emoji set with all eight colours; empty for an unknown id.
    /// </summary>
    public static readonly IReadOnlyList<string> PlayerColorEmoji =
    [
        "\U0001F49B", // 0 yellow heart
        "\u2764\uFE0F", // 1 red heart
        "\U0001FA75", // 2 light blue heart
        "\U0001F499", // 3 blue heart
        "\U0001F49A", // 4 green heart
        "\U0001F49C", // 5 purple heart
        "\U0001FA77", // 6 pink heart
        "\U0001F9E1", // 7 orange heart
    ];

    public static string ColorEmoji(int p_Color) => ((p_Color >= 0) && (p_Color < PlayerColorEmoji.Count)) ? PlayerColorEmoji[p_Color] : string.Empty;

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
