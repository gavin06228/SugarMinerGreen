namespace SugarMinerGreen.Core.Models;

public enum ConflictSeverity
{
    ConfirmedError,
    SuspectedWarning,
    Info
}

public sealed record ConflictIssue(
    ConflictSeverity Severity,
    string Category,
    string Title,
    string Reason,
    string SuggestedFix,
    IReadOnlyList<string> AffectedItems,
    string? LogExcerpt = null);

public sealed record ConflictScanReport(
    string InstanceId,
    DateTimeOffset ScannedAtUtc,
    string DisclaimerText,
    IReadOnlyList<ConflictIssue> Issues)
{
    public int ErrorCount => Issues.Count(i => i.Severity == ConflictSeverity.ConfirmedError);
    public int WarningCount => Issues.Count(i => i.Severity == ConflictSeverity.SuspectedWarning);
}
