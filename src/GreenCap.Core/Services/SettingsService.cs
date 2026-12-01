using System.Text.Json;
using GreenCap.Core.Models;

namespace GreenCap.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsPath { get; }

    public SettingsService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            SettingsPath = customPath;
        }
        else
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "screenCap");
            SettingsPath = Path.Combine(appData, "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    Sanitize(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback seguro a valores por defecto
        }

        var defaults = new AppSettings();
        Sanitize(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        Sanitize(settings);
        var dir = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsPath, overwrite: true);
    }

    public string BuildDefaultFilePath(AppSettings settings, string? suffix = null)
    {
        var dir = string.IsNullOrWhiteSpace(settings.SaveDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "screenCap")
            : settings.SaveDirectory;

        Directory.CreateDirectory(dir);

        var prefix = string.IsNullOrWhiteSpace(settings.FileNamePrefix) ? "screenCap" : settings.FileNamePrefix.Trim();
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var extra = string.IsNullOrWhiteSpace(suffix) ? string.Empty : "_" + suffix;
        var baseName = $"{prefix}_{stamp}{extra}";
        var candidate = Path.Combine(dir, baseName + settings.Extension);

        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{baseName}_{counter++}{settings.Extension}");
        }

        return candidate;
    }

    private static void Sanitize(AppSettings s)
    {
        s.ScrollDelayMs = Math.Clamp(s.ScrollDelayMs, 50, 2000);
        s.ScrollWheelNotches = Math.Clamp(s.ScrollWheelNotches, 1, 20);
        s.MaxScrollFrames = Math.Clamp(s.MaxScrollFrames, 2, 200);
        s.MaxScrollHeightPx = Math.Clamp(s.MaxScrollHeightPx, 500, 60000);
        s.ScrollbarExcludeWidthPx = Math.Clamp(s.ScrollbarExcludeWidthPx, 0, 80);
        s.JpegQuality = Math.Clamp(s.JpegQuality, 30, 100);
        s.DefaultStrokeThickness = Math.Clamp(s.DefaultStrokeThickness, 1, 30);
        s.DefaultFontSize = Math.Clamp(s.DefaultFontSize, 8, 96);
    }
}
