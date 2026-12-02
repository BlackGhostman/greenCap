using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace GreenCap.App.Services;

/// <summary>
/// Reconocimiento óptico de caracteres (OCR) y síntesis de voz (TTS) 100% locales
/// usando las APIs nativas de Windows 10/11 (Windows.Media.Ocr y Windows.Media.SpeechSynthesis).
/// </summary>
public static class OcrSpeechService
{
    public static async Task<string> RecognizeTextAsync(Bitmap sourceBitmap)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null)
        {
            var fallbackLang = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
            if (fallbackLang != null)
                engine = OcrEngine.TryCreateFromLanguage(fallbackLang);
        }

        if (engine == null)
            throw new InvalidOperationException("No hay ningún idioma de OCR instalado en Windows.");

        using var prepared = PrepareForOcr(sourceBitmap);
        using var ms = new MemoryStream();
        prepared.Save(ms, ImageFormat.Png);
        byte[] pngBytes = ms.ToArray();

        using var ras = new InMemoryRandomAccessStream();
        await ras.WriteAsync(pngBytes.AsBuffer());
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);

        var result = await engine.RecognizeAsync(softwareBitmap);
        if (result == null || result.Lines.Count == 0)
            return string.Empty;

        var lines = result.Lines
            .Select(l => l.Text?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t));

        return string.Join(Environment.NewLine, lines);
    }

    public static IReadOnlyList<VoiceInformation> GetAvailableVoices()
    {
        return SpeechSynthesizer.AllVoices
            .OrderByDescending(v => v.Language.StartsWith("es", StringComparison.OrdinalIgnoreCase))
            .ThenBy(v => v.DisplayName)
            .ToList();
    }

    public static async Task<SpeechSynthesisStream> SynthesizeAsync(string text, VoiceInformation? voice = null)
    {
        using var synth = new SpeechSynthesizer();
        if (voice != null)
        {
            synth.Voice = voice;
        }
        else
        {
            var preferred = GetAvailableVoices().FirstOrDefault();
            if (preferred != null)
                synth.Voice = preferred;
        }

        return await synth.SynthesizeTextToStreamAsync(text);
    }

    /// <summary>
    /// Amplía regiones pequeñas (x2) con interpolación bicúbica para mejorar la precisión del OCR en textos pequeños.
    /// </summary>
    private static Bitmap PrepareForOcr(Bitmap source)
    {
        int w = source.Width;
        int h = source.Height;

        bool needsUpscale = (w < 600 || h < 180) && w * 2 <= 4096 && h * 2 <= 4096;
        int targetW = needsUpscale ? w * 2 : w;
        int targetH = needsUpscale ? h * 2 : h;

        var bmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.DrawImage(source, new Rectangle(0, 0, targetW, targetH), new Rectangle(0, 0, w, h), GraphicsUnit.Pixel);
        return bmp;
    }
}
