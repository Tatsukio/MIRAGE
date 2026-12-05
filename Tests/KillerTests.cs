using MIRAGE.Shared.Cfg;
using MIRAGE.Shared.Processes;
using PWKiller.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MIRAGE.Tools.Tests;

internal static class KillerTests
{
    [Test]
    private static void Modes()
    {
        Assert.Equal(KillerMode.User, KillerModeParser.Parse([]));
        Assert.Equal(KillerMode.Watch, KillerModeParser.Parse(["--watch"]));
        Assert.Equal(KillerMode.Watch, KillerModeParser.Parse(["-SSSOffAfterPWExit"]), "old argument");
        Assert.Equal(KillerMode.KillAll, KillerModeParser.Parse(["-KillAll"]), "old argument");
        Assert.Equal(KillerMode.KillAll, KillerModeParser.Parse(["--kill-all"]));
        Assert.Equal(KillerMode.Invalid, KillerModeParser.Parse(["--watch", "x"]));
        Assert.Equal(KillerMode.Invalid, KillerModeParser.Parse(["/x"]));
        Assert.True(KillerModeParser.MutexName(KillerMode.User) != KillerModeParser.MutexName(KillerMode.Watch));
    }

    /// <summary>A fake process list: one entry per poll, e.g. "L", "C", "CS" (Paraworld, PWClient, PWServer).</summary>
    private sealed class FakeProbe(Func<string> p_Current, int?[] p_ServerExitCodes) : IProcessProbe
    {
        private int m_ended;

        public List<string> Tracked { get; } = [];

        public bool IsRunning(string p_Name)
        {
            string s = p_Current();
            return p_Name switch
            {
                GameProcesses.Launcher => s.Contains('L'),
                GameProcesses.Client => s.Contains('C'),
                GameProcesses.Server => s.Contains('S'),
                _ => false,
            };
        }

        public void Track(string p_Name) => Tracked.Add(p_Name);

        /// <summary>The exit codes of the 1st, 2nd ... PWServer.exe that ended (null = unknown).</summary>
        public int? GetExitCode(string p_Name) =>
            p_Name == GameProcesses.Server && m_ended < p_ServerExitCodes.Length ? p_ServerExitCodes[m_ended++] : null;
    }

    private static GameSessionWatcher Watcher(string[] p_Polls, List<string> p_Events, params int?[] p_ServerExitCodes)
    {
        int poll = 0;
        string Current() => p_Polls[Math.Min(poll, p_Polls.Length - 1)];
        return new GameSessionWatcher(new FakeProbe(Current, p_ServerExitCodes), (_, _) =>
        {
            poll++;
            p_Events.Add("poll" + poll);
            return Task.CompletedTask;
        })
        {
            StartTimeout = TimeSpan.FromSeconds(5),
            MaxStartWait = TimeSpan.FromSeconds(30),
            ClientStarted = () => p_Events.Add("client@" + poll),
            ServerStarted = () => p_Events.Add("server@" + poll),
            ServerEnded = p_Code => p_Events.Add("serverEnded:" + (p_Code?.ToString() ?? "?") + "@" + poll),
            ServerCrashed = p_Code => p_Events.Add("serverCrashed:" + p_Code + "@" + poll),
        };
    }

    /// <summary>Paraworld.exe starts slowly (longer than the start timeout), then PWClient; PWClient is closed.</summary>
    [Test]
    private static async Task WatcherWaitsForPWClientAndEndsWhenItIsGone()
    {
        List<string> ev = [];
        string[] polls = ["", "L", "L", "L", "L", "L", "L", "L", "LC", "C", "C", "", "", "", ""];
        Assert.Equal(WatchEnd.ClientGone, await Watcher(polls, ev).WatchAsync());
        Assert.True(ev.Contains("client@8"), "window opened when PWClient appeared, not before");
        Assert.Equal("poll13", ev[^1], "gone for 3 polls in a row");
    }

    /// <summary>A short gap (e.g. a hand-over) doesn't count.</summary>
    [Test]
    private static async Task WatcherBridgesShortGaps()
    {
        List<string> ev = [];
        string[] polls = ["C", "", "", "C", "C", "", "", "", ""];
        Assert.Equal(WatchEnd.ClientGone, await Watcher(polls, ev).WatchAsync());
        Assert.Equal("poll7", ev[^1]);
    }

