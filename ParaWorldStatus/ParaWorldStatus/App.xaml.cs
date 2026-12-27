using MIRAGE.Shared;
using MIRAGE.Shared.Logging;
using ParaWorldStatus.Services;
using ParaWorldStatus.ViewModels;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ParaWorldStatus;

/// <summary>
/// ParaWorldStatus.exe in Tools\ParaWorldStatus: shows the game state in Discord (rich presence) and starts the launcher
/// when someone clicks "Join". The game writes its state to %APPDATA%\SpieleEntwicklungsKombinat\Paraworld\DiscordState.
/// When the host of a network multiplayer match with at least two human players starts the match, it posts the match
/// info to the match webhook (<see cref="MatchWebhookAddress"/>; off with --no-match-webhook).
/// <para>--encode-webhook "&lt;address&gt;": writes the encoded address for MatchWebhookAddress.cs to webhook_data.txt and exits.</para>
/// </summary>
public partial class App : Application
{
    private const string c_MutexName = @"Local\MIRAGE_ParaWorldStatus";

    private Mutex? m_instanceMutex;
    private AppLog? m_log;
    private DiscordService? m_discord;
    private GameStateWatcher? m_watcher;
    private HttpClient? m_http;

    protected override void OnStartup(StartupEventArgs p_Args)
    {
        base.OnStartup(p_Args);

        if ((p_Args.Args.Length == 2) && (p_Args.Args[0] == "--encode-webhook"))
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "webhook_data.txt"), MatchWebhookAddress.ToCSharp(p_Args.Args[1]) + Environment.NewLine);
            Shutdown();
            return;
        }
        bool matchWebhook = !p_Args.Args.Contains("--no-match-webhook", StringComparer.OrdinalIgnoreCase);

        m_instanceMutex = new Mutex(true, c_MutexName, out bool isFirst);
        if (!isFirst)
        {
            // Already running (the launcher restarts it before every game; a second one would fight over Discord).
            m_instanceMutex.Dispose();
            m_instanceMutex = null;
            Shutdown();
            return;
        }

        var paths = GamePaths.FromToolSubDir(AppContext.BaseDirectory);
        m_log = new AppLog("MIRAGE.ParaWorldStatus", Path.Combine(paths.AppDataDir, "MIRAGE_ParaWorldStatus.log"), 0);
        AppLog log = m_log;
        DispatcherUnhandledException += (_, p_E) =>
        {
            log.Error($"Unhandled: {p_E.Exception}");
            p_E.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, p_E) => log.Error($"Unhandled: {p_E.ExceptionObject}");

        MapCatalog maps;
        try
        {
            maps = MapCatalog.LoadEmbedded();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log.Error($"Map lists can't be read: {ex.Message}");
            maps = new MapCatalog([], []);
        }

        PresenceBuilder builder = new(maps, PresenceBuilder.NewPartyId());
        m_discord = new DiscordService(log);
        LauncherStarter launcher = new(paths.LauncherExe, log);
        m_watcher = new GameStateWatcher(paths.DiscordStateDir, log);
        GameStateWatcher watcher = m_watcher;

        MainViewModel viewModel = new(builder, m_discord.SetPresence, watcher.ReadNow, Shutdown);
        m_discord.ConnectionChanged += viewModel.OnConnectionChanged;
        m_discord.JoinRequested += p_Secret =>
        {
            string? error = launcher.Join(p_Secret);
            if (error is not null)
            {
                _ = Dispatcher.Invoke(() => MessageBox.Show(error, "ParaWorld Status", MessageBoxButton.OK, MessageBoxImage.Error));
            }
        };
        watcher.StateChanged += viewModel.OnStateChanged;

        Uri? webhook = matchWebhook ? MatchWebhookAddress.Get() : null;
        MatchReporter reporter = new();
        if (webhook is not null)
        {
            m_http = WebhookSender.CreateClient();
            WebhookSender sender = new(m_http, webhook, log);
            DiscordAppAssets assets = new(m_http, log);
            string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
            watcher.StateChanged += p_State =>
            {
                if (reporter.OnState(p_State))
                {
                    log.Info($"Match started ({p_State.Humans} humans, {p_State.Players.Count} players): sending the match webhook.");
                    DateTime startUtc = DateTime.UtcNow;
                    _ = Task.Run(async () =>
                    {
                        string? image = MatchMessage.GetMapImageUrl(await assets.GetAsync().ConfigureAwait(false), maps, p_State);
                        _ = await sender.SendAsync(MatchMessage.BuildJson(p_State, maps, startUtc, version, image)).ConfigureAwait(false);
                    });
                }
            };
        }
        else
        {
            log.Info(matchWebhook ? "No match webhook address set." : "Match webhook switched off (--no-match-webhook).");
        }

        if (!m_discord.Start(PresenceBuilder.Starting()))
        {
            _ = MessageBox.Show("ParaWorldStatus could not start the Discord connection.", "ParaWorld Status", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        try
        {
            // The state file found now can be left over from a game that crashed: don't report that match again.
            reporter.IgnoreRunningMatch();
            watcher.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.Error($"Can't watch {paths.DiscordStateDir}: {ex.Message}");
        }
        finally
        {
            reporter.StopIgnoring();
        }

        Views.MainWindow window = new() { DataContext = viewModel };
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs p_Args)
    {
        m_watcher?.Dispose();
        m_discord?.Dispose();
        m_http?.Dispose();
        if (m_instanceMutex is not null)
        {
            m_instanceMutex.ReleaseMutex();
            m_instanceMutex.Dispose();
        }
        m_log?.Dispose();
        base.OnExit(p_Args);
    }
}
