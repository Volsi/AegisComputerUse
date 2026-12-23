using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace AegisComputerUse.Core.Native;

public static class Win32Interop
{
    public const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;
    public const uint BASE_SEARCH_PATH_ENABLE_SAFE_SEARCHMODE = 0x00000001;
    public const int HeapEnableTerminationOnCorruption = 1;

    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_MONITOR = 0x00000001;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    public const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWCP_ROUND = 2;

    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    public const int SRCCOPY = 0x00CC0020;
    public const int CAPTUREBLT = 0x40000000;

    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;

    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public const uint MOUSEEVENTF_HWHEEL = 0x01000;
    public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;
    public const uint VK_F12 = 0x7B;
    public const uint VK_V = 0x56;

    public const uint CALLBACK_NULL = 0x00000000;
    public const uint CALLBACK_EVENT = 0x00050000;
    public const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEFORMATEX
    {
        public ushort WFormatTag;
        public ushort NChannels;
        public uint NSamplesPerSec;
        public uint NAvgBytesPerSec;
        public ushort NBlockAlign;
        public ushort WBitsPerSample;
        public ushort CbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEHDR
    {
        public IntPtr LpData;
        public uint DwBufferLength;
        public uint DwBytesRecorded;
        public IntPtr DwUser;
        public uint DwFlags;
        public uint DwLoops;
        public IntPtr LpNext;
        public IntPtr Reserved;
    }

    // Crypt32 in-process memory protection
    public const uint CRYPTPROTECTMEMORY_SAME_PROCESS = 0x00;

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CryptProtectMemory(IntPtr pDataIn, uint cbDataIn, uint dwFlags);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CryptUnprotectMemory(IntPtr pDataIn, uint cbDataIn, uint dwFlags);

    // Kernel32 hardening
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDefaultDllDirectories(uint directoryFlags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetSearchPathMode(uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HeapSetInformation(
        IntPtr heapHandle,
        int heapInformationClass,
        IntPtr heapInformation,
        UIntPtr heapInformationLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetProcessHeap();

    // User32 screen, window, input
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessDPIAware();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern ushort MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // GDI32 capture
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(
        IntPtr hdc, int x, int y, int cx, int cy,
        IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    // WinMM audio capture
    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInOpen(
        out IntPtr phwi,
        uint uDeviceID,
        ref WAVEFORMATEX pwfx,
        IntPtr dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInStart(IntPtr hwi);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInStop(IntPtr hwi);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInReset(IntPtr hwi);

    [DllImport("winmm.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint waveInClose(IntPtr hwi);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    // DWM modern window chrome styling (Windows 10/11)
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public static void EnableModernDarkFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref dark, sizeof(int));

            int corner = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Subtle dark border #232A38 in Win32 COLORREF (0x00BBGGRR)
            int borderColor = 0x00382A23;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch { }
    }

    public static string GetActiveWindowTitle()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return string.Empty;
        var sb = new StringBuilder(256);
        int len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public static string GetWindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        var sb = new StringBuilder(256);
        int len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public const uint MONITORINFOF_PRIMARY = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    public static string GetWindowClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        var sb = new StringBuilder(128);
        int len = GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    public static string BuildLiveDesktopUiContext(RECT? targetBounds = null)
    {
        try
        {
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

            if (targetBounds is RECT tb && (tb.Right - tb.Left) > 10 && (tb.Bottom - tb.Top) > 10)
            {
                vx = tb.Left;
                vy = tb.Top;
                vw = tb.Right - tb.Left;
                vh = tb.Bottom - tb.Top;
            }

            (int nx, int ny) NormalizeCenter(RECT r)
            {
                double cx = ((r.Left + r.Right) * 0.5 - vx) / vw * 1000.0;
                double cy = ((r.Top + r.Bottom) * 0.5 - vy) / vh * 1000.0;
                return (Math.Clamp((int)Math.Round(cx), 0, 1000), Math.Clamp((int)Math.Round(cy), 0, 1000));
            }

            var sb = new StringBuilder(2048);
            sb.AppendLine("[Live Windows Screen UI Map — Browser DOM + Exact Coordinates 0..1000]");

            IntPtr fg = GetForegroundWindow();
            IntPtr ownMainHwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (fg != IntPtr.Zero && GetWindowRect(fg, out var fgRect))
            {
                string fgTitle = GetWindowTitle(fg);
                var (fcx, fcy) = NormalizeCenter(fgRect);
                sb.AppendLine($"Active Window: \"{fgTitle}\" center=({fcx},{fcy})");

                // 1. Fast time-bounded Windows UI Automation DOM/Accessibility scan (captures Chrome/Edge/YouTube/Web Quizzes/WPF/Electron buttons, links, inputs & text!)
                int uiaCount = 0;
                if (fg != ownMainHwnd && !IsLikelySensitiveTitle(fgTitle))
                {
                    string uiaBlock = TryExtractUiAutomationMap(fg, vx, vy, vw, vh, out uiaCount);
                    if (!string.IsNullOrWhiteSpace(uiaBlock))
                    {
                        sb.AppendLine(uiaBlock);
                    }
                }

                // 2. Classic Win32 child HWND scan fallback when UIA returned few items
                if (uiaCount < 8)
                {
                    int childCount = 0;
                    EnumChildWindows(fg, (childHwnd, _) =>
                    {
                        if (childCount >= 25) return false;
                        if (!IsWindowVisible(childHwnd)) return true;
                        if (!GetWindowRect(childHwnd, out var cr)) return true;
                        int cw = cr.Right - cr.Left;
                        int ch = cr.Bottom - cr.Top;
                        if (cw < 8 || ch < 8) return true;

                        string cText = GetWindowTitle(childHwnd).Trim();
                        string cClass = GetWindowClassName(childHwnd);
                        if (string.IsNullOrWhiteSpace(cText) &&
                            !cClass.Contains("Button", StringComparison.OrdinalIgnoreCase) &&
                            !cClass.Contains("Edit", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (cText.Length > 60) cText = cText[..57] + "...";
                        var (cx, cy) = NormalizeCenter(cr);
                        sb.AppendLine($"  • [{cClass}] \"{cText}\" at ({cx},{cy})");
                        childCount++;
                        return true;
                    }, IntPtr.Zero);
                }
            }

            int topCount = 0;
            sb.AppendLine("Visible Open Windows:");
            EnumWindows((hWnd, _) =>
            {
                if (topCount >= 12) return false;
                if (!IsWindowVisible(hWnd) || hWnd == ownMainHwnd) return true;
                string title = GetWindowTitle(hWnd).Trim();
                if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;
                if (!GetWindowRect(hWnd, out var wr)) return true;
                if ((wr.Right - wr.Left) < 40 || (wr.Bottom - wr.Top) < 30) return true;

                if (title.Length > 70) title = title[..67] + "...";
                var (wx, wy) = NormalizeCenter(wr);
                sb.AppendLine($"  - \"{title}\" center=({wx},{wy})");
                topCount++;
                return true;
            }, IntPtr.Zero);

            return sb.ToString().TrimEnd();
        }
        catch
        {
            return "[Live Windows Screen UI Map unavailable]";
        }
    }

    private static bool IsLikelySensitiveTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        return title.Contains("1password", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("keepass", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("bitwarden", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("windows security", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("безопасность windows", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("password", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("пароль", StringComparison.OrdinalIgnoreCase);
    }

    private static string TryExtractUiAutomationMap(IntPtr fgHwnd, int vx, int vy, int vw, int vh, out int extractedCount)
    {
        extractedCount = 0;
        try
        {
            var task = Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var lines = new List<string>(64);
                var seen = new HashSet<string>(StringComparer.Ordinal);

                AutomationElement? root = AutomationElement.FromHandle(fgHwnd);
                if (root is null) return lines;

                var queue = new Queue<(AutomationElement El, int Depth)>();
                queue.Enqueue((root, 0));
                int visited = 0;

                while (queue.Count > 0 && lines.Count < 65 && visited < 420 && sw.ElapsedMilliseconds < 210)
                {
                    var (el, depth) = queue.Dequeue();
                    visited++;

                    if (depth > 0)
                    {
                        try
                        {
                            var info = el.Current;
                            if (!info.IsOffscreen)
                            {
                                var rect = info.BoundingRectangle;
                                if (!rect.IsEmpty && rect.Width >= 6 && rect.Height >= 6 && rect.Width <= vw * 1.05 && rect.Height <= vh * 1.05)
                                {
                                    double cxRaw = (rect.Left + rect.Width * 0.5 - vx) / vw * 1000.0;
                                    double cyRaw = (rect.Top + rect.Height * 0.5 - vy) / vh * 1000.0;
                                    if (cxRaw >= -5 && cxRaw <= 1005 && cyRaw >= -5 && cyRaw <= 1005)
                                    {
                                        int nx = Math.Clamp((int)Math.Round(cxRaw), 0, 1000);
                                        int ny = Math.Clamp((int)Math.Round(cyRaw), 0, 1000);
                                        string roleTag = MapControlTypeShort(info.ControlType);
                                        string label = (info.Name ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();

                                        if (string.IsNullOrEmpty(label) && info.ControlType == ControlType.Edit)
                                        {
                                            label = info.AutomationId ?? "Input";
                                        }

                                        if (roleTag is not null && (!string.IsNullOrWhiteSpace(label) || info.ControlType == ControlType.Edit || info.ControlType == ControlType.CheckBox || info.ControlType == ControlType.RadioButton))
                                        {
                                            if (label.Length > 75) label = label[..72] + "...";
                                            string stateBadge = TryReadSelectionOrToggleBadge(el, info.ControlType);
                                            string dedupKey = $"{roleTag}:{label}:{nx / 8}:{ny / 8}";
                                            if (seen.Add(dedupKey))
                                            {
                                                lines.Add($"  • [{roleTag}{stateBadge}] \"{label}\" at ({nx},{ny})");
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Element vanished mid-render; continue safely
                        }
                    }

                    if (depth < 14 && sw.ElapsedMilliseconds < 200)
                    {
                        try
                        {
                            AutomationElement? child = TreeWalker.ControlViewWalker.GetFirstChild(el);
                            int siblings = 0;
                            while (child is not null && siblings < 45 && sw.ElapsedMilliseconds < 205)
                            {
                                queue.Enqueue((child, depth + 1));
                                siblings++;
                                child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                            }
                        }
                        catch { }
                    }
                }

                return lines;
            });

            if (task.Wait(250) && task.Result.Count > 0)
            {
                extractedCount = task.Result.Count;
                return "Interactive Elements & Visible Text on Active Screen:\n" + string.Join("\n", task.Result);
            }
        }
        catch
        {
            // Ignore UIA timeout/COM errors cleanly
        }

        return string.Empty;
    }

    private static string? MapControlTypeShort(ControlType? ct)
    {
        if (ct is null) return null;
        if (ct == ControlType.Button) return "Button";
        if (ct == ControlType.Hyperlink) return "Link";
        if (ct == ControlType.Edit) return "Input";
        if (ct == ControlType.RadioButton) return "Radio";
        if (ct == ControlType.CheckBox) return "CheckBox";
        if (ct == ControlType.ComboBox) return "ComboBox";
        if (ct == ControlType.TabItem) return "Tab";
        if (ct == ControlType.MenuItem) return "Menu";
        if (ct == ControlType.ListItem) return "Item";
        if (ct == ControlType.Text) return "Text";
        return null;
    }

    private static string TryReadSelectionOrToggleBadge(AutomationElement el, ControlType? ct)
    {
        try
        {
            if (ct == ControlType.RadioButton || ct == ControlType.TabItem || ct == ControlType.ListItem)
            {
                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? sp) &&
                    sp is SelectionItemPattern sel &&
                    sel.Current.IsSelected)
                {
                    return ":SELECTED";
                }
            }
            else if (ct == ControlType.CheckBox)
            {
                if (el.TryGetCurrentPattern(TogglePattern.Pattern, out object? tp) &&
                    tp is TogglePattern tog &&
                    tog.Current.ToggleState == ToggleState.On)
                {
                    return ":CHECKED";
                }
            }
        }
        catch { }
        return string.Empty;
    }
}
