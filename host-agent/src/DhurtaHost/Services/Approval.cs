namespace DhurtaHost.Services;

public enum ApprovalChoice { Reject, Full, ViewOnly }

/// <summary>What the person at the PC answered about a waiting connection.</summary>
public sealed record Approval(ApprovalChoice Choice, bool Trust = false);
