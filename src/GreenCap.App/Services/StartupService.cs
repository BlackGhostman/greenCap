using Microsoft.Win32;

namespace GreenCap.App.Services;

/// <summary>
/// Gestiona el registro de inicio automático silencioso en HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// No requiere privilegios de administrador.
/// </summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "screenCap";
    private const string LegacyValueName = "GreenCap";

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            // Limpiar clave anterior si existía
            if (key.GetValue(LegacyValueName) != null)
                key.DeleteValue(LegacyValueName, throwOnMissingValue: false);

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(AppValueName, $"\"{exePath}\" --tray");
            }
            else
            {
                if (key.GetValue(AppValueName) != null)
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
