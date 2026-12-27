# PWKiller

`Tools/PWKiller.exe`, .NET 10 (WinForms), started by the MIRAGE launcher. Uses `Shared` (`MIRAGE.Shared.dll`).

| Arguments | |
|---|---|
| none | Window with "End processes": ends `Paraworld.exe`, `PWClient.exe`, `PWServer.exe` and `ParaWorldStatus.exe`, sets `Root/Pest/Server/UseUslCPP` to `'1'` |
| `--watch` (old: `-SSSOffAfterPWExit`) | Background, no window. Waits for `PWClient.exe` (without a time limit while `Paraworld.exe` is still starting, otherwise one minute), then opens the PWKiller window. Ends the rest of the game (`Paraworld.exe`, `PWClient.exe`, `PWServer.exe`, the Discord status) when `PWClient.exe` is gone, or when a `PWServer.exe` (it can start and end any number of times) **crashes**, i.e. ends with an error exit code (e.g. `0xC0000005`). A `PWServer.exe` that ends with exit code 0 (a game is over, the client goes back to the menu), or whose exit code can't be read, is a normal end: the watch goes on. The exit codes are written to the PWKiller log. "Gone" = missing for 3 seconds in a row. Then it sets `UseUslCPP` to `'1'` and closes the PWKiller window. A dedicated server (`PWServer.exe` without `PWClient.exe`) ends when `PWServer.exe` is gone. |
| `--kill-all` (old: `-KillAll`) | No window. Ends the game and every other PWKiller, sets `UseUslCPP` to `'1'`. |

- The launcher starts `--watch` together with the game; `--watch` opens the window once `PWClient.exe` runs.
- One instance per mode (named mutex); a second start in the same mode does nothing.
- A process that can't be ended (already gone, no access) is logged and skipped; it doesn't crash PWKiller.
- ParaWorldStatus is ended last (2.1.0): after the game's processes, PWKiller asks it to finish (`DiscordStatusFinish`,
  so it sends the "match ended" message of a running match) and waits up to 10 s for it to exit before ending it.
- Log: `%APPDATA%\SpieleEntwicklungsKombinat\Paraworld\MIRAGE_PWKiller.log`.
- Texts: `PWKillerTitleText` / `PWKillerButtonText` from `Tools/MIRAGE Launcher/Locale.json` in the game language;
  English if the file is missing.
- `Core/` has the logic without WinForms (also compiled by the `Tests` project).