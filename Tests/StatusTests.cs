using ParaWorldStatus.Models;
using ParaWorldStatus.Services;
using ParaWorldStatus.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MIRAGE.Tools.Tests;

internal static class StatusTests
{
    private const string c_Lobby =
        "GSRVersion=1,StateType=StateFull,Details=In multiplayer,Additional=Lobby,Tribe=Hu,MapFile=single_05.ula," +
        "MapName=Holy City, the,MapSetting=cave1,GameMode=Deathmatch,Mods=BoosterPack1 MIRAGE,Server=1.2.3.4:6570,NumPlayers=2,MaxPlayers=4";

    [Test]
    private static void ParseStateLine()
    {
        var state = GameState.Parse(c_Lobby);
        Assert.NotNull(state);
        Assert.Equal(GameState.FullType, state!.StateType);
        Assert.Equal("Holy City, the", state.MapName, "a comma inside a value");
        Assert.Equal("BoosterPack1 MIRAGE", state.Mods);
        Assert.Equal(2, state.NumPlayers);
        Assert.Equal(4, state.MaxPlayers);

        var small = GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In main menu,Mods=MIRAGE");
        Assert.Equal("In main menu", small!.Details);
        Assert.Equal(string.Empty, small.Server);

        Assert.Null(GameState.Parse(string.Empty));
        Assert.Null(GameState.Parse("GSRVersion=2,StateType=StateSmall"), "unknown version");
        Assert.Equal(0, GameState.Parse("GSRVersion=1,StateType=StateFull,NumPlayers=x")!.NumPlayers, "bad number doesn't crash");
    }

    [Test]
    private static void MapCatalogFromJson()
    {
        MapCatalog maps = LoadMaps();
        Assert.Equal(121, maps.MapCount, "all map files of supported_maps.txt");
        Assert.Equal(114, maps.NameCount, "all names of map_translations.txt");
        Assert.Equal("map_single_05", maps.GetImageKey(new MapInfo("koth_holy_city", "x", "savanna")));
        Assert.Equal("map_multi_4_sav_901", maps.GetImageKey(new MapInfo("single_03 mp", "x", "")));
        Assert.Equal("mapsetting_savanna", maps.GetImageKey(new MapInfo("my_map", "x", "Cave1")));
        Assert.Equal("mapsetting_cave3", maps.GetImageKey(new MapInfo("my_map", "x", "cave3")));
        Assert.Equal(MapCatalog.UnknownImage, maps.GetImageKey(new MapInfo("my_map", "x", "moon")));
        Assert.Equal("Mission 0: Tutorial", maps.GetDisplayName(new MapInfo("single_00", "x", "")));
        Assert.Equal("My Map", maps.GetDisplayName(new MapInfo("my_map", "My Map", "")));
    }

