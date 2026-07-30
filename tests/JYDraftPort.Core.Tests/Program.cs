using System.Text;
using JYDraftPort.Core;
using JYDraftPort.Core.Engine;

namespace JYDraftPort.Core.Tests;

internal static class Program
{
    private static readonly (string Name, Func<Task> Run)[] Tests =
    [
        ("DraftFileClassifier recognizes supported name variants", TestClassifierVariantsAsync),
        ("DraftFileClassifier creates a pair from supported variants", TestClassifierPairAsync),
        ("DraftFileClassifier rejects duplicate kinds", TestClassifierDuplicateKindsAsync),
        ("DraftFileClassifier rejects missing kinds", TestClassifierMissingKindAsync),
        ("DraftFileClassifier rejects invalid names", TestClassifierInvalidNameAsync),
        ("DraftFileNames sanitizes labels", TestDraftFileNameSanitizationAsync),
        ("JsonFileValidator accepts valid JSON and rejects invalid JSON", TestJsonValidationAsync),
        ("FileTransaction publishes files and preserves backups", TestFileTransactionPublishAndBackupAsync),
        ("FileTransaction rejects duplicate destinations", TestFileTransactionDuplicateDestinationAsync),
        ("Process engine extracts the embedded backend and writes its environment", TestProcessEnginePreparationAsync),
        ("DraftPortWorkflow encrypts, installs, backs up, and decrypts", TestWorkflowRoundTripAsync),
        ("DraftPortWorkflow accepts mixed encrypted and plaintext draft files", TestWorkflowMixedEncryptedAndPlaintextAsync),
        ("DraftPortWorkflow rejects invalid plaintext JSON", TestWorkflowRejectsInvalidPlaintextAsync),
        ("DraftPortWorkflow rejects invalid decrypted JSON", TestWorkflowRejectsInvalidDecryptedJsonAsync)
    ];

    public static async Task<int> Main()
    {
        var failures = new List<(string Name, Exception Error)>();

        Console.WriteLine($"Running {Tests.Length} core tests.");
        foreach (var test in Tests)
        {
            try
            {
                await test.Run();
                Console.WriteLine($"PASS  {test.Name}");
            }
            catch (Exception exception)
            {
                failures.Add((test.Name, exception));
                Console.Error.WriteLine($"FAIL  {test.Name}");
                Console.Error.WriteLine(exception);
            }
        }

        Console.WriteLine();
        if (failures.Count == 0)
        {
            Console.WriteLine($"All {Tests.Length} tests passed.");
            return 0;
        }

        Console.Error.WriteLine(
            $"{failures.Count} of {Tests.Length} tests failed.");
        return 1;
    }

    private static Task TestClassifierVariantsAsync()
    {
        var variants = new (string Name, DraftFileKind ExpectedKind)[]
        {
            ("draft_content.json.dec.json", DraftFileKind.Content),
            ("draft_meta_info_release_candidate-v7.dec.json", DraftFileKind.MetaInfo),
            ("draft_content_Project Alpha.dec (1).json", DraftFileKind.Content),
            ("DRAFT_META_INFO (1).JSON", DraftFileKind.MetaInfo)
        };

        foreach (var variant in variants)
        {
            AssertEx.Equal(
                variant.ExpectedKind,
                DraftFileClassifier.Classify(variant.Name),
                $"Unexpected classification for {variant.Name}.");
        }

        AssertEx.Null(
            DraftFileClassifier.Classify("draft_content.json.txt"),
            "A non-JSON extension must not be classified.");
        AssertEx.Null(
            DraftFileClassifier.Classify("unrelated_draft_content.json"),
            "A name with an unrelated prefix must not be classified.");
        AssertEx.Null(
            DraftFileClassifier.Classify("draft_contentjson"),
            "A stem without a supported separator must not be classified.");

        return Task.CompletedTask;
    }

    private static Task TestClassifierPairAsync()
    {
        using var temp = new TestTempDirectory();
        var contentPath = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_content.json.dec.json");
        var metaInfoPath = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_meta_info_release.dec (1).json");

        var pair = DraftFileClassifier.CreatePair(
            [metaInfoPath, contentPath, contentPath]);

        AssertEx.PathEqual(contentPath, pair.ContentPath);
        AssertEx.PathEqual(metaInfoPath, pair.MetaInfoPath);
        return Task.CompletedTask;
    }

