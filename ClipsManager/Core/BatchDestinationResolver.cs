using System.Numerics;

namespace VideoTrayApp;

internal sealed record BatchDestination(string Path, bool Create)
{
    internal void Validate(string source)
    {
        ActionPreset.ValidateFolder(source);
        var folder = new DirectoryInfo(Path);
        if (folder.Parent is null || !ClipIdentifier.SamePath(source, folder.Parent.FullName))
            throw new IOException("The batch must be a direct subfolder of the source folder.");
        if (folder.Name.Equals("Backup", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The batch folder must be outside the source's Backup folder.");
        if (Create)
        {
            if (Directory.Exists(Path) || File.Exists(Path))
                throw new IOException($"The planned batch folder now exists. Run again to choose a fresh folder: {Path}");
        }
        else ActionPreset.ValidateFolder(Path);
    }
}

internal static class BatchDestinationResolver
{
    internal const string FolderHelp = "Clips move into the source folder’s highest-numbered c_ subfolder or a new batch folder there.";

    internal static BatchDestination Resolve(string source, string batchFolderName)
    {
        ActionPreset.ValidateFolder(source);
        ValidateName(batchFolderName);
        var current = Directory.EnumerateDirectories(source)
            .Where(path => Path.GetFileName(path).StartsWith("c_", StringComparison.OrdinalIgnoreCase)
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
            .OrderByDescending(path => Number(Path.GetFileName(path)[2..]))
            .ThenByDescending(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (current is not null)
        {
            var existing = new BatchDestination(current, false);
            existing.Validate(source);
            return existing;
        }

        string name = batchFolderName.Trim();
        string candidate = Path.Combine(source, string.IsNullOrEmpty(name) ? "batch_1" : name);
        for (long suffix = string.IsNullOrEmpty(name) ? 2 : 1; Directory.Exists(candidate) || File.Exists(candidate); suffix++)
            candidate = Path.Combine(source, string.IsNullOrEmpty(name) ? $"batch_{suffix}" : $"{name}_{suffix}");
        var created = new BatchDestination(candidate, true);
        created.Validate(source);
        return created;
    }

    internal static void ValidateName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        string stem = name.Split('.')[0];
        if (name is "." or ".." || name.EndsWith('.') || name.Length > 200
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Enter a valid batch folder name without a path or reserved Windows name.");
    }

    private static BigInteger Number(string suffix) => suffix.Length > 0 && suffix.All(char.IsAsciiDigit)
        && BigInteger.TryParse(suffix, out var number) ? number : -1;
}
