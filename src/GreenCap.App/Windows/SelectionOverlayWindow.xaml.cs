using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GreenCap.App.Native;
using GreenCap.App.Services;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using DrawingRect = System.Drawing.Rectangle;
using DrawingPoint = System.Drawing.Point;
using DrawingColor = System.Drawing.Color;

namespace GreenCap.App.Windows;

public enum OverlaySelectionMode
{
    Region,
    ScrollRegion,
    Window,
    ReadAloud
}

public sealed record OverlaySelectionResult(bool Confirmed, DrawingRect PhysicalRect);

internal sealed class SelectionOverlaySession
{
    private readonly TaskCompletionSource<OverlaySelectionResult> _tcs = new();
    private bool _isFinished;

    public OverlaySelectionMode Mode { get; }
    public List<DetectedWindowInfo> DetectedWindows { get; }
    public DrawingRect VirtualBounds { get; }
    public List<SelectionOverlayWindow> Windows { get; } = [];

    public bool IsDragging { get; private set; }
    public DrawingPoint DragStartPhysical { get; private set; }
    public DetectedWindowInfo? HoveredWindow { get; private set; }

    public Task<OverlaySelectionResult> CompletionTask => _tcs.Task;

    public SelectionOverlaySession(
        OverlaySelectionMode mode,
        List<DetectedWindowInfo> detectedWindows,
        DrawingRect virtualBounds)
    {
        Mode = mode;
        DetectedWindows = detectedWindows;
        VirtualBounds = virtualBounds;
    }

    public void StartDrag(DrawingPoint physicalStart)
    {
        IsDragging = true;
        DragStartPhysical = physicalStart;
        foreach (var w in Windows)
            w.HideCrosshair();
    }

    public void UpdateDrag(DrawingPoint physicalCurrent)
    {
        var physRect = MakePhysicalRect(DragStartPhysical, physicalCurrent);
        physRect = DrawingRect.Intersect(VirtualBounds, physRect);
        string label = $"{physRect.Width} × {physRect.Height} px";

        foreach (var w in Windows)
        {
            bool showDetails = w.ContainsPhysicalPoint(physicalCurrent);
            w.RenderGlobalSelection(physRect, label, showBadge: showDetails);
            if (showDetails)
                w.UpdateMagnifierAtPhysicalPoint(physicalCurrent);
            else
                w.HideMagnifier();
        }
    }

    public void FinishDrag(DrawingPoint physicalEnd)
    {
        IsDragging = false;
        var physRect = DrawingRect.Intersect(VirtualBounds, MakePhysicalRect(DragStartPhysical, physicalEnd));

        // Si el usuario solo hizo clic (sin arrastrar) en modo Region y hay una ventana debajo, capturar esa ventana
        if (physRect.Width < 8 && physRect.Height < 8 && Mode == OverlaySelectionMode.Region && HoveredWindow != null)
        {
            Complete(confirmed: true, HoveredWindow.Bounds);
            return;
        }

        if (physRect.Width >= 8 && physRect.Height >= 8)
        {
            Complete(confirmed: true, physRect);
            return;
        }

        // Selección demasiado pequeña: restaurar estado para intentar de nuevo
        foreach (var w in Windows)
        {
            w.ClearSelectionVisual();
        }
    }