    private static Task TestClassifierDuplicateKindsAsync()
    {
        using var temp = new TestTempDirectory();
        var contentOne = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_content_first.dec.json");
        var contentTwo = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_content_second.dec.json");
        var metaInfo = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_meta_info_only.dec.json");

        var exception = AssertEx.Throws<DraftFileSelectionException>(
            () => DraftFileClassifier.CreatePair(
                [contentOne, contentTwo, metaInfo]));

        AssertEx.Contains(
            "More than one draft_content",
            exception.Message,
            "The duplicate-kind error should identify draft_content.");
        return Task.CompletedTask;
    }

    private static Task TestClassifierMissingKindAsync()
    {
        using var temp = new TestTempDirectory();
        var contentPath = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_content_only.dec.json");

        var exception = AssertEx.Throws<DraftFileSelectionException>(
            () => DraftFileClassifier.CreatePair([contentPath]));

        AssertEx.Contains(
            "Both a draft_content JSON file and a draft_meta_info JSON file are required.",
            exception.Message);
        return Task.CompletedTask;
    }

    private static Task TestClassifierInvalidNameAsync()
    {
        using var temp = new TestTempDirectory();
        var contentPath = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_content_valid.dec.json");
        var metaInfoPath = temp.WriteTextAt(
            "{}",
            "selection",
            "draft_meta_info_valid.dec.json");
        var invalidPath = temp.WriteTextAt(
            "{}",
            "selection",
            "notes.json");

        var exception = AssertEx.Throws<DraftFileSelectionException>(
            () => DraftFileClassifier.CreatePair(
                [contentPath, metaInfoPath, invalidPath]));

        AssertEx.Contains("Unsupported file name(s): notes.json", exception.Message);
        return Task.CompletedTask;
    }

    private static Task TestDraftFileNameSanitizationAsync()
    {
        AssertEx.Equal("draft", DraftFileNames.SanitizeLabel(null));
        AssertEx.Equal("draft", DraftFileNames.SanitizeLabel(" .___ "));
        AssertEx.Equal(
            "Project_Alpha_Take",
            DraftFileNames.SanitizeLabel("  Project   Alpha/\t_Take...  "));
        AssertEx.Equal(
            new string('a', 64),
            DraftFileNames.SanitizeLabel(new string('a', 80)));
        AssertEx.Equal(
            "draft_content_Project_Alpha.dec.json",
            DraftFileNames.GetDecryptedName(
                DraftFileKind.Content,
                "Project Alpha"));
        AssertEx.Equal(
            "draft_meta_info_draft.dec.json",
            DraftFileNames.GetDecryptedName(
                DraftFileKind.MetaInfo,
                "   "));

        return Task.CompletedTask;
    }

    private static async Task TestJsonValidationAsync()
    {
        using var temp = new TestTempDirectory();
        var validPath = temp.WriteTextAt(
            """
            {
              "name": "draft",
              "items": [1, 2, 3],
              "enabled": true
            }
            """,
            "json",
            "valid.json");
        var invalidPath = temp.WriteTextAt(
            """{"name":"draft",}""",
            "json",
            "invalid.json");
        var validator = new JsonFileValidator();

        await validator.ValidateAsync(validPath);
        var exception = await AssertEx.ThrowsAsync<InvalidDataException>(
            () => validator.ValidateAsync(invalidPath));

        AssertEx.Contains("invalid.json is not valid JSON", exception.Message);
    }

