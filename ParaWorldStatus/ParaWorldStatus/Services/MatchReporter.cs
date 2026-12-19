using ParaWorldStatus.Models;

namespace ParaWorldStatus.Services;

/// <summary>
/// Decides when a multiplayer match has started: a state of a network multiplayer game that is not the lobby
/// ("In multiplayer" or "In game as spectator", Additional not "Lobby"). Only the host reports, and only with at least
/// two human players. The first states of a match come while it is still loading and have no players yet, so every
/// state of the match is checked until one qualifies; after that the match is reported. It counts as over when the
/// game leaves it (main menu, lobby, loading another game, lost connection).
/// </summary>
public sealed class MatchReporter
{
    public const int MinHumans = 2;

    private bool m_reported;

    /// <summary>True if <paramref name="p_State"/> should send the match webhook (once per match).</summary>
    public bool OnState(GameState p_State)
    {
        if (!IsInMatch(p_State))
        {
            m_reported = false;
            return false;
        }
        if (m_reported || !p_State.IsHost || (p_State.Humans < MinHumans))
        {
            return false;
        }
        m_reported = true;
        return true;
    }

    public static bool IsInMatch(GameState p_State) =>
        (p_State.StateType == GameState.FullType)
        && ((p_State.Details == "In multiplayer") || (p_State.Details == PresenceBuilder.InGameAsSpectator))
        && (p_State.Additional != "Lobby");
}
