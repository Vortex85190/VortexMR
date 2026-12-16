using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VortexMR.App.Engine
{
    public sealed class CapturableWindowInfo
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; }
        public string ProcessName { get; set; }
        public override string ToString() => $"{Title} ({ProcessName})";
    }

    /// <summary>
    /// Captures any running PCVR game window (for zero-mod SteamVR 4-Quadrant externalcamera.cfg games
    /// AND universal 2D overlay capture for Unreal/Source 2 games like Half-Life: Alyx, Ragnarock, Pavlov, Kayak VR).
    /// Uses PrintWindow(PW_RENDERFULLCONTENT) with BitBlt fallback for clean GPU-rendered window capture.
    /// </summary>
    public sealed class GameWindowCaptureService : IDisposable
    {
        private const uint PW_RENDERFULLCONTENT = 0x00000002;
        private const uint SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

        private IntPtr _memDc;
        private IntPtr _dibBitmap;
        private IntPtr _dibBits;
        private int _allocW;
        private int _allocH;

        public static List<CapturableWindowInfo> EnumerateGameWindows()
        {
            var list = new List<CapturableWindowInfo>();
            int myPid = Process.GetCurrentProcess().Id;

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if ((int)pid == myPid) return true;

                var sb = new StringBuilder(len + 1);
                GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrEmpty(title)) return true;

                if (!GetClientRect(hwnd, out RECT rc) || (rc.Right - rc.Left) < 200 || (rc.Bottom - rc.Top) < 150)
                    return true;

                string procName = "";
                try { procName = Process.GetProcessById((int)pid).ProcessName; }
                catch { }

                if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                    return true;

                list.Add(new CapturableWindowInfo
                {
                    Hwnd = hwnd,
                    Title = title,
                    ProcessName = procName
                });
                return true;
            }, IntPtr.Zero);

            return list;
        }

        public bool TryCaptureWindowBgra(IntPtr hwnd, ref byte[] outBgra, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
            if (!GetClientRect(hwnd, out RECT rc)) return false;

            int w = rc.Right - rc.Left;
            int h = rc.Bottom - rc.Top;
            if (w < 64 || h < 64 || w > 4096 || h > 4096) return false;

            EnsureDib(w, h);
            if (_memDc == IntPtr.Zero || _dibBits == IntPtr.Zero) return false;

            bool ok = PrintWindow(hwnd, _memDc, PW_RENDERFULLCONTENT);
            if (!ok)
            {
                IntPtr winDc = GetDC(hwnd);
                if (winDc != IntPtr.Zero)
                {
                    try { ok = BitBlt(_memDc, 0, 0, w, h, winDc, 0, 0, SRCCOPY); }
                    finally { ReleaseDC(hwnd, winDc); }
                }
            }

            if (!ok) return false;

            int byteCount = w * h * 4;
            if (outBgra == null || outBgra.Length != byteCount)
                outBgra = new byte[byteCount];

            Marshal.Copy(_dibBits, outBgra, 0, byteCount);
            width = w;
            height = h;
            return true;
        }

        private void EnsureDib(int w, int h)
        {
            if (_memDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero && _allocW == w && _allocH == h)
                return;

            ReleaseDib();
            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(screenDc);
                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h, // top-down BGRA
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0 // BI_RGB
                    }
                };
                _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_dibBitmap != IntPtr.Zero)
                {
                    SelectObject(_memDc, _dibBitmap);
                    _allocW = w;
                    _allocH = h;
                }
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseDib()
        {
            if (_dibBitmap != IntPtr.Zero) { DeleteObject(_dibBitmap); _dibBitmap = IntPtr.Zero; }
            if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            _dibBits = IntPtr.Zero;
            _allocW = 0;
            _allocH = 0;
        }

        public void Dispose()
        {
            ReleaseDib();
        }
    }
}
