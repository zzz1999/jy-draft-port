namespace JYDraftPort.Core;

public sealed class DraftFileSelectionException : Exception
{
    public DraftFileSelectionException(string message)
        : base(message)
    {
    }
}

public static class DraftFileClassifier
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static DraftFileKind? Classify(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var fileName = Path.GetFileName(path);
        if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (MatchesStem(fileName, DraftFileNames.MetaInfoStem))
        {
            return DraftFileKind.MetaInfo;
        }

        if (MatchesStem(fileName, DraftFileNames.ContentStem))
        {
            return DraftFileKind.Content;
        }

        return null;
    }

    public static DraftFilePair CreatePair(IEnumerable<string> paths, bool requireExistingFiles = true)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var normalized = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(PathComparer)
            .ToArray();

        if (normalized.Length == 0)
        {
            throw new DraftFileSelectionException("Select two draft JSON files.");
        }

        var recognized = new Dictionary<DraftFileKind, List<string>>
        {
            [DraftFileKind.Content] = [],
            [DraftFileKind.MetaInfo] = []
        };

        var unrecognized = new List<string>();
        foreach (var path in normalized)
        {
            if (requireExistingFiles && !File.Exists(path))
            {
                throw new DraftFileSelectionException($"File does not exist: {path}");
            }

            var kind = Classify(path);
            if (kind is null)
            {
                unrecognized.Add(Path.GetFileName(path));
                continue;
            }

            recognized[kind.Value].Add(path);
        }

        if (unrecognized.Count > 0)
        {
            throw new DraftFileSelectionException(
                $"Unsupported file name(s): {string.Join(", ", unrecognized)}. " +
                "Names must start with draft_content or draft_meta_info and end with .json.");
        }

        foreach (var (kind, matches) in recognized)
        {
            if (matches.Count > 1)
            {
                throw new DraftFileSelectionException(
                    $"More than one {DraftFileNames.GetStem(kind)} file was selected: " +
                    string.Join(", ", matches.Select(Path.GetFileName)));
            }
        }

        if (recognized[DraftFileKind.Content].Count == 0 ||
            recognized[DraftFileKind.MetaInfo].Count == 0)
        {
            throw new DraftFileSelectionException(
                "Both a draft_content JSON file and a draft_meta_info JSON file are required.");
        }

        return new DraftFilePair(
            recognized[DraftFileKind.Content][0],
            recognized[DraftFileKind.MetaInfo][0]);
    }

    private static bool MatchesStem(string fileName, string stem)
    {
        if (!fileName.StartsWith(stem, StringComparison.OrdinalIgnoreCase) ||
            fileName.Length <= stem.Length)
        {
            return false;
        }

        return fileName[stem.Length] is '.' or '_' or '-' or ' ' or '(' or '[';
    }
}