    [Test]
    private static void PresenceFromStates()
    {
        PresenceBuilder builder = new(LoadMaps(), "party");
        PresenceData lobby = builder.Build(GameState.Parse(c_Lobby));
        Assert.Equal("In multiplayer as \U0001f417 tribe", lobby.Details);
        Assert.Equal("Lobby", lobby.State);
        Assert.Equal("map_single_05", lobby.LargeImage.Key);
        Assert.Equal("Mission 5: The Holy City", lobby.LargeImage.Text);
        Assert.Equal("mod_mirage", lobby.SmallImage!.Key);
        Assert.Equal("1.2.3.4:6570#BoosterPack1|MIRAGE", lobby.JoinSecret);
        Assert.Null(lobby.SpectateSecret);
        Assert.Equal(0, lobby.Buttons.Count, "no buttons with Join");
        Assert.Equal(new PresenceParty("party", 2, 4), lobby.Party);

        PresenceData full = builder.Build(GameState.Parse(c_Lobby.Replace("NumPlayers=2", "NumPlayers=4")));
        Assert.Null(full.JoinSecret);
        Assert.Equal("1.2.3.4:6570#BoosterPack1|MIRAGE", full.SpectateSecret);

        PresenceData paused = builder.Build(GameState.Parse(c_Lobby.Replace("Additional=Lobby", "Additional=Player left").Replace("Details=In multiplayer", "Details=In game as spectator")));
        Assert.Equal("In game as spectator", paused.Details, "no tribe for spectators");
        Assert.Equal("Deathmatch", paused.State);
        Assert.Equal(new PresenceImage("game_paused", "Paused: Player left", PresenceBuilder.MirageUrl), paused.SmallImage);
        Assert.Equal(2, paused.Buttons.Count);

        PresenceData editor = builder.Build(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In the map editor,Mods=LevelEd MIRAGE"));
        Assert.Equal("state_editor", editor.LargeImage.Key);

        PresenceData noParty = builder.Build(GameState.Parse("GSRVersion=1,StateType=StateFull,Details=In singleplayer,MapFile=x.ula,MaxPlayers=0"));
        Assert.Null(noParty.Party, "Discord rejects a party without a maximum");
        Assert.Equal("Loading...", builder.Build(null).Details);
    }

    [Test]
    private static void TextLimits()
    {
        string longText = string.Concat(Enumerable.Repeat("\U0001f417ab", 60));
        string cut = PresenceBuilder.Limit(longText);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(cut) <= PresenceBuilder.MaxTextBytes, cut);
        Assert.True(cut.EndsWith("...", StringComparison.Ordinal));
        Assert.False(char.IsHighSurrogate(cut[^4]), "no half character");
        Assert.Equal("short", PresenceBuilder.Limit("short"));
        Assert.Equal(string.Empty, PresenceBuilder.Limit(null));
    }

    [Test]
    private static void WatcherReadsTheStateFile()
    {
        using TempDir dir = new();
        string folder = Path.Combine(dir.Path, "DiscordState");
        using GameStateWatcher watcher = new(folder, new ListLog());
        List<GameState> states = [];
        watcher.StateChanged += states.Add;
        watcher.Start();
        Assert.True(Directory.Exists(folder), "the folder is created");
        Assert.Equal(0, states.Count, "no file yet");

        File.WriteAllText(watcher.StateFile, c_Lobby + "\r\n");
        watcher.ReadNow();
        watcher.ReadNow();
        Assert.Equal(1, states.Count, "the same line only once");
        File.Delete(watcher.StateFile);
        watcher.ReadNow();
        Assert.Equal(1, states.Count, "a deleted file is ignored");
        File.WriteAllText(watcher.StateFile, "GSRVersion=1,StateType=StateSmall,Details=In main menu,Mods=MIRAGE");
        watcher.ReadNow();
        Assert.Equal("In main menu", states[^1].Details);
    }

    [Test]
    private static void JoinStartsTheLauncher()
    {
        System.Diagnostics.ProcessStartInfo info = LauncherStarter.CreateStartInfo(@"C:\Game\Tools\MIRAGE Launcher\MIRAGE Launcher.exe", "1.2.3.4:6570#MIRAGE");
        Assert.Equal("-PWSJoin|-1.2.3.4:6570#MIRAGE", string.Join('|', info.ArgumentList));
        Assert.True(MIRAGE_Launcher.Services.GameStartService.TryParseServerInfo(info.ArgumentList[1], out string address, out List<string> addons), "the launcher accepts it");
        Assert.Equal("1.2.3.4:6570", address);
        Assert.Equal("MIRAGE", addons.Single());
        Assert.Equal("missing.exe not found.", Path.GetFileName(new LauncherStarter("missing.exe", new ListLog()).Join("x") ?? string.Empty));
    }

    [Test]
    private static void StatusViewModel()
    {
        List<PresenceData> published = [];
        bool exited = false;
        int refreshed = 0;
        MainViewModel vm = new(new PresenceBuilder(LoadMaps(), "p"), published.Add, () => refreshed++, () => exited = true);
        Assert.Equal("Discord: not connected", vm.ConnectionText);
        vm.OnConnectionChanged(true);
        Assert.Equal("Discord: connected", vm.ConnectionText);
        vm.OnStateChanged(GameState.Parse(c_Lobby)!);
        Assert.Equal(1, published.Count);
        Assert.Equal("In multiplayer as \U0001f417 tribe - Lobby", vm.PresenceText);
        vm.RefreshCommand.Execute(null);
        vm.ExitCommand.Execute(null);
        Assert.Equal(1, refreshed);
        Assert.True(exited);
    }

