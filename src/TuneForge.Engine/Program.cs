using System.Diagnostics;
using System.Security.Principal;
using TuneForge.Engine.Core;
using TuneForge.Engine.Core.Catalog;

// Arguments: --pipe <name> --client-sid <sid> --parent-pid <pid>
var arguments = ParseArguments(args);
if (arguments is null)
{
    return 2;
}

if (EngineChecks.UnsafeEnvironment(name => Environment.GetEnvironmentVariable(name)))
{
    return 4;
}

#if !DEBUG
// An installed engine sits in Program Files, where only admins can change it or its files.
if (!EngineChecks.InProtectedFolder(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)))
{
    return 5;
}
#endif

var hostPath = Path.Combine(AppContext.BaseDirectory, "TuneForge.exe");
using var stop = new CancellationTokenSource();
Process parent;
try
{
    parent = Process.GetProcessById(arguments.Value.ParentPid);
}
catch (ArgumentException)
{
    return 6;
}

using var _ = parent;
parent.EnableRaisingEvents = true;
parent.Exited += (_, _) => stop.Cancel();

JournalLocation.EnsureProtected();
using var journal = Journal.OpenForWriting(JournalLocation.DatabasePath);
var registry = new WindowsRegistryStore(arguments.Value.ClientSid);
var userPaths = UserPaths.For(arguments.Value.ClientSid);
var runner = new WindowsProcessRunner();
var system = new SystemOperations(
    new CleanupService(CleanupService.Standard(userPaths), new WindowsRecycleBin()),
    new StartupService(registry, userPaths),
    new ServiceManager(registry, new WindowsServiceSource()),
    new FeatureService(runner, new WmiFeatureStateReader()),
    new RepairService(runner, new WindowsDirectoryMover()),
    new BuiltInAppService(runner, AppCatalogs.LoadBuiltIn()),
    new DnsService(runner, new WindowsDnsAdapters(), new FileDnsBackup(JournalLocation.DnsBackupPath)),
    new AdvancedService(runner, new FileAdvancedState(JournalLocation.AdvancedStatePath), new WindowsAdapterSettings()),
    new SecurityService(runner),
    new BandwidthLimits(runner),
    new BiosRestart(runner),
    new DisplayDriverRemover(
        runner,
        new SystemRestorePointService(),
        DisplayDriverRemover.DefaultInfFolder,
        DisplayDriverRemover.DefaultBackupRoot,
        Environment.OSVersion.Version.Build),
    new RestorePointManager(),
    new HostsFile(HostsFile.DefaultPath, Path.Combine(JournalLocation.Folder, "hosts-backup")),
    new AllDriversBackup(runner, userPaths.Profile, Environment.OSVersion.Version.Build),
    new FirewallBlocks(runner),
    runner,
    runner,
    new TrackingControl(new WindowsTrackingSource(registry), runner, new FileTrackingMemory(TrackingControl.DefaultMemoryPath)),
    new UpdateControl(registry));
var tweaks = new TweakEngine(
    TweakCatalog.LoadEmbedded(),
    registry,
    journal,
    new SystemRestorePointService(),
    arguments.Value.ClientSid.Value,
    Environment.OSVersion.Version.Build,
    typeof(TweakEngine).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

var server = new EngineServer(
    new EngineOptions(
        arguments.Value.Pipe,
        arguments.Value.ClientSid,
        hostPath,
        TimeSpan.FromSeconds(30)),
    tweaks,
    system);

try
{
    await server.RunAsync(stop.Token);
    return 0;
}
catch (OperationCanceledException)
{
    return 0;
}
catch (UnauthorizedAccessException)
{
    return 3;
}

static (string Pipe, SecurityIdentifier ClientSid, int ParentPid)? ParseArguments(string[] values)
{
    if (values.Length != 6 || values[0] != "--pipe" || values[2] != "--client-sid" || values[4] != "--parent-pid")
    {
        return null;
    }

    if (!values[1].StartsWith("TuneForge.Engine.", StringComparison.Ordinal)
        || !int.TryParse(values[5], out var parentPid))
    {
        return null;
    }

    try
    {
        return (values[1], new SecurityIdentifier(values[3]), parentPid);
    }
    catch (ArgumentException)
    {
        return null;
    }
}