    /// <summary>PWServer starts later; when it crashes (error exit code), the session ends although PWClient still runs.</summary>
    [Test]
    private static async Task WatcherEndsWhenPWServerCrashes()
    {
        List<string> ev = [];
        string[] polls = ["C", "C", "C", "CS", "CS", "CS", "C", "C", "C", "C"];
        Assert.Equal(WatchEnd.ServerGone, await Watcher(polls, ev, unchecked((int)0xC0000005)).WatchAsync());
        Assert.True(ev.Contains("server@3"));
        Assert.Equal("serverCrashed:-1073741819@8", ev[^1], "gone for 3 polls, then the exit code is read");

        // PWClient crashes while PWServer runs.
        ev.Clear();
        polls = ["CS", "CS", "S", "S", "S", "S"];
        Assert.Equal(WatchEnd.ClientGone, await Watcher(polls, ev).WatchAsync());
    }

    /// <summary>
    /// PWServer.exe ends normally (exit code 0) when a game is over and the client goes back to the menu: the watch goes
    /// on, a new PWServer.exe is watched again, and the session ends with PWClient.exe.
    /// </summary>
    [Test]
    private static async Task WatcherGoesOnWhenPWServerEndsNormally()
    {
        List<string> ev = [];
        string[] polls = ["C", "CS", "CS", "C", "C", "C", "C", "CS", "CS", "C", "C", "C", "C", "", "", "", ""];
        Assert.Equal(WatchEnd.ClientGone, await Watcher(polls, ev, 0, null).WatchAsync());
        Assert.True(ev.Contains("serverEnded:0@5"), "1st game: exit code 0");
        Assert.True(ev.Contains("server@7"), "2nd game: PWServer.exe is watched again");
        Assert.True(ev.Contains("serverEnded:?@11"), "an unknown exit code counts as normal");
        Assert.Equal("poll15", ev[^1]);

        // A crash of the second server ends the session.
        ev.Clear();
        Assert.Equal(WatchEnd.ServerGone, await Watcher(polls, ev, 0, 3).WatchAsync());
        Assert.True(ev.Contains("serverCrashed:3@11"));
    }

    /// <summary>Without PWServer ever running, only PWClient counts.</summary>
    [Test]
    private static async Task WatcherIgnoresAMissingPWServer()
    {
        List<string> ev = [];
        string[] polls = ["C", "C", "C", "C", "C", "", "", ""];
        Assert.Equal(WatchEnd.ClientGone, await Watcher(polls, ev).WatchAsync());
        Assert.False(ev.Exists(static e => e.StartsWith("server", StringComparison.Ordinal)));
    }

    /// <summary>A dedicated server: PWServer.exe without PWClient.exe.</summary>
    [Test]
    private static async Task WatcherDedicatedServer()
    {
        List<string> ev = [];
        string[] polls = ["L", "LS", "S", "S", "S", "", "", ""];
        Assert.Equal(WatchEnd.ServerGone, await Watcher(polls, ev).WatchAsync());
        Assert.False(ev.Exists(static e => e.StartsWith("client", StringComparison.Ordinal)), "no PWKiller window");
    }

    [Test]
    private static async Task WatcherGivesUpIfTheGameNeverStarts()
    {
        List<string> ev = [];
        Assert.Equal(WatchEnd.NeverStarted, await Watcher([""], ev).WatchAsync());
        Assert.Equal(5, ev.Count, "StartTimeout 5 s");

        ev.Clear();
        Assert.Equal(WatchEnd.NeverStarted, await Watcher(["L"], ev).WatchAsync());
        Assert.Equal(30, ev.Count, "Paraworld.exe hangs: MaxStartWait 30 s");

        using CancellationTokenSource cts = new();
        cts.Cancel();
        GameSessionWatcher cancelled = new(static _ => true);
        bool threw = false;
        try
        {
            _ = await cancelled.WatchAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            threw = true;
        }
        Assert.True(threw);
    }

    [Test]
    private static void ResetServerScriptsAndTexts()
    {
        using FakeGame game = new();
        KillerActions actions = new(game.Paths, game.Log);
        _ = GameSettings.SetValue(game.Paths.SettingsCfg, GameSettings.UseUslCpp, "0");
        Assert.True(actions.ResetServerScripts());
        Assert.Equal("1", CfgDocument.Load(game.Paths.SettingsCfg).Get(GameSettings.UseUslCpp));

        File.WriteAllText(game.Paths.SettingsCfg, "Root {");
        Assert.False(actions.ResetServerScripts(), "a damaged Settings.cfg is reported, not overwritten");
        Assert.Equal("Root {", File.ReadAllText(game.Paths.SettingsCfg));

        Assert.Equal(KillerTexts.English, KillerTexts.Load(game.Paths), "no Locale.json");
        _ = game.Dir.File("Paraworld/Tools/MIRAGE Launcher/Locale.json", "{ \"UK\": { \"PWKillerTitleText\": \"T\", \"PWKillerButtonText\": \"B\" } }");
        Assert.Equal(new KillerTexts("T", "B"), KillerTexts.Load(game.Paths));
    }
}