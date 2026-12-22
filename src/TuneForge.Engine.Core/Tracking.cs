using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using TuneForge.Contracts;
using TuneForge.Engine.Core.Catalog;

namespace TuneForge.Engine.Core;

public interface ITrackingSource
{
    /// <summary>The start setting as sc.exe names it, or null when this PC doesn't have the service.</summary>
    string? ServiceStart(string name);

    /// <summary>Whether the task may run, or null when this PC doesn't have it.</summary>
    bool? TaskEnabled(string path);
}

/// <summary>Reads services and tasks. It changes nothing and needs no admin rights.</summary>
public sealed class WindowsTrackingSource(IRegistryStore registry) : ITrackingSource
{
    public string? ServiceStart(string name)
    {
        var path = $@"SYSTEM\CurrentControlSet\Services\{name}";
        return registry.Read("HKLM", path, "Start")?.Data switch
        {
            "2" => registry.Read("HKLM", path, "DelayedAutostart")?.Data == "1" ? "delayed-auto" : "auto",
            "3" => "demand",
            "4" => "disabled",
            _ => null,
        };
    }

    public bool? TaskEnabled(string path)
    {
        try
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            service.Connect();
            return (bool)service.GetFolder("\\").GetTask(path).Enabled;
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or ArgumentNullException)
        {
            return null;
        }
    }
}

/// <summary>What was on before, so turning tracking back on restores exactly that.</summary>
public sealed record TrackingMemory(Dictionary<string, string> Services, List<string> Tasks, bool Firewall);

public interface ITrackingMemory
{
    TrackingMemory? Load();

    void Save(TrackingMemory memory);

    void Clear();
}

/// <summary>Sits beside the journal, so only admins can write it. The app without admin rights only reads it.</summary>
public sealed class FileTrackingMemory(string path) : ITrackingMemory
{
    public TrackingMemory? Load()
    {
        try
        {
            var memory = JsonSerializer.Deserialize<TrackingMemory>(File.ReadAllText(path));
            return memory is { Services: not null, Tasks: not null } ? memory : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(TrackingMemory memory) => File.WriteAllText(path, JsonSerializer.Serialize(memory));

    public void Clear() => File.Delete(path);
}

/// <summary>
/// The parts of Windows that collect usage data and send it to Microsoft. The list is fixed, and anything
/// this PC doesn't have is skipped. Tasks Windows needs for updates or app compatibility aren't on it.
/// </summary>
public sealed class TrackingControl(ITrackingSource source, IProcessRunner runner, ITrackingMemory memory)
{
    public const string FirewallRule = "TuneForge block Windows tracking";
    private const string TaskRoot = @"\Microsoft\Windows\";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly (string Name, string Title)[] Services =
    [
        ("DiagTrack", "Tracking service"),
        ("InventorySvc", "App inventory service"),
    ];

    private static readonly (string Path, string Title)[] Tasks =
    [
        (@"Application Experience\Microsoft Compatibility Appraiser", "App and hardware report"),
        (@"Application Experience\Microsoft Compatibility Appraiser Exp", "App and hardware report (new)"),
        (@"Application Experience\ProgramDataUpdater", "Installed programs report"),
        (@"Autochk\Proxy", "Disk check report"),
        (@"Customer Experience Improvement Program\Consolidator", "Usage report"),
        (@"Customer Experience Improvement Program\UsbCeip", "USB device report"),
        (@"Customer Experience Improvement Program\KernelCeipTask", "System usage report"),
        (@"Device Information\Device", "Hardware report"),
        (@"Device Information\Device User", "Hardware report for your account"),
        (@"DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector", "Disk report"),
        (@"Feedback\Siuf\DmClient", "Feedback requests"),
        (@"Feedback\Siuf\DmClientOnScenarioDownload", "Feedback downloads"),
        (@"Flighting\FeatureConfig\UsageDataReporting", "Feature usage report"),
        (@"Flighting\FeatureConfig\UsageDataFlushing", "Feature usage collection"),
        (@"Flighting\FeatureConfig\UsageDataReceiver", "Feature usage receiver"),
        (@"Flighting\FeatureConfig\BootstrapUsageDataReporting", "Feature usage report at startup"),
        (@"Flighting\FeatureConfig\GovernedFeatureUsageProcessing", "Feature usage processing"),
    ];

    public static string DefaultMemoryPath => Path.Combine(JournalLocation.Folder, "tracking.json");

    public IReadOnlyList<TrackingPart> Read()
    {
        var remembered = memory.Load();
        var parts = new List<TrackingPart>();
        foreach (var (name, title) in Services)
        {
            if (source.ServiceStart(name) is { } start)
            {
                var on = start != "disabled";
                parts.Add(new TrackingPart(name, title, "service", on, on && remembered?.Services.ContainsKey(name) == true));
            }
        }

        foreach (var (path, title) in Tasks)
        {
            if (source.TaskEnabled(TaskRoot + path) is { } on)
            {
                parts.Add(new TrackingPart(path, title, "task", on, on && remembered?.Tasks.Contains(path) == true));
            }
        }

        return parts;
    }

    public bool TurnedOff => memory.Load() is not null;

    public OperationResult Set(TrackingSetRequest request) => request.Off ? TurnOff() : TurnOn();

    private OperationResult TurnOff()
    {
        // Kept from the first time, so doing this again after an update can't forget how the PC started out.
        var remembered = memory.Load() ?? new TrackingMemory([], [], false);
        var changed = 0;
        var refused = 0;
        foreach (var (name, _) in Services)
        {
            if (source.ServiceStart(name) is not { } start || start == "disabled")
            {
                continue;
            }

            // Saved before each change, so a crash part way still leaves a way back.
            var added = remembered.Services.TryAdd(name, start);
            memory.Save(remembered);
            runner.Run("sc.exe", ["config", name, "start=", "disabled"], Limit);
            runner.Run("sc.exe", ["stop", name], Limit);
            var off = source.ServiceStart(name) == "disabled";
            Count(off, ref changed, ref refused);
            if (!off && added)
            {
                // Never went off, so it mustn't look later as if Windows turned it back on.
                remembered.Services.Remove(name);
            }
        }

        foreach (var (path, _) in Tasks)
        {
            if (source.TaskEnabled(TaskRoot + path) != true)
            {
                continue;
            }

            var added = !remembered.Tasks.Contains(path);
            if (added)
            {
                remembered.Tasks.Add(path);
            }

            memory.Save(remembered);
            runner.Run("schtasks.exe", ["/change", "/tn", TaskRoot + path, "/disable"], Limit);
            var off = source.TaskEnabled(TaskRoot + path) == false;
            Count(off, ref changed, ref refused);
            if (!off && added)
            {
                remembered.Tasks.Remove(path);
            }
        }

        // Removed first, so doing this twice doesn't leave two rules.
        RemoveRule();
        var blocked = runner.Run(
            "netsh.exe",
            ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=out", "action=block",
                $"program={Path.Combine(Environment.SystemDirectory, "svchost.exe")}", "service=DiagTrack", "enable=yes"],
            Limit) == 0;
        memory.Save(remembered with { Firewall = blocked });

        var text = changed == 0 && refused == 0
            ? "Windows tracking was already off."
            : $"Turned off {Things(changed)}.";
        if (refused > 0)
        {
            text += $" Windows refused {Things(refused)}.";
        }

        return new OperationResult(refused == 0 && blocked, blocked ? text : $"{text} The firewall rule couldn't be added.");
    }

    private OperationResult TurnOn()
    {
        var remembered = memory.Load() ?? throw new CatalogRequestException("TuneForge hasn't turned tracking off on this PC.");
        var refused = 0;

        // Names come from the fixed lists, never straight from the file.
        foreach (var (name, _) in Services)
        {
            if (remembered.Services.TryGetValue(name, out var start) && start is "auto" or "delayed-auto" or "demand"
                && source.ServiceStart(name) == "disabled"
                && runner.Run("sc.exe", ["config", name, "start=", start], Limit) != 0)
            {
                refused++;
            }
        }

        foreach (var (path, _) in Tasks)
        {
            if (remembered.Tasks.Contains(path) && source.TaskEnabled(TaskRoot + path) == false
                && runner.Run("schtasks.exe", ["/change", "/tn", TaskRoot + path, "/enable"], Limit) != 0)
            {
                refused++;
            }
        }

        RemoveRule();
        if (refused > 0)
        {
            return new OperationResult(false, $"Windows refused {Things(refused)}. Try again to restore the rest.");
        }

        memory.Clear();
        return new OperationResult(true, "Everything is back the way it was before. Services start again after a restart.", true);
    }

    private void RemoveRule() =>
        runner.Run("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule}"], Limit);