    private const string c_Match =
        "GSRVersion=1,StateType=StateFull,Details=In multiplayer,Additional=,Tribe=Hu,MapFile=multi_4_sav_901.ula," +
        "MapName=Lake, the,MapSetting=savanna,GameMode=Domination,Mods=BoosterPack1 MIRAGE,Server=9.8.7.6:6570,NumPlayers=3,MaxPlayers=4," +
        "Host=1,Humans=2,Players=Bob_*|Hu|1|0|3;@everyone|Aje_Ninigi|2|0|1;AI|SEAS|2|1|10";

    [Test]
    private static void ParseMatchFields()
    {
        var state = GameState.Parse(c_Match)!;
        Assert.True(state.IsHost);
        Assert.Equal(2, state.Humans);
        Assert.Equal(3, state.Players.Count);
        Assert.Equal(new PlayerInfo("Bob_*", "Hu", 1, false, 3), state.Players[0]);
        Assert.Equal(new PlayerInfo("AI", "SEAS", 2, true, 10), state.Players[2]);
        Assert.Equal(new PlayerInfo("x", "Hu", 1, false, 0), PlayerInfo.ParseList("x|Hu|1|0")[0], "2.1 scripts: no HQ");
        Assert.Equal("Lake, the", state.MapName, "a comma inside a value still works");
        var old = GameState.Parse(c_Lobby)!;
        Assert.False(old.IsHost, "old scripts: no Host field");
        Assert.Equal(0, old.Players.Count);
        Assert.Equal(0, PlayerInfo.ParseList("broken;x|y").Count, "incomplete entries are skipped");
    }

    [Test]
    private static void MatchReportedOncePerMatch()
    {
        MatchReporter reporter = new();
        var lobby = GameState.Parse(c_Lobby.Replace("NumPlayers=2,MaxPlayers=4", "NumPlayers=3,MaxPlayers=4,Host=1,Humans=2,Players=a|Hu|1|0;b|Hu|2|0;c|Hu|2|1"))!;
        var match = GameState.Parse(c_Match)!;
        Assert.False(reporter.OnState(lobby), "not in the lobby");
        Assert.True(reporter.OnState(match), "the match starts");
        Assert.False(reporter.OnState(match with { Additional = "watching menu" }), "pause / menu: same match");
        Assert.False(reporter.OnState(match), "still the same match");
        Assert.False(reporter.OnState(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!), "match over");
        Assert.True(reporter.OnState(match), "next match");

        MatchReporter other = new();
        Assert.False(other.OnState(match with { IsHost = false }), "only the host sends");
        Assert.False(new MatchReporter().OnState(match with { Humans = 1 }), "one human + AI is no match for the webhook");
        Assert.False(new MatchReporter().OnState(match with { Details = "In singleplayer" }), "skirmish is no multiplayer match");
        Assert.True(new MatchReporter().OnState(match with { Details = PresenceBuilder.InGameAsSpectator }), "a spectating host reports too");

        // The first match states come while loading, before the players are known.
        MatchReporter loading = new();
        Assert.False(loading.OnState(match with { Humans = 0, Players = [] }), "loading: no players yet");
        Assert.False(loading.OnState(match with { IsHost = false, Humans = 0 }), "loading: client id not known yet");
        Assert.True(loading.OnState(match), "sent once the players are there");
        Assert.False(loading.OnState(match with { Additional = "watching menu" }), "only once");

        // A match state found when ParaWorldStatus starts can be left over from a crashed game: not reported.
        MatchReporter restarted = new();
        restarted.IgnoreRunningMatch();
        Assert.False(restarted.OnState(match), "stale state at start-up");
        restarted.StopIgnoring();
        Assert.False(restarted.OnState(match with { Additional = "watching menu" }), "still that match");
        Assert.False(restarted.OnState(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!), "back in the menu");
        Assert.True(restarted.OnState(match), "the next match is reported");

        MatchReporter noFile = new();
        noFile.IgnoreRunningMatch();
        noFile.StopIgnoring();
        Assert.True(noFile.OnState(match), "no state file at start-up: the first match is reported");
    }