    private static async Task TestFileTransactionPublishAndBackupAsync()
    {
        using var temp = new TestTempDirectory();
        var sourceOne = temp.WriteTextAt(
            "new content",
            "sources",
            "one.json");
        var sourceTwo = temp.WriteTextAt(
            "new metadata",
            "sources",
            "two.json");
        var destinationOne = temp.WriteTextAt(
            "old content",
            "destination",
            "one.json");
        var destinationTwo = temp.GetPath(
            "destination",
            "two.json");
        var backupRoot = temp.CreateDirectory("backups");
        var transaction = new FileTransaction(backupRoot);

        var result = await transaction.PublishAsync(
        [
            new FileReplacement(
                sourceOne,
                destinationOne,
                Path.Combine("draft", "one.json")),
            new FileReplacement(
                sourceTwo,
                destinationTwo,
                Path.Combine("draft", "two.json"))
        ]);

        AssertEx.Equal("new content", File.ReadAllText(destinationOne));
        AssertEx.Equal("new metadata", File.ReadAllText(destinationTwo));

        var backupDirectory = AssertEx.NotNull(
            result.BackupDirectory,
            "Publishing over an existing destination must create a backup.");
        AssertEx.DirectoryIsWithin(backupRoot, backupDirectory);
        AssertEx.Equal(
            "old content",
            File.ReadAllText(
                Path.Combine(backupDirectory, "draft", "one.json")));
        AssertEx.False(
            File.Exists(
                Path.Combine(backupDirectory, "draft", "two.json")),
            "A destination that did not exist must not have a backup file.");
    }

    private static async Task TestProcessEnginePreparationAsync()
    {
        using var temp = new TestTempDirectory();
        var inputPath = temp.WriteTextAt("{}", "input", "draft_content.json");
        var outputPath = temp.GetPath("output", "draft_content.json");
        var installDirectory = temp.CreateDirectory("Jianying Version");
        temp.WriteBytesAt([], "Jianying Version", "videoeditor.dll");
        var runtimeDirectory = temp.CreateDirectory("runtime");
        var engine = new JyDraftcProcessEngine(
            runtimeDirectory: runtimeDirectory,
            resourceAssembly: typeof(Program).Assembly);

        await AssertEx.ThrowsAsync<EngineException>(
            () => engine.TransformAsync(
                EngineOperation.Encrypt,
                inputPath,
                outputPath,
                installDirectory));

        var extractedPath = Path.Combine(runtimeDirectory, "jy-draftc.exe");
        AssertEx.True(
            File.Exists(extractedPath),
            "The embedded backend should be extracted before it is launched.");
        AssertEx.Equal(
            "This test resource intentionally is not an executable.",
            File.ReadAllText(extractedPath).TrimEnd('\r', '\n'));

        var environmentPath = Path.Combine(runtimeDirectory, ".env");
        AssertEx.True(
            File.Exists(environmentPath),
            "The backend environment file should be created.");
        AssertEx.Equal(
            $"JY_INSTALL_DIR=\"{Path.GetFullPath(installDirectory)}\"{Environment.NewLine}",
            File.ReadAllText(environmentPath));
    }

    private static async Task TestFileTransactionDuplicateDestinationAsync()
    {
        using var temp = new TestTempDirectory();
        var sourceOne = temp.WriteTextAt(
            "first",
            "sources",
            "first.json");
        var sourceTwo = temp.WriteTextAt(
            "second",
            "sources",
            "second.json");
        var destination = temp.WriteTextAt(
            "original",
            "destination",
            "same.json");
        var equivalentDestination = Path.Combine(
            Path.GetDirectoryName(destination)
                ?? throw new InvalidOperationException("Destination has no directory."),
            ".",
            Path.GetFileName(destination));
        var transaction = new FileTransaction(temp.CreateDirectory("backups"));

        var exception = await AssertEx.ThrowsAsync<InvalidOperationException>(
            () => transaction.PublishAsync(
            [
                new FileReplacement(sourceOne, destination, "first.json"),
                new FileReplacement(sourceTwo, equivalentDestination, "second.json")
            ]));

        AssertEx.Contains(
            "The same destination was specified more than once",
            exception.Message);
        AssertEx.Equal("original", File.ReadAllText(destination));
    }

