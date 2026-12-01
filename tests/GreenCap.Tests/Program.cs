using System.Drawing;
using System.Drawing.Imaging;
using GreenCap.Core.History;
using GreenCap.Core.Imaging;
using GreenCap.Core.Models;
using GreenCap.Core.Services;
using GreenCap.Core.Stitching;

int passed = 0;
int failed = 0;

void RunTest(string name, Action test)
{
    try
    {
        test();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"[PASS] {name}");
        Console.ResetColor();
        passed++;
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        Console.ResetColor();
        failed++;
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// Genera una imagen sintética larga con contenido único en cada banda vertical (texto simulado, barras, formas)
Bitmap GenerateRichSyntheticPage(int width, int height)
{
    var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.Clear(Color.FromArgb(255, 248, 250, 252));

    var rng = new Random(42);
    using var font = new Font("Segoe UI", 12, FontStyle.Bold);
    using var textBrush = new SolidBrush(Color.FromArgb(255, 30, 41, 59));

    for (int y = 10; y < height - 20; y += 36)
    {
        var accent = Color.FromArgb(255, rng.Next(40, 220), rng.Next(40, 220), rng.Next(40, 220));
        using var b = new SolidBrush(accent);
        int barW = rng.Next(width / 4, width - 80);
        g.FillRectangle(b, 20, y, barW, 12);
        g.DrawString($"Linea unica #{y / 36} - codigo {rng.Next(1000, 9999)}", font, textBrush, 20, y + 14);
    }

    return bmp;
}

List<ImageBuffer> SliceFrames(
    Bitmap fullPage,
    int viewportHeight,
    double overlapRatio,
    int stickyTop = 0,
    int stickyBottom = 0,
    bool simulateMovingScrollbar = false)
{
    int contentHeight = viewportHeight - stickyTop - stickyBottom;
    int step = Math.Max(1, (int)Math.Round(contentHeight * (1.0 - overlapRatio)));
    int maxScrollY = Math.Max(0, fullPage.Height - stickyTop - stickyBottom - contentHeight);

    var frames = new List<ImageBuffer>();
    int scrollY = 0;
    int frameIndex = 0;

    while (true)
    {
        using var frame = new Bitmap(fullPage.Width, viewportHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frame))
        {
            // Sticky Header desde el inicio de la página
            if (stickyTop > 0)
            {
                g.DrawImage(fullPage,
                    new Rectangle(0, 0, fullPage.Width, stickyTop),
                    new Rectangle(0, 0, fullPage.Width, stickyTop),
                    GraphicsUnit.Pixel);
            }

            // Contenido desplazable
            g.DrawImage(fullPage,
                new Rectangle(0, stickyTop, fullPage.Width, contentHeight),
                new Rectangle(0, stickyTop + scrollY, fullPage.Width, contentHeight),
                GraphicsUnit.Pixel);

            // Sticky Footer desde el final de la página
            if (stickyBottom > 0)
            {
                g.DrawImage(fullPage,
                    new Rectangle(0, viewportHeight - stickyBottom, fullPage.Width, stickyBottom),
                    new Rectangle(0, fullPage.Height - stickyBottom, fullPage.Width, stickyBottom),
                    GraphicsUnit.Pixel);
            }

            // Simular barra de desplazamiento derecha con pulgar móvil
            if (simulateMovingScrollbar)
            {
                using var trackBrush = new SolidBrush(Color.FromArgb(255, 226, 232, 240));
                using var thumbBrush = new SolidBrush(Color.FromArgb(255, 100, 116, 139));
                g.FillRectangle(trackBrush, fullPage.Width - 16, 0, 16, viewportHeight);
                int thumbY = Math.Min(viewportHeight - 50, frameIndex * 30);
                g.FillRectangle(thumbBrush, fullPage.Width - 14, thumbY, 12, 48);
            }
        }

        frames.Add(ImageBuffer.FromBitmap(frame));
        frameIndex++;

        if (scrollY >= maxScrollY) break;
        scrollY = Math.Min(maxScrollY, scrollY + step);
    }

    return frames;
}

double ComputeMeanPixelDifference(Bitmap a, Bitmap b, int excludeRightPx = 0)
{
    Assert(a.Width == b.Width && a.Height == b.Height,
        $"Dimensiones distintas: {a.Width}x{a.Height} vs {b.Width}x{b.Height}");

    var ba = ImageBuffer.FromBitmap(a);
    var bb = ImageBuffer.FromBitmap(b);
    int usableW = a.Width - excludeRightPx;
    long diff = 0;
    long count = 0;

    for (int y = 0; y < a.Height; y++)
    {
        for (int x = 0; x < usableW; x++)
        {
            int idx = (y * a.Width + x) * 4;
            diff += Math.Abs(ba.BgraPixels[idx] - bb.BgraPixels[idx]);
            diff += Math.Abs(ba.BgraPixels[idx + 1] - bb.BgraPixels[idx + 1]);
            diff += Math.Abs(ba.BgraPixels[idx + 2] - bb.BgraPixels[idx + 2]);
            count += 3;
        }
    }

    return (double)diff / count;
}

