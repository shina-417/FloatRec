using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FloatRec
{
    /// <summary>全画面を薄暗くして、ドラッグで録画範囲を選ばせるウィンドウ</summary>
    internal sealed class SelectionOverlay : Window
    {
        public event Action<Native.RECT> Completed;
        public event Action Cancelled;

        readonly Native.RECT _screen = Native.VirtualScreen();
        readonly Canvas _canvas = new Canvas();
        readonly Path _dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0)) };
        readonly Rectangle _frame = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(255, 60, 60)),
            StrokeThickness = 2,
            Visibility = Visibility.Collapsed,
        };
        readonly TextBlock _sizeText = new TextBlock { Foreground = Brushes.White, FontSize = 12 };
        readonly Border _sizeBox;
        readonly Border _hint;

        bool _dragging, _finished;
        Native.POINT _start;

        public SelectionOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _screen.Left; Top = _screen.Top; Width = _screen.Width; Height = _screen.Height;
            Cursor = Cursors.Cross;
            Title = "FloatRec - 範囲選択";

            // ほぼ透明な背景にしてクリックを受け取れるようにする
            _canvas.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

            _sizeBox = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                Child = _sizeText,
                Visibility = Visibility.Collapsed,
            };

            _hint = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(220, 30, 30, 30)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 6, 10, 6),
                Child = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = 13,
                    Text = "ドラッグで録画する範囲を選択　/　Esc・右クリックでキャンセル",
                },
            };

            _canvas.Children.Add(_dim);
            _canvas.Children.Add(_frame);
            _canvas.Children.Add(_sizeBox);
            _canvas.Children.Add(_hint);
            Content = _canvas;

            SourceInitialized += (s, e) => Native.Place(this, _screen, true);
            Loaded += (s, e) =>
            {
                Native.Place(this, _screen, true);
                Activate();
                Focus();
                ShowFullDim();
                var p = ToLocal(Native.Cursor());
                Canvas.SetLeft(_hint, p.X + 16);
                Canvas.SetTop(_hint, p.Y + 20);
            };
        }

        double Scale() => VisualTreeHelper.GetDpi(this).DpiScaleX;

        Point ToLocal(Native.POINT p)
        {
            double s = Scale();
            return new Point((p.X - _screen.Left) / s, (p.Y - _screen.Top) / s);
        }

        Rect FullRect() => new Rect(0, 0, Math.Max(ActualWidth, 1), Math.Max(ActualHeight, 1));

        void ShowFullDim() => _dim.Data = new RectangleGeometry(FullRect());

        Native.RECT Normalize(Native.POINT a, Native.POINT b)
        {
            int l = Math.Max(Math.Min(a.X, b.X), _screen.Left);
            int t = Math.Max(Math.Min(a.Y, b.Y), _screen.Top);
            int r = Math.Min(Math.Max(a.X, b.X) + 1, _screen.Right);
            int bt = Math.Min(Math.Max(a.Y, b.Y) + 1, _screen.Bottom);
            // H.264 は幅・高さが偶数である必要があるので切り下げる
            int w = Math.Max(0, r - l) & ~1;
            int h = Math.Max(0, bt - t) & ~1;
            return new Native.RECT(l, t, l + w, t + h);
        }

        void UpdateSelection()
        {
            var r = Normalize(_start, Native.Cursor());
            double s = Scale();
            double x = (r.Left - _screen.Left) / s, y = (r.Top - _screen.Top) / s;
            double w = r.Width / s, h = r.Height / s;

            _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(FullRect()), new RectangleGeometry(new Rect(x, y, w, h)));

            Canvas.SetLeft(_frame, x - 1);
            Canvas.SetTop(_frame, y - 1);
            _frame.Width = w + 2;
            _frame.Height = h + 2;
            _frame.Visibility = Visibility.Visible;

            _sizeText.Text = $"{r.Width} × {r.Height}";
            Canvas.SetLeft(_sizeBox, x);
            Canvas.SetTop(_sizeBox, y >= 26 ? y - 26 : y + 4);
            _sizeBox.Visibility = Visibility.Visible;
        }

        void ResetSelection()
        {
            _frame.Visibility = Visibility.Collapsed;
            _sizeBox.Visibility = Visibility.Collapsed;
            _hint.Visibility = Visibility.Visible;
            ShowFullDim();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _dragging = true;
            _start = Native.Cursor();
            _hint.Visibility = Visibility.Collapsed;
            CaptureMouse();
            UpdateSelection();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) UpdateSelection();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();

            var r = Normalize(_start, Native.Cursor());
            if (r.Width < 16 || r.Height < 16)
            {
                ResetSelection(); // 小さすぎる場合は選び直し
                return;
            }
            Finish(r);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => Cancel();

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Cancel();
        }

        void Finish(Native.RECT r)
        {
            if (_finished) return;
            _finished = true;
            Close();
            Completed?.Invoke(r);
        }

        void Cancel()
        {
            if (_finished) return;
            _finished = true;
            Close();
            Cancelled?.Invoke();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (!_finished)
            {
                _finished = true;
                Cancelled?.Invoke();
            }
        }
    }
}
