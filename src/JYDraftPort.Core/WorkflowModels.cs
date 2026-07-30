namespace JYDraftPort.Core;

public sealed record EncryptDraftRequest(
    DraftFilePair PlaintextFiles,
    string JianyingInstallDirectory,
    string DraftDirectory,
    string OutputDirectory);

public sealed record DecryptDraftRequest(
    string JianyingInstallDirectory,
    string DraftDirectory,
    string OutputDirectory);

public sealed record DraftWorkflowResult(
    DraftFilePair OutputFiles,
    string? BackupDirectory);