// --- PRUEBAS ---

foreach (double overlap in new[] { 0.30, 0.50, 0.70 })
{
    RunTest($"Stitching exacto sin sticky (solapamiento {(int)(overlap * 100)}%)", () =>
    {
        using var original = GenerateRichSyntheticPage(420, 1350);
        var frames = SliceFrames(original, viewportHeight: 360, overlapRatio: overlap);

        using var result = ScrollStitcher.Stitch(frames, new StitchOptions
        {
            ExcludeRightPx = 20,
            DetectStickyElements = true
        });

        Assert(result.Image.Height == original.Height,
            $"Altura esperada {original.Height}, obtenida {result.Image.Height}");
        double diff = ComputeMeanPixelDifference(original, result.Image, excludeRightPx: 20);
        Assert(diff == 0.0, $"Diferencia de píxeles esperada 0.0, obtenida {diff:F4}");
    });
}

RunTest("Stitching con Sticky Header (56px), Sticky Footer (36px) y Scrollbar móvil", () =>
{
    using var original = GenerateRichSyntheticPage(460, 1400);
    // Dibujar cabecera fija distintiva y pie fijo distintivo en la imagen original
    using (var g = Graphics.FromImage(original))
    {
        using var headerBg = new SolidBrush(Color.FromArgb(255, 15, 23, 42));
        using var footerBg = new SolidBrush(Color.FromArgb(255, 30, 41, 59));
        using var font = new Font("Segoe UI", 13, FontStyle.Bold);
        g.FillRectangle(headerBg, 0, 0, original.Width, 56);
        g.DrawString("NAVBAR FIJA GREENCAP", font, Brushes.LimeGreen, 18, 16);

        g.FillRectangle(footerBg, 0, original.Height - 36, original.Width, 36);
        g.DrawString("PIE DE PAGINA FIJO", font, Brushes.LightSkyBlue, 18, original.Height - 30);
    }

    var frames = SliceFrames(
        original,
        viewportHeight: 380,
        overlapRatio: 0.45,
        stickyTop: 56,
        stickyBottom: 36,
        simulateMovingScrollbar: true);

    using var result = ScrollStitcher.Stitch(frames, new StitchOptions
    {
        ExcludeRightPx = 24,
        DetectStickyElements = true
    });

    Assert(result.StickyHeaderHeight >= 54 && result.StickyHeaderHeight <= 58,
        $"StickyHeader esperado ~56px, detectado {result.StickyHeaderHeight}px");
    Assert(result.StickyFooterHeight >= 34 && result.StickyFooterHeight <= 38,
        $"StickyFooter esperado ~36px, detectado {result.StickyFooterHeight}px");
    Assert(result.Image.Height == original.Height,
        $"Altura esperada {original.Height}, obtenida {result.Image.Height}");

    double diff = ComputeMeanPixelDifference(original, result.Image, excludeRightPx: 24);
    Assert(diff == 0.0, $"Diferencia de píxeles esperada 0.0, obtenida {diff:F4}");
});

RunTest("Detección de fin de scroll (frames idénticos ignorando scrollbar)", () =>
{
    using var page = GenerateRichSyntheticPage(400, 400);
    using var copy = new Bitmap(page);
    using (var g = Graphics.FromImage(copy))
    {
        // Cambiar solo la franja del scrollbar derecho
        g.FillRectangle(Brushes.Red, 382, 20, 16, 80);
    }

    var bufA = ImageBuffer.FromBitmap(page);
    var bufB = ImageBuffer.FromBitmap(copy);
    Assert(ScrollStitcher.AreFramesIdentical(bufA, bufB, excludeRightPx: 24),
        "Debería detectar frames como idénticos al excluir el scrollbar.");

    using var different = GenerateRichSyntheticPage(400, 400);
    using (var g = Graphics.FromImage(different))
    {
        g.FillRectangle(Brushes.Black, 40, 40, 200, 200);
    }
    var bufC = ImageBuffer.FromBitmap(different);
    Assert(!ScrollStitcher.AreFramesIdentical(bufA, bufC, excludeRightPx: 24),
        "Debería detectar que frames distintos NO son idénticos.");
});

