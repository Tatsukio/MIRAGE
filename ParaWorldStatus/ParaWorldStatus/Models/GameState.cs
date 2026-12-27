using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ParaWorldStatus.Models;

/// <summary>
/// The line the game writes to DiscordState\state_mirage.txt (GameStateReporter.usl):
/// <c>GSRVersion=1,StateType=StateFull,Details=...,Additional=...,Tribe=...,MapFile=...,MapName=...,MapSetting=...,GameMode=...,Mods=...,Server=...,NumPlayers=2,MaxPlayers=4</c>
/// or <c>GSRVersion=1,StateType=StateSmall,Details=...,Mods=...</c>.
/// In network multiplayer the game also writes <c>Host=1,Humans=2,Players=Name|Tribe|Team|AI|HQ;...</c> (last field; no players while loading).
/// The host adds <c>Version=MIRAGE 2.6.8 build 01,GameName=...</c> and, on its end screen, the result
/// <c>Duration=1234,Stats=Name|Winner|Kills|Lost|Razed|Resources;...,Replay=match_replay.rpl</c> (before Host).
/// </summary>
public sealed partial record GameState
{
    public const string SmallType = "StateSmall";
    public const string FullType = "StateFull";

    public string StateType { get; init; } = string.Empty;

    public string Details { get; init; } = string.Empty;

    /// <summary>"Lobby", or the reason the game is paused.</summary>
    public string Additional { get; init; } = string.Empty;

    public string Tribe { get; init; } = string.Empty;

    public string MapFile { get; init; } = string.Empty;

    public string MapName { get; init; } = string.Empty;

    public string MapSetting { get; init; } = string.Empty;

    public string GameMode { get; init; } = string.Empty;

    /// <summary>Add-on ids separated by spaces, e.g. "BoosterPack1 MIRAGE".</summary>
    public string Mods { get; init; } = string.Empty;

    /// <summary>Address of the server, e.g. "1.2.3.4:6570".</summary>
    public string Server { get; init; } = string.Empty;

    public int NumPlayers { get; init; }

    public int MaxPlayers { get; init; }

    /// <summary>This game hosts the match (it runs the server and has client id 0). Only the host sends the match webhook.</summary>
    public bool IsHost { get; init; }

    /// <summary>Players that are not computer players.</summary>
    public int Humans { get; init; }

    public IReadOnlyList<PlayerInfo> Players { get; init; } = [];

    /// <summary>MIRAGE version of the host, e.g. "MIRAGE 2.6.8 build 01".</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Name the host gave the game in the lobby.</summary>
    public string GameName { get; init; } = string.Empty;

    /// <summary>Played time in seconds from the statistics (-1: not known); null while the match has no result.</summary>
    public int? Duration { get; init; }

    public IReadOnlyList<PlayerResult> Results { get; init; } = [];

    /// <summary>File name of the host's replay of this match in the DiscordState folder; empty if none.</summary>
    public string Replay { get; init; } = string.Empty;

    /// <summary>The state comes from the host's end screen and has the match result.</summary>
    public bool HasResult => Duration is not null;

    /// <summary>Name for the attached replay as the game's "Save replay" suggests it (without .rpl); empty from older games.</summary>
    public string ReplayName { get; init; } = string.Empty;

    /// <summary>Id of the loaded match (new for every game start, also Retry); empty from older games.</summary>
    public string MatchId { get; init; } = string.Empty;

    /// <summary>The match is decided (a winner or a draw was announced): the result is final.</summary>
    public bool Final { get; init; }

    /// <summary>
    /// Reads one state line. Values may contain commas (map names): a comma only starts the next field when a known key
    /// and '=' follow it. Returns null for an empty line or another GSRVersion than 1.
    /// </summary>
    public static GameState? Parse(string? p_Line)
    {
        if (string.IsNullOrWhiteSpace(p_Line))
        {
            return null;
        }
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        foreach (string part in FieldSeparator().Split(p_Line.Trim()))
        {
            int equals = part.IndexOf('=');
            if (equals > 0)
            {
                fields[part[..equals]] = part[(equals + 1)..];
            }
        }
        return !fields.TryGetValue("GSRVersion", out string? version) || (version != "1")
            ? null
            : new GameState
            {
                StateType = Get(fields, "StateType"),
                Details = Get(fields, "Details"),
                Additional = Get(fields, "Additional"),
                Tribe = Get(fields, "Tribe"),
                MapFile = Get(fields, "MapFile"),
                MapName = Get(fields, "MapName"),
                MapSetting = Get(fields, "MapSetting"),
                GameMode = Get(fields, "GameMode"),
                Mods = Get(fields, "Mods"),
                Server = Get(fields, "Server"),
                NumPlayers = GetInt(fields, "NumPlayers"),
                MaxPlayers = GetInt(fields, "MaxPlayers"),
                IsHost = Get(fields, "Host") == "1",
                Humans = GetInt(fields, "Humans"),
                Players = PlayerInfo.ParseList(Get(fields, "Players")),
                Version = Get(fields, "Version"),
                GameName = Get(fields, "GameName"),
                Duration = fields.ContainsKey("Duration") ? Math.Max(GetInt(fields, "Duration"), -1) : null,
                Results = PlayerResult.ParseList(Get(fields, "Stats")),
                Replay = Get(fields, "Replay"),
                MatchId = Get(fields, "MatchId"),
                ReplayName = Get(fields, "ReplayName"),
                Final = Get(fields, "Final") == "1",
            };
    }

    private static string Get(Dictionary<string, string> p_Fields, string p_Key) => p_Fields.TryGetValue(p_Key, out string? value) ? value.Trim() : string.Empty;

    private static int GetInt(Dictionary<string, string> p_Fields, string p_Key) => int.TryParse(Get(p_Fields, p_Key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;

    [GeneratedRegex(",(?=(?:GSRVersion|StateType|Details|Additional|Tribe|MapFile|MapName|MapSetting|GameMode|Mods|Server|NumPlayers|MaxPlayers|Version|GameName|Duration|Stats|Replay|ReplayName|MatchId|Final|Host|Humans|Players)=)")]
    private static partial Regex FieldSeparator();
}
