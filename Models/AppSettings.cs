using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Quartz.Models;

public sealed class AppSettings
{
    public int LowBatteryThreshold { get; set; } = 20;
    public bool SoundEnabled { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;

    public AppSettings Clone() => new()
    {
        LowBatteryThreshold = Math.Clamp(LowBatteryThreshold, 5, 50),
        SoundEnabled = SoundEnabled,
        StartWithWindows = StartWithWindows
    };
}

public static class SettingsStore
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Quartz";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Quartz");

    public static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        var settings = new AppSettings();

        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath, Utf8NoBom);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    settings = loaded.Clone();
                }
            }
        }
        catch
        {
            // При повреждённом файле используем значения по умолчанию.
        }

        settings.StartWithWindows = IsAutoStartEnabled();
        return settings;
    }

    public static (bool Success, string? ErrorMessage) Save(AppSettings settings)
    {
        var clean = settings.Clone();

        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(clean, JsonOptions);
            File.WriteAllText(SettingsFilePath, json, Utf8NoBom);
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось сохранить файл настроек: {ex.Message}");
        }

        var (regOk, regError) = SetAutoStart(clean.StartWithWindows);
        if (!regOk)
        {
            return (false, regError);
        }

        return (true, null);
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var value = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string? ErrorMessage) SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath);

            if (key is null)
            {
                return (false, "Не удалось открыть ветку реестра автозапуска.");
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = Application.ExecutablePath;
                }

                // При автозапуске Windows стартуем тихо в трее.
                key.SetValue(RunValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
            }
            else if (key.GetValue(RunValueName) is not null)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось обновить автозапуск в реестре: {ex.Message}");
        }
    }
}
