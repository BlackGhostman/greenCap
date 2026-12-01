using System.Drawing;
using System.Drawing.Imaging;

namespace GreenCap.Core.Imaging;

/// <summary>
/// Filtros rápidos de privacidad (desenfoque y pixelado) sobre regiones de un Bitmap.
/// </summary>
public static class PrivacyFilters
{
    public static Bitmap ApplyPixelate(Bitmap source, Rectangle region, int blockSize = 10)
    {
        blockSize = Math.Clamp(blockSize, 2, 64);
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        var clipped = Rectangle.Intersect(new Rectangle(0, 0, result.Width, result.Height), region);
        if (clipped.Width <= 0 || clipped.Height <= 0)
            return result;

        var data = result.LockBits(new Rectangle(0, 0, result.Width, result.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* scan0 = (byte*)data.Scan0;
                int stride = data.Stride;

                for (int by = clipped.Top; by < clipped.Bottom; by += blockSize)
                {
                    int endY = Math.Min(by + blockSize, clipped.Bottom);
                    for (int bx = clipped.Left; bx < clipped.Right; bx += blockSize)
                    {
                        int endX = Math.Min(bx + blockSize, clipped.Right);
                        long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                        int count = 0;

                        for (int y = by; y < endY; y++)
                        {
                            byte* row = scan0 + y * stride;
                            for (int x = bx; x < endX; x++)
                            {
                                int idx = x * 4;
                                sumB += row[idx];
                                sumG += row[idx + 1];
                                sumR += row[idx + 2];
                                sumA += row[idx + 3];
                                count++;
                            }
                        }

                        byte avgB = (byte)(sumB / count);
                        byte avgG = (byte)(sumG / count);
                        byte avgR = (byte)(sumR / count);
                        byte avgA = (byte)(sumA / count);

                        for (int y = by; y < endY; y++)
                        {
                            byte* row = scan0 + y * stride;
                            for (int x = bx; x < endX; x++)
                            {
                                int idx = x * 4;
                                row[idx] = avgB;
                                row[idx + 1] = avgG;
                                row[idx + 2] = avgR;
                                row[idx + 3] = avgA;
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            result.UnlockBits(data);
        }

        return result;
    }

    public static Bitmap ApplyBoxBlur(Bitmap source, Rectangle region, int radius = 8, int passes = 2)
    {
        radius = Math.Clamp(radius, 1, 32);
        passes = Math.Clamp(passes, 1, 3);

        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        var clipped = Rectangle.Intersect(new Rectangle(0, 0, result.Width, result.Height), region);
        if (clipped.Width <= 1 || clipped.Height <= 1)
            return result;

        int w = clipped.Width;
        int h = clipped.Height;
        var bufA = new byte[w * h * 4];
        var bufB = new byte[w * h * 4];

        var data = result.LockBits(clipped, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* scan0 = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), bufA, y * w * 4, w * 4);
                }

                for (int p = 0; p < passes; p++)
                {
                    // Pasada horizontal (bufA -> bufB)
                    for (int y = 0; y < h; y++)
                    {
                        int rowOffset = y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            int x0 = Math.Max(0, x - radius);
                            int x1 = Math.Min(w - 1, x + radius);
                            int count = x1 - x0 + 1;
                            int sb = 0, sg = 0, sr = 0, sa = 0;

                            for (int kx = x0; kx <= x1; kx++)
                            {
                                int idx = rowOffset + kx * 4;
                                sb += bufA[idx];
                                sg += bufA[idx + 1];
                                sr += bufA[idx + 2];
                                sa += bufA[idx + 3];
                            }

                            int dst = rowOffset + x * 4;
                            bufB[dst] = (byte)(sb / count);
                            bufB[dst + 1] = (byte)(sg / count);
                            bufB[dst + 2] = (byte)(sr / count);
                            bufB[dst + 3] = (byte)(sa / count);
                        }
                    }

                    // Pasada vertical (bufB -> bufA)
                    for (int y = 0; y < h; y++)
                    {
                        int y0 = Math.Max(0, y - radius);
                        int y1 = Math.Min(h - 1, y + radius);
                        int count = y1 - y0 + 1;

                        for (int x = 0; x < w; x++)
                        {
                            int sb = 0, sg = 0, sr = 0, sa = 0;
                            for (int ky = y0; ky <= y1; ky++)
                            {
                                int idx = (ky * w + x) * 4;
                                sb += bufB[idx];
                                sg += bufB[idx + 1];
                                sr += bufB[idx + 2];
                                sa += bufB[idx + 3];
                            }

                            int dst = (y * w + x) * 4;
                            bufA[dst] = (byte)(sb / count);
                            bufA[dst + 1] = (byte)(sg / count);
                            bufA[dst + 2] = (byte)(sr / count);
                            bufA[dst + 3] = (byte)(sa / count);
                        }
                    }
                }

                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(bufA, y * w * 4, IntPtr.Add(data.Scan0, y * stride), w * 4);
                }
            }
        }
        finally
        {
            result.UnlockBits(data);
        }

        return result;
    }
}
