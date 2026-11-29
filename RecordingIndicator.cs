using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FloatRec
{
    /// <summary>録画中に出す赤い枠と、停止ボタン付きの小さなパネル</summary>
    internal sealed class RecordingIndicator
    {
        const int FramePx = 3;

        public event Action StopRequested;

        readonly Window _frame;
        readonly Window _panel;
        readonly DispatcherTimer _timer;
        readonly Stopwatch _watch = new Stopwatch();
        readonly TextBlock _elapsed;
        readonly Native.RECT _region;

        public RecordingIndicator(Native.RECT region, string hotkeyLabel)
        {
            _region = region;

            // --- 赤い枠（録画範囲の外側に表示・クリックは素通り） ---
            var frameRect = new Native.RECT(region.Left - FramePx, region.Top - FramePx,
                                            region.Right + FramePx, region.Bottom + FramePx);
            var border = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(255, 50, 50)) };
            _frame = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = frameRect.Left, Top = frameRect.Top, Width = frameRect.Width, Height = frameRect.Height,
                Content = border,
                Title = "FloatRec - 録画中",
            };
            _frame.SourceInitialized += (s, e) =>
            {
                Native.Place(_frame, frameRect, true);
                Native.MakeClickThrough(_frame);
                Native.ExcludeFromCapture(_frame);
            };
            _frame.Loaded += (s, e) =>
            {
                Native.Place(_frame, frameRect, true);
                double scale = VisualTreeHelper.GetDpi(_frame).DpiScaleX;
                border.BorderThickness = new Thickness(FramePx / scale);
            };

            // --- 停止パネル ---
            _elapsed = new TextBlock
            {
                Text = "00:00",
                Foreground = Brushes.White,
                FontSize = 13,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 10, 0),
            };
            var stop = new Button
            {
                Content = $"■ 停止（{hotkeyLabel}）",
                Padding = new Thickness(10, 3, 10, 3),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            stop.Click += (s, e) => StopRequested?.Invoke();

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = "● REC",
                Foreground = new SolidColorBrush(Color.FromRgb(255, 70, 70)),
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(_elapsed);
            row.Children.Add(stop);

            _panel = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = region.Left, Top = region.Bottom + 8,
                Title = "FloatRec - 録画中",
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(235, 32, 32, 32)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6, 6, 6),
                    Child = row,
                },
            };
            _panel.SourceInitialized += (s, e) => Native.ExcludeFromCapture(_panel);
            _panel.Loaded += (s, e) => PlacePanel();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (s, e) => _elapsed.Text = _watch.Elapsed.ToString(@"mm\:ss");
        }

        /// <summary>パネルを録画範囲の下（入らなければ上、それも無理なら内側）に置く</summary>
        void PlacePanel()
        {
            var screen = Native.VirtualScreen();
            var size = Native.GetRect(_panel);
            int x = Math.Max(screen.Left, Math.Min(_region.Left - FramePx, screen.Right - size.Width));
            int y = _region.Bottom + FramePx + 6;
            if (y + size.Height > screen.Bottom) y = _region.Top - FramePx - 6 - size.Height;
            if (y < screen.Top) y = _region.Top + 6;
            Native.Move(_panel, x, y, true);
        }

        public void Show()
        {
            _frame.Show();
            _panel.Show();
            _watch.Start();
            _timer.Start();
        }

        public void Close()
        {
            _timer.Stop();
            _watch.Stop();
            _frame.Close();
            _panel.Close();
        }
    }
}
