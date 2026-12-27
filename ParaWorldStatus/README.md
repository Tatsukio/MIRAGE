# ParaWorldStatus

`Tools/ParaWorldStatus/ParaWorldStatus.exe` (optional package `GameFiles/Optional/DiscordRPC`): shows what you do in
ParaWorld as your Discord status (rich presence), and lets friends join your multiplayer lobby from Discord.
.NET 10 WPF, MVVM like the launcher. Packages: only `DiscordRichPresence` and its `Newtonsoft.Json`.

## How it works

1. The game writes one line to `%APPDATA%\SpieleEntwicklungsKombinat\Paraworld\DiscordState\state_mirage.txt` on every
   change (`GameStateReporter.usl`), e.g.
   `GSRVersion=1,StateType=StateFull,Details=In multiplayer,Additional=Lobby,Tribe=Hu,MapFile=single_05.ula,...`.
2. `GameStateWatcher` notices the change, waits a quarter second (the game deletes and rewrites the file), reads it
   and parses it (`GameState.Parse`).
3. `PresenceBuilder` turns it into what Discord shows: text, map picture (`map_<map>` or `mapsetting_<setting>`), add-on
   picture, party size, and in a multiplayer lobby the "Join" (or "Spectate" when full) secret
   `<server>#<addon>|<addon>`.
4. `DiscordService` sends it to Discord (application id 723292670327390248).
5. "Join" / "Spectate" in Discord starts `MIRAGE Launcher.exe -PWSJoin -<secret>`; the launcher checks the add-ons and
   starts the game with `-autoconnect`.

## Match webhook

When the host of a network multiplayer match with at least two human players starts the match, ParaWorldStatus posts
"Multiplayer match started" (map, mode, setting, add-ons, players by team) to the match webhook
(`MatchWebhookAddress.cs`; off with `--no-match-webhook`). When the match is over (the host's game leaves it), the same
message is changed to "Multiplayer match ended":

- duration (game time of the statistics), winner (the team, or the winners' names), and per player kills, lost units,
  razed buildings and gathered food + wood + stone, from the host's end screen (state fields `Duration`, `Stats`);
- the host's replay of the match, saved by the game as `MIRAGE_match_replay.rpl` in its replay folder (2.3.4; before `DiscordState\match_replay.rpl`, which the game does not write) (only when
  "RecordReplay" is on), attached as `<version> ~ <mode> ~ <lobby name or map> ~ <yyyy-MM-dd HH-mm>.rpl`. It is attached
  only if it was written after the match started and is at most 10 MB;
- without an end screen (the host left early) the winner is "Unknown" and the duration is the time since the start.

Only the computer that runs the server reports (state `Host=1`: it has the server and client id 0; it is also the only
one that can save the replay), so a match is never sent twice. The server announces every player's game over to all
clients (`MatchOutcome`); as soon as a player wins (or a draw), the host's game writes the final result (`Final=1`) and
saves the replay, and the message is changed right then (3 s later, so that every team member's win is in), also when
the host lost before and only watches. Without statistics the players are listed with the winners only
(`Stats` values -1, `Duration=-1`: time since the start). Every loaded match has a new `MatchId`: Retry ends the old
match and starts the new one even if the game never leaves the match states.

The replay is read with file sharing (the game may still hold it open). If the change with the replay fails, the
message is changed without it; if the change fails, the result is posted as a new message. Players show their player
colour as a coloured heart (Players field `Name|Tribe|Team|AI|HQ|Color`). Everything is logged to
`%APPDATA%\SpieleEntwicklungsKombinat\Paraworld\MIRAGE_ParaWorldStatus.log`.

Every match keeps the id of its own start message (`MatchWebhook`), so the result never goes to another match's
message; if the start message failed, the result is posted as a new message.

Since 2.4.0 the start message is sent only when the match still runs 5 minutes after its start (`MatchWebhook.StartDelay`):
a match that crashes at once, is restarted right away or is shorter than 5 minutes sends nothing at all.

The launcher starts ParaWorldStatus before every game when "EnableDiscordStatus" is on; PWKiller ends it after the
game. Since 2.4.0 PWKiller (and the launcher before a new game) first asks it to finish with the named event
`Local\MIRAGE_ParaWorldStatus_Finish` (`MIRAGE.Shared.Processes.DiscordStatusFinish`): a reported match that still
runs (e.g. the host ended the game with PWKiller) gets its "Multiplayer match ended" message (winner "Unknown" without
a result), then ParaWorldStatus exits. PWKiller waits at most 10 s, then ends it as before.

## Structure

| Folder / file | |
|---|---|
| `Models/` | `GameState` (the state line), `MapInfo`, `PresenceData` (what Discord shows, without Discord types) |
| `Services/` | `GameStateWatcher`, `PresenceBuilder`, `MapCatalog` (the two JSON files), `LauncherStarter`, `DiscordService` (the only class with DiscordRPC types) |
| `ViewModels/` | `MainViewModel`: connection and status text, "Update status" / "Exit" |
| `Views/MainWindow.xaml` | The small window (starts minimized): the icon, the connection and the current status; right click for the menu |
| `App.xaml.cs` | Creates everything; one instance (named mutex) |
| `supported_maps.json`, `map_translations.json` | Embedded in the exe |

## The map files

Both are grouped only for reading ("Singleplayer maps", "SEK maps", "Custom maps"). Map file names are lower case,
without `.ula`.

`supported_maps.json`: maps that have a picture in the Discord application. The key needs the picture `map_<key>`; the
list has other map files that show the same picture.

```json
{ "Singleplayer maps": { "single_05": [ "multi_single_05", "koth_holy_city", "multi_4_sav_govhc" ] } }
```

`map_translations.json`: the name shown instead of the name in the map file.

```json
{ "Singleplayer maps": { "single_05": "Mission 5: The Holy City" } }
```

Maps without a picture show their setting (`mapsetting_savanna` ... ; `cave1` / `cave2` as savanna / ash valley), else
`mod_unknown`.

Log: `%APPDATA%\SpieleEntwicklungsKombinat\Paraworld\MIRAGE_ParaWorldStatus.log`.
