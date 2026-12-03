using System.Windows.Interop;
using GreenCap.App.Native;
using GreenCap.Core.Models;

namespace GreenCap.App.Services;

public enum HotkeyAction
{
    CaptureRegion = 1001,
    CaptureScroll = 1002,
    CaptureWindow = 1003,
    ReadAloud = 1004
}

/// <summary>
/// Registra y escucha atajos globales de teclado Win32 sin requerir ninguna ventana visible.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private HwndSource? _hwndSource;
    private readonly HashSet<int> _registeredIds = new();

    public event EventHandler<HotkeyAction>? HotkeyPressed;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("screenCapHotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = NativeMethods.HWND_MESSAGE
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public (bool RegionOk, bool ScrollOk, bool WindowOk, bool ReadAloudOk) RegisterAll(AppSettings settings)
    {
        UnregisterAll();

        bool rOk = Register(HotkeyAction.CaptureRegion, settings.RegionHotkeyModifiers, settings.RegionHotkeyKey);
        bool sOk = Register(HotkeyAction.CaptureScroll, settings.ScrollHotkeyModifiers, settings.ScrollHotkeyKey);
        bool wOk = Register(HotkeyAction.CaptureWindow, settings.WindowHotkeyModifiers, settings.WindowHotkeyKey);
        bool raOk = Register(HotkeyAction.ReadAloud, settings.ReadAloudHotkeyModifiers, settings.ReadAloudHotkeyKey);

        return (rOk, sOk, wOk, raOk);
    }

    private bool Register(HotkeyAction action, uint modifiers, uint vk)
    {
        if (_hwndSource == null || vk == 0) return false;
        int id = (int)action;
        bool ok = NativeMethods.RegisterHotKey(_hwndSource.Handle, id, modifiers | NativeMethods.MOD_NOREPEAT, vk);
        if (ok)
        {
            _registeredIds.Add(id);
        }
        return ok;
    }

    public void UnregisterAll()
    {
        if (_hwndSource == null) return;
        foreach (int id in _registeredIds)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }
        _registeredIds.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (Enum.IsDefined(typeof(HotkeyAction), id))
            {
                handled = true;
                HotkeyPressed?.Invoke(this, (HotkeyAction)id);
            }
        }

        return IntPtr.Zero;
    }

    public static string FormatHotkey(uint modifiers, uint vk)
    {
        var parts = new List<string>();
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");

        string keyName = vk switch
        {
            NativeMethods.VK_SNAPSHOT => "Impr Pant",
            >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
            _ => ((System.Windows.Forms.Keys)vk).ToString()
        };

        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
