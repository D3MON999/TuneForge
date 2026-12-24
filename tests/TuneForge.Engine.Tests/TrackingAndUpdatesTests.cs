using TuneForge.Contracts;
using TuneForge.Engine.Core;
using TuneForge.Engine.Core.Catalog;
using Xunit;

namespace TuneForge.Engine.Tests;

public sealed class TrackingAndUpdatesTests : IDisposable
{
    private const string Task1 = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator";
    private const string Task2 = @"\Microsoft\Windows\Autochk\Proxy";
    private const string User = "S-1-5-21-1-2-3-1001";
    private readonly string _folder = Directory.CreateTempSubdirectory("tuneforge-tracking").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>A PC whose services and tasks answer to the same commands Windows' tools take.</summary>
    private sealed class FakePc : ITrackingSource, IProcessRunner
    {
        public Dictionary<string, string> Services { get; } = new() { ["DiagTrack"] = "auto", ["InventorySvc"] = "delayed-auto" };

        public Dictionary<string, bool> Tasks { get; } = new() { [Task1] = true, [Task2] = false };

        public HashSet<string> Refuse { get; } = [];

        public List<string> Lines { get; } = [];

        public string? ServiceStart(string name) => Services.GetValueOrDefault(name);

        public bool? TaskEnabled(string path) => Tasks.TryGetValue(path, out var on) ? on : null;

        public int Run(string tool, IReadOnlyList<string> arguments, TimeSpan timeLimit)
        {
            Lines.Add($"{tool} {string.Join(' ', arguments)}");
            if (arguments.Any(Refuse.Contains))
            {
                return 5;
            }

            if (tool == "sc.exe" && arguments[0] == "config")
            {
                Services[arguments[1]] = arguments[3];
            }

            if (tool == "schtasks.exe")
            {
                Tasks[arguments[2]] = arguments[3] == "/enable";
            }

            return 0;
        }
    }

    private (FakePc Pc, TrackingControl Control) Pc()
    {
        var pc = new FakePc();
        return (pc, new TrackingControl(pc, pc, new FileTrackingMemory(Path.Combine(_folder, "tracking.json"))));
    }

    [Fact]
    public void TurningTrackingOffAndOnRestoresExactlyWhatWasThere()
    {
        var (pc, control) = Pc();
        Assert.True(control.Set(new TrackingSetRequest(true)).Ok);
        Assert.True(control.TurnedOff);
        Assert.All(control.Read(), part => Assert.False(part.Running));
        Assert.Contains(pc.Lines, line => line.Contains("add rule") && line.Contains("service=DiagTrack"));

        Assert.True(control.Set(new TrackingSetRequest(false)).Ok);
        Assert.False(control.TurnedOff);
        Assert.Equal("auto", pc.Services["DiagTrack"]);
        Assert.Equal("delayed-auto", pc.Services["InventorySvc"]);
        Assert.True(pc.Tasks[Task1]);
        Assert.False(pc.Tasks[Task2]);
    }

    [Fact]
    public void AnUpdateTurningTrackingBackOnIsNoticedAndTheFirstStateIsKept()
    {
        var (pc, control) = Pc();
        control.Set(new TrackingSetRequest(true));
        pc.Services["DiagTrack"] = "demand";
        pc.Tasks[Task1] = true;

        Assert.Equal(["Tracking service", "Usage report"], control.Read().Where(part => part.BackOn).Select(part => part.Title));

        control.Set(new TrackingSetRequest(true));
        control.Set(new TrackingSetRequest(false));
        Assert.Equal("auto", pc.Services["DiagTrack"]);
    }

    [Fact]
    public void ARefusedChangeIsReportedAndDoesNotLookLikeItCameBack()
    {
        var (pc, control) = Pc();
        pc.Refuse.Add("InventorySvc");
        var result = control.Set(new TrackingSetRequest(true));

        Assert.False(result.Ok);
        Assert.Contains("refused 1 part", result.Message);
        Assert.DoesNotContain(control.Read(), part => part.BackOn);
        Assert.True(control.Read().Single(part => part.Id == "InventorySvc").Running);
    }

    [Fact]
    public void TurningItOnWithoutHavingTurnedItOffIsRefused() =>
        Assert.Throws<CatalogRequestException>(() => Pc().Control.Set(new TrackingSetRequest(false)));

    [Fact]
    public void AnInterruptedSaveKeepsWhatWasRememberedBefore()
    {
        var path = Path.Combine(_folder, "memory.json");
        var memory = new FileTrackingMemory(path);
        memory.Save(new TrackingMemory(new() { ["DiagTrack"] = "auto" }, [], false));

        // Blocks the save part way, at the point where the finished file would replace the old one.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => memory.Save(new TrackingMemory([], [], false)));
        }

