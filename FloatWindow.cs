using System;
using System.Collections.Specialized;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FloatRec
{
    /// <summary>録画した動画を、録画した場所にそのまま浮かべてループ再生するウィンドウ</summary>
    internal sealed class FloatWindow : Window
    {
        readonly string _mp4;
        readonly string _ffmpeg;
        readonly Native.RECT _origin;
        readonly DateTime _created = DateTime.Now;
        readonly MediaElement _media;
        readonly TextBlock _toastText = new TextBlock { Foreground = Brushes.White, FontSize = 12 };
        readonly Border _toast;
        readonly DispatcherTimer _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        readonly MenuItem _pauseItem, _topItem;

        // シークバー
        readonly Border _seekPanel;
        readonly Slider _seek;
        readonly TextBlock _timeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 11,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        readonly DispatcherTimer _posTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        bool _seeking;          // つまみをドラッグ中
        bool _updatingSeek;     // 再生位置に合わせてプログラムから動かしている最中
        bool _resumeAfterSeek;
        const double FrameSec = 1.0 / 30;

        double _zoom = 1.0;
        bool _paused;
        string _gif;           // 変換済みGIF（一度作ったら使い回す）
        bool _busy;

        public FloatWindow(string mp4Path, Native.RECT region, string ffmpeg)
        {
            _mp4 = mp4Path;
            _ffmpeg = ffmpeg;
            _origin = region;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            Title = "FloatRec";
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = region.Left; Top = region.Top; Width = region.Width; Height = region.Height;

            _media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                IsMuted = true,
                ScrubbingEnabled = true,   // 一時停止中でもシーク先のコマを表示する
                Source = new Uri(mp4Path),
            };
            _media.MediaEnded += (s, e) =>
            {
                _media.Position = TimeSpan.Zero;
                if (!_paused && !_seeking) _media.Play();
            };
            _media.MediaOpened += (s, e) =>
            {
                if (_media.NaturalDuration.HasTimeSpan)
                    _seek.Maximum = Math.Max(0.01, _media.NaturalDuration.TimeSpan.TotalSeconds);
                UpdateTimeText();
            };
            _media.MediaFailed += (s, e) =>
                MessageBox.Show(this, "動画を再生できませんでした（保存やコピーはできます）。\n\n" + e.ErrorException?.Message, "FloatRec");

            _toast = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(210, 20, 20, 20)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 0, 0),
                Child = _toastText,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); if (!_busy) _toast.Visibility = Visibility.Collapsed; };

            var grid = new Grid { Background = Brushes.Black };
            grid.Children.Add(_media);
            // 録画完了を示す水色の縁（現れた瞬間に太く光ってから落ち着く）
            var cyan = Color.FromRgb(0x38, 0xD6, 0xFF);
            grid.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(cyan),
                BorderThickness = new Thickness(2),
                IsHitTestVisible = false,
            });
            var flash = new Border
            {
                BorderBrush = new SolidColorBrush(cyan),
                BorderThickness = new Thickness(6),
                Background = new SolidColorBrush(Color.FromArgb(60, cyan.R, cyan.G, cyan.B)),
                IsHitTestVisible = false,
                Opacity = 0,
            };
            grid.Children.Add(flash);
            Loaded += (s, e) => flash.BeginAnimation(OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(700))
                {
                    EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                });
            grid.Children.Add(_toast);

            // --- シークバー（マウスを乗せたときだけ下に出る） ---
            _seek = new Slider
            {
                Minimum = 0,
                Maximum = 1,
                IsMoveToPointEnabled = true,   // バーをクリックした位置へ飛ぶ
                Focusable = false,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _seek.ValueChanged += (s, e) =>
            {
                if (_updatingSeek) return;
                _media.Position = TimeSpan.FromSeconds(_seek.Value);
                UpdateTimeText();
            };
            _seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((s, e) =>
            {
                _seeking = true;
                _resumeAfterSeek = !_paused;
                _media.Pause();
            }));
            _seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((s, e) =>
            {
                _seeking = false;
                if (_resumeAfterSeek) _media.Play();
                if (!IsMouseOver) _seekPanel.Visibility = Visibility.Collapsed;
            }));

            var seekRow = new Grid();
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            seekRow.Children.Add(_seek);
            Grid.SetColumn(_timeText, 1);
            seekRow.Children.Add(_timeText);

            _seekPanel = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 4, 8, 4),
                Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(200, 0, 0, 0), 90),
                Child = seekRow,
                Visibility = Visibility.Collapsed,
            };
            grid.Children.Add(_seekPanel);

            MouseEnter += (s, e) => _seekPanel.Visibility = Visibility.Visible;
            MouseLeave += (s, e) => { if (!_seeking) _seekPanel.Visibility = Visibility.Collapsed; };

            _posTimer.Tick += (s, e) => SyncSeekBar();
            _posTimer.Start();

            Content = grid;

            // --- 右クリックメニュー ---
            var menu = new ContextMenu();
            _pauseItem = Item("一時停止", "Space", (s, e) => TogglePause());
            menu.Items.Add(_pauseItem);
            menu.Items.Add(Item("原寸（100%）に戻す", "", (s, e) => SetZoom(1.0)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("MP4で保存…", "Ctrl+S", (s, e) => SaveMp4()));
            menu.Items.Add(Item("GIFで保存…", "", async (s, e) => await SaveGifAsync()));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("MP4をコピー", "Ctrl+C", (s, e) => CopyFile(_mp4)));
            menu.Items.Add(Item("GIFをコピー", "", async (s, e) => await CopyGifAsync()));
            menu.Items.Add(new Separator());
            _topItem = new MenuItem { Header = "常に手前に表示", IsCheckable = true, IsChecked = true };
            _topItem.Click += (s, e) => Topmost = _topItem.IsChecked;
            menu.Items.Add(_topItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("閉じる", "Esc", (s, e) => Close()));
            ContextMenu = menu;

            SourceInitialized += (s, e) => Native.Place(this, _origin, true);
            Loaded += (s, e) =>
            {
                Native.Place(this, _origin, true);
                _media.Play();
                Activate();
            };
        }

        static MenuItem Item(string header, string gesture, RoutedEventHandler onClick)
        {
            var m = new MenuItem { Header = header, InputGestureText = gesture };
            m.Click += onClick;
            return m;
        }

        // ---------- 操作 ----------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            // シークバーの上ではウィンドウを動かさない
            if (e.OriginalSource is DependencyObject d && _seekPanel.IsAncestorOf(d)) return;
            if (e.ClickCount == 2) { TogglePause(); return; }
            try { DragMove(); } catch { }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            SetZoom(e.Delta > 0 ? _zoom * 1.1 : _zoom / 1.1);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Space) TogglePause();
            else if (e.Key == Key.Left || e.Key == Key.Right)
            {
                // ←→ でコマ送り（Shift を押しながらだと1秒ずつ）
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                double step = shift ? 1.0 : FrameSec;
                StepFrame(e.Key == Key.Left ? -step : step);
            }
            else if (ctrl && e.Key == Key.S) SaveMp4();
            else if (ctrl && e.Key == Key.C) CopyFile(_mp4);
        }

        void SyncSeekBar()
        {
            if (_seeking || !_media.NaturalDuration.HasTimeSpan) return;
            _updatingSeek = true;
            _seek.Value = Math.Min(_seek.Maximum, _media.Position.TotalSeconds);
            _updatingSeek = false;
            UpdateTimeText();
        }

        void UpdateTimeText()
        {
            var total = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : TimeSpan.Zero;
            _timeText.Text = $"{Format(_media.Position)} / {Format(total)}";
        }

        static string Format(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";

        void StepFrame(double seconds)
        {
            if (!_paused) TogglePause();
            double max = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan.TotalSeconds : 0;
            double target = Math.Max(0, Math.Min(max, _media.Position.TotalSeconds + seconds));
            _media.Position = TimeSpan.FromSeconds(target);
            SyncSeekBar();
            _seekPanel.Visibility = Visibility.Visible;
        }

        void TogglePause()
        {
            _paused = !_paused;
            if (_paused) _media.Pause(); else _media.Play();
            _pauseItem.Header = _paused ? "再生" : "一時停止";
            Toast(_paused ? "一時停止" : "再生");
        }

        void SetZoom(double zoom)
        {
            _zoom = Math.Max(0.2, Math.Min(5.0, zoom));
            int w = Math.Max(40, (int)Math.Round(_origin.Width * _zoom));
            int h = Math.Max(30, (int)Math.Round(_origin.Height * _zoom));
            Native.Resize(this, w, h, Topmost);
            Toast($"{Math.Round(_zoom * 100)}%");
        }

        string DefaultName(string ext) => $"FloatRec_{_created:yyyyMMdd_HHmmss}{ext}";

        void SaveMp4()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = DefaultName(".mp4"),
                Filter = "MP4 動画|*.mp4",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.Copy(_mp4, dlg.FileName, true);
                Toast("保存しました");
            }
            catch (Exception ex) { MessageBox.Show(this, "保存できませんでした。\n" + ex.Message, "FloatRec"); }
        }

        async Task<string> EnsureGifAsync()
        {
            if (_gif != null && File.Exists(_gif)) return _gif;
            if (_busy) return null;

            _busy = true;
            Toast("GIFに変換中…", sticky: true);
            Cursor = Cursors.Wait;
            try
            {
                var output = Path.ChangeExtension(_mp4, ".gif");
                var (ok, err) = await Ffmpeg.ToGifAsync(_ffmpeg, _mp4, output);
                if (!ok)
                {
                    MessageBox.Show(this, "GIFへの変換に失敗しました。\n\n" + err, "FloatRec");
                    return null;
                }
                _gif = output;
                return _gif;
            }
            finally
            {
                _busy = false;
                Cursor = null;
                _toast.Visibility = Visibility.Collapsed;
            }
        }

        async Task SaveGifAsync()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = DefaultName(".gif"),
                Filter = "GIF アニメーション|*.gif",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            };
            if (dlg.ShowDialog(this) != true) return;

            var gif = await EnsureGifAsync();
            if (gif == null) return;
            try
            {
                File.Copy(gif, dlg.FileName, true);
                Toast("保存しました");
            }
            catch (Exception ex) { MessageBox.Show(this, "保存できませんでした。\n" + ex.Message, "FloatRec"); }
        }

        async Task CopyGifAsync()
        {
            var gif = await EnsureGifAsync();
            if (gif != null) CopyFile(gif);
        }

        /// <summary>ファイルとしてクリップボードへ（エクスプローラーやチャットに貼り付けできる）</summary>
        void CopyFile(string path)
        {
            try
            {
                Clipboard.SetFileDropList(new StringCollection { path });
                Toast("コピーしました");
            }
            catch (Exception ex) { MessageBox.Show(this, "コピーできませんでした。\n" + ex.Message, "FloatRec"); }
        }

        void Toast(string text, bool sticky = false)
        {
            _toastText.Text = text;
            _toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            if (!sticky) _toastTimer.Start();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _toastTimer.Stop();
            _posTimer.Stop();
            try { _media.Stop(); _media.Close(); } catch { }
            // コピーした後に貼り付けられるよう、一時ファイルはすぐには消さない（起動時に古いものを掃除）
        }
    }
}
