using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using TuneForge.Contracts;
using TuneForge.Engine.Core.Catalog;

namespace TuneForge.Engine.Core;

/// <summary>
/// Makes Windows Update wait: it asks before downloading, never restarts while you're signed in, and stays on
/// the current Windows version until that version stops getting security updates. Written through the journal.
/// </summary>
public sealed class UpdateControl(IRegistryStore registry)
{
    private const string Policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string ChangeId = "updates:only-when-i-say";
    private const string VersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public string? Version => registry.Read("HKLM", VersionKey, "DisplayVersion")?.Data;

    public bool Manual => Settings(null).All(action => action.Target!.SameAs(registry.Read(action.Hive, action.Path, action.Name)));

    public OperationResult Set(TweakEngine engine, bool manual, int build)
    {
        if (manual)
        {
            return engine.ApplyBuilt(BuildChange(true, build));
        }

        // Without a record of the change, the values were set some other way, so they're simply removed.
        return engine.UndoBuilt(ChangeId) ?? engine.ApplyBuilt(BuildChange(false, build));
    }

    private TweakItem BuildChange(bool manual, int build)
    {
        if (Version is not { Length: > 0 } version)
        {
            throw new CatalogRequestException("Windows didn't say which version this is, so nothing was changed.");
        }

        var actions = Settings((build >= 22000 ? "Windows 11" : "Windows 10", version));
        if (!manual)
        {
            // Only values that are still ours go, so a choice made elsewhere since is left alone. The pinned
            // version is matched by name, because Windows may have moved on since it was set.
            actions = actions
                .Where(action => registry.Read(action.Hive, action.Path, action.Name) is { } current
                    && (action.Target!.SameAs(current) || action.Name == "TargetReleaseVersionInfo"))
                .Select(action => action with { Kind = null, Value = null, Delete = true })
                .ToList();
        }

        return new TweakItem(
            manual ? ChangeId : "updates:automatic", "Updates only when I say", "update", null, "medium", null, "none",
            [], null, null, "TuneForge", actions);
    }

    private static List<RegistryAction> Settings((string Product, string Version)? pin)
    {
        var actions = new List<RegistryAction>
        {
            Number(Policy + @"\AU", "AUOptions", 2),
            Number(Policy + @"\AU", "NoAutoUpdate", 0),
            Number(Policy + @"\AU", "NoAutoRebootWithLoggedOnUsers", 1),
            Number(Policy, "TargetReleaseVersion", 1),
        };
        if (pin is { } wanted)
        {
            actions.Add(Text(Policy, "TargetReleaseVersionInfo", wanted.Version));
            actions.Add(Text(Policy, "ProductVersion", wanted.Product));
        }

        return actions;
    }

    private static RegistryAction Number(string path, string name, int value) =>
        new("HKLM", path, name, "dword", JsonSerializer.SerializeToElement(value));

    private static RegistryAction Text(string path, string name, string value) =>
        new("HKLM", path, name, "string", JsonSerializer.SerializeToElement(value));
}

/// <summary>What Windows Update already knows about. It doesn't go online, download or install anything.</summary>
public static class WaitingUpdates
{
    private const int Software = 1;
    private const int NeverRestarts = 0;

    public static (string State, IReadOnlyList<string> Titles) Read()
    {
        try
        {
            dynamic info = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo")!)!;
            bool restart = info.RebootRequired;

            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")!)!;
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = false;
            var found = new List<(string Title, bool Downloaded)>();
            foreach (dynamic update in searcher.Search("IsInstalled=0 and IsHidden=0").Updates)
            {
                // Optional drivers and Defender definitions never hold up a shutdown.
                if ((int)update.Type == Software && (int)update.InstallationBehavior.RebootBehavior != NeverRestarts)
                {
                    found.Add(((string)update.Title, (bool)update.IsDownloaded));
                }
            }

            return Decide(restart, found);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or ArgumentNullException or UnauthorizedAccessException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return ("unknown", []);
        }
    }

    public static (string State, IReadOnlyList<string> Titles) Decide(bool restart, IReadOnlyList<(string Title, bool Downloaded)> found)
    {
        var titles = found.Select(update => update.Title).ToList();
        return restart ? ("restart", titles)
            : found.Any(update => update.Downloaded) ? ("downloaded", titles)
            : found.Count > 0 ? ("available", titles)
            : ("none", titles);
    }
}

/// <summary>
/// Shuts down or restarts without asking Windows to install what's waiting. Programs still get to ask about
/// unsaved work, and it needs no admin rights.
/// </summary>
public static class SkipUpdatesPower
{
    public const uint InstallUpdates = 0x40;
    private const uint RestartFlag = 0x4;
    private const uint PowerOff = 0x8;
    private const uint Hybrid = 0x200;
    private const uint PlannedReason = 0x80000000;
    private const int OthersSignedIn = 1191;
    private const int AlreadyStarted = 1115;
    private const int AlreadyScheduled = 1190;

    /// <summary>Never includes the flag that installs updates. A restart is always a full one.</summary>
    public static uint Flags(bool restart, bool fastStartup) => restart ? RestartFlag : fastStartup ? PowerOff | Hybrid : PowerOff;

    public static OperationResult Run(bool restart)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
        var fastStartup = key?.GetValue("HiberbootEnabled") is 1;
        if (!AllowShutdown())
        {
            return new OperationResult(false, "Windows didn't let TuneForge shut down this PC.");
        }

        return InitiateShutdownW(null, null, 0, Flags(restart, fastStartup), PlannedReason) switch
        {
            0 => new OperationResult(true, restart ? "Restarting without installing updates." : "Shutting down without installing updates."),
            OthersSignedIn => new OperationResult(false, "Someone else is signed in to this PC. Sign them out first."),
            AlreadyStarted or AlreadyScheduled => new OperationResult(false, "A shutdown is already under way."),
            var code => new OperationResult(false, $"Windows didn't shut down ({new Win32Exception(code).Message})."),
        };
    }

    private static bool AllowShutdown()
    {
        const uint adjustAndQuery = 0x20 | 0x8;
        if (!OpenProcessToken(GetCurrentProcess(), adjustAndQuery, out var token))
        {
            return false;
        }

        try
        {
            var privileges = new TokenPrivileges { Count = 1, Attributes = 2 };
            return LookupPrivilegeValueW(null, "SeShutdownPrivilege", out privileges.Luid)
                && AdjustTokenPrivileges(token, false, ref privileges, 0, 0, 0)
                && Marshal.GetLastPInvokeError() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int InitiateShutdownW(string? machine, string? message, uint gracePeriod, uint flags, uint reason);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TokenPrivileges state, uint length, nint previous, nint returned);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
