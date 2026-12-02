using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using GreenCap.App.Native;
using GreenCap.Core.Models;

namespace GreenCap.App.Services;

public sealed record DetectedWindowInfo(IntPtr Handle, string Title, Rectangle Bounds);
public sealed record MonitorDisplayInfo(Rectangle PhysicalBounds, uint DpiX, uint DpiY);

/// <summary>
/// Captura de pantalla multi-monitor en coordenadas físicas reales, detección de ventanas DWM,
/// guardado en PNG/JPG/BMP y utilidades de portapapeles.
/// </summary>
public static class ScreenCaptureService
{
    public static Rectangle GetVirtualScreenBounds()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    public static List<MonitorDisplayInfo> GetMonitors()
    {
        var monitors = new List<MonitorDisplayInfo>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref NativeMethods.RECT rect, IntPtr _) =>
        {
            var bounds = rect.ToRectangle();
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                uint dpiX = 96;
                uint dpiY = 96;
                try
                {
                    if (NativeMethods.GetDpiForMonitor(hMon, 0, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                    {
                        dpiX = dx;
                        dpiY = dy;
                    }
                }
                catch
                {
                    // Fallback a 96 DPI si shcore no está disponible
                }

                monitors.Add(new MonitorDisplayInfo(bounds, dpiX, dpiY));
            }
            return true;
        }, IntPtr.Zero);

        if (monitors.Count == 0)
        {
            monitors.Add(new MonitorDisplayInfo(GetVirtualScreenBounds(), 96, 96));
        }

        return monitors;
    }

    public static Bitmap CaptureVirtualScreen()
    {
        var bounds = GetVirtualScreenBounds();
        return CaptureRegion(bounds);
    }

    public static Bitmap CaptureRegion(Rectangle physicalRect)
    {
        int w = Math.Max(1, physicalRect.Width);
        int h = Math.Max(1, physicalRect.Height);

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(physicalRect.Left, physicalRect.Top, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    public static List<DetectedWindowInfo> EnumerateVisibleWindows(IntPtr? excludeHandle = null)
    {
        var result = new List<DetectedWindowInfo>();
        var virtualBounds = GetVirtualScreenBounds();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (excludeHandle.HasValue && hwnd == excludeHandle.Value)
                return true;

            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                return true;

            if (NativeMethods.IsWindowCloaked(hwnd))
                return true;

            if (!NativeMethods.TryGetExtendedWindowBounds(hwnd, out var rect))
                return true;

            var clipped = Rectangle.Intersect(virtualBounds, rect);
            if (clipped.Width < 30 || clipped.Height < 30)
                return true;

            var sb = new StringBuilder(256);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title))
                return true;

            // Ignorar la ventana del escritorio "Program Manager"
            if (title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase))
                return true;

            result.Add(new DetectedWindowInfo(hwnd, title, clipped));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        var hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            NativeMethods.DeleteObject(hBitmap);
        }
    }

    public static Bitmap FromBitmapSource(BitmapSource source)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(ms);
        ms.Position = 0;
        using var temp = new Bitmap(ms);
        return new Bitmap(temp);
    }

    public static void CopyToClipboard(Bitmap bitmap)
    {
        var source = ToBitmapSource(bitmap);
        CopyToClipboard(source);
    }

    public static void CopyToClipboard(BitmapSource source)
    {
        // Reintento breve por si otra app bloquea el portapapeles de Windows momentáneamente
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetImage(source);
                return;
            }
            catch
            {
                Thread.Sleep(35);
            }
        }
    }

    public static void SaveBitmap(Bitmap bitmap, string filePath, SaveImageFormat format, int jpegQuality = 92)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        switch (format)
        {
            case SaveImageFormat.Jpg:
                SaveJpeg(bitmap, filePath, jpegQuality);
                break;
            case SaveImageFormat.Bmp:
                bitmap.Save(filePath, ImageFormat.Bmp);
                break;
            default:
                bitmap.Save(filePath, ImageFormat.Png);
                break;
        }
    }

    public static void SaveBitmapSource(BitmapSource source, string filePath, SaveImageFormat format, int jpegQuality = 92)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        BitmapEncoder encoder = format switch
        {
            SaveImageFormat.Jpg => new JpegBitmapEncoder { QualityLevel = Math.Clamp(jpegQuality, 30, 100) },
            SaveImageFormat.Bmp => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };

        encoder.Frames.Add(BitmapFrame.Create(source));
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);
    }

    private static void SaveJpeg(Bitmap bitmap, string filePath, int quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

        if (codec == null)
        {
            bitmap.Save(filePath, ImageFormat.Jpeg);
            return;
        }

        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Math.Clamp(quality, 30, 100));
        bitmap.Save(filePath, codec, ep);
    }
}
