using System.Text.Json;

namespace JYDraftPort.Core;

public sealed class JsonFileValidator
{
    public async Task ValidateAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            using var document = await JsonDocument.ParseAsync(
                stream,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 2048
                },
                cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(path)} is not valid JSON: {exception.Message}",
                exception);
        }
    }
}

