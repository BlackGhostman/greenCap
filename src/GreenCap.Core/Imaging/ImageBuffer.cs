using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GreenCap.Core.Imaging;

/// <summary>
/// Buffer rápido de píxeles BGRA32 en memoria con luminancia precalculada para algoritmos de stitching.
/// </summary>
public sealed class ImageBuffer
{
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public byte[] BgraPixels { get; }

    private byte[]? _luma;

    public ImageBuffer(int width, int height, byte[] bgraPixels)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Las dimensiones deben ser positivas.");
        if (bgraPixels.Length != width * height * 4)
            throw new ArgumentException("El tamaño del buffer BGRA no coincide con las dimensiones.", nameof(bgraPixels));

        Width = width;
        Height = height;
        BgraPixels = bgraPixels;
    }

    /// <summary>
    /// Mapa de luminancia (1 byte por píxel) calculado bajo demanda.
    /// </summary>
    public byte[] Luma
    {
        get
        {
            if (_luma != null) return _luma;
            var luma = new byte[Width * Height];
            var src = BgraPixels;
            for (int i = 0, p = 0; i < luma.Length; i++, p += 4)
            {
                // Rec.601 aproximado rápido con enteros: (29*B + 150*G + 77*R) >> 8
                luma[i] = (byte)((29 * src[p] + 150 * src[p + 1] + 77 * src[p + 2]) >> 8);
            }
            _luma = luma;
            return luma;
        }
    }

    public static ImageBuffer FromBitmap(Bitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        var pixels = new byte[w * h * 4];

        var rect = new Rectangle(0, 0, w, h);
        BitmapData? data = null;
        Bitmap? converted = null;
        try
        {
            Bitmap target = bitmap;
            if (bitmap.PixelFormat != PixelFormat.Format32bppArgb &&
                bitmap.PixelFormat != PixelFormat.Format32bppPArgb &&
                bitmap.PixelFormat != PixelFormat.Format32bppRgb)
            {
                converted = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(converted);
                g.DrawImage(bitmap, 0, 0, w, h);
                target = converted;
            }

            data = target.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int rowBytes = w * 4;
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            }
            else
            {
                for (int y = 0; y < h; y++)
                {
                    IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(rowPtr, pixels, y * rowBytes, rowBytes);
                }
            }
        }
        finally
        {
            if (data != null)
                (converted ?? bitmap).UnlockBits(data);
            converted?.Dispose();
        }

        return new ImageBuffer(w, h, pixels);
    }

    public Bitmap ToBitmap()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, Width, Height);
        var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = Width * 4;
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(BgraPixels, 0, data.Scan0, BgraPixels.Length);
            }
            else
            {
                for (int y = 0; y < Height; y++)
                {
                    IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(BgraPixels, y * rowBytes, rowPtr, rowBytes);
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }
}
