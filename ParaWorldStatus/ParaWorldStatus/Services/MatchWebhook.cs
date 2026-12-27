using MIRAGE.Shared.Logging;
using ParaWorldStatus.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ParaWorldStatus.Services;

/// <summary>
/// Sends "Multiplayer match started" when the host's match starts and changes that same message to "Multiplayer match
/// ended" when the match is over (<see cref="MatchReporter"/>). Each match has its own <see cref="Session"/>: the ended
/// message always goes to the message id that the start message got, and only the replay written during that match is
/// attached (the game saves it on the host's end screen as DiscordState\match_replay.rpl). A replay over
/// <see cref="WebhookSender.MaxFileBytes"/> is not attached. If the start message failed, the ended message is posted
/// as a new message. A final result (a winner or a draw was announced) changes the message at once, after
/// <see cref="FinalResultDelay"/> so that the win of every team member is in (the latest result of the match is used).
/// The start message is only sent when the match still runs <see cref="StartDelay"/> after its start (5 minutes): a match
/// that crashes or is restarted at once, or a short match, sends nothing at all. When the game is ended from outside
/// (PWKiller, <see cref="OnGameClosed"/>) a reported match that still runs gets its "ended" message at once.
/// </summary>
public sealed class MatchWebhook(WebhookSender p_Sender, Func<Task<IReadOnlyDictionary<string, string>>> p_GetAssets, MapCatalog p_Maps, string p_Version, string p_StateDir, ILog p_Log)
{
    private readonly WebhookSender m_sender = p_Sender;
    private readonly Func<Task<IReadOnlyDictionary<string, string>>> m_getAssets = p_GetAssets;
    private readonly MapCatalog m_maps = p_Maps;
    private readonly string m_version = p_Version;
    private readonly string m_stateDir = p_StateDir;
    private readonly ILog m_log = p_Log;
    private readonly Lock m_lock = new();
    private Session? m_session;
    private Session? m_ending;
    private string m_lastStateLog = string.Empty;

    public MatchReporter Reporter { get; } = new();

    /// <summary>The only replay file taken from outside the DiscordState folder (the game saves it in its replay folder).</summary>
    public const string ReplayFileName = "MIRAGE_match_replay.rpl";

    /// <summary>For tests: the clock.</summary>
    public Func<DateTime> UtcNow { get; init; } = static () => DateTime.UtcNow;

