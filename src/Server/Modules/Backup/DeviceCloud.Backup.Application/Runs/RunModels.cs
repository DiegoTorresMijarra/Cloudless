namespace DeviceCloud.Backup.Application.Runs;

/// <summary>A Run as the adapters see it (no domain types). <c>State</c> and <c>PlanPhase</c> are snake_case; <c>Created</c> tells a new Run from a resumed one.</summary>
public sealed record RunView(Guid Id, Guid JobId, string State, string? PlanPhase, int JobRevision, DateTimeOffset StartedAt, int AcceptedBatches,
    int AcceptedEntries, bool Resumed, bool Created, string? EndReason, DateTimeOffset? FinishedAt);

/// <summary><c>Trigger</c> is <c>scheduled</c> or <c>manual</c>.</summary>
public sealed record OpenRunCommand(Guid JobId, string Trigger);
