namespace InvoiceGuard.Core.Domain;

public enum IssueSeverity { Info, Warning, Error }

/// <summary>Who raised an issue: the plain-code checks (a problem in the document) or the model pass.</summary>
public enum IssueSource { Rules, Model }

public sealed record VerificationIssue(
    string Field, string Message, IssueSeverity Severity, IssueSource Source = IssueSource.Rules);

/// <summary>What the verifier found. A model can flag issues here; it never approves anything.</summary>
public sealed record VerificationResult(IReadOnlyList<VerificationIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}
