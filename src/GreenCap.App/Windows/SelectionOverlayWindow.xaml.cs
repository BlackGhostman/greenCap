using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GreenCap.App.Native;
using GreenCap.App.Services;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using DrawingRect = System.Drawing.Rectangle;
using DrawingColor = System.Drawing.Color;

namespace GreenCap.App.Windows;

public enum OverlaySelectionMode
{
    Region,
    ScrollRegion,
    Window
}

public partial class SelectionOverlayWindow : Window
{
    private readonly Bitmap _frozenScreen;
    private readonly DrawingRect _virtualBounds;
    private readonly OverlaySelectionMode _mode;
    private readonly List<DetectedWindowInfo> _windows;

    private bool _isDragging;
    private WpfPoint _dragStartDip;
    private WpfPoint _dragCurrentDip;
    private DetectedWindowInfo? _hoveredWindow;

    public DrawingRect SelectedPhysicalRect { get; private set; } = DrawingRect.Empty;
    public bool SelectionConfirmed { get; private set; }

    public SelectionOverlayWindow(
        Bitmap frozenScreen,
        DrawingRect virtualBounds,
        OverlaySelectionMode mode,
        List<DetectedWindowInfo> windows)
    {
        InitializeComponent();

        _frozenScreen = frozenScreen;
        _virtualBounds = virtualBounds;
        _mode = mode;
        _windows = windows;

        BackgroundImage.Source = ScreenCaptureService.ToBitmapSource(_frozenScreen);

        BannerText.Text = mode switch
        {
            OverlaySelectionMode.ScrollRegion => "Captura con Scroll — Arrastra para seleccionar el área desplazable (Esc para cancelar)",
            OverlaySelectionMode.Window => "Capturar Ventana — Haz clic sobre una ventana para capturarla (Esc para cancelar)",
            _ => "Capturar Área — Arrastra para seleccionar o haz clic en una ventana (Esc para cancelar)"
        };

        if (mode == OverlaySelectionMode.ScrollRegion)
        {
            BannerBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            SelectionRect.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            SizeBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        }

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Posicionamiento exacto en coordenadas físicas sobre el escritorio virtual completo (multi-monitor / DPI mixto)
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            _virtualBounds.Left,
            _virtualBounds.Top,
            _virtualBounds.Width,
            _virtualBounds.Height,
            NativeMethods.SWP_SHOWWINDOW);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Activate();
        Focus();
        UpdateDimOverlay(WpfRect.Empty);
    }

    private (double ScaleX, double ScaleY) GetDipToPhysicalScale()
    {
        double w = Math.Max(1, ActualWidth);
        double h = Math.Max(1, ActualHeight);
        return (_virtualBounds.Width / w, _virtualBounds.Height / h);
    }

    private DrawingRect DipRectToPhysicalRect(WpfRect dipRect)
    {
        var (sx, sy) = GetDipToPhysicalScale();
        int left = _virtualBounds.Left + (int)Math.Round(dipRect.Left * sx);
        int top = _virtualBounds.Top + (int)Math.Round(dipRect.Top * sy);
        int width = Math.Max(1, (int)Math.Round(dipRect.Width * sx));
        int height = Math.Max(1, (int)Math.Round(dipRect.Height * sy));

        var rect = new DrawingRect(left, top, width, height);
        return DrawingRect.Intersect(_virtualBounds, rect);
    }

    private WpfRect PhysicalRectToDipRect(DrawingRect physical)
    {
        var (sx, sy) = GetDipToPhysicalScale();
        double left = (physical.Left - _virtualBounds.Left) / sx;
        double top = (physical.Top - _virtualBounds.Top) / sy;
        double width = physical.Width / sx;
        double height = physical.Height / sy;
        return new WpfRect(left, top, Math.Max(0, width), Math.Max(0, height));
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(RootGrid);

        if (_mode == OverlaySelectionMode.Window)
        {
            if (_hoveredWindow != null)
            {
                SelectedPhysicalRect = _hoveredWindow.Bounds;
                SelectionConfirmed = true;
                Close();
            }
            return;
        }

        _isDragging = true;
        _dragStartDip = pos;
        _dragCurrentDip = pos;
        Mouse.Capture(this);
        CrosshairH.Visibility = Visibility.Collapsed;
        CrosshairV.Visibility = Visibility.Collapsed;
    }

    private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(RootGrid);

        if (_isDragging)
        {
            _dragCurrentDip = pos;
            var dipRect = MakeRect(_dragStartDip, _dragCurrentDip);
            var physRect = DipRectToPhysicalRect(dipRect);

            ShowSelectionVisual(dipRect, $"{physRect.Width} × {physRect.Height} px");
            UpdateMagnifier(pos);
            return;
        }

        // Crosshair cuando no se está arrastrando
        CrosshairH.X1 = 0;
        CrosshairH.X2 = ActualWidth;
        CrosshairH.Y1 = pos.Y;
        CrosshairH.Y2 = pos.Y;

        CrosshairV.Y1 = 0;
        CrosshairV.Y2 = ActualHeight;
        CrosshairV.X1 = pos.X;
        CrosshairV.X2 = pos.X;

        // Detección de ventana bajo el cursor
        var (sx, sy) = GetDipToPhysicalScale();
        int physX = _virtualBounds.Left + (int)Math.Round(pos.X * sx);
        int physY = _virtualBounds.Top + (int)Math.Round(pos.Y * sy);

        _hoveredWindow = _windows.FirstOrDefault(w => w.Bounds.Contains(physX, physY));
        if (_hoveredWindow != null && _mode != OverlaySelectionMode.ScrollRegion)
        {
            var dipWinRect = PhysicalRectToDipRect(_hoveredWindow.Bounds);
            string label = _mode == OverlaySelectionMode.Window
                ? $"{Truncate(_hoveredWindow.Title, 36)} ({_hoveredWindow.Bounds.Width} × {_hoveredWindow.Bounds.Height})"
                : $"{_hoveredWindow.Bounds.Width} × {_hoveredWindow.Bounds.Height} px";
            ShowSelectionVisual(dipWinRect, label);
        }
        else
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            UpdateDimOverlay(WpfRect.Empty);
        }

        if (_mode != OverlaySelectionMode.Window)
        {
            UpdateMagnifier(pos);
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;

        _isDragging = false;
        Mouse.Capture(null);

        var dipRect = MakeRect(_dragStartDip, e.GetPosition(RootGrid));
        var physRect = DipRectToPhysicalRect(dipRect);

        // Si el usuario solo hizo clic (sin arrastrar) en modo Region y hay una ventana debajo, capturar esa ventana
        if (physRect.Width < 8 && physRect.Height < 8 && _mode == OverlaySelectionMode.Region && _hoveredWindow != null)
        {
            SelectedPhysicalRect = _hoveredWindow.Bounds;
            SelectionConfirmed = true;
            Close();
            return;
        }

        if (physRect.Width >= 8 && physRect.Height >= 8)
        {
            SelectedPhysicalRect = physRect;
            SelectionConfirmed = true;
            Close();
        }
        else
        {
            // Selección demasiado pequeña: restaurar estado para intentar de nuevo
            SelectionRect.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            CrosshairH.Visibility = Visibility.Visible;
            CrosshairV.Visibility = Visibility.Visible;
            UpdateDimOverlay(WpfRect.Empty);
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        CancelSelection();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelSelection();
        }
    }

    private void CancelSelection()
    {
        SelectionConfirmed = false;
        SelectedPhysicalRect = DrawingRect.Empty;
        Close();
    }

    private void ShowSelectionVisual(WpfRect dipRect, string label)
    {
        SelectionRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRect, dipRect.Left);
        Canvas.SetTop(SelectionRect, dipRect.Top);
        SelectionRect.Width = Math.Max(1, dipRect.Width);
        SelectionRect.Height = Math.Max(1, dipRect.Height);

        SizeBadge.Visibility = Visibility.Visible;
        SizeBadgeText.Text = label;

        double badgeTop = dipRect.Top - 28;
        if (badgeTop < 8) badgeTop = dipRect.Bottom + 6;
        double badgeLeft = Math.Clamp(dipRect.Left, 8, Math.Max(8, ActualWidth - 180));
        Canvas.SetLeft(SizeBadge, badgeLeft);
        Canvas.SetTop(SizeBadge, badgeTop);

        UpdateDimOverlay(dipRect);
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

    private void UpdateMagnifier(WpfPoint cursorDip)
    {
        var (sx, sy) = GetDipToPhysicalScale();
        int cx = Math.Clamp((int)Math.Round(cursorDip.X * sx), 0, _frozenScreen.Width - 1);
        int cy = Math.Clamp((int)Math.Round(cursorDip.Y * sy), 0, _frozenScreen.Height - 1);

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
        MagnifierInfoText.Text = $"#{pixelColor.R:X2}{pixelColor.G:X2}{pixelColor.B:X2} ({_virtualBounds.Left + cx},{_virtualBounds.Top + cy})";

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

    private static WpfRect MakeRect(WpfPoint a, WpfPoint b)
    {
        return new WpfRect(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Abs(b.X - a.X),
            Math.Abs(b.Y - a.Y));
    }

    private static string Truncate(string text, int maxLen)
        => text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";
}
