namespace JYDraftPort.Core;

public sealed class JianyingInstallLocator
{
    private const int MaximumSearchDepth = 4;

    public string? FindBest()
    {
        var matches = new List<(string Directory, DateTime LastWriteTimeUtc)>();

        foreach (var root in GetSearchRoots().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            FindUnderRoot(root, matches);
        }

        return matches
            .OrderByDescending(match => match.LastWriteTimeUtc)
            .Select(match => match.Directory)
            .FirstOrDefault();
    }

    public IReadOnlyList<string> FindAll()
    {
        var matches = new List<(string Directory, DateTime LastWriteTimeUtc)>();
        foreach (var root in GetSearchRoots().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            FindUnderRoot(root, matches);
        }

        return matches
            .OrderByDescending(match => match.LastWriteTimeUtc)
            .Select(match => match.Directory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> GetSearchRoots()
    {
        var configured = Environment.GetEnvironmentVariable("JY_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            yield return configured;
        }

        foreach (var specialFolder in new[]
                 {
                     Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86
                 })
        {
            var baseDirectory = Environment.GetFolderPath(specialFolder);
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                continue;
            }

            yield return Path.Combine(baseDirectory, "JianyingPro");
            yield return Path.Combine(baseDirectory, "JianyingPro", "Apps");
        }
    }

    private static void FindUnderRoot(
        string root,
        ICollection<(string Directory, DateTime LastWriteTimeUtc)> matches)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        var queue = new Queue<(string Directory, int Depth)>();
        queue.Enqueue((Path.GetFullPath(root), 0));

        while (queue.Count > 0)
        {
            var (directory, depth) = queue.Dequeue();
            var dllPath = Path.Combine(directory, "videoeditor.dll");

            try
            {
                if (File.Exists(dllPath))
                {
                    matches.Add((directory, File.GetLastWriteTimeUtc(dllPath)));
                }

                if (depth >= MaximumSearchDepth)
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    try
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                        {
                            queue.Enqueue((child, depth + 1));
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
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