    private static async Task TestWorkflowRoundTripAsync()
    {
        using var temp = new TestTempDirectory();
        var installDirectory = CreateFakeInstall(temp);
        var draftDirectory = temp.CreateDirectory(
            "drafts",
            "Project Alpha");
        var encryptionOutput = temp.CreateDirectory("encrypted-output");
        var decryptionOutput = temp.CreateDirectory("decrypted-output");
        var contentJson =
            """{"kind":"content","items":[{"id":1,"name":"clip"}]}""";
        var metaInfoJson =
            """{"kind":"meta","name":"Project Alpha","duration":42}""";
        var plaintextPair = new DraftFilePair(
            temp.WriteTextAt(
                contentJson,
                "plaintext",
                "draft_content_client-copy.dec.json"),
            temp.WriteTextAt(
                metaInfoJson,
                "plaintext",
                "draft_meta_info_client-copy.dec.json"));
        var draftContentPath = temp.WriteTextAt(
            "old encrypted content",
            "drafts",
            "Project Alpha",
            DraftFileNames.ContentEncrypted);
        var draftMetaInfoPath = temp.WriteTextAt(
            "old encrypted metadata",
            "drafts",
            "Project Alpha",
            DraftFileNames.MetaInfoEncrypted);
        var engine = new FakeJyDraftEngine();
        var workflow = CreateWorkflow(temp, engine);

        var encryptionResult = await workflow.EncryptAndInstallAsync(
            new EncryptDraftRequest(
                plaintextPair,
                installDirectory,
                draftDirectory,
                encryptionOutput));

        var expectedOutputContent = Path.Combine(
            encryptionOutput,
            DraftFileNames.ContentEncrypted);
        var expectedOutputMetaInfo = Path.Combine(
            encryptionOutput,
            DraftFileNames.MetaInfoEncrypted);
        AssertEx.PathEqual(
            expectedOutputContent,
            encryptionResult.OutputFiles.ContentPath);
        AssertEx.PathEqual(
            expectedOutputMetaInfo,
            encryptionResult.OutputFiles.MetaInfoPath);
        AssertEx.SequenceEqual(
            [DraftFileNames.ContentEncrypted, DraftFileNames.MetaInfoEncrypted],
            Directory.GetFiles(encryptionOutput)
                .Select(path => Path.GetFileName(path) ?? string.Empty)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());

        var expectedEncryptedContent =
            FakeJyDraftEngine.EncryptPayload(contentJson);
        var expectedEncryptedMetaInfo =
            FakeJyDraftEngine.EncryptPayload(metaInfoJson);
        AssertEx.Equal(
            expectedEncryptedContent,
            File.ReadAllText(expectedOutputContent));
        AssertEx.Equal(
            expectedEncryptedMetaInfo,
            File.ReadAllText(expectedOutputMetaInfo));
        AssertEx.Equal(
            expectedEncryptedContent,
            File.ReadAllText(draftContentPath));
        AssertEx.Equal(
            expectedEncryptedMetaInfo,
            File.ReadAllText(draftMetaInfoPath));

        var backupDirectory = AssertEx.NotNull(
            encryptionResult.BackupDirectory,
            "Replacing the draft files must create a backup.");
        AssertEx.Equal(
            "old encrypted content",
            File.ReadAllText(
                Path.Combine(
                    backupDirectory,
                    "draft",
                    DraftFileNames.ContentEncrypted)));
        AssertEx.Equal(
            "old encrypted metadata",
            File.ReadAllText(
                Path.Combine(
                    backupDirectory,
                    "draft",
                    DraftFileNames.MetaInfoEncrypted)));
        AssertEx.Equal(2, engine.Calls.Count);
        AssertEx.True(
            engine.Calls.All(call => call.Operation == EngineOperation.Encrypt),
            "Both encryption engine calls must use Encrypt.");
        AssertEx.True(
            engine.Calls.All(
                call => PathsEqual(
                    installDirectory,
                    call.JianyingInstallDirectory)),
            "Every engine call must receive the selected install directory.");

        engine.Calls.Clear();
        var decryptionResult = await workflow.DecryptAsync(
            new DecryptDraftRequest(
                installDirectory,
                draftDirectory,
                decryptionOutput));

        var expectedDecryptedContent = Path.Combine(
            decryptionOutput,
            "draft_content_Project_Alpha.dec.json");
        var expectedDecryptedMetaInfo = Path.Combine(
            decryptionOutput,
            "draft_meta_info_Project_Alpha.dec.json");
        AssertEx.PathEqual(
            expectedDecryptedContent,
            decryptionResult.OutputFiles.ContentPath);
        AssertEx.PathEqual(
            expectedDecryptedMetaInfo,
            decryptionResult.OutputFiles.MetaInfoPath);
        AssertEx.Null(
            decryptionResult.BackupDirectory,
            "A first publish into an empty output directory needs no backup.");
        AssertEx.Equal(contentJson, File.ReadAllText(expectedDecryptedContent));
        AssertEx.Equal(metaInfoJson, File.ReadAllText(expectedDecryptedMetaInfo));
        AssertEx.SequenceEqual(
            [
                "draft_content_Project_Alpha.dec.json",
                "draft_meta_info_Project_Alpha.dec.json"
            ],
            Directory.GetFiles(decryptionOutput)
                .Select(path => Path.GetFileName(path) ?? string.Empty)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
        AssertEx.Equal(2, engine.Calls.Count);
        AssertEx.True(
            engine.Calls.All(call => call.Operation == EngineOperation.Decrypt),
            "Both decryption engine calls must use Decrypt.");
    }

    private static async Task TestWorkflowMixedEncryptedAndPlaintextAsync()
    {
        using var temp = new TestTempDirectory();
        var installDirectory = CreateFakeInstall(temp);
        var draftDirectory = temp.CreateDirectory("drafts", "Mixed Draft");
        var outputDirectory = temp.CreateDirectory("mixed-decryption-output");
        var contentJson = """{"kind":"content","items":[1,2,3]}""";
        var metaInfoJson = """{"kind":"meta","name":"Already plaintext"}""";
        temp.WriteTextAt(
            FakeJyDraftEngine.EncryptPayload(contentJson),
            "drafts",
            "Mixed Draft",
            DraftFileNames.ContentEncrypted);
        temp.WriteTextAt(
            metaInfoJson,
            "drafts",
            "Mixed Draft",
            DraftFileNames.MetaInfoEncrypted);
        var engine = new FakeJyDraftEngine();
        var workflow = CreateWorkflow(temp, engine);

        var result = await workflow.DecryptAsync(
            new DecryptDraftRequest(
                installDirectory,
                draftDirectory,
                outputDirectory));

        AssertEx.Equal(contentJson, File.ReadAllText(result.OutputFiles.ContentPath));
        AssertEx.Equal(metaInfoJson, File.ReadAllText(result.OutputFiles.MetaInfoPath));
        AssertEx.Equal(1, engine.Calls.Count);
        var call = engine.Calls.Single();
        AssertEx.Equal(EngineOperation.Decrypt, call.Operation);
        AssertEx.Equal("draft_content.encrypted.json", Path.GetFileName(call.InputPath));
    }

    private static async Task TestWorkflowRejectsInvalidPlaintextAsync()
    {
        using var temp = new TestTempDirectory();
        var installDirectory = CreateFakeInstall(temp);
        var draftDirectory = temp.CreateDirectory("drafts", "Invalid Plaintext");
        var draftContentPath = temp.WriteTextAt(
            "existing content",
            "drafts",
            "Invalid Plaintext",
            DraftFileNames.ContentEncrypted);
        var draftMetaInfoPath = temp.WriteTextAt(
            "existing metadata",
            "drafts",
            "Invalid Plaintext",
            DraftFileNames.MetaInfoEncrypted);
        var outputDirectory = temp.GetPath("invalid-plaintext-output");
        var plaintextPair = new DraftFilePair(
            temp.WriteTextAt(
                """{"valid":true}""",
                "plaintext",
                "draft_content_valid.dec.json"),
            temp.WriteTextAt(
                """{"invalid":true,}""",
                "plaintext",
                "draft_meta_info_invalid.dec.json"));
        var engine = new FakeJyDraftEngine();
        var workflow = CreateWorkflow(temp, engine);

        await AssertEx.ThrowsAsync<InvalidDataException>(
            () => workflow.EncryptAndInstallAsync(
                new EncryptDraftRequest(
                    plaintextPair,
                    installDirectory,
                    draftDirectory,
                    outputDirectory)));

        AssertEx.Equal(0, engine.Calls.Count);
        AssertEx.Equal("existing content", File.ReadAllText(draftContentPath));
        AssertEx.Equal("existing metadata", File.ReadAllText(draftMetaInfoPath));
        AssertEx.False(
            Directory.Exists(outputDirectory),
            "Invalid plaintext must be rejected before output publication.");
    }

    private static async Task TestWorkflowRejectsInvalidDecryptedJsonAsync()
    {
        using var temp = new TestTempDirectory();
        var installDirectory = CreateFakeInstall(temp);
        var draftDirectory = temp.CreateDirectory("drafts", "Invalid Decryption");
        temp.WriteTextAt(
            "encrypted content",
            "drafts",
            "Invalid Decryption",
            DraftFileNames.ContentEncrypted);
        temp.WriteTextAt(
            "encrypted metadata",
            "drafts",
            "Invalid Decryption",
            DraftFileNames.MetaInfoEncrypted);
        var outputDirectory = temp.GetPath("invalid-decryption-output");
        var engine = new FakeJyDraftEngine
        {
            WriteInvalidJsonForDecrypt = true
        };
        var workflow = CreateWorkflow(temp, engine);

        await AssertEx.ThrowsAsync<InvalidDataException>(
            () => workflow.DecryptAsync(
                new DecryptDraftRequest(
                    installDirectory,
                    draftDirectory,
                    outputDirectory)));

        AssertEx.Equal(2, engine.Calls.Count);
        AssertEx.True(
            Directory.Exists(outputDirectory),
            "The workflow creates the selected output directory before transformation.");
        AssertEx.Equal(
            0,
            Directory.GetFiles(outputDirectory, "*.json").Length,
            "Invalid decrypted JSON must never be published.");
    }

    private static DraftPortWorkflow CreateWorkflow(
        TestTempDirectory temp,
        IJyDraftEngine engine)
    {
        return new DraftPortWorkflow(
            engine,
            new JsonFileValidator(),
            new FileTransaction(temp.CreateDirectory("backups")),
            temp.CreateDirectory("work"));
    }

    private static string CreateFakeInstall(TestTempDirectory temp)
    {
        var installDirectory = temp.CreateDirectory("jianying");
        temp.WriteBytesAt([], "jianying", "videoeditor.dll");
        return installDirectory;
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }
}

internal sealed record FakeEngineCall(
    EngineOperation Operation,
    string InputPath,
    string OutputPath,
    string JianyingInstallDirectory);

internal sealed class FakeJyDraftEngine : IJyDraftEngine
{
    private const string EncryptedPrefix = "fake-encrypted:";

