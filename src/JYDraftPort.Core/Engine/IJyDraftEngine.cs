namespace JYDraftPort.Core.Engine;

public enum EngineOperation
{
    Encrypt,
    Decrypt
}

public interface IJyDraftEngine
{
    Task TransformAsync(
        EngineOperation operation,
        string inputPath,
        string outputPath,
        string jianyingInstallDirectory,
        CancellationToken cancellationToken = default);
}

