namespace JYDraftPort.Core;

public sealed record FileReplacement(
    string SourcePath,
    string DestinationPath,
    string BackupRelativePath);

public sealed record FileTransactionResult(string? BackupDirectory);

public sealed class FileTransaction
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly string _backupRoot;
    private readonly TimeProvider _timeProvider;

    public FileTransaction(string? backupRoot = null, TimeProvider? timeProvider = null)
    {
        _backupRoot = Path.GetFullPath(backupRoot ?? DraftPortPaths.BackupRoot);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<FileTransactionResult> PublishAsync(
        IEnumerable<FileReplacement> replacements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replacements);

        var entries = replacements
            .Select(replacement => replacement with
            {
                SourcePath = Path.GetFullPath(replacement.SourcePath),
                DestinationPath = Path.GetFullPath(replacement.DestinationPath)
            })
            .ToArray();

        if (entries.Length == 0)
        {
            throw new ArgumentException("At least one file replacement is required.", nameof(replacements));
        }

        var duplicate = entries
            .GroupBy(entry => entry.DestinationPath, PathComparer)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"The same destination was specified more than once: {duplicate.Key}");
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(entry.SourcePath))
            {
                throw new FileNotFoundException("Replacement source not found.", entry.SourcePath);
            }

            var destinationDirectory = Path.GetDirectoryName(entry.DestinationPath)
                ?? throw new InvalidOperationException(
                    $"Destination has no parent directory: {entry.DestinationPath}");
            Directory.CreateDirectory(destinationDirectory);
        }

        var existingEntries = entries.Where(entry => File.Exists(entry.DestinationPath)).ToArray();
        string? backupDirectory = null;
        var backups = new Dictionary<string, string>(PathComparer);

        if (existingEntries.Length > 0)
        {
            backupDirectory = CreateBackupDirectory();
            foreach (var entry in existingEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backupPath = ResolveSafeBackupPath(backupDirectory, entry.BackupRelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                await CopyFileAsync(entry.DestinationPath, backupPath, cancellationToken);
                backups[entry.DestinationPath] = backupPath;
            }
        }

        var staged = new Dictionary<string, string>(PathComparer);
        try
        {
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destinationDirectory = Path.GetDirectoryName(entry.DestinationPath)!;
                var stagePath = Path.Combine(
                    destinationDirectory,
                    $".jydraftport.{Guid.NewGuid():N}.tmp");
                await CopyFileAsync(entry.SourcePath, stagePath, cancellationToken);
                staged[entry.DestinationPath] = stagePath;
            }

            var committed = new List<FileReplacement>();
            try
            {
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(staged[entry.DestinationPath], entry.DestinationPath, overwrite: true);
                    staged.Remove(entry.DestinationPath);
                    committed.Add(entry);
                }
            }
            catch (Exception commitException)
            {
                try
                {
                    RollBack(committed, backups);
                }
                catch (Exception rollbackException)
                {
                    throw new AggregateException(
                        "Publishing files failed, and the previous files could not be fully restored.",
                        commitException,
                        rollbackException);
                }

                throw new IOException(
                    "Publishing files failed. The previous files were restored.",
                    commitException);
            }
        }
        finally
        {
            foreach (var stagePath in staged.Values)
            {
                TryDeleteFile(stagePath);
            }
        }

        return new FileTransactionResult(backupDirectory);
    }

    private string CreateBackupDirectory()
    {
        var timestamp = _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss-fff");
        var directory = Path.Combine(_backupRoot, $"{timestamp}-{Guid.NewGuid():N}"[..(timestamp.Length + 9)]);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string ResolveSafeBackupPath(string backupDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("Backup paths must be non-empty relative paths.");
        }

        var root = Path.GetFullPath(backupDirectory);
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(
                prefix,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
        {
            throw new ArgumentException("A backup path cannot leave the backup directory.");
        }

        return candidate;
    }

    private static async Task CopyFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await source.CopyToAsync(destination, cancellationToken);
        await destination.FlushAsync(cancellationToken);
    }

    private static void RollBack(
        IEnumerable<FileReplacement> committed,
        IReadOnlyDictionary<string, string> backups)
    {
        foreach (var entry in committed.Reverse())
        {
            if (backups.TryGetValue(entry.DestinationPath, out var backupPath))
            {
                File.Copy(backupPath, entry.DestinationPath, overwrite: true);
            }
            else
            {
                TryDeleteFile(entry.DestinationPath);
            }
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
}