    /// <summary>Wait after a final result before the message is changed (team members win one after another, the requested statistics arrive).</summary>
    public TimeSpan FinalResultDelay { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>The start message is sent only when the match still runs this long after it started (zero: at once).</summary>
    public TimeSpan StartDelay { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The game was ended from outside (PWKiller, the launcher; ParaWorldStatus is asked to finish): a reported match
    /// that is still running gets its "ended" message now, with the last result the host wrote; a final result that is
    /// waiting for <see cref="FinalResultDelay"/> is sent without waiting further. Returns the webhook calls to wait for
    /// (null if there are none).
    /// </summary>
    public Task? OnGameClosed()
    {
        lock (m_lock)
        {
            Task? waiting = null;
            Session? ending = m_ending;
            if (ending is not null)
            {
                _ = ending.Hurry.TrySetResult();
                waiting = ending.EndTask;
            }
            Session? session = m_session;
            GameState? result = Reporter.LastResult;
            bool reported = Reporter.GameClosed();
            m_session = null;
            if ((session is null) || !reported)
            {
                return waiting;
            }
            _ = session.Cancelled.TrySetResult();
            if (!session.Posted)
            {
                m_log.Info("Game closed before the match message was due: nothing sent.");
                return waiting;
            }
            session.Latest = result;
            m_log.Info("Game closed from outside (PWKiller): changing the match message.");
            session.EndTask = SendEndedAsync(session, TimeSpan.Zero, UtcNow());
            return (waiting is null) ? session.EndTask : Task.WhenAll(waiting, session.EndTask);
        }
    }

    /// <summary>The webhook calls of a state (null if it causes none); the caller runs it in the background.</summary>
    public Task? OnState(GameState p_State)
    {
        lock (m_lock)
        {
            LogState(p_State);
            Task? first = Handle(p_State);
            if (!Reporter.Restarted)
            {
                return first;
            }
            // A new match id (Retry): the old match ended, the same state may start the next one.
            Task? second = Handle(p_State);
            return (first is null) ? second : (second is null) ? first : Task.WhenAll(first, second);
        }
    }

    /// <summary>One log line whenever the match-relevant part of the state changes (to see what the game wrote).</summary>
    private void LogState(GameState p_State)
    {
        string line = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"State: {p_State.Details} / {p_State.Additional}, host {(p_State.IsHost ? 1 : 0)}, humans {p_State.Humans}, players {p_State.Players.Count} ({p_State.Players.Count(static p_P => p_P.Color >= 0)} with colour), match id '{p_State.MatchId}', result {(p_State.HasResult ? $"{p_State.Results.Count} players, {p_State.Results.Count(static p_R => p_R.Winner)} winners, duration {p_State.Duration}" : "none")}, final {(p_State.Final ? 1 : 0)}, replay '{p_State.Replay}'");
        if (line != m_lastStateLog)
        {
            m_lastStateLog = line;
            m_log.Info(line);
        }
    }

    private Task? Handle(GameState p_State)
    {
        MatchEvent matchEvent = Reporter.OnState(p_State);
        Session? ending = m_ending;
        if ((ending is not null) && ReferenceEquals(Reporter.StartState, ending.Start) && (Reporter.LastResult is not null))
        {
            ending.Latest = Reporter.LastResult;
        }
        switch (matchEvent)
        {
            case MatchEvent.Started:
            {
                Session session = new(p_State, UtcNow(), DateTime.Now) { ColorsSent = p_State.Players.Any(static p_P => p_P.Color >= 0) };
                m_session = session;
                if (StartDelay <= TimeSpan.Zero)
                {
                    m_log.Info($"Match started ({p_State.Humans} humans, {p_State.Players.Count} players): sending the match webhook.");
                    session.Posted = true;
                    session.MessageId = PostStartAsync(session);
                    return session.MessageId;
                }
                m_log.Info($"Match started ({p_State.Humans} humans, {p_State.Players.Count} players): the match webhook is sent if it still runs in {StartDelay.TotalMinutes:0.#} minutes.");
                return PostStartLaterAsync(session);
            }
            case MatchEvent.Ended:
            {
                Session? session = m_session;
                m_session = null;
                if (session is null)
                {
                    return null;
                }
                _ = session.Cancelled.TrySetResult();
                if (!session.Posted)
                {
                    m_log.Info($"Match ended within {StartDelay.TotalMinutes:0.#} minutes of its start: no match message.");
                    return null;
                }
                GameState? result = Reporter.LastResult;
                bool final = result?.Final == true;
                session.Latest = result;
                m_ending = final ? session : null;
                m_log.Info((result is null) ? "Match ended without a result: changing the match message." : final ? "Match decided: changing the match message." : "Match ended: changing the match message.");
                session.EndTask = SendEndedAsync(session, final ? FinalResultDelay : TimeSpan.Zero, UtcNow());
                return session.EndTask;
            }
            case MatchEvent.None:
            default:
                return RefreshStart(p_State);
        }
    }

    /// <summary>
    /// The players' colours may not be known yet when the start message is sent (the game writes -1 / no colour until the
    /// slots have them): when a later state of the same match has colours that the start message lacked, the start
    /// message is changed once with them (the ended message then has them too).
    /// </summary>
    private Task? RefreshStart(GameState p_State)
    {
        Session? session = m_session;
        if ((session is null) || session.ColorsSent || !MatchReporter.IsInMatch(p_State) || (p_State.MatchId != session.Start.MatchId))
        {
            return null;
        }
        if ((p_State.Players.Count != session.Start.Players.Count) || !p_State.Players.Any(static p_P => p_P.Color >= 0) || session.Start.Players.Any(static p_P => p_P.Color >= 0))
        {
            return null;
        }
        for (int i = 0; i < p_State.Players.Count; i++)
        {
            if (p_State.Players[i].Name != session.Start.Players[i].Name)
            {
                return null;
            }
        }
        session.ColorsSent = true;
        session.Start = session.Start with { Players = p_State.Players };
        m_log.Info("Player colours known: changing the start message.");
        return EditStartAsync(session);
    }

    private async Task EditStartAsync(Session p_Session)
    {
        string? id = (p_Session.MessageId is null) ? null : await p_Session.MessageId.ConfigureAwait(false);
        if (id is null)
        {
            return;
        }
        string? image = await GetImageAsync(p_Session.Start).ConfigureAwait(false);
        _ = await m_sender.EditAsync(id, MatchMessage.BuildJson(p_Session.Start, m_maps, p_Session.StartUtc, m_version, image)).ConfigureAwait(false);
    }

    /// <summary>Sends the start message after <see cref="StartDelay"/> if the match is still the running one.</summary>
    private async Task PostStartLaterAsync(Session p_Session)
    {
        _ = await Task.WhenAny(Task.Delay(StartDelay), p_Session.Cancelled.Task).ConfigureAwait(false);
        Task<string?> post;
        lock (m_lock)
        {
            if (!ReferenceEquals(m_session, p_Session) || p_Session.Cancelled.Task.IsCompleted)
            {
                return;
            }
            m_log.Info($"Match still running after {StartDelay.TotalMinutes:0.#} minutes: sending the match webhook.");
            p_Session.Posted = true;
            post = PostStartAsync(p_Session);
            p_Session.MessageId = post;
        }
        _ = await post.ConfigureAwait(false);
    }

    private async Task<string?> PostStartAsync(Session p_Session)
    {
        string? image = await GetImageAsync(p_Session.Start).ConfigureAwait(false);
        return await m_sender.PostAsync(MatchMessage.BuildJson(p_Session.Start, m_maps, p_Session.StartUtc, m_version, image)).ConfigureAwait(false);
    }

    private async Task SendEndedAsync(Session p_Session, TimeSpan p_Delay, DateTime p_EndUtc)
    {
        if (p_Delay > TimeSpan.Zero)
        {
            _ = await Task.WhenAny(Task.Delay(p_Delay), p_Session.Hurry.Task).ConfigureAwait(false);
        }
        GameState? result;
        lock (m_lock)
        {
            result = p_Session.Latest;
            if (ReferenceEquals(m_ending, p_Session))
            {
                m_ending = null;
            }
        }
        string? id = (p_Session.MessageId is null) ? null : await p_Session.MessageId.ConfigureAwait(false);
        string? image = await GetImageAsync(p_Session.Start).ConfigureAwait(false);
        string? replay = FindReplay(result, p_Session.StartUtc);
        if (replay is not null)
        {
            replay = await WaitUntilWrittenAsync(replay).ConfigureAwait(false);
        }
        string? name = (replay is null) ? null : MatchMessage.ReplayName(p_Session.Start, result, m_maps, p_Session.StartLocal);
        m_log.Info($"Match result: {(result is null ? "none" : (result.Final ? "final" : "end screen"))}, {result?.Results.Count ?? 0} players, replay {(replay is null ? "none" : name)}.");
        string json = MatchMessage.BuildEndedJson(p_Session.Start, result, m_maps, p_Session.StartUtc, p_EndUtc, m_version, image, name);
        // Fallbacks, so that the result always arrives: without the replay, then as a new message.
        if ((id is not null) && await m_sender.EditAsync(id, json, replay, name).ConfigureAwait(false))
        {
            return;
        }
        string plain = (replay is null) ? json : MatchMessage.BuildEndedJson(p_Session.Start, result, m_maps, p_Session.StartUtc, p_EndUtc, m_version, image, null);
        if (replay is not null)
        {
            m_log.Warn("Match message with the replay failed: trying without it.");
            if ((id is not null) && await m_sender.EditAsync(id, plain).ConfigureAwait(false))
            {
                return;
            }
            if ((id is null) && (await m_sender.PostAsync(json, replay, name).ConfigureAwait(false) is not null))
            {
                return;
            }
        }
        _ = await m_sender.PostAsync(plain).ConfigureAwait(false);
    }

    /// <summary>
    /// The replay the end screen named, if it is in the DiscordState folder, was written after the match started and is
    /// at most <see cref="WebhookSender.MaxFileBytes"/>; else null.
    /// </summary>
    public string? FindReplay(GameState? p_Result, DateTime p_StartUtc)
    {
        if ((p_Result is null) || string.IsNullOrWhiteSpace(p_Result.Replay))
        {
            return null;
        }
        string given = p_Result.Replay.Trim();
        string fileName = Path.GetFileName(given);
        string path;
        if ((fileName.Length > 0) && (fileName == given))
        {
            path = Path.Combine(m_stateDir, fileName);      // older game scripts: a file in the DiscordState folder
        }
        else if (Path.IsPathRooted(given) && string.Equals(fileName, ReplayFileName, StringComparison.OrdinalIgnoreCase))
        {
            path = given;                                     // the game's replay folder, only this one file name
        }
        else
        {
            m_log.Warn($"Replay name ignored: {p_Result.Replay}");
            return null;
        }
        try
        {
            FileInfo file = new(path);
            if (!file.Exists)
            {
                m_log.Info("No replay file for the match.");
                return null;
            }
            if (file.LastWriteTimeUtc < p_StartUtc.AddMinutes(-1))
            {
                m_log.Info("The replay file is from an earlier match: not attached.");
                return null;
            }
            if (file.Length > WebhookSender.MaxFileBytes)
            {
                m_log.Info($"Replay too large to attach ({file.Length} bytes).");
                return null;
            }
            return file.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            m_log.Warn($"Replay can't be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>The game may still be writing the replay: wait until its size stays the same for a second (at most
    /// 10 s), then check the size limit again.</summary>
    private async Task<string?> WaitUntilWrittenAsync(string p_File)
    {
        try
        {
            long size = new FileInfo(p_File).Length;
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                long now = new FileInfo(p_File).Length;
                if ((now == size) && (now > 0))
                {
                    break;
                }
                size = now;
            }
            return ((size > 0) && (size <= WebhookSender.MaxFileBytes)) ? p_File : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            m_log.Warn($"Replay can't be read: {ex.Message}");
            return null;
        }
    }

    private async Task<string?> GetImageAsync(GameState p_State) => MatchMessage.GetMapImageUrl(await m_getAssets().ConfigureAwait(false), m_maps, p_State);

    private sealed class Session(GameState p_Start, DateTime p_StartUtc, DateTime p_StartLocal)
    {
        public GameState Start { get; set; } = p_Start;

        /// <summary>The start message was changed once to add the player colours.</summary>
        public bool ColorsSent { get; set; }

        public DateTime StartUtc { get; } = p_StartUtc;

        public DateTime StartLocal { get; } = p_StartLocal;

        public Task<string?>? MessageId { get; set; }

        /// <summary>The result the ended message shows (updated until it is sent).</summary>
        public GameState? Latest { get; set; }

        /// <summary>The start message was sent (or is being sent); false while <see cref="StartDelay"/> runs.</summary>
        public bool Posted { get; set; }

        /// <summary>Set when the match ended or the game was closed: the waiting start message is not sent.</summary>
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Set when the game is closed: a final result doesn't wait for <see cref="FinalResultDelay"/> any longer.</summary>
        public TaskCompletionSource Hurry { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The "ended" webhook calls, once started.</summary>
        public Task? EndTask { get; set; }
    }
}
