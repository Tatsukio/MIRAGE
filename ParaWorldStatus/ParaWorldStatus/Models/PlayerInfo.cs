using System;
using System.Collections.Generic;
using System.Globalization;

namespace ParaWorldStatus.Models;

/// <summary>
/// One player of the state line's Players field: <c>Name|Tribe|Team|AI|HQ|Color</c>, players separated by ';'.
/// HQ is the start position (1..n) when the players chose their headquarters, else 0; older game versions write no HQ.
/// Color is the player colour id of the slot (0-7 player colours), -1 if the game didn't write it.
/// </summary>
public sealed record PlayerInfo(string Name, string Tribe, int Team, bool IsAi, int Hq = 0, int Color = -1)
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
            int hq = (parts.Length > 4) ? ToInt(parts[4]) : 0;
            int color = ((parts.Length > 5) && (parts[5].Trim().Length > 0)) ? ToInt(parts[5]) : -1;
            players.Add(new PlayerInfo(parts[0].Trim(), parts[1].Trim(), ToInt(parts[2]), parts[3].Trim() == "1", Math.Max(hq, 0), color));
        }
        return players;
    }

    private static int ToInt(string p_Text) => int.TryParse(p_Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
