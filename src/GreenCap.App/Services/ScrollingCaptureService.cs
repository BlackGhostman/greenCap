using System.Drawing;
using GreenCap.App.Native;
using GreenCap.App.Windows;
using GreenCap.Core.Imaging;
using GreenCap.Core.Models;
using GreenCap.Core.Stitching;

namespace GreenCap.App.Services;

/// <summary>
/// Controlador en vivo de Captura con Scroll: desplaza mediante SendInput, detecta el final o cancelación con Esc
/// y ensambla todos los frames mediante ScrollStitcher.
/// </summary>
public static class ScrollingCaptureService
{
    public static async Task<StitchResult?> CaptureAsync(Rectangle physicalRegion, AppSettings settings)
    {
        if (physicalRegion.Width < 16 || physicalRegion.Height < 16)
            return null;

        using var cts = new CancellationTokenSource();
        var statusWindow = new ScrollStatusWindow();
        statusWindow.StopRequested += (_, _) => cts.Cancel();
        statusWindow.Show();

        NativeMethods.GetCursorPos(out var originalCursor);

        try
        {
            // Breve pausa para asegurar que el overlay de selección desapareció del compositor DWM
            await Task.Delay(150);

            // Posicionar el cursor dentro del área desplazable (evitando la barra de scroll derecha)
            int cursorX = physicalRegion.Left + Math.Max(8, (physicalRegion.Width - Math.Min(40, physicalRegion.Width / 4)) / 2);
            int cursorY = physicalRegion.Top + physicalRegion.Height / 2;
            NativeMethods.SetCursorPos(cursorX, cursorY);

            var frames = new List<ImageBuffer>();
            int unchangedStreak = 0;

            await Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested && frames.Count < settings.MaxScrollFrames)
                {
                    if (IsEscapePressed())
                    {
                        cts.Cancel();
                        break;
                    }

                    using var frameBmp = ScreenCaptureService.CaptureRegion(physicalRegion);
                    var buffer = ImageBuffer.FromBitmap(frameBmp);

                    if (frames.Count > 0)
                    {
                        bool identical = ScrollStitcher.AreFramesIdentical(
                            frames[^1],
                            buffer,
                            settings.ScrollbarExcludeWidthPx,
                            meanDiffThreshold: 0.9);

                        if (identical)
                        {
                            unchangedStreak++;
                            if (unchangedStreak >= 2)
                                break;
                        }
                        else
                        {
                            unchangedStreak = 0;
                            frames.Add(buffer);
                            statusWindow.UpdateProgress(frames.Count);
                        }
                    }
                    else
                    {
                        frames.Add(buffer);
                        statusWindow.UpdateProgress(frames.Count);
                    }

                    if (frames.Count >= settings.MaxScrollFrames)
                        break;

                    // Mantener cursor dentro de la región por si el usuario lo movió levemente
                    NativeMethods.SetCursorPos(cursorX, cursorY);

                    // Enviar scroll hacia abajo controlado
                    int wheelDelta = -NativeMethods.WHEEL_DELTA * Math.Clamp(settings.ScrollWheelNotches, 1, 20);
                    NativeMethods.SendMouseWheel(wheelDelta);

                    // Esperar renderizado (smooth scrolling / lazy load) chequeando Esc con alta frecuencia
                    int waited = 0;
                    const int sliceMs = 30;
                    while (waited < settings.ScrollDelayMs)
                    {
                        if (cts.IsCancellationRequested || IsEscapePressed())
                        {
                            cts.Cancel();
                            break;
                        }
                        int step = Math.Min(sliceMs, settings.ScrollDelayMs - waited);
                        await Task.Delay(step);
                        waited += step;
                    }
                }
            });

            if (frames.Count == 0)
                return null;

            statusWindow.SetStitchingState();

            var options = new StitchOptions
            {
                ExcludeRightPx = settings.ScrollbarExcludeWidthPx,
                MaxHeightPx = settings.MaxScrollHeightPx,
                DetectStickyElements = settings.DetectStickyElements
            };

            return await Task.Run(() => ScrollStitcher.Stitch(frames, options));
        }
        finally
        {
            NativeMethods.SetCursorPos(originalCursor.X, originalCursor.Y);
            statusWindow.Close();
        }
    }

    private static bool IsEscapePressed()
    {
        return (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
    }
}
