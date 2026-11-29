using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FloatRec
{
    /// <summary>Win32 API まわり。座標はすべて物理ピクセル。</summary>
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public RECT(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
        public const int WM_HOTKEY = 0x0312;

        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000;
        const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

        public static POINT Cursor()
        {
            GetCursorPos(out var p);
            return p;
        }

        /// <summary>全モニターを合わせた範囲</summary>
        public static RECT VirtualScreen()
        {
            int x = GetSystemMetrics(76), y = GetSystemMetrics(77);
            int w = GetSystemMetrics(78), h = GetSystemMetrics(79);
            return new RECT(x, y, x + w, y + h);
        }

        static IntPtr Handle(Window w) => new WindowInteropHelper(w).Handle;

        /// <summary>
        /// ウィンドウを物理ピクセルで配置する。
        /// DPIの違うモニターへ移ると WPF が自動でサイズを変えるので、2回呼んで上書きする。
        /// </summary>
        public static void Place(Window w, RECT r, bool topmost)
        {
            var h = Handle(w);
            if (h == IntPtr.Zero) return;
            var z = topmost ? HWND_TOPMOST : HWND_NOTOPMOST;
            for (int i = 0; i < 2; i++)
                SetWindowPos(h, z, r.Left, r.Top, r.Width, r.Height, SWP_NOACTIVATE);
        }

        public static void Move(Window w, int x, int y, bool topmost)
        {
            var h = Handle(w);
            var z = topmost ? HWND_TOPMOST : HWND_NOTOPMOST;
            for (int i = 0; i < 2; i++)
                SetWindowPos(h, z, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }

        public static void Resize(Window w, int width, int height, bool topmost)
        {
            var h = Handle(w);
            var z = topmost ? HWND_TOPMOST : HWND_NOTOPMOST;
            SetWindowPos(h, z, 0, 0, width, height, SWP_NOMOVE | SWP_NOACTIVATE);
        }

        public static RECT GetRect(Window w)
        {
            GetWindowRect(Handle(w), out var r);
            return r;
        }

        /// <summary>マウス操作を下のウィンドウに素通りさせる</summary>
        public static void MakeClickThrough(Window w)
        {
            var h = Handle(w);
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
        }

        /// <summary>録画に写り込まないようにする（Windows 10 2004 以降）</summary>
        public static void ExcludeFromCapture(Window w)
        {
            try { SetWindowDisplayAffinity(Handle(w), WDA_EXCLUDEFROMCAPTURE); } catch { }
        }
    }
}
