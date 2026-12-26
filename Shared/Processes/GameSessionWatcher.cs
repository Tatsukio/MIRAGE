using System;
using System.Threading;
using System.Threading.Tasks;

namespace MIRAGE.Shared.Processes;

/// <summary>Why <see cref="GameSessionWatcher.WatchAsync"/> returned.</summary>
public enum WatchEnd
{
    /// <summary>Neither PWClient.exe nor PWServer.exe appeared.</summary>
    NeverStarted,

    /// <summary>PWClient.exe ran and is gone (closed or crashed).</summary>
    ClientGone,

    /// <summary>PWServer.exe crashed (ended with an error code), or a dedicated server's PWServer.exe is gone.</summary>
    ServerGone,
}

/// <summary>What the watcher needs to know about the game's processes (<see cref="GameProcessProbe"/>, or a fake in tests).</summary>
public interface IProcessProbe
{
    /// <summary>Whether a process with this name (without ".exe") runs.</summary>
    bool IsRunning(string p_Name);

    /// <summary>Remembers the running processes with this name, so that their exit code can be read after they ended.</summary>
    void Track(string p_Name);

    /// <summary>The exit code of the tracked process with this name that ended last; null if it is not known.</summary>
    int? GetExitCode(string p_Name);
}

/// <summary>
/// Watches one game session for PWKiller --watch:
/// <list type="number">
/// <item>waits until PWClient.exe runs (while Paraworld.exe is still starting, without a time limit);</item>
/// <item>from then on: ends when PWClient.exe is gone;</item>
/// <item>PWServer.exe can start and end any number of times (a game ends, the client goes back to the menu).
/// A PWServer.exe that ends with exit code 0, or with an exit code that can't be read, is a normal end and the watch
/// goes on. One that ends with an error code (e.g. 0xC0000005 after a crash) ends the session.</item>
/// </list>
/// A dedicated server (PWServer.exe without PWClient.exe) ends when PWServer.exe is gone.
/// "Gone" means missing for <see cref="ExitConfirmTime"/> in a row.
/// </summary>
public sealed class GameSessionWatcher
{
    private readonly IProcessProbe m_probe;
    private readonly Func<TimeSpan, CancellationToken, Task> m_delay;

    public GameSessionWatcher(IProcessProbe p_Probe, Func<TimeSpan, CancellationToken, Task>? p_Delay = null)
    {
        m_probe = p_Probe;
        m_delay = p_Delay ?? Task.Delay;
    }

    /// <summary>Only "is it running" is known: every PWServer.exe end counts as normal (exit code unknown).</summary>
    public GameSessionWatcher(Func<string, bool> p_IsRunning, Func<TimeSpan, CancellationToken, Task>? p_Delay = null)
        : this(new RunningOnlyProbe(p_IsRunning), p_Delay)
    {
    }

    /// <summary>How long to wait for the game when Paraworld.exe isn't running either (default 60 s).</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The longest wait for PWClient.exe / PWServer.exe while Paraworld.exe runs (default 10 min).</summary>
    public TimeSpan MaxStartWait { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A process must be missing this long in a row to count as gone (default 3 s).</summary>
    public TimeSpan ExitConfirmTime { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Called once, when PWClient.exe is seen for the first time.</summary>
    public Action? ClientStarted { get; init; }

    /// <summary>Called each time PWServer.exe starts.</summary>
    public Action? ServerStarted { get; init; }

    /// <summary>Called when PWServer.exe ended normally while PWClient.exe goes on (exit code, null = unknown).</summary>
    public Action<int?>? ServerEnded { get; init; }

    /// <summary>Called when PWServer.exe ended with an error code; the session ends.</summary>
    public Action<int>? ServerCrashed { get; init; }

    public async Task<WatchEnd> WatchAsync(CancellationToken p_Token = default)
    {
        // 1. Start: until PWClient.exe (or, for a dedicated server, PWServer.exe) runs.
        TimeSpan withoutLauncher = TimeSpan.Zero;
        TimeSpan total = TimeSpan.Zero;
        while (!m_probe.IsRunning(GameProcesses.Client) && !m_probe.IsRunning(GameProcesses.Server))
        {
            bool starting = m_probe.IsRunning(GameProcesses.Launcher);
            if ((!starting && withoutLauncher >= StartTimeout) || total >= MaxStartWait)
            {
                return WatchEnd.NeverStarted;
            }
            await m_delay(PollInterval, p_Token).ConfigureAwait(false);
            total += PollInterval;
            if (!starting)
            {
                withoutLauncher += PollInterval;
            }
        }

        // 2. The session.
        bool clientSeen = false;
        bool serverRuns = false;
        TimeSpan clientMissing = TimeSpan.Zero;
        TimeSpan serverMissing = TimeSpan.Zero;
        while (true)
        {
            bool client = m_probe.IsRunning(GameProcesses.Client);
            bool server = m_probe.IsRunning(GameProcesses.Server);
            if (client && !clientSeen)
            {
                clientSeen = true;
                ClientStarted?.Invoke();
            }
            if (server)
            {
                if (!serverRuns)
                {
                    serverRuns = true;
                    ServerStarted?.Invoke();
                }
                m_probe.Track(GameProcesses.Server);
            }
            clientMissing = clientSeen && !client ? clientMissing + PollInterval : TimeSpan.Zero;
            serverMissing = serverRuns && !server ? serverMissing + PollInterval : TimeSpan.Zero;
            if (clientMissing >= ExitConfirmTime)
            {
                return WatchEnd.ClientGone;
            }
            if (serverMissing >= ExitConfirmTime)
            {
                if (!clientSeen)
                {
                    return WatchEnd.ServerGone;     // dedicated server
                }
                int? exitCode = m_probe.GetExitCode(GameProcesses.Server);
                if (exitCode is int code && code != 0)
                {
                    ServerCrashed?.Invoke(code);
                    return WatchEnd.ServerGone;
                }
                // A normal end (the game is over, the client is back in the menu): watch on.
                ServerEnded?.Invoke(exitCode);
                serverRuns = false;
                serverMissing = TimeSpan.Zero;
            }
            await m_delay(PollInterval, p_Token).ConfigureAwait(false);
        }
    }

    private sealed class RunningOnlyProbe(Func<string, bool> p_IsRunning) : IProcessProbe
    {
        public bool IsRunning(string p_Name) => p_IsRunning(p_Name);

        public void Track(string p_Name)
        {
        }

        public int? GetExitCode(string p_Name) => null;
    }
}
