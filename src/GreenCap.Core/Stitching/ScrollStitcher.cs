using System.Drawing;
using GreenCap.Core.Imaging;

namespace GreenCap.Core.Stitching;

public sealed class StitchOptions
{
    public int ExcludeRightPx { get; set; } = 24;
    public int MaxHeightPx { get; set; } = 30000;
    public bool DetectStickyElements { get; set; } = true;
    public double IdenticalFrameThreshold { get; set; } = 0.8;
    public double LowConfidenceThreshold { get; set; } = 12.0;
}

public sealed record OverlapMatch(
    int NewContentRows,
    int OverlapRows,
    double MeanAbsoluteDiff,
    bool IsLowConfidence);

public sealed class StitchResult : IDisposable
{
    public Bitmap Image { get; }
    public int FrameCount { get; }
    public int StickyHeaderHeight { get; }
    public int StickyFooterHeight { get; }
    public IReadOnlyList<string> Warnings { get; }
    public bool ReachedMaxHeight { get; }

    public StitchResult(
        Bitmap image,
        int frameCount,
        int stickyHeaderHeight,
        int stickyFooterHeight,
        IReadOnlyList<string> warnings,
        bool reachedMaxHeight)
    {
        Image = image;
        FrameCount = frameCount;
        StickyHeaderHeight = stickyHeaderHeight;
        StickyFooterHeight = stickyFooterHeight;
        Warnings = warnings;
        ReachedMaxHeight = reachedMaxHeight;
    }

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// Motor de cosido vertical (Image Stitching) para capturas con scroll.
/// Soporta exclusión de scrollbar, detección de sticky headers/footers y emparejamiento robusto SAD.
/// </summary>
public static class ScrollStitcher
{
    /// <summary>
    /// Determina si dos frames son visualmente equivalentes (excluyendo el scrollbar derecho).
    /// </summary>
    public static bool AreFramesIdentical(
        ImageBuffer a,
        ImageBuffer b,
        int excludeRightPx = 24,
        double meanDiffThreshold = 0.8)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            return false;

        int usableWidth = GetUsableWidth(a.Width, excludeRightPx);
        var lumaA = a.Luma;
        var lumaB = b.Luma;
        int stride = a.Width;

        long totalDiff = 0;
        long samples = 0;