    public List<FakeEngineCall> Calls { get; } = [];

    public bool WriteInvalidJsonForDecrypt { get; init; }

    public async Task TransformAsync(
        EngineOperation operation,
        string inputPath,
        string outputPath,
        string jianyingInstallDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(
                Path.Combine(
                    jianyingInstallDirectory,
                    "videoeditor.dll")))
        {
            throw new FileNotFoundException(
                "The fake engine requires a fake videoeditor.dll.");
        }

        Calls.Add(
            new FakeEngineCall(
                operation,
                inputPath,
                outputPath,
                jianyingInstallDirectory));

        var input = await File.ReadAllTextAsync(
            inputPath,
            cancellationToken);
        var output = operation switch
        {
            EngineOperation.Encrypt => EncryptPayload(input),
            EngineOperation.Decrypt when WriteInvalidJsonForDecrypt =>
                """{"invalid":true,}""",
            EngineOperation.Decrypt => DecryptPayload(input),
            _ => throw new ArgumentOutOfRangeException(
                nameof(operation),
                operation,
                "Unsupported fake-engine operation.")
        };

        var outputDirectory = Path.GetDirectoryName(outputPath)
            ?? throw new InvalidOperationException(
                "The fake engine output path has no parent directory.");
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllTextAsync(
            outputPath,
            output,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);
    }

