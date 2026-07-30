using System.Text;

namespace JYDraftPort.Core;

public enum DraftFileKind
{
    Content,
    MetaInfo
}

public sealed record DraftFilePair(string ContentPath, string MetaInfoPath)
{
    public string GetPath(DraftFileKind kind) =>
        kind == DraftFileKind.Content ? ContentPath : MetaInfoPath;

    public IEnumerable<(DraftFileKind Kind, string Path)> Enumerate()
    {
        yield return (DraftFileKind.Content, ContentPath);
        yield return (DraftFileKind.MetaInfo, MetaInfoPath);
    }
}

public static class DraftFileNames
{
    public const string ContentStem = "draft_content";
    public const string MetaInfoStem = "draft_meta_info";
    public const string ContentEncrypted = "draft_content.json";
    public const string MetaInfoEncrypted = "draft_meta_info.json";

    public static string GetStem(DraftFileKind kind) =>
        kind == DraftFileKind.Content ? ContentStem : MetaInfoStem;

    public static string GetEncryptedName(DraftFileKind kind) =>
        kind == DraftFileKind.Content ? ContentEncrypted : MetaInfoEncrypted;

    public static string GetDecryptedName(DraftFileKind kind, string label)
    {
        var safeLabel = SanitizeLabel(label);
        return $"{GetStem(kind)}_{safeLabel}.dec.json";
    }

    public static string SanitizeLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "draft";
        }

        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var builder = new StringBuilder(label.Length);
        var previousWasSeparator = false;

        foreach (var character in label.Trim())
        {
            var replace = invalid.Contains(character) || char.IsControl(character);
            var value = replace || char.IsWhiteSpace(character) ? '_' : character;

            if (value == '_')
            {
                if (previousWasSeparator)
                {
                    continue;
                }

                previousWasSeparator = true;
            }
            else
            {
                previousWasSeparator = false;
            }

            builder.Append(value);
            if (builder.Length >= 64)
            {
                break;
            }
        }

        var result = builder.ToString().Trim('_', '.', ' ');
        return string.IsNullOrEmpty(result) ? "draft" : result;
    }
}

