using MIRAGE.Shared.Logging;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MIRAGE.Shared.Processes;

/// <summary>
/// Asking a running ParaWorldStatus to finish before it is ended: it sends the "match ended" message of a reported match
/// that is still running (the game was ended from outside, e.g. by PWKiller) and exits by itself. Used by PWKiller and
/// the launcher before they end ParaWorldStatus; ParaWorldStatus waits on <see cref="EventName"/>.
/// </summary>
public static class DiscordStatusFinish
{
    /// <summary>The named event ParaWorldStatus waits on (per Windows session).</summary>
    public const string EventName = @"Local\MIRAGE_ParaWorldStatus_Finish";

    /// <summary>How long PWKiller and the launcher wait for ParaWorldStatus to send the message and exit.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Signals a running ParaWorldStatus and waits until it has exited, at most <paramref name="p_Wait"/>. Returns true if
    /// none runs or all exited by themselves; false if one is still running (older version without the event, or it took
    /// too long): the caller ends it as before.
    /// </summary>
    public static bool Request(TimeSpan p_Wait, ILog? p_Log)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(GameProcesses.DiscordStatus);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
        {
            return true;
        }
        try
        {
            if (processes.Length == 0)
            {
                return true;
            }
            try
            {
                using EventWaitHandle finish = EventWaitHandle.OpenExisting(EventName);
                _ = finish.Set();
            }
            catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or PlatformNotSupportedException or IOException)
            {
                p_Log?.Info($"ParaWorldStatus can't be asked to finish ({ex.GetType().Name}): it is ended directly.");
                return false;
            }
            p_Log?.Info("Asked ParaWorldStatus to finish (match message), waiting for it to exit.");
            DateTime until = DateTime.UtcNow + p_Wait;
            bool allExited = true;
            foreach (Process process in processes)
            {
                try
                {
                    TimeSpan left = until - DateTime.UtcNow;
                    if (!process.WaitForExit((left > TimeSpan.Zero) ? (int)left.TotalMilliseconds : 0))
                    {
                        allExited = false;
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    _ = ex;
                    // Gone or no access: KillAll handles what is left.
                }
            }
            p_Log?.Info(allExited ? "ParaWorldStatus finished." : "ParaWorldStatus didn't finish in time: it is ended.");
            return allExited;
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }
}
