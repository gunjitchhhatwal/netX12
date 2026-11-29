namespace NetX12.Diagnostics;

public enum X12DiagnosticSeverity
{
    Information,
    Warning,
    Error,
}

public readonly record struct X12SourceLocation(
    long CharacterOffset,
    int SegmentIndex,
    int ElementIndex = 0,
    int ComponentIndex = 0);

public sealed record X12Diagnostic(
    string Code,
    string Message,
    X12DiagnosticSeverity Severity,
    X12SourceLocation Location);