        // Muestreo denso cada 2 filas/columnas para máxima velocidad
        for (int y = 0; y < a.Height; y += 2)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < usableWidth; x += 2)
            {
                totalDiff += Math.Abs(lumaA[rowOffset + x] - lumaB[rowOffset + x]);
                samples++;
            }
        }

        if (samples == 0) return true;
        double meanDiff = (double)totalDiff / samples;
        return meanDiff <= meanDiffThreshold;
    }

    /// <summary>
    /// Detecta franjas fijas (sticky header superior y sticky footer inferior) comparando frames consecutivos.
    /// </summary>
    public static (int StickyTop, int StickyBottom) DetectStickyRegions(
        IReadOnlyList<ImageBuffer> frames,
        int excludeRightPx = 24)
    {
        if (frames.Count < 2)
            return (0, 0);

        int width = frames[0].Width;
        int height = frames[0].Height;
        int usableWidth = GetUsableWidth(width, excludeRightPx);

        // No permitir que los sticky superen el 35% de la altura cada uno
        int maxStickyTop = (int)(height * 0.35);
        int maxStickyBottom = (int)(height * 0.30);

        // Comparamos frame 0 con frame 1 (y con frame 2 si existe, para evitar falsos positivos por fondos planos)
        int compareCount = Math.Min(frames.Count - 1, 2);

        int stickyTop = 0;
        for (int y = 0; y < maxStickyTop; y++)
        {
            bool rowFixed = true;
            for (int f = 0; f < compareCount; f++)
            {
                if (!AreRowsEqual(frames[0], frames[f + 1], y, usableWidth))
                {
                    rowFixed = false;
                    break;
                }
            }

            if (rowFixed)
                stickyTop++;
            else
                break;
        }

        int stickyBottom = 0;
        for (int offset = 0; offset < maxStickyBottom; offset++)
        {
            int y = height - 1 - offset;
            if (y <= stickyTop + 20) break;

            bool rowFixed = true;
            for (int f = 0; f < compareCount; f++)
            {
                if (!AreRowsEqual(frames[0], frames[f + 1], y, usableWidth))
                {
                    rowFixed = false;
                    break;
                }
            }

            if (rowFixed)
                stickyBottom++;
            else
                break;
        }

        // Si toda la parte detectada es prácticamente un color uniforme (ej. margen blanco),
        // reducir para no recortar contenido vacío innecesariamente, pero mantener headers con contenido real.
        if (stickyTop > 0 && IsUniformBand(frames[0], 0, stickyTop, usableWidth))
            stickyTop = 0;

        if (stickyBottom > 0 && IsUniformBand(frames[0], height - stickyBottom, stickyBottom, usableWidth))
            stickyBottom = 0;

        return (stickyTop, stickyBottom);
    }

    /// <summary>
    /// Encuentra el solapamiento vertical entre dos frames consecutivos dentro de la región útil (sin sticky).
    /// </summary>
    public static OverlapMatch FindVerticalOverlap(
        ImageBuffer prev,
        ImageBuffer next,
        int stickyTop,
        int stickyBottom,
        int excludeRightPx = 24,
        double lowConfidenceThreshold = 12.0)
    {
        int width = prev.Width;
        int height = prev.Height;
        int usableWidth = GetUsableWidth(width, excludeRightPx);

        int contentTop = stickyTop;
        int contentBottom = height - stickyBottom; // exclusivo
        int contentHeight = contentBottom - contentTop;

        if (contentHeight <= 16)
            return new OverlapMatch(contentHeight, 0, 255.0, true);

        // Elegir una plantilla (banda) dentro de la mitad inferior del contenido útil de 'prev'
        // que tenga suficiente detalle/varianza (evita emparejar bandas completamente blancas).
        int bandHeight = Math.Clamp(contentHeight / 5, 16, 64);
        int templateStart = SelectInformativeBand(prev, contentTop, contentBottom, bandHeight, usableWidth);

        var lumaPrev = prev.Luma;
        var lumaNext = next.Luma;

        // Cuando se hace scroll hacia abajo, la banda que estaba en 'templateStart' en prev
        // aparece más arriba (en una posición y <= templateStart) en next.
        // El desplazamiento vertical hacia abajo es dy = templateStart - yNext >= 0.
        int minNextY = contentTop;
        int maxNextY = templateStart;

        int bestY = -1;
        double bestMad = double.MaxValue;

        // Paso 1: búsqueda gruesa (cada 2 filas, paso horizontal 4)
        var candidates = new List<(int Y, double Mad)>();
        for (int yNext = minNextY; yNext <= maxNextY; yNext += 2)
        {
            double mad = ComputeBandMad(lumaPrev, lumaNext, width, usableWidth, templateStart, yNext, bandHeight, stepX: 4, stepY: 2);
            if (mad < bestMad)
            {
                bestMad = mad;
                bestY = yNext;
            }
            if (mad < lowConfidenceThreshold * 2.5)
            {
                candidates.Add((yNext, mad));
            }
        }

        // Paso 2: refinamiento fino alrededor de los mejores candidatos (incluyendo vecinos +-2 filas)
        candidates.Sort((a, b) => a.Mad.CompareTo(b.Mad));
        var refineSet = new HashSet<int>();
        if (bestY >= 0)
        {
            for (int d = -2; d <= 2; d++)
                if (bestY + d >= minNextY && bestY + d <= maxNextY)
                    refineSet.Add(bestY + d);
        }

        for (int i = 0; i < Math.Min(candidates.Count, 8); i++)
        {
            int cy = candidates[i].Y;
            for (int d = -2; d <= 2; d++)
                if (cy + d >= minNextY && cy + d <= maxNextY)
                    refineSet.Add(cy + d);
        }

        int refinedBestY = bestY;
        double refinedBestScore = double.MaxValue;

        foreach (int yNext in refineSet)
        {
            int dy = templateStart - yNext;
            // Verificar no solo la banda sino todo el solapamiento completo resultante (submuestreado)
            // para evitar falsos positivos en patrones repetitivos (listas, tablas, código).
            int overlapRows = contentHeight - dy;
            if (overlapRows < Math.Min(12, contentHeight / 4))
                continue;

            double bandMad = ComputeBandMad(lumaPrev, lumaNext, width, usableWidth, templateStart, yNext, bandHeight, stepX: 2, stepY: 1);
            double fullOverlapMad = ComputeBandMad(
                lumaPrev,
                lumaNext,
                width,
                usableWidth,
                contentTop + dy,
                contentTop,
                overlapRows,
                stepX: 4,
                stepY: Math.Max(1, overlapRows / 48));

            // Combinamos coincidencia de la banda + coincidencia del solapamiento total
            double combined = bandMad * 0.4 + fullOverlapMad * 0.6;
            if (combined < refinedBestScore)
            {
                refinedBestScore = combined;
                refinedBestY = yNext;
            }
        }

        if (refinedBestY < 0)
        {
            return new OverlapMatch(contentHeight, 0, 255.0, true);
        }

        int finalDy = templateStart - refinedBestY;
        int finalOverlap = contentHeight - finalDy;
        bool lowConfidence = refinedBestScore > lowConfidenceThreshold;

        return new OverlapMatch(finalDy, finalOverlap, refinedBestScore, lowConfidence);
    }

    /// <summary>
    /// Ensambla una secuencia de frames capturados durante el scroll en una única imagen continua.
    /// </summary>
    public static StitchResult Stitch(IReadOnlyList<ImageBuffer> frames, StitchOptions? options = null)
    {
        if (frames == null || frames.Count == 0)
            throw new ArgumentException("Se requiere al menos un frame para realizar el stitching.", nameof(frames));

        options ??= new StitchOptions();
        var warnings = new List<string>();

        if (frames.Count == 1)
        {
            return new StitchResult(frames[0].ToBitmap(), 1, 0, 0, warnings, false);
        }

        int width = frames[0].Width;
        int height = frames[0].Height;

        // Validar dimensiones uniformes
        for (int i = 1; i < frames.Count; i++)
        {
            if (frames[i].Width != width || frames[i].Height != height)
                throw new InvalidOperationException("Todos los frames deben tener las mismas dimensiones.");
        }

        // Filtrar frames duplicados consecutivos al final o intermedios
        var uniqueFrames = new List<ImageBuffer> { frames[0] };
        for (int i = 1; i < frames.Count; i++)
        {
            if (!AreFramesIdentical(uniqueFrames[^1], frames[i], options.ExcludeRightPx, options.IdenticalFrameThreshold))
            {
                uniqueFrames.Add(frames[i]);
            }
        }

        if (uniqueFrames.Count == 1)
        {
            return new StitchResult(uniqueFrames[0].ToBitmap(), 1, 0, 0, warnings, false);
        }

        int stickyTop = 0;
        int stickyBottom = 0;
        if (options.DetectStickyElements)
        {
            (stickyTop, stickyBottom) = DetectStickyRegions(uniqueFrames, options.ExcludeRightPx);
        }

        int contentTop = stickyTop;
        int contentBottom = height - stickyBottom;
        int contentHeight = contentBottom - contentTop;

        // Plan de bloques a copiar: (FrameIndex, SourceY, RowCount)
        var slices = new List<(int FrameIndex, int SourceY, int RowCount)>();

        // Del primer frame conservamos header + contenido útil (el footer irá al final)
        slices.Add((0, 0, contentBottom));
        int totalHeight = contentBottom;
        bool reachedMax = false;

        for (int i = 1; i < uniqueFrames.Count; i++)
        {
            var match = FindVerticalOverlap(
                uniqueFrames[i - 1],
                uniqueFrames[i],
                stickyTop,
                stickyBottom,
                options.ExcludeRightPx,
                options.LowConfidenceThreshold);

            int newRows = match.NewContentRows;

            if (match.IsLowConfidence)
            {
                warnings.Add($"Baja confianza de alineación en frame {i + 1} (MAD={match.MeanAbsoluteDiff:F1}).");
                // Fallback conservador: si no hubo coincidencia razonable, evitar añadir 0 filas o duplicar todo
                if (newRows <= 0)
                    newRows = Math.Max(1, contentHeight / 2);
            }

            if (newRows <= 0)
                continue;

            int sourceY = contentBottom - newRows;
            if (sourceY < contentTop)
            {
                newRows = contentHeight;
                sourceY = contentTop;
            }

            if (totalHeight + newRows + stickyBottom > options.MaxHeightPx)
            {
                int allowed = Math.Max(0, options.MaxHeightPx - totalHeight - stickyBottom);
                if (allowed > 0)
                {
                    slices.Add((i, sourceY, allowed));
                    totalHeight += allowed;
                }
                reachedMax = true;
                warnings.Add($"Se alcanzó el límite máximo de altura ({options.MaxHeightPx} px).");
                break;
            }

            slices.Add((i, sourceY, newRows));
            totalHeight += newRows;
        }

        // Añadir el sticky footer del último frame capturado
        if (stickyBottom > 0)
        {
            slices.Add((uniqueFrames.Count - 1, contentBottom, stickyBottom));
            totalHeight += stickyBottom;
        }

        // Ensamblar buffer final BGRA32
        int rowBytes = width * 4;
        var outputPixels = new byte[totalHeight * rowBytes];
        int destRow = 0;

        foreach (var (frameIdx, srcY, rowCount) in slices)
        {
            var srcPixels = uniqueFrames[frameIdx].BgraPixels;
            int srcOffset = srcY * rowBytes;
            int dstOffset = destRow * rowBytes;
            int copyBytes = rowCount * rowBytes;
            Buffer.BlockCopy(srcPixels, srcOffset, outputPixels, dstOffset, copyBytes);
            destRow += rowCount;
        }

        var stitchedBuffer = new ImageBuffer(width, totalHeight, outputPixels);
        return new StitchResult(
            stitchedBuffer.ToBitmap(),
            uniqueFrames.Count,
            stickyTop,
            stickyBottom,
            warnings,
            reachedMax);
    }

    private static int GetUsableWidth(int width, int excludeRightPx)
    {
        int usable = width - excludeRightPx;
        return usable >= 32 ? usable : width;
    }

    private static bool AreRowsEqual(ImageBuffer a, ImageBuffer b, int y, int usableWidth)
    {
        var la = a.Luma;
        var lb = b.Luma;
        int offset = y * a.Width;
        int diffSum = 0;
        int samples = 0;

        for (int x = 0; x < usableWidth; x += 2)
        {
            int d = Math.Abs(la[offset + x] - lb[offset + x]);
            if (d > 6) return false;
            diffSum += d;
            samples++;
        }

        return samples > 0 && ((double)diffSum / samples) <= 1.2;
    }

    private static bool IsUniformBand(ImageBuffer buffer, int startY, int height, int usableWidth)
    {
        if (height <= 0) return true;
        var luma = buffer.Luma;
        int stride = buffer.Width;
        byte first = luma[startY * stride];
        int maxDelta = 0;

        for (int y = startY; y < startY + height; y += 2)
        {
            int row = y * stride;
            for (int x = 0; x < usableWidth; x += 4)
            {
                int d = Math.Abs(luma[row + x] - first);
                if (d > maxDelta) maxDelta = d;
                if (maxDelta > 10) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Selecciona una banda en la mitad inferior de 'prev' con la mayor riqueza de bordes/detalle
    /// para garantizar un emparejamiento inequívoco.
    /// </summary>
    private static int SelectInformativeBand(
        ImageBuffer buffer,
        int contentTop,
        int contentBottom,
        int bandHeight,
        int usableWidth)
    {
        int contentHeight = contentBottom - contentTop;
        int preferredStart = Math.Max(contentTop, contentBottom - bandHeight - Math.Min(16, contentHeight / 12));
        int earliestStart = contentTop + contentHeight / 3;
        if (earliestStart > preferredStart)
            return preferredStart;

        int bestStart = preferredStart;
        long bestEnergy = -1;
        var luma = buffer.Luma;
        int stride = buffer.Width;

        // Evaluar candidatas desde abajo hacia arriba (preferimos bandas cercanas al borde inferior
        // para soportar desplazamientos grandes de scroll)
        int step = Math.Max(8, bandHeight / 2);
        for (int startY = preferredStart; startY >= earliestStart; startY -= step)
        {
            long energy = ComputeBandEnergy(luma, stride, usableWidth, startY, bandHeight);
            // Si la banda inferior ya tiene muy buen detalle, usarla directamente para maximizar rango de desplazamiento
            if (startY == preferredStart && energy > usableWidth * bandHeight * 2)
                return preferredStart;

            if (energy > bestEnergy)
            {
                bestEnergy = energy;
                bestStart = startY;
            }
        }

        return bestStart;
    }

    private static long ComputeBandEnergy(byte[] luma, int stride, int usableWidth, int startY, int bandHeight)
    {
        long energy = 0;
        for (int y = startY; y < startY + bandHeight - 1; y += 2)
        {
            int r0 = y * stride;
            int r1 = (y + 1) * stride;
            for (int x = 0; x < usableWidth - 2; x += 4)
            {
                energy += Math.Abs(luma[r0 + x] - luma[r0 + x + 2]);
                energy += Math.Abs(luma[r0 + x] - luma[r1 + x]);
            }
        }
        return energy;
    }

    private static double ComputeBandMad(
        byte[] lumaPrev,
        byte[] lumaNext,
        int stride,
        int usableWidth,
        int startYPrev,
        int startYNext,
        int bandHeight,
        int stepX,
        int stepY)
    {
        long totalDiff = 0;
        long samples = 0;

        for (int dy = 0; dy < bandHeight; dy += stepY)
        {
            int rowPrev = (startYPrev + dy) * stride;
            int rowNext = (startYNext + dy) * stride;
            for (int x = 0; x < usableWidth; x += stepX)
            {
                totalDiff += Math.Abs(lumaPrev[rowPrev + x] - lumaNext[rowNext + x]);
                samples++;
            }
        }

        return samples == 0 ? 255.0 : (double)totalDiff / samples;
    }
}
