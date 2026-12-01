using System.Drawing;
using System.Windows;
using System.Windows.Input;
using GreenCap.App.Services;

namespace GreenCap.App.Windows;

public enum QuickMenuChoice
{
    Discard,
    OpenEditor,
    CopyToClipboard,
    SaveQuick,
    SaveAs
}

public partial class QuickPostCaptureWindow : Window
{
    public QuickMenuChoice Choice { get; private set; } = QuickMenuChoice.Discard;

    public QuickPostCaptureWindow(Bitmap captured, string? subtitle = null)
    {
        InitializeComponent();

        PreviewImage.Source = ScreenCaptureService.ToBitmapSource(captured);
        InfoText.Text = string.IsNullOrWhiteSpace(subtitle)
            ? $"{captured.Width} × {captured.Height} px"
            : $"{captured.Width} × {captured.Height} px · {subtitle}";

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Posicionar cerca del cursor dentro del área de trabajo del monitor actual
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double targetLeft = cursor.X / dpiX + 12;
        double targetTop = cursor.Y / dpiY + 12;

        double workRight = screen.Right / dpiX;
        double workBottom = screen.Bottom / dpiY;
        double workLeft = screen.Left / dpiX;
        double workTop = screen.Top / dpiY;

        if (targetLeft + ActualWidth > workRight - 8)
            targetLeft = workRight - ActualWidth - 8;
        if (targetTop + ActualHeight > workBottom - 8)
            targetTop = workBottom - ActualHeight - 8;

        Left = Math.Max(workLeft + 8, targetLeft);
        Top = Math.Max(workTop + 8, targetTop);

        Activate();
        Focus();
    }

    private void OpenEditor_Click(object sender, RoutedEventArgs e) => Finish(QuickMenuChoice.OpenEditor);
    private void Copy_Click(object sender, RoutedEventArgs e) => Finish(QuickMenuChoice.CopyToClipboard);
    private void SaveQuick_Click(object sender, RoutedEventArgs e) => Finish(QuickMenuChoice.SaveQuick);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => Finish(QuickMenuChoice.SaveAs);
    private void Discard_Click(object sender, RoutedEventArgs e) => Finish(QuickMenuChoice.Discard);

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
            case Key.E:
                Finish(QuickMenuChoice.OpenEditor);
                break;
            case Key.C:
                Finish(QuickMenuChoice.CopyToClipboard);
                break;
            case Key.S:
                Finish(QuickMenuChoice.SaveQuick);
                break;
            case Key.A:
                Finish(QuickMenuChoice.SaveAs);
                break;
            case Key.Escape:
                Finish(QuickMenuChoice.Discard);
                break;
        }
    }

    private void Finish(QuickMenuChoice choice)
    {
        Choice = choice;
        Close();
    }
}
