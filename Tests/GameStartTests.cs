using MIRAGE.Shared.Cfg;
using MIRAGE_Launcher.Models;
using MIRAGE_Launcher.Services;
using System.IO;
using System.Linq;

namespace MIRAGE.Tools.Tests;

internal static class GameStartTests
{
    [Test]
    private static void MissingExeStopsTheStart()
    {
        using Setup setup = new();
        File.Delete(setup.Game.Paths.GetGameExe("PWServer"));
        Assert.False(setup.Start.Start(GameMode.Game));
        Assert.True(setup.Dialogs.Messages.Single().StartsWith("ERROR LogMessage#15", System.StringComparison.Ordinal), setup.Dialogs.Messages.Single());
        Assert.True(setup.Dialogs.Messages.Single().Contains("PWServer.exe", System.StringComparison.Ordinal));
        Assert.Equal("1", setup.UseUslCpp, "Settings.cfg not touched");
    }

    [Test]
    private static void PEST_ControlMismatchAsks()
    {
        using Setup setup = new();
        setup.Settings.Settings.PEST_Control.Hashes["PWClient.exe"] = ["0000"];
        Assert.False(setup.Start.Start(GameMode.Game));
        Assert.True(setup.Dialogs.Messages.Single().StartsWith("ERROR LogMessage#16", System.StringComparison.Ordinal));
        Assert.Equal("1", setup.UseUslCpp);
    }

    [Test]
    private static void MissingAddonStopsTheStart()
    {
        using Setup setup = new();
        setup.Addons.SetEnabled("BoosterPack3", false);
        Assert.False(setup.Start.Start(GameMode.Game));
        string message = setup.Dialogs.Messages.Single();
        Assert.True(message.StartsWith("ERROR LogMessage#14", System.StringComparison.Ordinal) && message.Contains(" - BoosterPack3", System.StringComparison.Ordinal), message);
    }

    /// <summary>All checks pass; starting the fake exe fails, so UseUslCPP must be set back to 1.</summary>
    [Test]
    private static void FailedStartResetsUseUslCpp()
    {
        using Setup setup = new();
        setup.Settings.Settings.PEST_Control.Hashes["Paraworld.exe"] = [FakeGame.Sha256("Paraworld exe")];
        _ = setup.Game.Dir.File("Temp/old.bin", "x");
        Assert.False(setup.Start.Start(GameMode.MapEditor));
        Assert.True(setup.Dialogs.Messages[0].StartsWith("WARN LogMessage#17", System.StringComparison.Ordinal), "no translated videos: shown once");
        Assert.True(setup.Settings.Settings.Launcher.SkipVideoCheck);
        Assert.True(setup.Dialogs.Messages[1].StartsWith("ERROR LogMessage#19", System.StringComparison.Ordinal), setup.Dialogs.Messages[1]);
        Assert.False(File.Exists(Path.Combine(setup.Game.Paths.CacheDir, "old.bin")), "cache cleared");
        Assert.Equal("1", setup.UseUslCpp);
        Assert.True(setup.Game.Log.Lines.Any(static l => l.Contains("Starting PWClient.exe -leveled -enable BoosterPack3 -enable MIRAGE", System.StringComparison.Ordinal)), string.Join('\n', setup.Game.Log.Lines));

        setup.Dialogs.Messages.Clear();
        _ = setup.Start.Start(GameMode.Game);
        Assert.False(setup.Dialogs.Messages.Any(static m => m.StartsWith("WARN LogMessage#17", System.StringComparison.Ordinal)), "only once");
    }

    [Test]
    private static void JoinNeedsTheServerAddons()
    {
        using Setup setup = new();
        Assert.False(setup.Start.JoinServer("1.2.3.4#MIRAGE|Wintermod"));
        Assert.True(setup.Dialogs.Messages.Single().Contains("Wintermod", System.StringComparison.Ordinal));
        setup.Dialogs.Messages.Clear();
        Assert.False(setup.Start.JoinServer("1.2.3.4 -x#MIRAGE"));
        Assert.True(setup.Dialogs.Messages.Single().StartsWith("ERROR LogMessage#20", System.StringComparison.Ordinal));
    }

    /// <summary>Joining keeps the player's own enabled locale add-ons, but must not turn on disabled ones.</summary>
    [Test]
    private static void JoinPassesOnlyEnabledLocaleAddons()
    {
        using Setup setup = new();
        _ = setup.Game.Dir.File("Paraworld/Data/Info/ReColor.info", "id ReColor\nrequires BoosterPack3\ntype locale\n");
        _ = setup.Game.Dir.File("Paraworld/Data/Info/UIfor4K.info", "id UIfor4K\nrequires MIRAGE\ntype locale\n");
        setup.Settings.Settings.Addons.Enabled = ["BoosterPack3", "MIRAGE", "UIfor4K"];
        setup.Addons.Load();
        setup.Settings.Settings.PEST_Control.Hashes["Paraworld.exe"] = [FakeGame.Sha256("Paraworld exe")];
        _ = setup.Start.JoinServer("1.2.3.4#BoosterPack3|MIRAGE");
        string start = setup.Game.Log.Lines.First(static l => l.Contains("Starting", System.StringComparison.Ordinal) && l.Contains("-autoconnect", System.StringComparison.Ordinal));
        Assert.True(start.Contains("-enable UIfor4K", System.StringComparison.Ordinal), start);
        Assert.False(start.Contains("ReColor", System.StringComparison.Ordinal), start);
    }

