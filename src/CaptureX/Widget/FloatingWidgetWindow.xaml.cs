using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CaptureX.Widget
{
    /// <summary>
    /// The small always-on-top pill shown while recording. Stays visible for the entire
    /// recording (no auto-hide) so it's always there when you want to stop - it moved to
    /// this after auto-hide made the widget hard to find again during real use.
    /// SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) means the OS itself removes this
    /// window from any screen/window capture (including our own), so it can never leak
    /// into the recorded video no matter where it's positioned.
    /// </summary>
    public partial class FloatingWidgetWindow : Window
    {
        public event Action? PauseRequested;
        public event Action? StopRequested;

        private readonly DispatcherTimer _clock;
        private DateTime _recordingStarted;
        private TimeSpan _totalPausedDuration = TimeSpan.Zero;
        private DateTime? _pauseBeganAt;
        private bool _isPaused;
        private bool _saving;

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011; // Windows 10 2004+

        public FloatingWidgetWindow()
        {
            InitializeComponent();

            _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clock.Tick += (_, _) => UpdateTimerText();

            Loaded += (_, _) => ApplyCaptureExclusion();
        }

        private void ApplyCaptureExclusion()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        }

        public void BeginTracking()
        {
            _recordingStarted = DateTime.Now;
            _totalPausedDuration = TimeSpan.Zero;
            _pauseBeganAt = null;
            _isPaused = false;
            _saving = false;
            PauseButton.IsEnabled = StopButton.IsEnabled = true;
            PauseIcon.Text = "\uE769"; // This used to only reset the _isPaused
            // boolean, not the icon itself - so a recording that started right after a
            // previous one ended mid-pause would show the wrong (play) icon while
            // actually actively recording. Reset explicitly here every time.
            UpdateTimerText(); // show 00:00:00 immediately rather than waiting for the first tick
            _clock.Start();

            // Show FIRST, then position: this window uses SizeToContent, so Width/Height
            // are NaN until the first layout pass happens (which Show() triggers). Reading
            // them beforehand - the previous bug here - fed NaN into Left/Top, and WPF
            // silently falls back to an OS-chosen position for NaN coordinates, which is
            // exactly what looked like "appears randomly anywhere."
            ShowWidget();
            Dispatcher.InvokeAsync(PositionBottomRight, DispatcherPriority.Loaded);
        }

        private void PositionBottomRight()
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 24;
            Top = area.Bottom - ActualHeight - 24;
        }

        private void Border_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // The Pause/Stop buttons mark this event Handled during their own click
            // processing, so this only fires for drags on the pill's background/timer area.
            if (!e.Handled)
                DragMove();
        }

        private void UpdateTimerText()
        {
            if (_saving) return; // the pill says "Saving..." instead
            TimeSpan elapsed;
            if (_isPaused && _pauseBeganAt.HasValue)
            {
                // Frozen at the moment the current pause began, not at "now" - otherwise
                // the displayed time would keep silently advancing while paused.
                elapsed = _pauseBeganAt.Value - _recordingStarted - _totalPausedDuration;
            }
            else
            {
                elapsed = DateTime.Now - _recordingStarted - _totalPausedDuration;
            }
            TimerText.Text = elapsed.ToString(@"hh\:mm\:ss");
        }

        public void ShowWidget()
        {
            Show();
            Activate();
        }

        public void HideWidget() => Hide(); // still used to hide it once recording actually stops

        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            // This used to toggle _isPaused and the icon immediately and
            // unconditionally, purely based on the widget's own guess - completely
            // disconnected from whether RecordingSession.Pause()/Resume() actually
            // succeeded or what the session's real state was. Any timing hiccup (or even
            // just normal async latency) could leave the icon showing the wrong state
            // indefinitely, which is exactly the "sometimes shows play, sometimes pause,
            // doesn't match what's actually happening" symptom. Now this only asks; the
            // actual visual state is set exclusively by SetPausedVisual(), called by
            // MainWindow in response to RecordingSession.StateChanged - the one source of
            // truth for what the recording is actually doing.
            PauseRequested?.Invoke();
        }

        /// <summary>
        /// The only place _isPaused and the icon are allowed to change. Called by
        /// MainWindow once RecordingSession.StateChanged confirms the real state, never
        /// optimistically from the button click itself.
        /// </summary>
        public void SetPausedVisual(bool isPaused)
        {
            if (_isPaused == isPaused) return; // already showing the correct state

            _isPaused = isPaused;
            if (_isPaused)
            {
                _pauseBeganAt = DateTime.Now;
            }
            else if (_pauseBeganAt.HasValue)
            {
                _totalPausedDuration += DateTime.Now - _pauseBeganAt.Value;
                _pauseBeganAt = null;
            }
            PauseIcon.Text = _isPaused ? "\uE768" : "\uE769"; // Play glyph vs Pause glyph
            UpdateTimerText(); // don't wait for the next 1-second tick to reflect this
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            // Answer the click at once: finishing the file can take a few seconds.
            _clock.Stop();
            _saving = true;
            TimerText.Text = "Saving...";
            PauseButton.IsEnabled = StopButton.IsEnabled = false;
            StopRequested?.Invoke();
        }
    }
}
