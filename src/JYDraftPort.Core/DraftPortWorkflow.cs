using JYDraftPort.Core.Engine;

namespace JYDraftPort.Core;

public sealed class DraftPortWorkflow
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IJyDraftEngine _engine;
    private readonly JsonFileValidator _jsonValidator;
    private readonly FileTransaction _fileTransaction;
    private readonly string _workRoot;

    public DraftPortWorkflow(
        IJyDraftEngine engine,
        JsonFileValidator? jsonValidator = null,
        FileTransaction? fileTransaction = null,
        string? workRoot = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _jsonValidator = jsonValidator ?? new JsonFileValidator();
        _fileTransaction = fileTransaction ?? new FileTransaction();
        _workRoot = Path.GetFullPath(workRoot ?? DraftPortPaths.WorkRoot);
    }

    public async Task<DraftWorkflowResult> EncryptAndInstallAsync(
        EncryptDraftRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateInstallationAndDraftDirectory(
            request.JianyingInstallDirectory,
            request.DraftDirectory);

        foreach (var (_, path) in request.PlaintextFiles.Enumerate())
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("Plaintext draft file not found.", path);
            }

            await _jsonValidator.ValidateAsync(path, cancellationToken);
        }

        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        using var session = SessionDirectory.Create(_workRoot);
        var stagedInput = CreatePair(session.Path, "input", ".plain.json");
        var stagedEncrypted = CreatePair(session.Path, "encrypted", ".json");

        await CopyPairAsync(request.PlaintextFiles, stagedInput, cancellationToken);

        await _engine.TransformAsync(
            EngineOperation.Encrypt,
            stagedInput.ContentPath,
            stagedEncrypted.ContentPath,
            request.JianyingInstallDirectory,
            cancellationToken);
        await _engine.TransformAsync(
            EngineOperation.Encrypt,
            stagedInput.MetaInfoPath,
            stagedEncrypted.MetaInfoPath,
            request.JianyingInstallDirectory,
            cancellationToken);

        var outputPair = new DraftFilePair(
            Path.Combine(outputDirectory, DraftFileNames.ContentEncrypted),
            Path.Combine(outputDirectory, DraftFileNames.MetaInfoEncrypted));
        var draftDirectory = Path.GetFullPath(request.DraftDirectory);
        var draftPair = new DraftFilePair(
            Path.Combine(draftDirectory, DraftFileNames.ContentEncrypted),
            Path.Combine(draftDirectory, DraftFileNames.MetaInfoEncrypted));

        var replacements = new List<FileReplacement>();
        AddPairReplacements(replacements, stagedEncrypted, outputPair, "encrypted-output");

        if (!PathsAreEqual(outputDirectory, draftDirectory))
        {
            AddPairReplacements(replacements, stagedEncrypted, draftPair, "draft");
        }

        var transaction = await _fileTransaction.PublishAsync(replacements, cancellationToken);
        return new DraftWorkflowResult(outputPair, transaction.BackupDirectory);
    }

    public async Task<DraftWorkflowResult> DecryptAsync(
        DecryptDraftRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateInstallationAndDraftDirectory(
            request.JianyingInstallDirectory,
            request.DraftDirectory);

        var draftDirectory = Path.GetFullPath(request.DraftDirectory);
        var encryptedPair = new DraftFilePair(
            Path.Combine(draftDirectory, DraftFileNames.ContentEncrypted),
            Path.Combine(draftDirectory, DraftFileNames.MetaInfoEncrypted));

        foreach (var (_, path) in encryptedPair.Enumerate())
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"The selected draft does not contain {Path.GetFileName(path)}.",
                    path);
            }
        }

        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        using var session = SessionDirectory.Create(_workRoot);
        var stagedInput = CreatePair(session.Path, "input", ".encrypted.json");
        var stagedPlaintext = CreatePair(session.Path, "decrypted", ".dec.json");
        await CopyPairAsync(encryptedPair, stagedInput, cancellationToken);

        foreach (var (kind, inputPath) in stagedInput.Enumerate())
        {
            var outputPath = stagedPlaintext.GetPath(kind);
            if (await CopyPlaintextJsonIfValidAsync(
                    inputPath,
                    outputPath,
                    cancellationToken))
            {
                continue;
            }

            await _engine.TransformAsync(
                EngineOperation.Decrypt,
                inputPath,
                outputPath,
                request.JianyingInstallDirectory,
                cancellationToken);
        }

        await _jsonValidator.ValidateAsync(stagedPlaintext.ContentPath, cancellationToken);
        await _jsonValidator.ValidateAsync(stagedPlaintext.MetaInfoPath, cancellationToken);

        var draftLabel = DraftFileNames.SanitizeLabel(
            new DirectoryInfo(draftDirectory).Name);
        var outputPair = new DraftFilePair(
            Path.Combine(
                outputDirectory,
                DraftFileNames.GetDecryptedName(DraftFileKind.Content, draftLabel)),
            Path.Combine(
                outputDirectory,
                DraftFileNames.GetDecryptedName(DraftFileKind.MetaInfo, draftLabel)));

        var replacements = new List<FileReplacement>();
        AddPairReplacements(replacements, stagedPlaintext, outputPair, "decrypted-output");
        var transaction = await _fileTransaction.PublishAsync(replacements, cancellationToken);

        return new DraftWorkflowResult(outputPair, transaction.BackupDirectory);
    }

    private static DraftFilePair CreatePair(string sessionPath, string subdirectory, string suffix)
    {
        var directory = Path.Combine(sessionPath, subdirectory);
        Directory.CreateDirectory(directory);
        return new DraftFilePair(
            Path.Combine(directory, DraftFileNames.ContentStem + suffix),
            Path.Combine(directory, DraftFileNames.MetaInfoStem + suffix));
    }

    private async Task<bool> CopyPlaintextJsonIfValidAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await _jsonValidator.ValidateAsync(sourcePath, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        await CopyFileAsync(sourcePath, destinationPath, cancellationToken);
        return true;
    }

    private static async Task CopyPairAsync(
        DraftFilePair source,
        DraftFilePair destination,
        CancellationToken cancellationToken)
    {
        foreach (var (kind, sourcePath) in source.Enumerate())
        {
            await CopyFileAsync(
                sourcePath,
                destination.GetPath(kind),
                cancellationToken);
        }
    }

    private static async Task CopyFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous);
        await input.CopyToAsync(output, cancellationToken);
    }

    private static void AddPairReplacements(
        ICollection<FileReplacement> replacements,
        DraftFilePair source,
        DraftFilePair destination,
        string backupGroup)
    {
        foreach (var (kind, sourcePath) in source.Enumerate())
        {
            replacements.Add(new FileReplacement(
                sourcePath,
                destination.GetPath(kind),
                Path.Combine(backupGroup, Path.GetFileName(destination.GetPath(kind)))));
        }
    }

    private static void ValidateInstallationAndDraftDirectory(
        string installDirectory,
        string draftDirectory)
    {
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

        if (!Directory.Exists(draftDirectory))
        {
            throw new DirectoryNotFoundException($"Draft directory not found: {draftDirectory}");
        }
    }

    private static bool PathsAreEqual(string left, string right)
    {
        var normalizedLeft = Path.TrimEndingDirectorySeparator(Path.GetFullPath(left));
        var normalizedRight = Path.TrimEndingDirectorySeparator(Path.GetFullPath(right));
        return string.Equals(normalizedLeft, normalizedRight, PathComparison);
    }

    private sealed class SessionDirectory : IDisposable
    {
        private readonly string _root;
        private bool _disposed;

        private SessionDirectory(string root, string path)
        {
            _root = root;
            Path = path;
        }

        public string Path { get; }

        public static SessionDirectory Create(string root)
        {
            var normalizedRoot = System.IO.Path.GetFullPath(root);
            Directory.CreateDirectory(normalizedRoot);
            var path = System.IO.Path.Combine(normalizedRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return new SessionDirectory(normalizedRoot, path);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            var prefix = _root.EndsWith(System.IO.Path.DirectorySeparatorChar)
                ? _root
                : _root + System.IO.Path.DirectorySeparatorChar;
            if (!Path.StartsWith(prefix, PathComparison) || !Directory.Exists(Path))
            {
                return;
            }

            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