    [Test]
    private static void MatchMessageJson()
    {
        var state = GameState.Parse(c_Match)!;
        string json = MatchMessage.BuildJson(state, LoadMaps(), new DateTime(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc), "2.1.0");
        Assert.False(json.Contains("9.8.7.6", StringComparison.Ordinal), "no server address");
        Assert.False(json.Contains("6570", StringComparison.Ordinal), "no port");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength(), "no mentions");
        JsonElement embed = root.GetProperty("embeds")[0];
        Assert.Equal("2026-12-18T20:00:00Z", embed.GetProperty("timestamp").GetString());
        var fields = embed.GetProperty("fields").EnumerateArray().ToDictionary(static p_F => p_F.GetProperty("name").GetString()!, static p_F => p_F.GetProperty("value").GetString()!);
        Assert.Equal("Domination", fields["Mode"]);
        Assert.False(fields.ContainsKey("Players"), "no player count field (removed in pws_update2)");
        Assert.Equal("3\uFE0F\u20E3 Bob\\_\\* <:pw_tribe_hu:1044992562617929828>", fields["Team 1"], "HQ emoji, markdown escaped, tribe emoji");
        Assert.Equal("1\uFE0F\u20E3 @\u200Beveryone <:pw_tribe_dr:1044992469047189566><:pw_tribe_dc:1044992319427981463>\n\U0001F51F AI <:pw_tribe_seas:1044992470959783956> (AI)", fields["Team 2"]);
        Assert.Equal("BoosterPack1, MIRAGE", fields["Add-ons"]);
        Assert.False(embed.TryGetProperty("image", out _), "no picture without the asset list");
        Assert.True(json.Length < 6000, "Discord embed limit");