        Assert.Equal("auto", memory.Load()!.Services["DiagTrack"]);
    }

    [Fact]
    public void ResetTweaksAreOnlyOnesTuneForgeSetAndNobodyUndid()
    {
        const int build = 26300;
        var catalog = TweakCatalog.LoadEmbedded();
        var registry = new FakeRegistry();
        using var journal = Journal.OpenForWriting(Path.Combine(_folder, "journal.db"));
        var engine = new TweakEngine(catalog, registry, journal, new FakeRestorePoints(), User, build, "1.0.0");
        var scanner = new TweakScanner(catalog, registry, build);
        IReadOnlyList<string> Reset() => TrackingSummary.Build([], false, scanner.Scan(), journal.ActiveTweaks(User, catalog)).ResetTweaks.Select(tweak => tweak.Id).ToList();

        engine.Apply(new ApplyRequest(["ai.disable-notepad-ai", "ai.settings-agent", "privacy.activity"], false));
        Assert.Empty(Reset());

        registry.DeleteValue("HKLM", @"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures");
        engine.RemoveLock("ai.settings-agent");
        Assert.Equal(["ai.disable-notepad-ai"], Reset());

        engine.UndoAll();
        Assert.Empty(Reset());
    }

    [Fact]
    public void YourOwnUndoIsNeverBlamedOnWindows()
    {
        const int build = 26300;
        var catalog = TweakCatalog.LoadEmbedded();
        var registry = new FakeRegistry();
        using var journal = Journal.OpenForWriting(Path.Combine(_folder, "journal.db"));
        var engine = new TweakEngine(catalog, registry, journal, new FakeRestorePoints(), User, build, "1.0.0");
        var scanner = new TweakScanner(catalog, registry, build);
        IReadOnlyList<string> Reset() => TrackingSummary.Build([], false, scanner.Scan(), journal.ActiveTweaks(User, catalog)).ResetTweaks.Select(tweak => tweak.Id).ToList();
        void WindowsResets(string id)
        {
            foreach (var action in catalog.Items.Single(item => item.Id == id).Actions)
            {
                registry.DeleteValue(action.Hive, action.Path, action.Name);
            }
        }

        const string notepad = "ai.disable-notepad-ai";
        engine.Apply(new ApplyRequest([notepad], false));
        WindowsResets(notepad);
        Assert.Equal([notepad], Reset());

        var again = engine.Apply(new ApplyRequest([notepad], false));
        engine.Undo(again.ChangeSetId);
        Assert.Empty(Reset());

        // Turning it on once more means a later reset is Windows' doing again.
        engine.Apply(new ApplyRequest([notepad], false));
        Assert.Empty(Reset());
        WindowsResets(notepad);
        Assert.Equal([notepad], Reset());
        engine.Apply(new ApplyRequest([notepad], false));

        // These two share a setting, so undoing the first takes part of the second with it.
        var first = engine.Apply(new ApplyRequest(["privacy.disable-telemetry"], false));
        engine.Apply(new ApplyRequest(["privacy.activity"], false));
        engine.Undo(first.ChangeSetId);
        Assert.Equal(TweakStates.NotApplied, scanner.Scan().Single(tweak => tweak.Id == "privacy.activity").State);
        Assert.Empty(Reset());
    }

    [Fact]
    public void UpdatesOnlyWhenISayPinsThisVersionAndUndoesCleanly()
    {
        var registry = new FakeRegistry();
        registry.Write("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", new RegistryValue("string", "26H2"));
        using var journal = Journal.OpenForWriting(Path.Combine(_folder, "journal.db"));
        var engine = new TweakEngine(TweakCatalog.LoadEmbedded(), registry, journal, new FakeRestorePoints(), User, 26300, "1.0.0");
        var control = new UpdateControl(registry);
        const string policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        engine.Apply(new ApplyRequest(["update.prevent-update-auto-reboot"], false));

        Assert.False(control.Manual);
        Assert.True(control.Set(engine, true, 26300).Ok);
        Assert.True(control.Manual);
        Assert.Equal("26H2", registry.Read("HKLM", policy, "TargetReleaseVersionInfo")!.Data);
        Assert.Equal("Windows 11", registry.Read("HKLM", policy, "ProductVersion")!.Data);

        Assert.True(control.Set(engine, false, 26300).Ok);
        Assert.False(control.Manual);
        Assert.Null(registry.Read("HKLM", policy, "TargetReleaseVersionInfo"));
        Assert.Null(registry.Read("HKLM", policy + @"\AU", "AUOptions"));

        // Set by its own tweak before the switch, so it stays.
        Assert.Equal("1", registry.Read("HKLM", policy + @"\AU", "NoAutoRebootWithLoggedOnUsers")!.Data);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SkippingUpdatesNeverAsksWindowsToInstallThem(bool restart, bool fastStartup) =>
        Assert.Equal(0u, SkipUpdatesPower.Flags(restart, fastStartup) & SkipUpdatesPower.InstallUpdates);

    [Fact]
    public void WaitingUpdatesAreNamedByTheMostUrgentState()
    {
        Assert.Equal("none", WaitingUpdates.Decide(false, []).State);
        Assert.Equal("available", WaitingUpdates.Decide(false, [("A", false)]).State);
        Assert.Equal("downloaded", WaitingUpdates.Decide(false, [("A", false), ("B", true)]).State);
        Assert.Equal("restart", WaitingUpdates.Decide(true, [("B", true)]).State);
    }

    [Theory]
    [InlineData("privacy.tracking-service")]
    [InlineData("ai.app-models")]
    [InlineData("browser.edge-telemetry")]
    [InlineData("update.prevent-update-auto-reboot")]
    public void AdvancedIncludesTheNewSafeTweaks(string id) => Assert.Contains(id, TweakCatalog.LoadEmbedded().PresetIds("advanced"));
}