    public void UpdateHover(SelectionOverlayWindow activeWindow, DrawingPoint physicalCursor)
    {
        HoveredWindow = DetectedWindows.FirstOrDefault(w => w.Bounds.Contains(physicalCursor.X, physicalCursor.Y));

        DrawingRect highlightRect = DrawingRect.Empty;
        string label = string.Empty;

        if (HoveredWindow != null && Mode != OverlaySelectionMode.ScrollRegion && Mode != OverlaySelectionMode.ReadAloud)
        {
            highlightRect = HoveredWindow.Bounds;
            label = Mode == OverlaySelectionMode.Window
                ? $"{Truncate(HoveredWindow.Title, 36)} ({HoveredWindow.Bounds.Width} × {HoveredWindow.Bounds.Height})"
                : $"{HoveredWindow.Bounds.Width} × {HoveredWindow.Bounds.Height} px";
        }

        foreach (var w in Windows)
        {
            bool isCursorMonitor = ReferenceEquals(w, activeWindow);

            if (isCursorMonitor)
                w.UpdateCrosshairAtPhysicalPoint(physicalCursor);
            else
                w.HideCrosshair();

            if (!highlightRect.IsEmpty)
                w.RenderGlobalSelection(highlightRect, label, showBadge: isCursorMonitor);
            else
                w.ClearSelectionVisual();

            if (isCursorMonitor && Mode != OverlaySelectionMode.Window)
                w.UpdateMagnifierAtPhysicalPoint(physicalCursor);
            else
                w.HideMagnifier();
        }
    }

    public void ConfirmHoveredWindow()
    {
        if (HoveredWindow != null)
        {
            Complete(confirmed: true, HoveredWindow.Bounds);
        }
    }

    public void Cancel()
    {
        Complete(confirmed: false, DrawingRect.Empty);
    }

    private void Complete(bool confirmed, DrawingRect physicalRect)
    {
        if (_isFinished) return;
        _isFinished = true;

        foreach (var w in Windows)
        {
            w.ForceClose();
        }

        _tcs.TrySetResult(new OverlaySelectionResult(confirmed, physicalRect));
    }

    private static DrawingRect MakePhysicalRect(DrawingPoint a, DrawingPoint b)
    {
        int left = Math.Min(a.X, b.X);
        int top = Math.Min(a.Y, b.Y);
        int width = Math.Abs(b.X - a.X);
        int height = Math.Abs(b.Y - a.Y);
        return new DrawingRect(left, top, Math.Max(1, width), Math.Max(1, height));
    }

    private static string Truncate(string text, int maxLen)
        => text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";
}

public partial class SelectionOverlayWindow : Window
{
    private readonly Bitmap _frozenScreen;
    private readonly DrawingRect _virtualBounds;
    private readonly MonitorDisplayInfo _monitor;
    private readonly SelectionOverlaySession _session;
    private bool _isClosingInternally;

    public static Task<OverlaySelectionResult> SelectRegionAsync(
        Bitmap frozenScreen,
        DrawingRect virtualBounds,
        OverlaySelectionMode mode,
        List<DetectedWindowInfo> windows)
    {
        var session = new SelectionOverlaySession(mode, windows, virtualBounds);
        var monitors = ScreenCaptureService.GetMonitors();

        NativeMethods.GetCursorPos(out var cursorPt);
        SelectionOverlayWindow? cursorWindow = null;

        foreach (var monitor in monitors)
        {
            var win = new SelectionOverlayWindow(frozenScreen, virtualBounds, monitor, session);
            session.Windows.Add(win);
            if (monitor.PhysicalBounds.Contains(cursorPt.X, cursorPt.Y))
                cursorWindow = win;
        }

        foreach (var win in session.Windows)
        {
            win.Show();
        }

        var focusTarget = cursorWindow ?? session.Windows.FirstOrDefault();
        if (focusTarget != null)
        {
            focusTarget.Activate();
            focusTarget.Focus();
        }

        return session.CompletionTask;
    }

