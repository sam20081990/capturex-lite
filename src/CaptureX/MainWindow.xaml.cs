using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using CaptureX.Audio;
using CaptureX.Helpers;
using CaptureX.Licensing;
using CaptureX.Models;
using CaptureX.Widget;

namespace CaptureX
{
    public partial class MainWindow : Window
    {
        private readonly RecordingOptions _options = new();
        private FloatingWidgetWindow? _widget;
        private RecordingSession? _session;
        private string? _pendingOutputFile;
        private bool _isDarkTheme = true;
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly GlassManager _glass;
        private readonly bool _forceSolid;
        private bool _lookUiReady;

        // Bundled next to the exe - see /README.md for how to obtain a build.
        private static readonly string FfmpegPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");

        public MainWindow(bool forceSolid = false)
        {
            InitializeComponent();
            _forceSolid = forceSolid;
            _glass = new GlassManager(this);
            SourceInitialized += (_, _) => InitLook();
            PreviewKeyDown += MainWindow_PreviewKey;
            PreviewKeyUp += MainWindow_PreviewKey;
            Title = $"{ProductEdition.DisplayName} — {ProductEdition.VersionLabel}";
            EditionBadge.Text = ProductEdition.Badge;
            VersionLabel.Text = ProductEdition.VersionLabel;
            GetProButton.Visibility = Visibility.Visible;
            LoadMicrophones();
        }

        // ---------- Population ----------

        private void LoadMicrophones()
        {
            MicCombo.ItemsSource = AudioCaptureService.GetMicrophones();
        }

        // ---------- Card selection handlers ----------

        private void Source_Checked(object sender, RoutedEventArgs e)
        {
            _options.Source = ParseEnum<CaptureSource>((sender as RadioButton)?.Tag as string);
            RefreshStartButton();
        }

        private void Audio_Checked(object sender, RoutedEventArgs e)
        {
            _options.Audio = ParseEnum<AudioMode>((sender as RadioButton)?.Tag as string);
            MicPickerPanel.Visibility = _options.NeedsMicPicker ? Visibility.Visible : Visibility.Collapsed;
            RefreshStartButton();
        }

        private void VideoCodec_Checked(object sender, RoutedEventArgs e)
        {
            _options.VideoCodec = ParseVideoCodec((sender as RadioButton)?.Tag as string);
            RefreshStartButton();
        }

        // Fired by the microphone ComboBox.
        private void Options_Changed(object sender, SelectionChangedEventArgs e)
        {
            _options.SelectedMic = MicCombo.SelectedItem as DeviceOption;
            RefreshStartButton();
        }

        private void RefreshStartButton() => StartButton.IsEnabled = _options.IsComplete();

        private static TEnum ParseEnum<TEnum>(string? tag) where TEnum : struct, Enum =>
            tag != null && Enum.TryParse<TEnum>(tag, out var value) ? value : default;

        private static VideoCodecOption ParseVideoCodec(string? tag) => tag switch
        {
            "H264" => VideoCodecOption.H264_Lossless,
            "HEVC" => VideoCodecOption.HEVC_Lossless,
            "AV1" => VideoCodecOption.AV1_Lossless,
            _ => VideoCodecOption.None
        };

        // ---------- Theme ----------

        private void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            _isDarkTheme = !_isDarkTheme;
            ApplyTheme();
            _glass.Apply(_glass.RequestedMode, _glass.Opacity, _isDarkTheme); // glass tints follow the theme
            _settings.DarkTheme = _isDarkTheme;
            _settings.Save();
        }

        private void ApplyTheme()
        {
            string themeFile = _isDarkTheme ? "Themes/CyberpunkDark.xaml" : "Themes/CyberpunkLight.xaml";
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var newDict = new ResourceDictionary { Source = new Uri(themeFile, UriKind.Relative) };
            // The theme palette is always merged first (index 0), Styles.xaml second - replace only the palette.
            dictionaries[0] = newDict;
            ThemeToggle.IsChecked = _isDarkTheme; // the knob sits next to the moon
        }

        // ---------- Window look (frosted glass / fade / solid) ----------

        private void InitLook()
        {
            _isDarkTheme = _settings.DarkTheme;
            ApplyTheme();

            if (!_settings.GlassChosen)
            {
                _settings.Glass = GlassManager.DefaultMode();
                _settings.GlassChosen = true;
                _settings.Save();
            }
            var mode = _forceSolid ? GlassMode.Solid : _settings.Glass;

            _glass.Attach();
            _glass.Apply(mode, _settings.Opacity, _isDarkTheme);

            LookSlider.Value = _settings.Opacity;
            (mode switch { GlassMode.Frosted => LookFrosted, GlassMode.Fade => LookFade, _ => LookSolid }).IsChecked = true;
            _lookUiReady = true;
            UpdateLookUi();
        }

