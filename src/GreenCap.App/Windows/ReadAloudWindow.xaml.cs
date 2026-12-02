using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using GreenCap.App.Native;
using GreenCap.App.Services;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace GreenCap.App.Windows;

public partial class ReadAloudWindow : Window
{
    private readonly IReadOnlyList<VoiceInformation> _voices;
    private readonly MediaPlayer _player = new();
    private SpeechSynthesisStream? _currentStream;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _isInitialized;
    private bool _isClosed;

    public ReadAloudWindow(string recognizedText)
    {
        InitializeComponent();

        _voices = OcrSpeechService.GetAvailableVoices();
        foreach (var v in _voices)
        {
            VoiceCombo.Items.Add($"{v.DisplayName} ({v.Language})");
        }
        if (VoiceCombo.Items.Count > 0)
            VoiceCombo.SelectedIndex = 0;

        RecognizedTextBox.Text = recognizedText;

        _player.MediaEnded += OnMediaEnded;

        SourceInitialized += (_, _) => PositionOnCursorMonitor();
        Loaded += async (_, _) =>
        {
            PositionOnCursorMonitor();
            _isInitialized = true;

            if (string.IsNullOrWhiteSpace(recognizedText))
            {
                StatusText.Text = "No se detectó texto en el área seleccionada.";
                PlayPauseBtn.Content = "Reproducir";
                return;
            }

            await StartSpeakingAsync();
        };

        Closed += (_, _) =>
        {
            _isClosed = true;
            StopInternal();
            _player.MediaEnded -= OnMediaEnded;
            _player.Dispose();
        };
    }

    private void PositionOnCursorMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        NativeMethods.GetCursorPos(out var cursor);
        var workArea = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int finalW = Math.Min((int)Math.Round(Width * dpiX), Math.Max(400, workArea.Width - 32));
        int finalH = Math.Min((int)Math.Round(Height * dpiY), Math.Max(280, workArea.Height - 32));

        int left = workArea.Left + Math.Max(0, (workArea.Width - finalW) / 2);
        int top = workArea.Top + Math.Max(0, (workArea.Height - finalH) / 2);

        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            left,
            top,
            finalW,
            finalH,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_SHOWWINDOW);
    }

    private async Task StartSpeakingAsync()
    {
        var text = RecognizedTextBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "No hay texto para leer.";
            return;
        }

        StopInternal();

        try
        {
            StatusText.Text = "Sintetizando voz...";
            PlayPauseBtn.IsEnabled = false;

            VoiceInformation? selectedVoice = VoiceCombo.SelectedIndex >= 0 && VoiceCombo.SelectedIndex < _voices.Count
                ? _voices[VoiceCombo.SelectedIndex]
                : null;

            var stream = await OcrSpeechService.SynthesizeAsync(text, selectedVoice);
            if (_isClosed)
            {
                stream.Dispose();
                return;
            }

            _currentStream = stream;
            _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            _player.PlaybackSession.PlaybackRate = SpeedSlider.Value;
            _player.Play();

            _isPlaying = true;
            _isPaused = false;
            PlayPauseBtn.Content = "Pausar";
            StatusText.Text = "Leyendo en voz alta...";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error de voz: {ex.Message}";
            PlayPauseBtn.Content = "Reproducir";
        }
        finally
        {
            PlayPauseBtn.IsEnabled = true;
        }
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        if (_isClosed) return;
        Dispatcher.BeginInvoke(() =>
        {
            _isPlaying = false;
            _isPaused = false;
            PlayPauseBtn.Content = "Reproducir";
            StatusText.Text = "Lectura finalizada.";
        });
    }

    private void StopInternal()
    {
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch { }

        _currentStream?.Dispose();
        _currentStream = null;
        _isPlaying = false;
        _isPaused = false;
    }

    private async void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_isPlaying && !_isPaused)
        {
            _player.Pause();
            _isPaused = true;
            PlayPauseBtn.Content = "Continuar";
            StatusText.Text = "En pausa.";
        }
        else if (_isPlaying && _isPaused)
        {
            _player.PlaybackSession.PlaybackRate = SpeedSlider.Value;
            _player.Play();
            _isPaused = false;
            PlayPauseBtn.Content = "Pausar";
            StatusText.Text = "Leyendo en voz alta...";
        }
        else
        {
            await StartSpeakingAsync();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopInternal();
        PlayPauseBtn.Content = "Reproducir";
        StatusText.Text = "Detenido.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(RecognizedTextBox.Text))
        {
            try
            {
                System.Windows.Clipboard.SetText(RecognizedTextBox.Text);
                StatusText.Text = "Texto copiado al portapapeles.";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"No se pudo copiar: {ex.Message}";
            }
        }
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedLabel != null)
            SpeedLabel.Text = $"{e.NewValue:0.00}x";

        if (_isInitialized && _isPlaying)
        {
            try
            {
                _player.PlaybackSession.PlaybackRate = e.NewValue;
            }
            catch { }
        }
    }

    private async void VoiceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitialized && (_isPlaying || _isPaused))
        {
            await StartSpeakingAsync();
        }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