    private static void Count(bool worked, ref int changed, ref int refused)
    {
        if (worked)
        {
            changed++;
        }
        else
        {
            refused++;
        }
    }

    private static string Things(int count) => count == 1 ? "1 part" : $"{count.ToString(CultureInfo.InvariantCulture)} parts";
}

/// <summary>Puts the tracking parts and the privacy tweaks together, and spots what was undone since.</summary>
public static class TrackingSummary
{
    private static bool IsPrivacy(TweakStatus tweak) => tweak.Category is "privacy" or "ai";

    /// <summary>applied holds the tweaks TuneForge set and hasn't undone, from the journal.</summary>
    public static TrackingReport Build(
        IReadOnlyList<TrackingPart> parts,
        bool turnedOff,
        IReadOnlyList<TweakStatus> tweaks,
        IReadOnlySet<string> applied)
    {
        var privacy = tweaks.Where(tweak => IsPrivacy(tweak) && tweak.State != TweakStates.Unsupported).ToList();
        var reset = privacy
            .Where(tweak => tweak.State == TweakStates.NotApplied && applied.Contains(tweak.Id))
            .Select(tweak => new ResetTweak(tweak.Id, tweak.Title))
            .ToList();

        // The service is already counted as a part, so its tweak isn't counted twice.
        var counted = privacy.Where(tweak => tweak.Presets.Count > 0 && tweak.Id != "privacy.tracking-service").ToList();
        return new TrackingReport(
            parts,
            turnedOff,
            reset,
            parts.Count(part => !part.Running) + counted.Count(tweak => tweak.State == TweakStates.Applied),
            parts.Count + counted.Count);
    }

    public static IReadOnlyList<string> BackOn(TrackingReport report) =>
        report.Parts.Where(part => part.BackOn).Select(part => part.Title)
            .Concat(report.ResetTweaks.Select(tweak => tweak.Title))
            .ToList();
}
