using MIRAGE.Shared;
using MIRAGE.Shared.Cfg;
using MIRAGE.Shared.Logging;
using MIRAGE.Shared.Processes;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PWKiller.Core;

/// <summary>What PWKiller does, without the window (the window is only the button of the user mode).</summary>
public sealed class KillerActions(GamePaths p_Paths, ILog p_Log)
{
    private readonly GamePaths m_paths = p_Paths;
    private readonly ILog m_log = p_Log;

    /// <summary>Ends Paraworld.exe, PWClient.exe, PWServer.exe and the Discord status, then resets UseUslCPP.</summary>
    public void KillGame()
    {
        KillGameAndStatus();
        _ = ResetServerScripts();
    }

    /// <summary>
    /// Ends the game's processes first, then asks ParaWorldStatus to finish (it sends the "match ended" message of a match
    /// it reported, then exits; <see cref="DiscordStatusFinish"/>) and ends it if it is still running.
    /// </summary>
    private void KillGameAndStatus()
    {
        _ = GameProcesses.KillAll(GameProcesses.All, m_log);
        FinishStatus();
    }

    private void FinishStatus()
    {
        _ = DiscordStatusFinish.Request(DiscordStatusFinish.DefaultWait, m_log);
        _ = GameProcesses.KillAll([GameProcesses.DiscordStatus], m_log);
    }

    /// <summary>
    /// Background mode (<c>--watch</c>, started hidden by the launcher with the game):
    /// <list type="number">
    /// <item>waits until PWClient.exe runs, then opens the PWKiller window;</item>
    /// <item>when PWClient.exe is gone (closed or crashed), ends the rest of the game;</item>
    /// <item>once PWServer.exe has run (it can start at any time), also ends the rest when PWServer.exe is gone;</item>
    /// <item>then resets UseUslCPP and closes the PWKiller window.</item>
    /// </list>
    /// </summary>
    public async Task WatchAsync(CancellationToken p_Token = default)
    {
        using GameProcessProbe probe = new();
        GameSessionWatcher watcher = new(probe)
        {
            ClientStarted = () =>
            {
                m_log.Info("PWClient.exe started.");
                _ = StartWindow();
            },
            ServerStarted = () => m_log.Info("PWServer.exe started."),
            ServerEnded = p_Code => m_log.Info($"PWServer.exe ended normally (exit code {FormatExitCode(p_Code)}); PWClient.exe goes on."),
            ServerCrashed = p_Code => m_log.Warn($"PWServer.exe ended with error code {FormatExitCode(p_Code)}."),
        };
        WatchEnd end = await watcher.WatchAsync(p_Token).ConfigureAwait(false);
        switch (end)
        {
            case WatchEnd.ClientGone:
                m_log.Info("PWClient.exe is gone (closed or crashed): ending the rest of the game.");
                KillGameAndStatus();
                break;
            case WatchEnd.ServerGone:
                m_log.Info("PWServer.exe crashed (or a dedicated server ended): ending the rest of the game.");
                KillGameAndStatus();
                break;
            default:
                m_log.Info("The game didn't start.");
                FinishStatus();
                break;
        }
        _ = ResetServerScripts();
        CloseOtherKillers();
    }

    private static string FormatExitCode(int? p_Code) => p_Code is int code ? $"0x{code:X8} ({code})" : "unknown";

    /// <summary>Opens the PWKiller window (user mode). Only one window can run (mutex).</summary>
    public bool StartWindow()
    {
        if (!File.Exists(m_paths.PWKillerExe))
        {
            m_log.Warn($"{m_paths.PWKillerExe} not found.");
            return false;
        }
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(m_paths.PWKillerExe)
            {
                WorkingDirectory = m_paths.ToolsDir,
                UseShellExecute = false,
            });
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            m_log.Error($"Could not start the PWKiller window: {ex.Message}");
            return false;
        }
    }

    /// <summary>The "Kill PW processes" button of the launcher: everything at once, and the PWKiller window too.</summary>
    public void KillAll()
    {
        KillGame();
        CloseOtherKillers();
    }

    /// <summary>Sets Pest/Server/UseUslCPP back to '1' (the compiled scripts of the original game).</summary>
    public bool ResetServerScripts()
    {
        if (!File.Exists(m_paths.SettingsCfg))
        {
            m_log.Warn($"{m_paths.SettingsCfg} not found, UseUslCPP not reset.");
            return false;
        }
        try
        {
            if (GameSettings.SetValue(m_paths.SettingsCfg, GameSettings.UseUslCpp, "1"))
            {
                m_log.Info("UseUslCPP set to 1.");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CfgParseException)
        {
            m_log.Error($"Could not reset UseUslCPP in {m_paths.SettingsCfg}: {ex.Message}");
            return false;
        }
    }

    private void CloseOtherKillers() => GameProcesses.KillAll([GameProcesses.PWKiller], m_log);
}