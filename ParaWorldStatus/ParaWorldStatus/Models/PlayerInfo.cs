using System;
using System.Collections.Generic;
using System.Globalization;

namespace ParaWorldStatus.Models;

/// <summary>One player of the state line's Players field: <c>Name|Tribe|Team|AI</c>, players separated by ';'.</summary>
public sealed record PlayerInfo(string Name, string Tribe, int Team, bool IsAi)
{
    public static IReadOnlyList<PlayerInfo> ParseList(string? p_Text)
    {
        List<PlayerInfo> players = [];
        if (string.IsNullOrWhiteSpace(p_Text))
        {
            return players;
        }
        foreach (string entry in p_Text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = entry.Split('|');
            if (parts.Length < 4)
            {
                continue;
            }
            int team = int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
            players.Add(new PlayerInfo(parts[0].Trim(), parts[1].Trim(), team, parts[3].Trim() == "1"));
        }
        return players;
    }
}