RunTest("Límite de seguridad MaxHeightPx en Stitching", () =>
{
    using var original = GenerateRichSyntheticPage(360, 1600);
    var frames = SliceFrames(original, viewportHeight: 360, overlapRatio: 0.40);

    using var result = ScrollStitcher.Stitch(frames, new StitchOptions
    {
        MaxHeightPx = 800,
        ExcludeRightPx = 20
    });

    Assert(result.ReachedMaxHeight, "Debería marcar ReachedMaxHeight = true.");
    Assert(result.Image.Height <= 800, $"Altura {result.Image.Height} excedió el máximo de 800.");
});

RunTest("Filtros de privacidad (Blur y Pixelate) respetan región objetivo", () =>
{
    using var bmp = new Bitmap(120, 120, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp))
    {
        g.Clear(Color.White);
        // Patrón de alto contraste dentro de la región (20,20,60,60)
        for (int y = 20; y < 80; y += 4)
            for (int x = 20; x < 80; x += 4)
                g.FillRectangle((x + y) % 8 == 0 ? Brushes.Black : Brushes.White, x, y, 4, 4);
    }

    var region = new Rectangle(20, 20, 60, 60);
    using var pixelated = PrivacyFilters.ApplyPixelate(bmp, region, blockSize: 12);
    using var blurred = PrivacyFilters.ApplyBoxBlur(bmp, region, radius: 6, passes: 2);

    // Píxel fuera de la región debe permanecer intacto (blanco puro)
    Assert(pixelated.GetPixel(5, 5).ToArgb() == Color.White.ToArgb(), "Pixelate alteró píxel exterior.");
    Assert(blurred.GetPixel(5, 5).ToArgb() == Color.White.ToArgb(), "Blur alteró píxel exterior.");

    // Píxel dentro de la región debe haber sido promediado (gris intermedio)
    var pCenter = pixelated.GetPixel(40, 40);
    var bCenter = blurred.GetPixel(40, 40);
    Assert(pCenter.R > 20 && pCenter.R < 240, $"Pixelate no promedió la región (R={pCenter.R}).");
    Assert(bCenter.R > 20 && bCenter.R < 240, $"Blur no suavizó la región (R={bCenter.R}).");
});

RunTest("UndoRedoManager (Execute, Undo, Redo y límite de historial)", () =>
{
    var mgr = new UndoRedoManager(maxCapacity: 3);
    int value = 0;

    for (int i = 1; i <= 4; i++)
    {
        int delta = i;
        mgr.Execute(new DelegateCmd(() => value += delta, () => value -= delta));
    }

    Assert(value == 10, $"Valor esperado 10, obtenido {value}");
    Assert(mgr.UndoCount == 3, $"Capacidad máxima de undo debe ser 3, obtenida {mgr.UndoCount}");

    Assert(mgr.Undo() && value == 6, "Primer Undo falló.");
    Assert(mgr.Undo() && value == 3, "Segundo Undo falló.");
    Assert(mgr.Redo() && value == 6, "Redo falló.");

    // Ejecutar nuevo comando limpia pila Redo
    mgr.Execute(new DelegateCmd(() => value += 100, () => value -= 100));
    Assert(!mgr.CanRedo, "Redo debería haberse limpiado tras nuevo comando.");
    Assert(value == 106, $"Valor esperado 106, obtenido {value}");
});

RunTest("SettingsService (guardado, carga y sanitización)", () =>
{
    var tmpPath = Path.Combine(Path.GetTempPath(), $"greencap_test_{Guid.NewGuid():N}.json");
    try
    {
        var svc = new SettingsService(tmpPath);
        var s = new AppSettings
        {
            ScrollDelayMs = 999999, // fuera de rango
            JpegQuality = 5,        // fuera de rango
            FileNamePrefix = "TestCap"
        };
        svc.Save(s);
        var loaded = svc.Load();

        Assert(loaded.ScrollDelayMs == 2000, $"ScrollDelayMs sanitizado esperado 2000, obtenido {loaded.ScrollDelayMs}");
        Assert(loaded.JpegQuality == 30, $"JpegQuality sanitizado esperado 30, obtenido {loaded.JpegQuality}");
        Assert(loaded.FileNamePrefix == "TestCap", "Prefijo no se preservó.");
    }
    finally
    {
        if (File.Exists(tmpPath)) File.Delete(tmpPath);
    }
});

Console.WriteLine();
Console.WriteLine($"Resumen: {passed} pasadas, {failed} fallidas.");
return failed == 0 ? 0 : 1;

file sealed class DelegateCmd(Action exec, Action undo) : IEditorCommand
{
    public string Description => "Test";
    public void Execute() => exec();
    public void Undo() => undo();
}