    public static string EncryptPayload(string plaintext)
    {
        return EncryptedPrefix
            + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
    }

    private static string DecryptPayload(string encrypted)
    {
        if (!encrypted.StartsWith(
                EncryptedPrefix,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The fake encrypted payload has an invalid prefix.");
        }

        var encoded = encrypted[EncryptedPrefix.Length..];
        return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
    }
}

internal sealed class TestTempDirectory : IDisposable
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly string _safeParent;
    private bool _disposed;

    public TestTempDirectory()
    {
        _safeParent = Path.GetFullPath(
            Path.Combine(
                Path.GetTempPath(),
                "JYDraftPort.Core.Tests"));
        RootPath = Path.Combine(
            _safeParent,
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public string GetPath(params string[] relativeParts)
    {
        var path = RootPath;
        foreach (var part in relativeParts)
        {
            path = Path.Combine(path, part);
        }

        return path;
    }

    public string CreateDirectory(params string[] relativeParts)
    {
        var path = GetPath(relativeParts);
        Directory.CreateDirectory(path);
        return path;
    }

    public string WriteTextAt(
        string content,
        params string[] relativeParts)
    {
        var path = GetPath(relativeParts);
        var parent = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException(
                "The temporary file path has no parent directory.");
        Directory.CreateDirectory(parent);
        File.WriteAllText(
            path,
            content,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    public string WriteBytesAt(
        byte[] content,
        params string[] relativeParts)
    {
        var path = GetPath(relativeParts);
        var parent = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException(
                "The temporary file path has no parent directory.");
        Directory.CreateDirectory(parent);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var normalizedRoot = Path.GetFullPath(RootPath);
        var safePrefix = _safeParent.EndsWith(
            Path.DirectorySeparatorChar)
            ? _safeParent
            : _safeParent + Path.DirectorySeparatorChar;

        if (!normalizedRoot.StartsWith(safePrefix, PathComparison))
        {
            throw new InvalidOperationException(
                "Refusing to delete a temporary directory outside the test root.");
        }

        if (Directory.Exists(normalizedRoot))
        {
            Directory.Delete(normalizedRoot, recursive: true);
        }
    }
}

internal static class AssertEx
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new TestAssertionException(message);
        }
    }

    public static void False(bool condition, string message)
    {
        True(!condition, message);
    }

    public static void Null(object? value, string message)
    {
        if (value is not null)
        {
            throw new TestAssertionException(
                $"{message} Actual value: {value}");
        }
    }

    public static void Null(object? value)
    {
        Null(value, "Expected a null value.");
    }

    public static T NotNull<T>(T? value, string message)
        where T : class
    {
        return value ?? throw new TestAssertionException(message);
    }

    public static void Equal<T>(
        T expected,
        T actual,
        string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new TestAssertionException(
                message
                ?? $"Expected <{expected}> but found <{actual}>.");
        }
    }