    internal SelectionOverlayWindow(
        Bitmap frozenScreen,
        DrawingRect virtualBounds,
        MonitorDisplayInfo monitor,
        SelectionOverlaySession session)
    {
        InitializeComponent();

        _frozenScreen = frozenScreen;
        _virtualBounds = virtualBounds;
        _monitor = monitor;
        _session = session;

        // Left/Top iniciales en WPF usan el DPI del monitor primario; usar esa escala garantiza
        // que el HWND se cree directamente dentro del monitor destino (sin cruzar monitores ni disparar WM_DPICHANGED).
        double primaryScale = GetSystemDpiScale();
        double monitorScaleX = monitor.DpiX / 96.0;
        double monitorScaleY = monitor.DpiY / 96.0;
        Left = monitor.PhysicalBounds.Left / primaryScale;
        Top = monitor.PhysicalBounds.Top / primaryScale;
        Width = monitor.PhysicalBounds.Width / monitorScaleX;
        Height = monitor.PhysicalBounds.Height / monitorScaleY;

        BackgroundImage.Source = CreateMonitorSliceBitmapSource(frozenScreen, virtualBounds, monitor.PhysicalBounds);

        BannerText.Text = session.Mode switch
        {
            OverlaySelectionMode.ScrollRegion => "Captura con Scroll — Arrastra para seleccionar el área desplazable (Esc para cancelar)",
            OverlaySelectionMode.Window => "Capturar Ventana — Haz clic sobre una ventana para capturarla (Esc para cancelar)",
            OverlaySelectionMode.ReadAloud => "Leer texto en voz alta — Arrastra sobre el texto que deseas escuchar (Esc para cancelar)",
            _ => "Capturar Área — Arrastra para seleccionar o haz clic en una ventana (Esc para cancelar)"
        };

        if (session.Mode == OverlaySelectionMode.ScrollRegion)
        {
            BannerBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            SelectionRect.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            SizeBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        }
        else if (session.Mode == OverlaySelectionMode.ReadAloud)
        {
            BannerBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(168, 85, 247));
            SelectionRect.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(168, 85, 247));
            SizeBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(168, 85, 247));
        }

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        DpiChanged += OnDpiChanged;
        Closed += OnClosed;
    }

    private static System.Windows.Media.Imaging.BitmapSource CreateMonitorSliceBitmapSource(
        Bitmap frozenScreen,
        DrawingRect virtualBounds,
        DrawingRect monitorBounds)
    {
        var sliceRect = new DrawingRect(
            monitorBounds.Left - virtualBounds.Left,
            monitorBounds.Top - virtualBounds.Top,
            monitorBounds.Width,
            monitorBounds.Height);

        var clipped = DrawingRect.Intersect(new DrawingRect(0, 0, frozenScreen.Width, frozenScreen.Height), sliceRect);

        using var monitorBmp = new Bitmap(monitorBounds.Width, monitorBounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(monitorBmp))
        {
            g.Clear(DrawingColor.Black);
            if (clipped.Width > 0 && clipped.Height > 0)
            {
                int dstX = clipped.Left - sliceRect.Left;
                int dstY = clipped.Top - sliceRect.Top;
                g.DrawImage(
                    frozenScreen,
                    new DrawingRect(dstX, dstY, clipped.Width, clipped.Height),
                    clipped,
                    GraphicsUnit.Pixel);
            }
        }

        return ScreenCaptureService.ToBitmapSource(monitorBmp);
    }

    private static double GetSystemDpiScale()
    {
        try
        {
            uint dpi = NativeMethods.GetDpiForSystem();
            if (dpi >= 96) return dpi / 96.0;
        }
        catch
        {
            // Fallback a 96 DPI
        }
        return 1.0;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyPhysicalBounds();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyPhysicalBounds();
        // Re-aplicar después del primer pase de layout/render de WPF para garantizar 1:1 físico exacto
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            ApplyPhysicalBounds();
            UpdateDimOverlay(WpfRect.Empty);
        });
        UpdateDimOverlay(WpfRect.Empty);
    }

    private void OnDpiChanged(object sender, System.Windows.DpiChangedEventArgs e)
    {
        // WPF aplica el rectángulo sugerido por Windows justo después de DpiChanged;
        // re-aplicar en DispatcherPriority.Render garantiza que prevalezcan los límites físicos exactos del monitor.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            ApplyPhysicalBounds();
            UpdateDimOverlay(WpfRect.Empty);
        });
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (!_isClosingInternally)
        {
            _session.Cancel();
        }
    }

    internal void ForceClose()
    {
        if (_isClosingInternally) return;
        _isClosingInternally = true;
        try
        {
            if (IsLoaded)
                Close();
        }
        catch
        {
            // Ignorar si ya estaba cerrándose
        }
    }

    private void ApplyPhysicalBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Fijar exactamente las coordenadas físicas de este monitor (1:1 sin zoom ni desplazamiento por DPI)
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            _monitor.PhysicalBounds.Left,
            _monitor.PhysicalBounds.Top,
            _monitor.PhysicalBounds.Width,
            _monitor.PhysicalBounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    internal bool ContainsPhysicalPoint(DrawingPoint pt)
        => _monitor.PhysicalBounds.Contains(pt.X, pt.Y);

    private (double ScaleX, double ScaleY) GetDipToPhysicalScale()
    {
        double w = Math.Max(1, ActualWidth);
        double h = Math.Max(1, ActualHeight);
        return (_monitor.PhysicalBounds.Width / w, _monitor.PhysicalBounds.Height / h);
    }

    private WpfPoint PhysicalPointToLocalDip(DrawingPoint physical)
    {
        var (sx, sy) = GetDipToPhysicalScale();
        return new WpfPoint(
            (physical.X - _monitor.PhysicalBounds.Left) / sx,
            (physical.Y - _monitor.PhysicalBounds.Top) / sy);
    }

    private DrawingPoint GetPhysicalCursorPosition(WpfPoint fallbackLocalDip)
    {
        if (NativeMethods.GetCursorPos(out var pt))
            return new DrawingPoint(pt.X, pt.Y);

        var (sx, sy) = GetDipToPhysicalScale();
        return new DrawingPoint(
            _monitor.PhysicalBounds.Left + (int)Math.Round(fallbackLocalDip.X * sx),
            _monitor.PhysicalBounds.Top + (int)Math.Round(fallbackLocalDip.Y * sy));
    }

    private WpfRect PhysicalRectToLocalDipRect(DrawingRect physical)
    {
        var (sx, sy) = GetDipToPhysicalScale();
        double left = (physical.Left - _monitor.PhysicalBounds.Left) / sx;
        double top = (physical.Top - _monitor.PhysicalBounds.Top) / sy;
        double width = physical.Width / sx;
        double height = physical.Height / sy;
        return new WpfRect(left, top, Math.Max(0, width), Math.Max(0, height));
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var physPt = GetPhysicalCursorPosition(e.GetPosition(RootGrid));

        if (_session.Mode == OverlaySelectionMode.Window)
        {
            _session.ConfirmHoveredWindow();
            return;
        }

        _session.StartDrag(physPt);
        Mouse.Capture(this);
    }

    private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var physPt = GetPhysicalCursorPosition(e.GetPosition(RootGrid));

        if (_session.IsDragging)
        {
            _session.UpdateDrag(physPt);
            return;
        }

        _session.UpdateHover(this, physPt);
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_session.IsDragging) return;

        Mouse.Capture(null);
        var physPt = GetPhysicalCursorPosition(e.GetPosition(RootGrid));
        _session.FinishDrag(physPt);
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _session.Cancel();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _session.Cancel();
        }
    }

    internal void UpdateCrosshairAtPhysicalPoint(DrawingPoint physicalCursor)
    {
        var pos = PhysicalPointToLocalDip(physicalCursor);
        CrosshairH.Visibility = Visibility.Visible;
        CrosshairV.Visibility = Visibility.Visible;

        CrosshairH.X1 = 0;
        CrosshairH.X2 = ActualWidth;
        CrosshairH.Y1 = pos.Y;
        CrosshairH.Y2 = pos.Y;

        CrosshairV.Y1 = 0;
        CrosshairV.Y2 = ActualHeight;
        CrosshairV.X1 = pos.X;
        CrosshairV.X2 = pos.X;
    }

    internal void HideCrosshair()
    {
        CrosshairH.Visibility = Visibility.Collapsed;
        CrosshairV.Visibility = Visibility.Collapsed;
    }

    internal void RenderGlobalSelection(DrawingRect globalPhysicalRect, string label, bool showBadge)
    {
        var intersected = DrawingRect.Intersect(_monitor.PhysicalBounds, globalPhysicalRect);
        if (intersected.IsEmpty || intersected.Width < 1 || intersected.Height < 1)
        {
            ClearSelectionVisual();
            return;
        }

        var dipRect = PhysicalRectToLocalDipRect(intersected);

        SelectionRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRect, dipRect.Left);
        Canvas.SetTop(SelectionRect, dipRect.Top);
        SelectionRect.Width = Math.Max(1, dipRect.Width);
        SelectionRect.Height = Math.Max(1, dipRect.Height);

        if (showBadge)
        {
            SizeBadge.Visibility = Visibility.Visible;
            SizeBadgeText.Text = label;

            double badgeTop = dipRect.Top - 28;
            if (badgeTop < 8) badgeTop = dipRect.Bottom + 6;
            double badgeLeft = Math.Clamp(dipRect.Left, 8, Math.Max(8, ActualWidth - 180));
            Canvas.SetLeft(SizeBadge, badgeLeft);
            Canvas.SetTop(SizeBadge, badgeTop);
        }
        else
        {
            SizeBadge.Visibility = Visibility.Collapsed;
        }

        UpdateDimOverlay(dipRect);
    }

    internal void ClearSelectionVisual()
    {
        SelectionRect.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        UpdateDimOverlay(WpfRect.Empty);
    }

    private void UpdateDimOverlay(WpfRect hole)
    {
        var full = new RectangleGeometry(new WpfRect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
        if (hole.IsEmpty || hole.Width < 1 || hole.Height < 1)
        {
            DimOverlayPath.Data = full;
            return;
        }

        var holeGeom = new RectangleGeometry(hole);
        DimOverlayPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, holeGeom);
    }

    internal void HideMagnifier()
    {
        MagnifierPanel.Visibility = Visibility.Collapsed;
    }

    internal void UpdateMagnifierAtPhysicalPoint(DrawingPoint physicalCursor)
    {
        var cursorDip = PhysicalPointToLocalDip(physicalCursor);
        int cx = Math.Clamp(physicalCursor.X - _virtualBounds.Left, 0, _frozenScreen.Width - 1);
        int cy = Math.Clamp(physicalCursor.Y - _virtualBounds.Top, 0, _frozenScreen.Height - 1);

        const int half = 9; // 19x19 píxeles
        const int size = half * 2 + 1;

        using var patch = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(patch))
        {
            g.Clear(DrawingColor.Black);
            int srcX = Math.Max(0, cx - half);
            int srcY = Math.Max(0, cy - half);
            int srcRight = Math.Min(_frozenScreen.Width, cx + half + 1);
            int srcBottom = Math.Min(_frozenScreen.Height, cy + half + 1);
            int dstX = srcX - (cx - half);
            int dstY = srcY - (cy - half);
            int w = srcRight - srcX;
            int h = srcBottom - srcY;
            if (w > 0 && h > 0)
            {
                g.DrawImage(_frozenScreen, new DrawingRect(dstX, dstY, w, h), new DrawingRect(srcX, srcY, w, h), GraphicsUnit.Pixel);
            }
        }

        MagnifierImage.Source = ScreenCaptureService.ToBitmapSource(patch);

        var pixelColor = _frozenScreen.GetPixel(cx, cy);
        ColorSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(pixelColor.R, pixelColor.G, pixelColor.B));
        MagnifierInfoText.Text = $"#{pixelColor.R:X2}{pixelColor.G:X2}{pixelColor.B:X2} ({physicalCursor.X},{physicalCursor.Y})";

        MagnifierPanel.Visibility = Visibility.Visible;

        double panelW = 132;
        double panelH = 148;
        double left = cursorDip.X + 20;
        double top = cursorDip.Y + 20;
        if (left + panelW > ActualWidth - 10) left = cursorDip.X - panelW - 16;
        if (top + panelH > ActualHeight - 10) top = cursorDip.Y - panelH - 16;

        Canvas.SetLeft(MagnifierPanel, Math.Max(8, left));
        Canvas.SetTop(MagnifierPanel, Math.Max(8, top));
    }
}
