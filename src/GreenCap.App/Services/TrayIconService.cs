using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using GreenCap.App.Native;
using GreenCap.Core.Models;

namespace GreenCap.App.Services;

/// <summary>
/// Icono residente en la Bandeja del Sistema (System Tray) con menú contextual completo.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly Icon _trayIcon;
    private readonly ToolStripMenuItem _regionItem;
    private readonly ToolStripMenuItem _scrollItem;
    private readonly ToolStripMenuItem _windowItem;
    private readonly ToolStripMenuItem _readAloudItem;

    public event EventHandler? CaptureRegionRequested;
    public event EventHandler? CaptureScrollRequested;
    public event EventHandler? CaptureWindowRequested;
    public event EventHandler? CaptureFullScreenRequested;
    public event EventHandler? ReadAloudRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(AppSettings settings)
    {
        _trayIcon = LoadAppIcon();

        _contextMenu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        _regionItem = new ToolStripMenuItem("Capturar área seleccionada", null, (_, _) => CaptureRegionRequested?.Invoke(this, EventArgs.Empty));
        _scrollItem = new ToolStripMenuItem("Captura con Scroll", null, (_, _) => CaptureScrollRequested?.Invoke(this, EventArgs.Empty));
        _windowItem = new ToolStripMenuItem("Capturar ventana", null, (_, _) => CaptureWindowRequested?.Invoke(this, EventArgs.Empty));
        var fullItem = new ToolStripMenuItem("Capturar pantalla completa", null, (_, _) => CaptureFullScreenRequested?.Invoke(this, EventArgs.Empty));
        _readAloudItem = new ToolStripMenuItem("Leer texto en voz alta (OCR)", null, (_, _) => ReadAloudRequested?.Invoke(this, EventArgs.Empty));
        var folderItem = new ToolStripMenuItem("Abrir carpeta de capturas", null, (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty));
        var settingsItem = new ToolStripMenuItem("Configuración...", null, (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        var exitItem = new ToolStripMenuItem("Salir", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _contextMenu.Items.Add(_regionItem);
        _contextMenu.Items.Add(_scrollItem);
        _contextMenu.Items.Add(_windowItem);
        _contextMenu.Items.Add(fullItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_readAloudItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(folderItem);
        _contextMenu.Items.Add(settingsItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "screenCap — Captura de pantalla",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        // Clic izquierdo muestra el menú rápido o lanza captura en doble clic
        _notifyIcon.DoubleClick += (_, _) => CaptureRegionRequested?.Invoke(this, EventArgs.Empty);

        UpdateShortcutLabels(settings);
    }

    public void UpdateShortcutLabels(AppSettings settings)
    {
        var regionText = GlobalHotkeyService.FormatHotkey(settings.RegionHotkeyModifiers, settings.RegionHotkeyKey);
        var scrollText = GlobalHotkeyService.FormatHotkey(settings.ScrollHotkeyModifiers, settings.ScrollHotkeyKey);
        var windowText = GlobalHotkeyService.FormatHotkey(settings.WindowHotkeyModifiers, settings.WindowHotkeyKey);
        var readAloudText = GlobalHotkeyService.FormatHotkey(settings.ReadAloudHotkeyModifiers, settings.ReadAloudHotkeyKey);

        _regionItem.ShortcutKeyDisplayString = regionText;
        _scrollItem.ShortcutKeyDisplayString = scrollText;
        _windowItem.ShortcutKeyDisplayString = windowText;
        _readAloudItem.ShortcutKeyDisplayString = readAloudText;

        var tip = $"screenCap ({regionText})";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info, int timeoutMs = 2500)
    {
        _notifyIcon.ShowBalloonTip(timeoutMs, title, message, icon);
    }

    /// <summary>
    /// Carga el icono oficial de screenCap incrustado en el ensamblado (con fallback al icono del exe).
    /// </summary>
    public static Icon LoadAppIcon()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info?.Stream != null)
            {
                using var stream = info.Stream;
                return new Icon(stream);
            }
        }
        catch { }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _trayIcon.Dispose();
    }
}
