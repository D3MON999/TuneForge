namespace TuneForge.Contracts;

/// <summary>One service, scheduled task or firewall rule. BackOn means TuneForge turned it off and something turned it on again.</summary>
public sealed record TrackingPart(string Id, string Title, string Kind, bool Running, bool BackOn);

/// <summary>A privacy tweak TuneForge applied that no longer holds.</summary>
public sealed record ResetTweak(string Id, string Title);

/// <summary>Off and Total count these parts plus the recommended privacy and AI tweaks this PC supports.</summary>
public sealed record TrackingReport(
    IReadOnlyList<TrackingPart> Parts,
    bool TurnedOff,
    IReadOnlyList<ResetTweak> ResetTweaks,
    int Off,
    int Total);

public sealed record TrackingSetRequest(bool Off);

/// <summary>State is "none", "available", "downloaded", "restart" or "unknown". Manual means updates wait for you.</summary>
public sealed record UpdateState(string State, IReadOnlyList<string> Titles, bool Manual, string? Version);

public sealed record UpdateControlRequest(bool Manual);

public sealed record SkipUpdatesRequest(bool Restart);