    /// <summary>The start adds Server/AllowAlienCommands = 1 (MIRAGE default) if it is missing and keeps an existing value.</summary>
    [Test]
    private static void StartAddsAllowAlienCommands()
    {
        using Setup setup = new();
        setup.Settings.Settings.PEST_Control.Hashes["Paraworld.exe"] = [FakeGame.Sha256("Paraworld exe")];
        Assert.Null(CfgDocument.Load(setup.Game.Paths.SettingsCfg).Get(GameSettings.AllowAlienCommands), "not in the test file");
        _ = setup.Start.Start(GameMode.Game);
        Assert.Equal("1", CfgDocument.Load(setup.Game.Paths.SettingsCfg).Get(GameSettings.AllowAlienCommands), "added, on");
        Assert.True(GameSettings.SetValue(setup.Game.Paths.SettingsCfg, GameSettings.AllowAlienCommands, "0"));
        _ = setup.Start.Start(GameMode.Game);
        Assert.Equal("0", CfgDocument.Load(setup.Game.Paths.SettingsCfg).Get(GameSettings.AllowAlienCommands), "an existing value is kept");
    }

    /// <summary>ResetMirageSettingsOnLaunch removes the keys of MirageSettings.txt (single keys and groups), nothing else.</summary>
    [Test]
    private static void StartResetsMirageSettingsWhenEnabled()
    {
        using Setup setup = new();
        setup.Settings.Settings.PEST_Control.Hashes["Paraworld.exe"] = [FakeGame.Sha256("Paraworld exe")];
        string cfg = setup.Game.Paths.SettingsCfg;
        Assert.True(GameSettings.SetValue(cfg, "Root/Server/GameplayOptions/UseFM", "0"));
        Assert.True(GameSettings.SetValue(cfg, "Root/Client/GlobalSoundFeedbacks/Mapping", "0"));
        Assert.True(GameSettings.SetValue(cfg, "Root/Server/AllowAlienCommands", "0"));
        _ = setup.Game.Dir.File("Paraworld/Tools/MIRAGE Launcher/MirageSettings.txt",
            "# comment\n\nServer/GameplayOptions/UseFM\nClient/GlobalSoundFeedbacks = x\nServer/AllowAlienCommands\nServer/GameplayOptions/NotThere\n");

        _ = setup.Start.Start(GameMode.Game);
        var document = CfgDocument.Load(cfg);
        Assert.Equal("0", document.Get("Root/Server/GameplayOptions/UseFM"), "off: nothing removed");

        setup.Settings.Settings.Launcher.ResetMirageSettingsOnLaunch = true;
        _ = setup.Start.Start(GameMode.Game);
        document = CfgDocument.Load(cfg);
        Assert.Null(document.Get("Root/Server/GameplayOptions/UseFM"), "key removed");
        Assert.Null(document.Find("Root/Client/GlobalSoundFeedbacks"), "group removed");
        Assert.Equal(GameSettings.AllowAlienCommandsDefault, document.Get(GameSettings.AllowAlienCommands), "removed, then added with the default");
        Assert.True(document.Get(GameSettings.UseUslCpp) is not null, "other entries stay");
    }

    /// <summary>The state of a crashed game must not reach the ParaWorldStatus started with the next game.</summary>
    [Test]
    private static void StartClearsTheDiscordState()
    {
        using Setup setup = new();
        string state = setup.Game.Dir.File("AppData/DiscordState/state_mirage.txt", "GSRVersion=1,StateType=StateFull,Details=In multiplayer");
        setup.Settings.Settings.PEST_Control.Hashes["Paraworld.exe"] = [FakeGame.Sha256("Paraworld exe")];
        _ = setup.Start.Start(GameMode.Game);
        Assert.False(File.Exists(state), "state file deleted");
        Assert.True(Directory.Exists(setup.Game.Paths.DiscordStateDir), "the folder stays");
    }

    private sealed class Setup : System.IDisposable
    {
        public Setup()
        {
            Settings = new(Game.Paths.LauncherSettingsFile, Game.Paths.LegacyLauncherSettingsFile, Game.Log);
            Settings.Load();
            Settings.Settings.Launcher.EnableDiscordStatus = false;
            Settings.Settings.Addons.Enabled = ["BoosterPack3", "MIRAGE"];
            Addons = new(Game.Paths, Settings, Game.Log);
            Addons.Load();
            Localization text = new(FakeGame.Locale);
            ShellService shell = new(Game.Log);
            Start = new GameStartService(
                Game.Paths, Settings, text, new GameConfigService(Game.Paths, Game.Log), Addons, new ExeIntegrityService(Game.Paths, Settings),
                new CacheService(Game.Paths, Game.Log), new ToolsService(Game.Paths, shell, Game.Log), shell, Dialogs, Game.Log);
        }

        public FakeGame Game { get; } = new();

        public FakeDialogs Dialogs { get; } = new();

        public LauncherSettingsStore Settings { get; }

        public AddonService Addons { get; }

        public GameStartService Start { get; }

        public string? UseUslCpp => CfgDocument.Load(Game.Paths.SettingsCfg).Get(GameSettings.UseUslCpp);

        public void Dispose() => Game.Dispose();
    }
}