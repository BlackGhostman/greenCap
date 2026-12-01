using System.Windows;
using System.Windows.Interop;
using GreenCap.App.Native;

namespace GreenCap.App.Windows;

public partial class ScrollStatusWindow : Window
{
    public event EventHandler? StopRequested;

    public ScrollStatusWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Excluir esta ventana flotante de cualquier captura de pantalla (Windows 10 2004+ / Windows 11)
        NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - ActualWidth) / 2.0;
        Top = workArea.Top + 16;
    }

    public void UpdateProgress(int frameCount, string? message = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StatusDetail.Text = message ?? $"Frames capturados: {frameCount} · Presiona Esc para detener";
        });
    }

    public void SetStitchingState()
    {
        Dispatcher.BeginInvoke(() =>
        {
            StatusTitle.Text = "Ensamblando imagen final...";
            StatusDetail.Text = "Calculando solapamientos y removiendo cabeceras fijas";
            StopButton.IsEnabled = false;
            StopButton.Opacity = 0.5;
        });
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        StopRequested?.Invoke(this, EventArgs.Empty);
    }
}
