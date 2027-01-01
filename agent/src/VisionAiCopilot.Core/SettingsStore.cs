using System.Text.Json;

namespace VisionAiCopilot.Core;

public sealed class SettingsStore
{
    public string SettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VisionAiCopilot",
        "settings.json");

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(SettingsPath))
        {
            return new AppSettings();
        }

        await using var stream = File.OpenRead(SettingsPath);
        return await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonDefaults.Options, cancellationToken) ?? new AppSettings();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(SettingsPath) ?? throw new InvalidOperationException("Settings directory is missing.");
        Directory.CreateDirectory(directory);
        await using var stream = File.Create(SettingsPath);
        await JsonSerializer.SerializeAsync(stream, settings, JsonDefaults.Options, cancellationToken);
    }
}

public sealed class ConfigStore
{
    public string RootPath { get; }

    public ConfigStore(string? rootPath = null)
    {
        RootPath = rootPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VisionAiCopilot",
            "configs");
    }

    public string DirectoryFor(string roiId) => Path.Combine(RootPath, SafeName(roiId));

    public async Task<string> SaveAsync(RoiConfig config, CancellationToken cancellationToken = default)
    {
        var directory = DirectoryFor(config.RoiId);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{SafeName(config.ConfigVersion)}.json");
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(stream, config, JsonDefaults.Options, cancellationToken);
        return path;
    }

    public IEnumerable<string> ListVersions(string roiId)
    {
        var directory = Path.Combine(RootPath, SafeName(roiId));
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "v*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            : [];
    }

    public async Task<RoiConfig> LoadAsync(string roiId, string version, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(RootPath, SafeName(roiId), $"{SafeName(version)}.json");
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<RoiConfig>(stream, JsonDefaults.Options, cancellationToken)
            ?? throw new InvalidDataException($"Could not read {path}.");
    }

    public static string NextVersion(IEnumerable<string> existingPaths)
    {
        var next = existingPaths
            .Select(Path.GetFileNameWithoutExtension)
            .Select(value => int.TryParse(value?.TrimStart('v', 'V'), out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;
        return $"v{next}";
    }

    private static string SafeName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.IsNullOrWhiteSpace(value.Trim('.', ' '))
            ? "unknown"
            : new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
    }
}
