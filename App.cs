using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace FloatRec
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            using var mutex = new Mutex(true, "FloatRec_SingleInstance", out bool isFirst);
            if (!isFirst)
            {
                MessageBox.Show("FloatRec はすでに起動しています。\n画面右下のタスクトレイ（赤い丸のアイコン）を確認してください。", "FloatRec");
                return;
            }
            new App().Run();
        }
    }

    public sealed class App : Application
    {
        // ===== 設定（ここを書き換えればホットキーやfpsを変えられます） =====
        const uint HotkeyModifiers = Native.MOD_CONTROL | Native.MOD_ALT;
        const uint HotkeyKey = 0x52;                 // 'R' のキーコード
        const string HotkeyLabel = "Ctrl+Alt+R";
        const int Fps = 30;
        // ====================================================================

        enum State { Idle, Selecting, Recording, Stopping }

        State _state = State.Idle;
        string _ffmpeg;
        System.Windows.Forms.NotifyIcon _tray;
        HwndSource _hotkeyWindow;
        bool _hotkeyRegistered;
        Recorder _recorder;
        RecordingIndicator _indicator;
        Native.RECT _region;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += (s, ex) =>
            {
                MessageBox.Show("予期しないエラーが発生しました。\n\n" + ex.Exception, "FloatRec");
                ex.Handled = true;
            };

            _ffmpeg = Ffmpeg.Locate();
            if (_ffmpeg == null)
            {
                MessageBox.Show(
                    "ffmpeg が見つかりませんでした。\n\n" +
                    "コマンドプロンプトで次を実行してから、もう一度起動してください。\n\n" +
                    "    winget install Gyan.FFmpeg\n\n" +
                    "（または ffmpeg.exe を FloatRec.exe と同じフォルダに置いてください）",
                    "FloatRec");
                Shutdown();
                return;
            }

            Ffmpeg.CleanupOldTemp();
            SetupTray();
            SetupHotkey();

            _tray.ShowBalloonTip(3000, "FloatRec",
                _hotkeyRegistered
                    ? $"{HotkeyLabel} またはトレイアイコンのクリックで録画できます。"
                    : "トレイアイコンをクリックすると録画できます。",
                System.Windows.Forms.ToolTipIcon.Info);
        }

        // ---------- タスクトレイ ----------

        void SetupTray()
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = MakeIcon(),
                Text = $"FloatRec（{HotkeyLabel} で録画）",
                Visible = true,
            };

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("範囲を選んで録画 / 停止", null, (s, a) => Trigger());
            menu.Items.Add("浮かんでいる動画をすべて閉じる", null, (s, a) =>
            {
                foreach (var w in Windows.OfType<FloatWindow>().ToList()) w.Close();
            });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("終了", null, (s, a) => ExitApp());
            _tray.ContextMenuStrip = menu;

            _tray.MouseClick += (s, a) =>
            {
                if (a.Button == System.Windows.Forms.MouseButtons.Left) Trigger();
            };
        }

        static System.Drawing.Icon MakeIcon()
        {
            var bmp = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var fill = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(230, 45, 45)))
            using (var pen = new System.Drawing.Pen(System.Drawing.Color.White, 3))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                g.FillEllipse(fill, 3, 3, 26, 26);
                g.DrawEllipse(pen, 3, 3, 26, 26);
            }
            return System.Drawing.Icon.FromHandle(bmp.GetHicon());
        }

        // ---------- ホットキー ----------

        void SetupHotkey()
        {
            var p = new HwndSourceParameters("FloatRecHotkey") { Width = 0, Height = 0, WindowStyle = 0 };
            _hotkeyWindow = new HwndSource(p);
            _hotkeyWindow.AddHook(WndProc);
            _hotkeyRegistered = Native.RegisterHotKey(_hotkeyWindow.Handle, 1, HotkeyModifiers | Native.MOD_NOREPEAT, HotkeyKey);
            if (!_hotkeyRegistered)
            {
                MessageBox.Show($"ホットキー {HotkeyLabel} は他のアプリが使っているため登録できませんでした。\nトレイアイコンのクリックで録画できます。", "FloatRec");
            }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == 1)
            {
                Trigger();
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ---------- 録画の流れ ----------

        /// <summary>ホットキー/トレイクリック：待機中なら範囲選択、録画中なら停止</summary>
        void Trigger()
        {
            switch (_state)
            {
                case State.Idle: StartSelection(); break;
                case State.Recording: _ = StopRecordingAsync(); break;
            }
        }

        void StartSelection()
        {
            _state = State.Selecting;
            var overlay = new SelectionOverlay();
            overlay.Completed += async rect =>
            {
                await Task.Delay(150); // 暗い画面が消えきるのを待つ
                StartRecording(rect);
            };
            overlay.Cancelled += () => _state = State.Idle;
            overlay.Show();
        }

        void StartRecording(Native.RECT rect)
        {
            _region = rect;
            _recorder = new Recorder(_ffmpeg);
            _recorder.Failed += err => Dispatcher.BeginInvoke(new Action(() => OnRecorderFailed(err)));
            try
            {
                _recorder.Start(rect, Fps);
            }
            catch (Exception ex)
            {
                _state = State.Idle;
                MessageBox.Show("録画を開始できませんでした。\n\n" + ex.Message, "FloatRec");
                return;
            }

            _state = State.Recording;
            _indicator = new RecordingIndicator(rect, HotkeyLabel);
            _indicator.StopRequested += () => _ = StopRecordingAsync();
            _indicator.Show();
        }

        void OnRecorderFailed(string err)
        {
            if (_state != State.Recording) return;
            _indicator?.Close();
            _indicator = null;
            _state = State.Idle;
            MessageBox.Show("録画が途中で止まりました。\n\n" + err, "FloatRec");
        }

        async Task StopRecordingAsync()
        {
            if (_state != State.Recording) return;
            _state = State.Stopping;

            _indicator?.Close();
            _indicator = null;

            var (ok, err) = await _recorder.StopAsync();
            _state = State.Idle;

            if (!ok)
            {
                MessageBox.Show("録画の保存に失敗しました。\n\n" + err, "FloatRec");
                return;
            }

            new FloatWindow(_recorder.OutputPath, _region, _ffmpeg).Show();
        }

        void ExitApp()
        {
            _recorder?.Kill();
            _indicator?.Close();
            if (_hotkeyRegistered) Native.UnregisterHotKey(_hotkeyWindow.Handle, 1);
            _hotkeyWindow?.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Shutdown();
        }
    }
}