    public static void SequenceEqual<T>(
        IReadOnlyList<T> expected,
        IReadOnlyList<T> actual)
    {
        if (expected.Count != actual.Count)
        {
            throw new TestAssertionException(
                $"Expected {expected.Count} items but found {actual.Count}.");
        }

        for (var index = 0; index < expected.Count; index++)
        {
            if (!EqualityComparer<T>.Default.Equals(
                    expected[index],
                    actual[index]))
            {
                throw new TestAssertionException(
                    $"Sequences differ at index {index}. "
                    + $"Expected <{expected[index]}> but found <{actual[index]}>.");
            }
        }
    }

    public static void Contains(
        string expectedSubstring,
        string actual,
        string? message = null)
    {
        if (!actual.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            throw new TestAssertionException(
                message
                ?? $"Expected <{actual}> to contain <{expectedSubstring}>.");
        }
    }

    public static void PathEqual(string expected, string actual)
    {
        var expectedFullPath = Path.GetFullPath(expected);
        var actualFullPath = Path.GetFullPath(actual);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(expectedFullPath, actualFullPath, comparison))
        {
            throw new TestAssertionException(
                $"Expected path <{expectedFullPath}> "
                + $"but found <{actualFullPath}>.");
        }
    }

    public static void DirectoryIsWithin(
        string expectedParent,
        string actualDirectory)
    {
        var parent = Path.GetFullPath(expectedParent);
        var actual = Path.GetFullPath(actualDirectory);
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!actual.StartsWith(prefix, comparison))
        {
            throw new TestAssertionException(
                $"Expected directory <{actual}> to be inside <{parent}>.");
        }
    }

    public static TException Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            throw new TestAssertionException(
                $"Expected {typeof(TException).Name}, "
                + $"but {exception.GetType().Name} was thrown.",
                exception);
        }

        throw new TestAssertionException(
            $"Expected {typeof(TException).Name}, but no exception was thrown.");
    }

    public static async Task<TException> ThrowsAsync<TException>(
        Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            throw new TestAssertionException(
                $"Expected {typeof(TException).Name}, "
                + $"but {exception.GetType().Name} was thrown.",
                exception);
        }

        throw new TestAssertionException(
            $"Expected {typeof(TException).Name}, but no exception was thrown.");
    }
}

internal sealed class TestAssertionException : Exception
{
    public TestAssertionException(string message)
        : base(message)
    {
    }

    public TestAssertionException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}
