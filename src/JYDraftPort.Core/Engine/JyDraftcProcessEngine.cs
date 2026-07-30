using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace JYDraftPort.Core.Engine;

public sealed class EngineException : Exception
{
    public EngineException(
        string message,
        int? exitCode = null,
        string? standardOutput = null,
        string? standardError = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput ?? string.Empty;
        StandardError = standardError ?? string.Empty;
    }

    public int? ExitCode { get; }

    public string StandardOutput { get; }

    public string StandardError { get; }
}

public sealed class JyDraftcProcessEngine : IJyDraftEngine
{
    private const string EmbeddedResourceName = "JYDraftPort.Native.jy-draftc.exe";

    private readonly string? _sourceExecutablePath;
    private readonly string _runtimeDirectory;
    private readonly Assembly _resourceAssembly;
    private readonly bool _debug;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public JyDraftcProcessEngine(
        string? executablePath = null,
        string? runtimeDirectory = null,
        Assembly? resourceAssembly = null,
        bool debug = false)
    {
        _sourceExecutablePath = string.IsNullOrWhiteSpace(executablePath)
            ? null
            : Path.GetFullPath(executablePath);
        _runtimeDirectory = Path.GetFullPath(
            runtimeDirectory ?? Path.Combine(DraftPortPaths.AppDataRoot, "Backend"));
        _resourceAssembly = resourceAssembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        _debug = debug;
    }

