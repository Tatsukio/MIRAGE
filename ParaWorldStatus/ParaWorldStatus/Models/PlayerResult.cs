using System;
using System.Collections.Generic;
using System.Globalization;

namespace ParaWorldStatus.Models;

/// <summary>
/// One player of the state line's Stats field (host's end screen): <c>Name|Winner|Kills|Lost|Razed|Resources</c>,
/// players separated by ';'. Kills: enemies killed, Lost: own units lost, Razed: buildings destroyed, Resources: food,
/// wood and stone gathered. -1 for all four: the statistics were not available (only the winner is known).
/// </summary>
public sealed record PlayerResult(string Name, bool Winner, int Kills, int Lost, int Razed, int Resources)
{
    /// <summary>The statistics values are known (not -1).</summary>
    public bool HasStats => Kills >= 0;

    public static IReadOnlyList<PlayerResult> ParseList(string? p_Text)
    {
        List<PlayerResult> players = [];
        if (string.IsNullOrWhiteSpace(p_Text))
        {
            return players;
        }
        foreach (string entry in p_Text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = entry.Split('|');
            if (parts.Length < 6)
            {
                continue;
            }
            players.Add(new PlayerResult(parts[0].Trim(), parts[1].Trim() == "1", ToInt(parts[2]), ToInt(parts[3]), ToInt(parts[4]), ToInt(parts[5])));
        }
        return players;
    }

    private static int ToInt(string p_Text) => int.TryParse(p_Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Max(value, -1) : 0;
}
