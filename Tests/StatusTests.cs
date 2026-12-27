using ParaWorldStatus.Models;
using ParaWorldStatus.Services;
using ParaWorldStatus.ViewModels;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        Assert.Equal(MatchEvent.None, reporter.OnState(lobby), "not in the lobby");
        Assert.Equal(MatchEvent.Started, reporter.OnState(match), "the match starts");
        Assert.Equal(MatchEvent.None, reporter.OnState(match with { Additional = "watching menu" }), "pause / menu: same match");
        Assert.Equal(MatchEvent.None, reporter.OnState(match), "still the same match");
        Assert.Equal(MatchEvent.Ended, reporter.OnState(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!), "match over");
        Assert.Equal(MatchEvent.Started, reporter.OnState(match), "next match");

        MatchReporter other = new();
        Assert.Equal(MatchEvent.None, other.OnState(match with { IsHost = false }), "only the host sends");
        Assert.Equal(MatchEvent.None, new MatchReporter().OnState(match with { Humans = 1 }), "one human + AI is no match for the webhook");
        Assert.Equal(MatchEvent.None, new MatchReporter().OnState(match with { Details = "In singleplayer" }), "skirmish is no multiplayer match");
        Assert.Equal(MatchEvent.Started, new MatchReporter().OnState(match with { Details = PresenceBuilder.InGameAsSpectator }), "a spectating host reports too");

        // The first match states come while loading, before the players are known.
        MatchReporter loading = new();
        Assert.Equal(MatchEvent.None, loading.OnState(match with { Humans = 0, Players = [] }), "loading: no players yet");
        Assert.Equal(MatchEvent.None, loading.OnState(match with { IsHost = false, Humans = 0 }), "loading: client id not known yet");
        Assert.Equal(MatchEvent.Started, loading.OnState(match), "sent once the players are there");
        Assert.Equal(MatchEvent.None, loading.OnState(match with { Additional = "watching menu" }), "only once");

        // A match state found when ParaWorldStatus starts can be left over from a crashed game: not reported.
        MatchReporter restarted = new();
        restarted.IgnoreRunningMatch();
        Assert.Equal(MatchEvent.None, restarted.OnState(match), "stale state at start-up");
        restarted.StopIgnoring();
        Assert.Equal(MatchEvent.None, restarted.OnState(match with { Additional = "watching menu" }), "still that match");
        Assert.Equal(MatchEvent.None, restarted.OnState(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!), "back in the menu: that match was never reported");
        Assert.Equal(MatchEvent.Started, restarted.OnState(match), "the next match is reported");

        MatchReporter noFile = new();
        noFile.IgnoreRunningMatch();
        noFile.StopIgnoring();
        Assert.Equal(MatchEvent.Started, noFile.OnState(match), "no state file at start-up: the first match is reported");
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

    private const string c_Result =
        "GSRVersion=1,StateType=StateFull,Details=In multiplayer,Additional=watching statistics,Tribe=Hu,MapFile=multi_4_sav_901.ula," +
        "MapName=Lake, the,MapSetting=savanna,GameMode=Domination,Mods=BoosterPack1 MIRAGE,Server=9.8.7.6:6570,NumPlayers=3,MaxPlayers=4," +
        "Version=MIRAGE 2.6.8 build 01,GameName=Kim's Game: 2v1,Duration=1510,Stats=Bob_*|0|12|30|1|4500;@everyone|1|25|3|7|9000;AI|1|8|9|0|2500;Ghost|0|1|1|1|1,Replay=match_replay.rpl," +
        "Host=1,Humans=2,Players=Bob_*|Hu|1|0|3;@everyone|Aje_Ninigi|2|0|1;AI|SEAS|2|1|10";

    [Test]
    private static void ParseResultFields()
    {
        var state = GameState.Parse(c_Result)!;
        Assert.True(state.HasResult);
        Assert.Equal(1510, state.Duration);
        Assert.Equal("MIRAGE 2.6.8 build 01", state.Version);
        Assert.Equal("Kim's Game: 2v1", state.GameName);
        Assert.Equal("match_replay.rpl", state.Replay);
        Assert.Equal(4, state.Results.Count);
        Assert.Equal(new PlayerResult("@everyone", true, 25, 3, 7, 9000), state.Results[1]);
        Assert.Equal(3, state.Players.Count, "Players is still read after the new fields");
        Assert.False(GameState.Parse(c_Match)!.HasResult, "no Duration: no result");
        Assert.Equal(0, PlayerResult.ParseList("a|1|2;b").Count, "incomplete entries are skipped");
    }

    [Test]
    private static void FinalResultAndMatchId()
    {
        var match = GameState.Parse(c_Match)! with { MatchId = "7-1" };
        var result = GameState.Parse(c_Result)! with { MatchId = "7-1" };
        var menu = GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!;
        var parsed = GameState.Parse(c_Result.Replace("Host=1", "MatchId=12-3,Final=1,Host=1"))!;
        Assert.Equal("12-3", parsed.MatchId);
        Assert.True(parsed.Final);
        Assert.Equal(3, parsed.Players.Count, "Players still read");
        var noStats = GameState.Parse(c_Result.Replace("Duration=1510", "Duration=-1").Replace("Stats=", "Stats=x|1|-1|-1|-1|-1;"))!;
        Assert.Equal(-1, noStats.Duration);
        Assert.True(noStats.HasResult);
        Assert.False(noStats.Results[0].HasStats, "-1: no statistics");

        // The winner was announced while the host only watches: the message changes at once, not again later.
        MatchReporter reporter = new();
        Assert.Equal(MatchEvent.Started, reporter.OnState(match));
        Assert.Equal(MatchEvent.None, reporter.OnState(result), "end screen after a defeat: not final yet");
        Assert.Equal(MatchEvent.Ended, reporter.OnState(result with { Final = true, Details = PresenceBuilder.InGameAsSpectator }), "decided");
        Assert.Equal(MatchEvent.None, reporter.OnState(result with { Final = true }), "a team member's win: already ended");
        Assert.True(reporter.LastResult!.Final, "the latest result is kept");
        Assert.Equal(MatchEvent.None, reporter.OnState(menu), "leaving the decided match: nothing more");
        Assert.Equal(MatchEvent.Started, reporter.OnState(match with { MatchId = "8-2" }), "next match");

        // Retry: a new match id while still in the match states.
        MatchReporter retry = new();
        Assert.Equal(MatchEvent.Started, retry.OnState(match));
        Assert.Equal(MatchEvent.Ended, retry.OnState(match with { MatchId = "9-2" }), "new match id: the old match ended");
        Assert.True(retry.Restarted);
        Assert.Equal(MatchEvent.Started, retry.OnState(match with { MatchId = "9-2" }), "checked again: the new match starts");
        Assert.False(retry.Restarted);
        Assert.Equal(MatchEvent.None, retry.OnState(match with { MatchId = "9-2" }));
        MatchReporter retryDecided = new();
        Assert.Equal(MatchEvent.Started, retryDecided.OnState(match));
        Assert.Equal(MatchEvent.Ended, retryDecided.OnState(result with { Final = true }));
        Assert.Equal(MatchEvent.None, retryDecided.OnState(match with { MatchId = "9-2" }), "already ended: no second end");
        Assert.True(retryDecided.Restarted);
        Assert.Equal(MatchEvent.Started, retryDecided.OnState(match with { MatchId = "9-2" }));
        Assert.Equal(MatchEvent.Started, new MatchReporter().OnState(match with { MatchId = "" }), "older game without match id");

        // Without statistics only the trophy is shown, and the duration is the time since the start.
        MapCatalog maps = LoadMaps();
        DateTime startUtc = new(2026, 12, 26, 17, 0, 0, DateTimeKind.Utc);
        var winnerOnly = GameState.Parse(c_Result.Replace("Duration=1510", "Duration=-1"))! with { Results = [new PlayerResult("Bob_*", true, -1, -1, -1, -1)] };
        string json = MatchMessage.BuildEndedJson(match, winnerOnly, maps, startUtc, startUtc.AddMinutes(20), "2.3.1");
        Assert.True(json.Contains("20 min", StringComparison.Ordinal), "duration from the clock");
        Assert.False(json.Contains("kills", StringComparison.Ordinal), "no statistics line");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement team1 = doc.RootElement.GetProperty("embeds")[0].GetProperty("fields").EnumerateArray().First(static p_F => p_F.GetProperty("name").GetString()!.StartsWith("Team 1", StringComparison.Ordinal));
        Assert.Equal("Team 1 \U0001F3C6", team1.GetProperty("name").GetString(), "trophy on the team title");
        Assert.False(team1.GetProperty("value").GetString()!.Contains('\n'), "no statistics line");
    }

    [Test]
    private static void PlayerColorsAndFallbacks()
    {
        var players = PlayerInfo.ParseList("a|Hu|1|0|2|3;b|Aje|2|1|0;c|SEAS|2|0|0|9");
        Assert.Equal(3, players[0].Color);
        Assert.Equal(-1, players[1].Color, "older games: no colour");
        Assert.Equal("\U0001F499 2\uFE0F\u20E3 a <:pw_tribe_hu:1044992562617929828>", MatchMessage.PlayerLine(players[0]), "colour, HQ, name, tribe");
        Assert.Equal(string.Empty, MatchMessage.ColorEmoji(9), "unknown colour id");
        Assert.Equal(8, MatchMessage.PlayerColorEmoji.Count);

        // The PATCH with the replay fails: the result is sent again without it.
        string dir = Path.Combine(Path.GetTempPath(), "pws_test_" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(dir);
        try
        {
            RecordingHandler handler = new() { PatchFileStatus = HttpStatusCode.RequestEntityTooLarge };
            using HttpClient http = new(handler);
            ListLog log = new();
            MatchWebhook matches = new(new WebhookSender(http, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.3.2", dir, log) { FinalResultDelay = TimeSpan.Zero, StartDelay = TimeSpan.Zero };
            matches.OnState(GameState.Parse(c_Match)!)!.GetAwaiter().GetResult();
            // The game may still hold the replay open: it is read with sharing.
            using (FileStream open = new(Path.Combine(dir, "match_replay.rpl"), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                open.Write([1, 2, 3]);
                open.Flush();
                Assert.Equal(3, WebhookSender.ReadShared(Path.Combine(dir, "match_replay.rpl")).Length, "read while open");
            }
            matches.OnState(GameState.Parse(c_Result)! with { Final = true })!.GetAwaiter().GetResult();
            Assert.Equal(3, handler.Requests.Count, "start, PATCH with replay, PATCH without");
            Assert.Equal("multipart/form-data", handler.Requests[1].ContentType);
            Assert.Equal("application/json", handler.Requests[2].ContentType);
            Assert.True(handler.Requests[2].Line.StartsWith("PATCH ", StringComparison.Ordinal) && handler.Requests[2].Body.Contains("Multiplayer match ended", StringComparison.Ordinal));

            // Colours known only after the start message: it is changed once.
            RecordingHandler handler2 = new();
            using HttpClient http2 = new(handler2);
            MatchWebhook colours = new(new WebhookSender(http2, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.3.3", dir, log) { StartDelay = TimeSpan.Zero };
            var start = GameState.Parse(c_Match)!;
            colours.OnState(start)!.GetAwaiter().GetResult();
            var coloured = start with { Players = [.. start.Players.Select(static (p_P, p_I) => p_P with { Color = p_I })], Additional = "x" };
            colours.OnState(coloured)!.GetAwaiter().GetResult();
            Assert.Equal(2, handler2.Requests.Count);
            Assert.True(handler2.Requests[1].Line.StartsWith("PATCH ", StringComparison.Ordinal) && handler2.Requests[1].Body.Contains("Multiplayer match started", StringComparison.Ordinal), "start message with colours");
            Assert.Null(colours.OnState(coloured with { Additional = "y" }), "only once");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    private static void StartDelayAndGameClosed()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pws_test_" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(dir);
        try
        {
            ListLog log = new();
            var match = GameState.Parse(c_Match)!;
            var menu = GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!;

            // A match that ends within the start delay sends nothing at all.
            RecordingHandler handler = new();
            using HttpClient http = new(handler);
            MatchWebhook shortMatch = new(new WebhookSender(http, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.4.0", dir, log) { StartDelay = TimeSpan.FromMilliseconds(300) };
            Task waiting = shortMatch.OnState(match)!;
            Assert.Null(shortMatch.OnState(menu), "ended before the delay: no ended message");
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(5)), "the waiting start ends");
            Assert.Equal(0, handler.Requests.Count, "short match: no webhook");
            Assert.Null(shortMatch.OnGameClosed(), "nothing open");

            // A match that still runs after the delay gets its start message; closing the game ends it.
            RecordingHandler handler2 = new();
            using HttpClient http2 = new(handler2);
            MatchWebhook longMatch = new(new WebhookSender(http2, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.4.0", dir, log) { StartDelay = TimeSpan.FromMilliseconds(200) };
            Assert.True(longMatch.OnState(match)!.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, handler2.Requests.Count, "start message after the delay");
            Assert.True(handler2.Requests[0].Line.StartsWith("POST ", StringComparison.Ordinal) && handler2.Requests[0].Body.Contains("Multiplayer match started", StringComparison.Ordinal));
            Task closed = longMatch.OnGameClosed()!;
            Assert.True(closed.Wait(TimeSpan.FromSeconds(15)));
            Assert.Equal(2, handler2.Requests.Count, "ended message when the game is closed");
            Assert.True(handler2.Requests[1].Line.StartsWith("PATCH ", StringComparison.Ordinal) && handler2.Requests[1].Body.Contains("Multiplayer match ended", StringComparison.Ordinal));
            Assert.Null(longMatch.OnState(menu), "not ended twice");
            Assert.Equal(2, handler2.Requests.Count);

            // Closing the game while a final result waits: sent without waiting for the rest of the delay.
            RecordingHandler handler3 = new();
            using HttpClient http3 = new(handler3);
            MatchWebhook decided = new(new WebhookSender(http3, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.4.0", dir, log) { StartDelay = TimeSpan.Zero, FinalResultDelay = TimeSpan.FromSeconds(60) };
            decided.OnState(match)!.GetAwaiter().GetResult();
            Task final = decided.OnState(GameState.Parse(c_Result)! with { Final = true })!;
            Assert.False(final.IsCompleted, "waits for the final delay");
            Stopwatch watch = Stopwatch.StartNew();
            Task hurry = decided.OnGameClosed()!;
            Assert.True(hurry.Wait(TimeSpan.FromSeconds(15)), "not 60 s");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
            Assert.Equal(2, handler3.Requests.Count, "start + ended");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    private static void ReporterKeepsLastResult()
    {
        MatchReporter reporter = new();
        var match = GameState.Parse(c_Match)!;
        var result = GameState.Parse(c_Result)!;
        Assert.Equal(MatchEvent.Started, reporter.OnState(match));
        Assert.Null(reporter.LastResult);
        Assert.Equal(MatchEvent.None, reporter.OnState(result), "end screen: same match");
        Assert.Equal(MatchEvent.None, reporter.OnState(match with { Details = PresenceBuilder.InGameAsSpectator }), "spectating after the end screen");
        Assert.Equal(MatchEvent.Ended, reporter.OnState(GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!));
        Assert.Equal(1510, reporter.LastResult!.Duration, "the end screen result is kept");
        Assert.Equal(MatchEvent.Started, reporter.OnState(match), "next match");
        Assert.Null(reporter.LastResult, "a new match starts without a result");
    }

    [Test]
    private static void MatchEndedJson()
    {
        var start = GameState.Parse(c_Match)!;
        var result = GameState.Parse(c_Result)!;
        MapCatalog maps = LoadMaps();
        DateTime startUtc = new(2026, 12, 26, 17, 0, 0, DateTimeKind.Utc);
        string json = MatchMessage.BuildEndedJson(start, result, maps, startUtc, startUtc.AddMinutes(30), "2.3.0", null, "x.rpl");
        Assert.False(json.Contains("9.8.7.6", StringComparison.Ordinal), "no server address");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal("x.rpl", root.GetProperty("attachments")[0].GetProperty("filename").GetString());
        Assert.Equal(0, root.GetProperty("attachments")[0].GetProperty("id").GetInt32());
        JsonElement embed = root.GetProperty("embeds")[0];
        Assert.Equal("Multiplayer match ended", embed.GetProperty("title").GetString());
        Assert.Equal("2026-12-26T17:30:00Z", embed.GetProperty("timestamp").GetString(), "end time");
        var fields = embed.GetProperty("fields").EnumerateArray().ToDictionary(static p_F => p_F.GetProperty("name").GetString()!, static p_F => p_F.GetProperty("value").GetString()!);
        Assert.Equal("25 min 10 s", fields["Duration"], "game time of the statistics");
        Assert.Equal("Team 2 (@\u200Beveryone, AI)", fields["Winner"]);
        Assert.Equal("3\uFE0F\u20E3 Bob\\_\\* <:pw_tribe_hu:1044992562617929828>\n\u200312 kills \u00B7 30 lost \u00B7 1 razed \u00B7 4,500 res", fields["Team 1"]);
        Assert.True(fields["Team 2 \U0001F3C6"].StartsWith("1\uFE0F\u20E3 @\u200Beveryone <:pw_tribe_dr:1044992469047189566><:pw_tribe_dc:1044992319427981463>\n\u200325 kills", StringComparison.Ordinal), "winner trophy on the team title");
        Assert.True(json.Length < 6000, "Discord embed limit");

        string noResult = MatchMessage.BuildEndedJson(start, null, maps, startUtc, startUtc.AddSeconds(3725), "2.3.0");
        using JsonDocument doc2 = JsonDocument.Parse(noResult);
        var fields2 = doc2.RootElement.GetProperty("embeds")[0].GetProperty("fields").EnumerateArray().ToDictionary(static p_F => p_F.GetProperty("name").GetString()!, static p_F => p_F.GetProperty("value").GetString()!);
        Assert.Equal("1 h 02 min", fields2["Duration"], "no result: time since the start");
        Assert.True(fields2["Winner"].StartsWith("Unknown", StringComparison.Ordinal));
        Assert.Equal(0, doc2.RootElement.GetProperty("attachments").GetArrayLength(), "no replay");

        Assert.Equal("No winner", MatchMessage.WinnerText(start.Players, result with { Results = [new PlayerResult("Bob_*", false, 0, 0, 0, 0)] }));
        Assert.Equal("Bob\\_\\*, @\u200Beveryone", MatchMessage.WinnerText(start.Players, result with { Results = [new PlayerResult("Bob_*", true, 0, 0, 0, 0), new PlayerResult("@everyone", true, 0, 0, 0, 0)] }), "winners of different teams");
        Assert.Equal("45 s", MatchMessage.FormatDuration(45));
    }

    [Test]
    private static void ReplayFileName()
    {
        var start = GameState.Parse(c_Match)!;
        var result = GameState.Parse(c_Result)!;
        MapCatalog maps = LoadMaps();
        DateTime local = new(2026, 12, 26, 18, 30, 0, DateTimeKind.Local);
        Assert.Equal("MIRAGE 2.6.8 build 01 ~ Domination ~ Kim's Game 2v1 ~ 2026-12-26 18-30.rpl", MatchMessage.ReplayName(start, result, maps, local), "':' is no file name character");
        string noName = MatchMessage.ReplayName(start, result with { GameName = "" }, maps, local);
        Assert.Equal("MIRAGE 2.6.8 build 01 ~ Domination ~ " + maps.GetDisplayName(MapInfo.FromState(start)) + " ~ 2026-12-26 18-30.rpl", noName, "no lobby name: the map");
        Assert.Equal("MIRAGE ~ Domination ~ a b ~ 2026-12-26 18-30.rpl", MatchMessage.ReplayName(start with { Version = "", GameName = "a/b" }, null, maps, local).Replace("ab", "a b"), "old game: no version");
        var named = GameState.Parse(c_Result.Replace("Replay=match_replay.rpl", "Replay=match_replay.rpl,ReplayName=27_12_2026_MIRAGE_2_6_8_Deathmatch_on_multi_4_(3_players)"))!;
        Assert.Equal("27_12_2026_MIRAGE_2_6_8_Deathmatch_on_multi_4_(3_players)", named.ReplayName);
        Assert.Equal("match_replay.rpl", named.Replay, "Replay still read");
        Assert.Equal("27_12_2026_MIRAGE_2_6_8_Deathmatch_on_multi_4_(3_players).rpl", MatchMessage.ReplayName(start, named, maps, local), "the game's Save replay name");
    }

    [Test]
    private static void MatchWebhookEditsTheStartMessage()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pws_test_" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(dir);
        try
        {
            RecordingHandler handler = new();
            using HttpClient http = new(handler);
            ListLog log = new();
            WebhookSender sender = new(http, new Uri("https://example.invalid/api/webhooks/1/abc"), log);
            DateTime now = DateTime.UtcNow;
            MatchWebhook matches = new(sender, static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.3.0", dir, log) { UtcNow = () => now, StartDelay = TimeSpan.Zero };
            var match = GameState.Parse(c_Match)!;
            var menu = GameState.Parse("GSRVersion=1,StateType=StateSmall,Details=In mainmenu,Mods=MIRAGE")!;

            matches.OnState(match)!.GetAwaiter().GetResult();
            Assert.Equal("POST https://example.invalid/api/webhooks/1/abc?wait=true", handler.Requests[0].Line, "start: wait for the message id");
            File.WriteAllBytes(Path.Combine(dir, "match_replay.rpl"), [1, 2, 3]);
            Assert.Null(matches.OnState(GameState.Parse(c_Result)!), "end screen: nothing sent yet");
            now = now.AddMinutes(30);
            matches.OnState(menu)!.GetAwaiter().GetResult();
            Assert.Equal("PATCH https://example.invalid/api/webhooks/1/abc/messages/777", handler.Requests[1].Line, "the start message is changed");
            Assert.Equal("multipart/form-data", handler.Requests[1].ContentType);
            Assert.True(handler.Requests[1].Body.Contains("name=\"files[0]\"", StringComparison.Ordinal) && handler.Requests[1].Body.Contains("2v1 ~ ", StringComparison.Ordinal), "replay attached under its new name");
            Assert.True(handler.Requests[1].Body.Contains("Multiplayer match ended", StringComparison.Ordinal));

            // A decided match is changed at once (with the latest result), and leaving it later sends nothing.
            RecordingHandler handler3 = new();
            using HttpClient http3 = new(handler3);
            MatchWebhook decided = new(new WebhookSender(http3, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.3.1", dir, log) { UtcNow = () => now, FinalResultDelay = TimeSpan.FromMilliseconds(200), StartDelay = TimeSpan.Zero };
            decided.OnState(match)!.GetAwaiter().GetResult();
            var final = GameState.Parse(c_Result)! with { Final = true, Results = [new PlayerResult("Bob_*", true, 1, 2, 3, 4)] };
            Task ended = decided.OnState(final)!;
            Assert.Null(decided.OnState(final with { Results = [new PlayerResult("Bob_*", true, 1, 2, 3, 4), new PlayerResult("@everyone", true, 5, 6, 7, 8)] }), "team member's win: same message");
            ended.GetAwaiter().GetResult();
            Assert.Equal("PATCH https://example.invalid/api/webhooks/1/abc/messages/777", handler3.Requests[1].Line, "changed while still in the match");
            Assert.True(handler3.Requests[1].Body.Contains("everyone", StringComparison.Ordinal), "the latest result is used");
            Assert.Null(decided.OnState(menu), "leaving afterwards: nothing more");
            Assert.Equal(2, handler3.Requests.Count);

            // A replay older than the match, too large or outside the folder is not attached.
            var result = GameState.Parse(c_Result)!;
            Assert.NotNull(matches.FindReplay(result, now.AddMinutes(-30)));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "match_replay.rpl"), now.AddHours(-2));
            Assert.Null(matches.FindReplay(result, now.AddMinutes(-30)), "from an earlier match");
            using (FileStream big = new(Path.Combine(dir, "big.rpl"), FileMode.Create))
            {
                big.SetLength(WebhookSender.MaxFileBytes + 1);
            }
            Assert.Null(matches.FindReplay(result with { Replay = "big.rpl" }, now.AddHours(-1)), "over 10 MB");
            Assert.Null(matches.FindReplay(result with { Replay = "..\\x.rpl" }, now.AddHours(-1)), "no paths");
            Assert.Null(matches.FindReplay(null, now), "no result, no replay");
            string full = Path.Combine(dir, MatchWebhook.ReplayFileName);
            File.WriteAllBytes(full, [4, 5]);
            Assert.Equal(full, matches.FindReplay(result with { Replay = full }, now.AddHours(-1)), "the game's replay folder, full path");
            Assert.Null(matches.FindReplay(result with { Replay = Path.Combine(dir, "other.rpl") }, now.AddHours(-1)), "full path: only the match replay name");

            // The start message failed: the result is posted as a new message, without a replay.
            RecordingHandler failing = new() { PostStatus = HttpStatusCode.InternalServerError };
            using HttpClient http2 = new(failing);
            MatchWebhook other = new(new WebhookSender(http2, new Uri("https://example.invalid/api/webhooks/1/abc"), log), static () => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()), LoadMaps(), "2.3.0", dir, log) { StartDelay = TimeSpan.Zero };
            other.OnState(match)!.GetAwaiter().GetResult();
            other.OnState(menu)!.GetAwaiter().GetResult();
            Assert.Equal(2, failing.Requests.Count);
            Assert.Equal("POST https://example.invalid/api/webhooks/1/abc?wait=true", failing.Requests[1].Line);
            Assert.Equal("application/json", failing.Requests[1].ContentType);
            Assert.True(failing.Requests[1].Body.Contains("Unknown", StringComparison.Ordinal), "no end screen: winner unknown");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    private static void WebhookMessageAddresses()
    {
        Assert.Equal("https://x.invalid/api/webhooks/1/abc/messages/5?thread_id=9", WebhookSender.MessageAddress(new Uri("https://x.invalid/api/webhooks/1/abc?thread_id=9"), "5").ToString(), "thread kept");
        Assert.Equal("https://x.invalid/h?thread_id=9&wait=true", WebhookSender.WithQuery(new Uri("https://x.invalid/h?thread_id=9"), "wait=true").ToString());
        Assert.Equal("123", WebhookSender.GetMessageId("{\"id\":\"123\",\"type\":0}"));
        Assert.Null(WebhookSender.GetMessageId("not json"));
        Assert.Null(WebhookSender.GetMessageId("{\"message\":\"x\"}"));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpStatusCode PostStatus { get; init; } = HttpStatusCode.OK;

        /// <summary>Status for a PATCH with a file (multipart).</summary>
        public HttpStatusCode PatchFileStatus { get; init; } = HttpStatusCode.OK;

        public List<(string Line, string? ContentType, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage p_Request, CancellationToken p_Cancel)
        {
            string body = (p_Request.Content is null) ? string.Empty : await p_Request.Content.ReadAsStringAsync(p_Cancel).ConfigureAwait(false);
            Requests.Add(($"{p_Request.Method} {p_Request.RequestUri}", p_Request.Content?.Headers.ContentType?.MediaType, body));
            HttpStatusCode code = (p_Request.Method == HttpMethod.Post) ? PostStatus
                : ((p_Request.Method == HttpMethod.Patch) && (p_Request.Content is MultipartFormDataContent)) ? PatchFileStatus : HttpStatusCode.OK;
            return new HttpResponseMessage(code) { Content = new StringContent((code == HttpStatusCode.OK) ? "{\"id\":\"777\"}" : "{\"message\":\"x\"}") };
        }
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
