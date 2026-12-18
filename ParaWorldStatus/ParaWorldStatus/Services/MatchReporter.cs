using ParaWorldStatus.Models;

namespace ParaWorldStatus.Services;

/// <summary>
/// Decides when a multiplayer match has started: the first state of a network multiplayer game that is not the lobby
/// ("In multiplayer" or "In game as spectator", Additional not "Lobby"). One match is reported once; it counts as over
/// when the game leaves it (main menu, lobby, loading another game, lost connection). Only the host reports, and only
/// with at least two human players, so the webhook gets one message per match.
/// </summary>
public sealed class MatchReporter
{
    public const int MinHumans = 2;

    private bool m_inMatch;

    /// <summary>True if <paramref name="p_State"/> is the start of a match that should be reported.</summary>
    public bool OnState(GameState p_State)
    {
        if (!IsInMatch(p_State))
        {
            m_inMatch = false;
            return false;
        }
        if (m_inMatch)
        {
            return false;
        }
        m_inMatch = true;
        return p_State.IsHost && (p_State.Humans >= MinHumans);
    }

    public static bool IsInMatch(GameState p_State) =>
        (p_State.StateType == GameState.FullType)
        && ((p_State.Details == "In multiplayer") || (p_State.Details == PresenceBuilder.InGameAsSpectator))
        && (p_State.Additional != "Lobby");
}
