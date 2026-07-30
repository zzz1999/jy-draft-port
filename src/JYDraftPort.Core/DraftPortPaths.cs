namespace JYDraftPort.Core;

public static class DraftPortPaths
{
    public static string AppDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JYDraftPort");

    public static string SettingsFile { get; } = Path.Combine(AppDataRoot, "settings.json");

    public static string WorkRoot { get; } = Path.Combine(AppDataRoot, "Work");

    public static string BackupRoot { get; } = Path.Combine(AppDataRoot, "Backups");

    public static string DefaultEncryptionOutput { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "JY DraftPort",
        "Encrypted");

    public static string DefaultDecryptionOutput { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "JY DraftPort",
        "Decrypted");
}

