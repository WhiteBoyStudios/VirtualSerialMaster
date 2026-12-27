// SPDX-License-Identifier: Artistic-2.0
using System.Text.Json;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App;

public sealed record AppSettings
{
    /// <summary>Closing the window leaves the program sharing radios from the notification area.</summary>
    public bool CloseToTray { get; init; } = true;
    public bool StartMinimized { get; init; }
    /// <summary>The user has been told where the program goes when its window closes.</summary>
    public bool ToldAboutTray { get; init; }
    /// <summary>Names of radios the user has stopped. They stay stopped at the next start.</summary>
    public IReadOnlyList<string> Stopped { get; init; } = [];
}

/// <summary>Where the app keeps its two files.</summary>
public sealed class AppFiles(string folder)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private string ConfigPath => Path.Combine(folder, "config.json");
    private string SettingsPath => Path.Combine(folder, "settings.json");

    /// <summary>Why the saved radios couldn't be read, if they couldn't.</summary>
    public string? LoadProblem { get; private set; }

    public SplitterConfig LoadConfig()
    {
        if (!File.Exists(ConfigPath))
            return new SplitterConfig();
        try
        {
            return SplitterConfig.Load(ConfigPath);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Keep the unreadable file: the next save would otherwise overwrite it.
            var kept = Path.Combine(folder, $"config.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(ConfigPath, kept); } catch (Exception c) when (c is IOException or UnauthorizedAccessException) { }
            LoadProblem = $"Your saved radios couldn't be read, so the list is empty. The old file was kept as {kept}. {e.Message}";
            return new SplitterConfig();
        }
    }

    public void SaveConfig(SplitterConfig config)
    {
        Directory.CreateDirectory(folder);
        config.Save(ConfigPath);
    }

    public AppSettings LoadSettings()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Options) ?? new AppSettings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new AppSettings(); }
    }

    public void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, Options));
    }
}