    public async Task TransformAsync(
        EngineOperation operation,
        string inputPath,
        string outputPath,
        string jianyingInstallDirectory,
        CancellationToken cancellationToken = default)
    {
        ValidateInputAndInstallation(inputPath, outputPath, jianyingInstallDirectory);
        await _operationGate.WaitAsync(cancellationToken);

        try
        {
            var executablePath = await PrepareBackendAsync(
                jianyingInstallDirectory,
                cancellationToken);
            await RunProcessAsync(
                executablePath,
                operation,
                inputPath,
                outputPath,
                cancellationToken);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task RunProcessAsync(
        string executablePath,
        EngineOperation operation,
        string inputPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (outputDirectory is not null)
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var inputFullPath = Path.GetFullPath(inputPath);
        var outputFullPath = Path.GetFullPath(outputPath);
        var workingDirectory = Path.GetDirectoryName(inputFullPath)
            ?? throw new InvalidOperationException("The input path has no parent directory.");
        var inputArgument = Path.GetFileName(inputFullPath);
        var outputArgument = Path.GetRelativePath(workingDirectory, outputFullPath);

        // The untouched upstream parser treats any comma in an argument as a
        // multi-file request. Workflow staging uses fixed comma-free names.
        if (inputArgument.Contains(',') || outputArgument.Contains(','))
        {
            throw new NotSupportedException(
                "The upstream backend cannot process staging file names that contain commas.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };

        if (_debug)
        {
            startInfo.ArgumentList.Add("--debug");
        }

        startInfo.ArgumentList.Add(operation == EngineOperation.Encrypt ? "--enc" : "--dec");
        startInfo.ArgumentList.Add(inputArgument);
        startInfo.ArgumentList.Add(outputArgument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new EngineException("The encryption backend could not be started.");
            }
        }
        catch (EngineException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new EngineException(
                $"The encryption backend could not be started: {exception.Message}",
                innerException: exception);
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var standardOutput = await standardOutputTask;
        var standardError = await standardErrorTask;

        if (process.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(standardError)
                ? standardOutput.Trim()
                : standardError.Trim();

            throw new EngineException(
                $"The encryption backend failed with exit code {process.ExitCode}" +
                (string.IsNullOrWhiteSpace(detail) ? "." : $": {detail}"),
                process.ExitCode,
                standardOutput,
                standardError);
        }

        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            throw new EngineException(
                "The encryption backend reported success but did not create a valid output file.",
                process.ExitCode,
                standardOutput,
                standardError);
        }
    }

    private async Task<string> PrepareBackendAsync(
        string installDirectory,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_runtimeDirectory);
        var runtimeExecutablePath = Path.Combine(_runtimeDirectory, "jy-draftc.exe");

        if (_sourceExecutablePath is not null)
        {
            if (!File.Exists(_sourceExecutablePath))
            {
                throw MissingBackendException(_sourceExecutablePath);
            }

            await CopyFileIfChangedAsync(
                _sourceExecutablePath,
                runtimeExecutablePath,
                cancellationToken);
        }
        else
        {
            var sidecarPath = Path.Combine(
                AppContext.BaseDirectory,
                "tools",
                "jy-draftc.exe");

            if (File.Exists(sidecarPath))
            {
                await CopyFileIfChangedAsync(
                    sidecarPath,
                    runtimeExecutablePath,
                    cancellationToken);
            }
            else
            {
                await ExtractEmbeddedBackendIfAvailableAsync(
                    runtimeExecutablePath,
                    cancellationToken);
            }
        }

        if (!File.Exists(runtimeExecutablePath))
        {
            throw MissingBackendException(runtimeExecutablePath);
        }

        var environmentPath = Path.Combine(_runtimeDirectory, ".env");
        var temporaryEnvironmentPath = Path.Combine(
            _runtimeDirectory,
            $".env.{Guid.NewGuid():N}.tmp");
        var environmentText = $"JY_INSTALL_DIR=\"{Path.GetFullPath(installDirectory)}\"{Environment.NewLine}";

        try
        {
            await File.WriteAllTextAsync(
                temporaryEnvironmentPath,
                environmentText,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            File.Move(temporaryEnvironmentPath, environmentPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryEnvironmentPath);
        }

        return runtimeExecutablePath;
    }

    private async Task ExtractEmbeddedBackendIfAvailableAsync(
        string runtimeExecutablePath,
        CancellationToken cancellationToken)
    {
        await using var resource = _resourceAssembly.GetManifestResourceStream(EmbeddedResourceName);
        if (resource is null)
        {
            return;
        }

        using var memory = new MemoryStream();
        await resource.CopyToAsync(memory, cancellationToken);
        var bytes = memory.ToArray();
        var embeddedHash = SHA256.HashData(bytes);

        if (File.Exists(runtimeExecutablePath))
        {
            await using var existing = File.OpenRead(runtimeExecutablePath);
            var existingHash = await SHA256.HashDataAsync(existing, cancellationToken);
            if (embeddedHash.AsSpan().SequenceEqual(existingHash))
            {
                return;
            }
        }

        var temporaryPath = Path.Combine(
            _runtimeDirectory,
            $"jy-draftc.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken);
            File.Move(temporaryPath, runtimeExecutablePath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    private static async Task CopyFileIfChangedAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var sourceHash = await ComputeFileHashAsync(sourcePath, cancellationToken);
        if (File.Exists(destinationPath))
        {
            var destinationHash = await ComputeFileHashAsync(destinationPath, cancellationToken);
            if (sourceHash.AsSpan().SequenceEqual(destinationHash))
            {
                return;
            }
        }

        var destinationDirectory = Path.GetDirectoryName(destinationPath)!;
        var temporaryPath = Path.Combine(
            destinationDirectory,
            $"jy-draftc.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(sourcePath, temporaryPath, overwrite: false);
            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    private static async Task<byte[]> ComputeFileHashAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await SHA256.HashDataAsync(stream, cancellationToken);
    }

    private static EngineException MissingBackendException(string checkedPath) =>
        new(
            $"Encryption backend not found (checked {checkedPath}). " +
            "Run scripts/build-native.ps1 or use a packaged release.");

    private static void ValidateInputAndInstallation(
        string inputPath,
        string outputPath,
        string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("Input file not found.", inputPath);
        }

        if (!Directory.Exists(installDirectory))
        {
            throw new DirectoryNotFoundException(
                $"Jianying installation directory not found: {installDirectory}");
        }

        var dllPath = Path.Combine(installDirectory, "videoeditor.dll");
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException(
                "videoeditor.dll was not found in the selected Jianying installation directory.",
                dllPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