        Assert.Equal("Name \u2753", MatchMessage.PlayerFields([new PlayerInfo("Name", "Random", 0, false)]).Single().Value, "random tribe, random HQ");
        Assert.Equal("Kim <:pw_tribe_hu:1044992562617929828>", MatchMessage.PlayerFields([new PlayerInfo("Kim", "Hu", 0, false)]).Single().Value, "no HQ number");
        Assert.Equal("Xyz", MatchMessage.TribeName("Xyz"), "unknown tribe as text");
    }

    [Test]
    private static void MatchMapImage()
    {
        var state = GameState.Parse(c_Match)!;
        MapCatalog maps = LoadMaps();
        var assets = DiscordAppAssets.Parse("[{\"id\":\"111\",\"type\":1,\"name\":\"mapsetting_savanna\"},{\"id\":\"222\",\"type\":1,\"name\":\"" + maps.GetImageKey(MapInfo.FromState(state)) + "\"},{\"bad\":1}]");
        Assert.Equal(2, assets.Count);
        Assert.Equal("https://cdn.discordapp.com/app-assets/723292670327390248/222.png?size=1024", MatchMessage.GetMapImageUrl(assets, maps, state), "map picture");
        Assert.Equal("https://cdn.discordapp.com/app-assets/723292670327390248/111.png?size=1024", MatchMessage.GetMapImageUrl(assets, maps, state with { MapFile = "unknown_map.ula" }), "setting picture");
        Assert.Equal("https://cdn.discordapp.com/app-assets/723292670327390248/111.png?size=1024", MatchMessage.GetMapImageUrl(assets, maps, state with { MapFile = "unknown_map.ula", MapSetting = "Cave1" }), "cave1 shows savanna");
        Assert.Null(MatchMessage.GetMapImageUrl(assets, maps, state with { MapFile = "unknown_map.ula", MapSetting = "moon" }), "no picture");
        string json = MatchMessage.BuildJson(state, maps, DateTime.UtcNow, "2.2.0", MatchMessage.GetMapImageUrl(assets, maps, state));
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("https://cdn.discordapp.com/app-assets/723292670327390248/222.png?size=1024", doc.RootElement.GetProperty("embeds")[0].GetProperty("image").GetProperty("url").GetString());

        FakeHandler handler = new([HttpStatusCode.InternalServerError]);
        using HttpClient http = new(handler);
        Assert.Equal(0, new DiscordAppAssets(http, new ListLog()).GetAsync().GetAwaiter().GetResult().Count, "no list: no picture, no exception");
    }

    [Test]
    private static void WebhookAddressRoundTrip()
    {
        const string address = "https://example.invalid/api/webhooks/1/abc";
        byte[] data = MatchWebhookAddress.Encode(address);
        Assert.Equal(address, MatchWebhookAddress.Decode(data));
        Assert.False(System.Text.Encoding.ASCII.GetString(data).Contains("webhooks", StringComparison.Ordinal), "not readable");
        Assert.True(MatchWebhookAddress.ToCSharp(address).StartsWith("    private static readonly byte[] s_data = [0x", StringComparison.Ordinal));
    }

    [Test]
    private static void WebhookSenderRetriesOnce()
    {
        FakeHandler handler = new([HttpStatusCode.TooManyRequests, HttpStatusCode.NoContent]);
        using HttpClient http = new(handler);
        ListLog log = new();
        WebhookSender sender = new(http, new Uri("https://example.invalid/hook"), log);
        Assert.True(sender.SendAsync("{}").GetAwaiter().GetResult());
        Assert.Equal(2, handler.Calls);
        Assert.Equal("application/json", handler.LastContentType);

        FakeHandler bad = new([HttpStatusCode.BadRequest]);
        using HttpClient http2 = new(bad);
        Assert.False(new WebhookSender(http2, new Uri("https://example.invalid/hook"), log).SendAsync("{}").GetAwaiter().GetResult());
        Assert.True(log.Lines.Any(static p_L => p_L.Contains("400", StringComparison.Ordinal)), "logged");

        using HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
        Assert.Equal(TimeSpan.FromSeconds(1.5), WebhookSender.GetRetryAfter(limited, "{\"retry_after\": 1.5}"));
        Assert.Equal(TimeSpan.FromSeconds(10), WebhookSender.GetRetryAfter(limited, "{\"retry_after\": 99}"), "capped");
    }

    [Test]
    private static void ElapsedTimeFromGameStart()
    {
        DateTime now = new(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);
        PresenceBuilder builder = new(LoadMaps(), "p") { UtcNow = () => now };
        Assert.Null(builder.Build(GameState.Parse(c_Lobby)).StartUtc, "the lobby counts from the program start");
        var match = GameState.Parse(c_Match)!;
        Assert.Equal(now, builder.Build(match).StartUtc);
        DateTime start = now;
        now = now.AddMinutes(5);
        Assert.Equal(start, builder.Build(match with { Additional = "watching menu" }).StartUtc, "pause keeps the start");
        Assert.Equal(PresenceBuilder.MirageUrl, builder.Build(match).SmallImage!.Url, "link on the mod picture");
    }

    private sealed class FakeHandler(HttpStatusCode[] p_Codes) : HttpMessageHandler
    {
        private readonly HttpStatusCode[] m_codes = p_Codes;

        public int Calls { get; private set; }

        public string? LastContentType { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage p_Request, CancellationToken p_Cancel)
        {
            LastContentType = p_Request.Content?.Headers.ContentType?.MediaType;
            HttpStatusCode code = m_codes[Math.Min(Calls, m_codes.Length - 1)];
            Calls++;
            HttpResponseMessage response = new(code) { Content = new StringContent((code == HttpStatusCode.TooManyRequests) ? "{\"retry_after\": 0.01}" : "{\"message\":\"x\"}") };
            return Task.FromResult(response);
        }
    }

    private static MapCatalog LoadMaps()
    {
        string? folder = RepoPaths.Find("ParaWorldStatus/ParaWorldStatus");
        Assert.NotNull(folder);
        using FileStream maps = File.OpenRead(Path.Combine(folder!, MapCatalog.SupportedMapsResource));
        using FileStream names = File.OpenRead(Path.Combine(folder!, MapCatalog.TranslationsResource));
        return MapCatalog.Load(maps, names);
    }
}
