using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;
using TuneForge.Contracts;
using TuneForge.Engine.Core;

namespace TuneForge.Host;

/// <summary>The tray icon and the once-a-minute automation check. It runs without admin rights.</summary>
public sealed class TrayAgent : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _trayImage;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly AutomationRunner _runner;
    private readonly GameBooster _games;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> Logged = new();
    private int _running;
    private int _gamesRunning;

    public TrayAgent(SettingsStore settings, IAutomationActions actions, IGameSettings gameSettings, IPowerPlans plans, IRunningApps apps, Action open, Action exit)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open TuneForge", null, (_, _) => open());
        menu.Items.Add(new ToolStripSeparator());
        var turbo = new ToolStripMenuItem("Turbo mode");
        turbo.Click += (_, _) => Guarded(() => _games!.SetTurbo(!_games.TurboOn));
        menu.Items.Add(turbo);
        menu.Items.Add("Clean memory", null, (_, _) => CleanMemory(actions));
        var power = new ToolStripMenuItem("Skip updates");
        power.DropDownItems.Add("Shut down...", null, (_, _) => SkipUpdates(restart: false));
        power.DropDownItems.Add("Restart...", null, (_, _) => SkipUpdates(restart: true));
        menu.Items.Add(power);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        menu.Opening += (_, _) => turbo.Checked = _games?.TurboOn == true;

        using var image = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/TuneForge.ico")).Stream;
        _trayImage = new Icon(image, SystemInformation.SmallIconSize);
        _icon = new NotifyIcon { Icon = _trayImage, Text = "TuneForge", ContextMenuStrip = menu };
        _icon.DoubleClick += (_, _) => open();

        _runner = new AutomationRunner(settings, actions, () => DateTimeOffset.UtcNow, Notify);
        _timer.Tick += (_, _) => Check();
        _games = new GameBooster(settings, gameSettings, plans, apps, Notify);
        _gameTimer.Tick += (_, _) => CheckGames();
        Guarded(_games.Recover);
    }

    public GameBooster Games => _games;

    /// <summary>Runs off the menu's thread, so the tray stays responsive while memory is trimmed.</summary>
    private void CleanMemory(IAutomationActions actions) => Task.Run(() =>
    {
        try
        {
            Notify("Clean memory", TrayMessages.Memory(actions.TrimMemory()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Notify("Clean memory", "Memory couldn't be cleaned this time.");
        }
    });

    private void SkipUpdates(bool restart)
    {
        var question = restart ? "Restart this PC now?" : "Shut down this PC now?";
        if (MessageBox.Show($"{question} Save your work first.", "Skip updates", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        Task.Run(() =>
        {
            var result = SkipUpdatesPower.Run(restart);
            if (!result.Ok)
            {
                Notify("Skip updates", result.Message);
            }
        });
    }

    /// <summary>The icon shows only while something needs it, and the checks only run then too.</summary>
    public void Apply(SettingsUpdate choices)
    {
        var automations = choices.MemoryAuto || choices.CleanAuto || choices.StartupWatch || choices.RegistryBackup || choices.HealthWeekly || choices.TrackingWatch;
        var games = _games.HasWork;
        _icon.Visible = automations || games || choices.CloseToTray || choices.StartWithWindows;
        _timer.IsEnabled = automations;
        _gameTimer.IsEnabled = games;
    }

    private void CheckGames()
    {
        if (Interlocked.Exchange(ref _gamesRunning, 1) == 0)
        {
            Task.Run(() =>
            {
                try
                {
                    Guarded(_games.Tick);
                }
                finally
                {
                    Interlocked.Exchange(ref _gamesRunning, 0);
                }
            });
        }
    }

    private static void Guarded(Action work)
    {
        try
        {
            work();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A check that can't finish tries again on its next turn.
        }
        catch (Exception exception)
        {
            // Unexpected, but one failure must not end every later check. Logged once per kind, as checks repeat every few seconds.
            if (Logged.TryAdd(exception.GetType(), true))
            {
                App.LogCrash(exception);
            }
        }
    }

    private void Notify(string title, string message) =>
        _icon.ShowBalloonTip(5000, title, message, ToolTipIcon.None);

    private void Check()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                Guarded(_runner.Tick);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        });
    }

    public void Dispose()
    {
        _timer.Stop();
        _gameTimer.Stop();
        Guarded(_games.End);
        _icon.Visible = false;
        _icon.Dispose();
        _trayImage.Dispose();
    }
}