        private void Look_Changed(object sender, RoutedEventArgs e)
        {
            if (!_lookUiReady) return;
            var mode = LookFrosted.IsChecked == true ? GlassMode.Frosted
                     : LookFade.IsChecked == true ? GlassMode.Fade
                     : GlassMode.Solid;
            SetLook(mode, (int)LookSlider.Value);
        }

        private void LookSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_lookUiReady) return;
            SetLook(_glass.RequestedMode, (int)Math.Round(e.NewValue));
        }

        private void SetLook(GlassMode mode, int opacity)
        {
            _glass.Apply(mode, opacity, _isDarkTheme);
            _settings.Glass = mode;
            _settings.Opacity = opacity;
            _settings.Save();
            UpdateLookUi();
        }

        private void UpdateLookUi()
        {
            LookSlider.IsEnabled = _glass.RequestedMode != GlassMode.Solid;
            LookSliderLabel.Text = _glass.EffectiveMode == GlassMode.Frosted ? "Glass tint" : "Transparency";
            LookNotice.Text = _glass.Notice;
            LookNotice.Visibility = string.IsNullOrEmpty(_glass.Notice) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void MainWindow_PreviewKey(object sender, KeyEventArgs e)
        {
            // Escape hatch: Ctrl+Shift+0 makes the window solid at once. Some Windows setups
            // keep the key-down for switching input languages, so listen for the key-up too.
            if ((e.Key == Key.D0 || e.Key == Key.NumPad0) &&
                Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                LookSolid.IsChecked = true;
                SetLook(GlassMode.Solid, (int)LookSlider.Value);
                e.Handled = true;
            }
        }

        // ---------- Pro ----------

        private void GetPro_Click(object sender, RoutedEventArgs e) => StoreConfig.OpenProPage();

        private void ProCard_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this,
                "Specific Window and Audio Only recording are part of CaptureX Pro.\n\nOpen the CaptureX Pro page?",
                "CaptureX Pro", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes) StoreConfig.OpenProPage();
        }

        // ---------- Recording lifecycle ----------

        private async void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (!File.Exists(FfmpegPath))
            {
                MessageBox.Show(this,
                    $"ffmpeg.exe was not found at:\n{FfmpegPath}\n\nSee README.md for where to place a build.",
                    "Missing encoder", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StartButton.IsEnabled = false;
            StartButton.Content = "Starting...";

            string ext = _options.ContainerExtension();
            string tempFile = Path.Combine(Path.GetTempPath(), $"CaptureX_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}");

            // Step aside BEFORE capture starts, so neither this window nor its see-through
            // glass can appear in the first frames of the recording. Shown again on failure
            // or once the recording has been finalized.
            Hide();
            await Task.Delay(250); // let the desktop compositor drop the window from the screen

            try
            {
                _session = new RecordingSession(_options, FfmpegPath);
                _session.ErrorOccurred += Session_ErrorOccurred;
                _session.StateChanged += Session_StateChanged;

                await _session.StartAsync(tempFile);

                _pendingOutputFile = tempFile;
                if (_widget == null)
                {
                    // Subscribe exactly once, here, at creation - not on every recording
                    // start. The widget instance is reused across multiple recordings in
                    // the same app run, but this used to re-subscribe on every Start click,
                    // so by your second recording, Widget_StopRequested was wired up twice
                    // and a single Stop click fired it twice: two overlapping StopAsync/
                    // DisposeAsync calls racing on the same session (cutting the recording
                    // short and tearing down the audio pipe early), plus two save dialogs -
                    // exactly what you were seeing.
                    _widget = new FloatingWidgetWindow();
                    _widget.PauseRequested += Widget_PauseRequested;
                    _widget.StopRequested += Widget_StopRequested;
                }
                _widget.BeginTracking();
            }
            catch (Exception ex)
            {
                CrashLogger.Log("StartButton_Click: recording failed to start", ex);
                Show();
                WindowState = WindowState.Normal;
                Activate();
                MessageBox.Show(this,
                    $"Couldn't start recording:\n\n{ex.Message}\n\nDetails were saved to:\n{CrashLogger.LogFilePath}",
                    "Recording error", MessageBoxButton.OK, MessageBoxImage.Error);

                if (_session != null)
                {
                    try { await _session.DisposeAsync(); } catch { /* best effort cleanup */ }
                    _session.ErrorOccurred -= Session_ErrorOccurred;
                    _session.StateChanged -= Session_StateChanged;
                    _session = null;
                }
                if (File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { /* best effort cleanup */ }
                }
            }
            finally
            {
                StartButton.IsEnabled = _options.IsComplete();
                StartButton.Content = "Start Recording";
            }
        }

        private void Session_ErrorOccurred(Exception ex)
        {
            CrashLogger.Log("RecordingSession: error during recording", ex);
            Dispatcher.Invoke(() =>
            {
                _widget?.Hide();
                Show();
                WindowState = WindowState.Normal;
                Activate();
                MessageBox.Show(this,
                    $"Recording stopped because of an error:\n\n{ex.Message}\n\nDetails were saved to:\n{CrashLogger.LogFilePath}",
                    "Recording error", MessageBoxButton.OK, MessageBoxImage.Error);
                StartButton.IsEnabled = _options.IsComplete();
                // Close the broken recording, or it would keep running behind the next one,
                // and offer to save what was recorded before the error.
                _ = FinishRecordingAsync(offerToSave: ex is not NoPictureException);
            });
        }

        private void Widget_PauseRequested()
        {
            if (_session == null) return;
            if (_session.State == SessionState.Recording) _session.Pause();
            else if (_session.State == SessionState.Paused) _session.Resume();
        }

        private void Session_StateChanged(SessionState state)
        {
            // The single source of truth for the widget's pause/play icon - see the bug
            // note on FloatingWidgetWindow.SetPausedVisual for why this replaced letting
            // the widget guess its own state from the button click alone.
            Dispatcher.Invoke(() => _widget?.SetPausedVisual(state == SessionState.Paused));
        }

        private bool _stopping;

        private void Widget_StopRequested() => _ = FinishRecordingAsync(offerToSave: true);

        private async Task FinishRecordingAsync(bool offerToSave)
        {
            if (_stopping || _session == null || _pendingOutputFile == null) return;
            _stopping = true;

            try
            {
                // Off the UI thread, so the pill can show "Saving..." right away.
                var session = _session;
                await Task.Run(() => session.StopAsync());
            }
            catch (Exception ex)
            {
                CrashLogger.Log("Widget_StopRequested: error while stopping", ex);
            }
            finally
            {
                _session.ErrorOccurred -= Session_ErrorOccurred;
                _session.StateChanged -= Session_StateChanged;
                try { await _session.DisposeAsync(); } catch { /* best effort cleanup */ }
                _widget?.Hide();
            }

            Show();
            WindowState = WindowState.Normal;
            Activate();

            if (offerToSave)
                PromptSaveLocation(_pendingOutputFile);
            else
                try { File.Delete(_pendingOutputFile); } catch { /* best effort cleanup */ }

            _session = null;
            _pendingOutputFile = null;
            _stopping = false;
        }

        private void PromptSaveLocation(string tempFile)
        {
            if (!File.Exists(tempFile))
            {
                // Can happen if the recording errored out before ffmpeg ever wrote/flushed
                // anything - Session_ErrorOccurred already told the user why in that case.
                MessageBox.Show(this,
                    $"No recording file was found at:\n{tempFile}\n\nIt looks like the recording didn't produce a file - check the error message above, if any, or {CrashLogger.LogFilePath}.",
                    "Nothing to save", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool isMp4 = Path.GetExtension(tempFile).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
            var dialog = new SaveFileDialog
            {
                Title = "Save recording",
                FileName = Path.GetFileName(tempFile),
                Filter = isMp4 ? "MP4 video (*.mp4)|*.mp4" : "Matroska video (*.mkv)|*.mkv",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };

            if (dialog.ShowDialog(this) == true)
            {
                File.Move(tempFile, dialog.FileName, overwrite: true);
                MessageBox.Show(this, $"Saved to:\n{dialog.FileName}", "Recording saved",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(this,
                    $"Recording left at:\n{tempFile}\n(you can move it manually later)",
                    "Not saved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        // ---------- Taskbar reactivation re-shows the widget while recording ----------
        // (Belt and suspenders - the widget no longer auto-hides at all during an active
        // recording, so this mainly matters if the window was minimized before Hide()
        // was called on it.)

        private void MainWindow_Activated(object? sender, EventArgs e)
        {
            if (_session is { State: SessionState.Recording or SessionState.Paused })
                _widget?.ShowWidget();
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized &&
                _session is { State: SessionState.Recording or SessionState.Paused })
            {
                _widget?.ShowWidget();
            }
        }

        // ---------- Clean shutdown ----------
        // Never use a short synchronous timeout while a recording is active. Doing so can
        // dispose/kill FFmpeg while it is finalizing a long recording, which risks losing
        // the container trailer/index. Cancel the close request, finish the same graceful
        // recording stop used by the Stop button, then close the window.
        private bool _closingAsync;

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_session != null && !_closingAsync)
            {
                e.Cancel = true;
                _closingAsync = true;
                _ = FinishApplicationCloseAsync();
                return;
            }

            _widget?.Close();
            base.OnClosing(e);
        }

        private async Task FinishApplicationCloseAsync()
        {
            try
            {
                if (_session != null)
                    await _session.StopAsync();
            }
            catch (Exception ex)
            {
                CrashLogger.Log("FinishApplicationCloseAsync: error stopping session", ex);
            }
            finally
            {
                if (_session != null)
                {
                    try { await _session.DisposeAsync(); }
                    catch (Exception ex) { CrashLogger.Log("FinishApplicationCloseAsync: error disposing session", ex); }
                    _session = null;
                }

                _widget?.Close();
                Close();
            }
        }
    }
}
