using ParaWorldStatus.Models;

namespace ParaWorldStatus.Services;

/// <summary>What a state means for the match webhook.</summary>
public enum MatchEvent
{
    None,

    /// <summary>The match started: send "Multiplayer match started".</summary>
    Started,

    /// <summary>The reported match is over: change its message to "Multiplayer match ended".</summary>
    Ended,
}

/// <summary>
/// Decides when a multiplayer match has started: a state of a network multiplayer game that is not the lobby
/// ("In multiplayer" or "In game as spectator", Additional not "Lobby"). Only the host reports, and only with at least
/// two human players. The first states of a match come while it is still loading and have no players yet, so every
/// state of the match is checked until one qualifies; after that the match is reported. It counts as over when the
/// game leaves it (main menu, lobby, loading another game, lost connection); <see cref="MatchEvent.Ended"/> comes only
/// for a match that was reported, with the last result the host's end screen wrote (<see cref="LastResult"/>).
/// It also comes at once when a state of the match has the final result (<see cref="GameState.Final"/>: a winner or a draw
/// was announced, also while the host only watches after a defeat); the match then doesn't end a second time when the
/// game leaves it. A new <see cref="GameState.MatchId"/> (Retry, next game without the menu) ends the reported match and
/// starts the next one: <see cref="Restarted"/> is set, call <see cref="OnState"/> again with the same state.
/// A match that is already running when ParaWorldStatus starts is never reported: its state file can be left over from
/// a game that crashed (or was reported by the ParaWorldStatus that ran before), see <see cref="IgnoreRunningMatch"/>.
/// </summary>
public sealed class MatchReporter
{
    public const int MinHumans = 2;

    private bool m_handled;
    private bool m_started;
    private bool m_ended;
    private bool m_ignoreRunning;
    private string m_matchId = string.Empty;

    /// <summary>The last <see cref="OnState"/> saw a new match id: check the same state again for the next match.</summary>
    public bool Restarted { get; private set; }

    /// <summary>The state that started the reported match.</summary>
    public GameState? StartState { get; private set; }

    /// <summary>The last state of the reported match that had a result (end screen); null if none came.</summary>
    public GameState? LastResult { get; private set; }

    /// <summary>
    /// While set, a match state counts as already reported. Set it before the first state is read and clear it with
    /// <see cref="StopIgnoring"/> right after, so only the state found at start-up is skipped.
    /// </summary>
    public void IgnoreRunningMatch() => m_ignoreRunning = true;

    public void StopIgnoring() => m_ignoreRunning = false;

    public MatchEvent OnState(GameState p_State)
    {
        Restarted = false;
        if (!IsInMatch(p_State))
        {
            return Leave();
        }
        if ((m_matchId.Length > 0) && (p_State.MatchId.Length > 0) && (p_State.MatchId != m_matchId))
        {
            // Another match was loaded without the game leaving the match states (Retry): end the old one first.
            Restarted = true;
            m_matchId = p_State.MatchId;
            return Leave();
        }
        if (p_State.MatchId.Length > 0)
        {
            m_matchId = p_State.MatchId;
        }
        if (m_ignoreRunning)
        {
            m_handled = true;
        }
        if (m_started && p_State.HasResult)
        {
            LastResult = p_State;
            if (p_State.Final && !m_ended)
            {
                m_ended = true;
                return MatchEvent.Ended;
            }
        }
        if (m_handled || !p_State.IsHost || (p_State.Humans < MinHumans))
        {
            return MatchEvent.None;
        }
        m_handled = true;
        m_started = true;
        m_ended = false;
        StartState = p_State;
        LastResult = p_State.HasResult ? p_State : null;
        return MatchEvent.Started;
    }

    /// <summary>
    /// The game was ended from outside (ParaWorldStatus is asked to finish): forget the match. Returns true if a reported
    /// match was running and had not ended yet (its "ended" message is still due).
    /// </summary>
    public bool GameClosed()
    {
        bool open = m_started && !m_ended;
        m_handled = false;
        m_started = false;
        m_ended = false;
        m_matchId = string.Empty;
        return open;
    }

    private MatchEvent Leave()
    {
        bool ended = m_started && !m_ended;
        m_handled = false;
        m_started = false;
        m_ended = false;
        if (!Restarted)
        {
            m_matchId = string.Empty;
        }
        return ended ? MatchEvent.Ended : MatchEvent.None;
    }

    public static bool IsInMatch(GameState p_State) =>
        (p_State.StateType == GameState.FullType)
        && ((p_State.Details == "In multiplayer") || (p_State.Details == PresenceBuilder.InGameAsSpectator))
        && (p_State.Additional != "Lobby");
}
