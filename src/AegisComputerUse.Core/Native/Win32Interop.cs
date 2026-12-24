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

    public const int SW_RESTORE = 9;

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHGetKnownFolderPath(in Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string? TryGetSystemDownloadsFolder()
    {
        IntPtr pszPath = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(in FolderIdDownloads, 0, IntPtr.Zero, out pszPath) == 0 && pszPath != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(pszPath);
            }
        }
        catch { }
        finally
        {
            if (pszPath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pszPath);
        }
        return null;
    }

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

    public static bool IsCurrentProcessOrHelperWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hWnd, out uint pid);
        if (pid == (uint)Environment.ProcessId)
            return true;

        string title = GetWindowTitle(hWnd);
        if (title.Contains("Aegis Gateway", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Antigravity Gateway", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Aegis Computer Use", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    public static string GetWindowProcessName(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return string.Empty;
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return string.Empty;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool BringWindowToFrontReliable(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd))
            return false;

        try
        {
            if (IsIconic(targetHwnd))
            {
                ShowWindow(targetHwnd, SW_RESTORE);
            }

            IntPtr fg = GetForegroundWindow();
            if (fg == targetHwnd)
                return true;

            uint currentThread = GetCurrentThreadId();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(targetHwnd, out _);

            bool attachedFg = false;
            bool attachedTarget = false;
            try
            {
                if (fgThread != 0 && fgThread != currentThread)
                    attachedFg = AttachThreadInput(currentThread, fgThread, true);
                if (targetThread != 0 && targetThread != currentThread && targetThread != fgThread)
                    attachedTarget = AttachThreadInput(currentThread, targetThread, true);

                BringWindowToTop(targetHwnd);
                SetForegroundWindow(targetHwnd);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
                if (attachedFg) AttachThreadInput(currentThread, fgThread, false);
            }

            return GetForegroundWindow() == targetHwnd;
        }
        catch
        {
            return false;
        }
    }

    private static readonly (string CyrStem, string LatTarget)[] UniversalAppPhoneticStems =
    [
        ("хром", "chrome"), ("гугл", "chrome"), ("яндекс", "browser"), ("опер", "opera"),
        ("брейв", "brave"), ("вивальд", "vivaldi"), ("фаерфокс", "firefox"), ("мозилл", "firefox"),
        ("эдж", "msedge"), ("телеграм", "telegram"), ("дискорд", "discord"), ("ватсап", "whatsapp"),
        ("слак", "slack"), ("стим", "steam"), ("спотиф", "spotify"), ("обсидиан", "obsidian"),
        ("фигм", "figma"), ("блендер", "blender"), ("фотошоп", "photoshop"), ("иллюстрат", "illustrator"),
        ("ворд", "winword"), ("эксел", "excel"), ("пауэрпоинт", "powerpnt"), ("аутлук", "outlook"),
        ("блокнот", "notepad"), ("проводник", "explorer"), ("терминал", "windowsterminal"),
        ("студи", "devenv"), ("райдер", "rider"), ("вскод", "code"), ("постман", "postman"),
        ("акробат", "acrobat"), ("телега", "telegram")
    ];

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "browser", "yandex", "arc", "waterfox", "zen", "thorium", "floorp"
    };

    private static readonly HashSet<string> PromptStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "открыт", "открыта", "открыто", "открыты", "открой", "закрой", "найди", "найти", "скачай", "скачать",
        "сохрани", "сохранить", "перенеси", "скопируй", "папка", "папку", "папке", "папки", "путь", "пути",
        "файл", "файлы", "файлов", "фото", "фотографии", "картинки", "изображения", "тетради", "тетрадь",
        "экран", "экране", "окно", "окне", "программа", "программе", "приложение", "приложении", "сейчас",
        "нужно", "надо", "чтобы", "которые", "который", "которая", "котором", "которой", "через", "после",
        "сделай", "сделать", "нажми", "кликни", "перейди", "зайди", "посмотри", "проверь", "список", "текст"
    };

    private static int ScoreWindowAgainstTokens(string titleLower, string procLower, string cls, string rawQueryLower, IReadOnlyList<string> tokens)
    {
        int score = 0;

        if (!string.IsNullOrEmpty(rawQueryLower) && rawQueryLower.Length <= 64)
        {
            if (titleLower.Equals(rawQueryLower, StringComparison.Ordinal)) score += 140;
            else if (titleLower.Contains(rawQueryLower, StringComparison.Ordinal)) score += 95;
            if (!string.IsNullOrEmpty(procLower) && procLower.Equals(rawQueryLower, StringComparison.Ordinal)) score += 110;
        }

        foreach (string tok in tokens)
        {
            if (tok.Length < 2) continue;

            if (tok is "браузер" or "браузере" or "browser")
            {
                if (BrowserProcessNames.Contains(procLower)) score += 80;
                continue;
            }

            if (titleLower.Contains(tok, StringComparison.Ordinal)) score += 65;
            if (!string.IsNullOrEmpty(procLower) && (procLower.Contains(tok, StringComparison.Ordinal) || tok.Contains(procLower, StringComparison.Ordinal)))
                score += 70;

            // Inflection-tolerant stem match (>=4 chars handles Russian cases: "яндексе"->"яндекс", "блендере"->"блендер", "обсидиане"->"обсидиан", etc.)
            if (tok.Length >= 5)
            {
                string stem = tok[..Math.Max(4, tok.Length - 2)];
                if (titleLower.Contains(stem, StringComparison.Ordinal)) score += 45;
                if (!string.IsNullOrEmpty(procLower) && procLower.Contains(stem, StringComparison.Ordinal)) score += 50;
            }

            foreach (var (cyrStem, latTarget) in UniversalAppPhoneticStems)
            {
                if (tok.StartsWith(cyrStem, StringComparison.Ordinal))
                {
                    if (procLower.Contains(latTarget, StringComparison.Ordinal) || titleLower.Contains(latTarget, StringComparison.Ordinal))
                        score += 85;
                    else if (latTarget == "telegram" && BrowserProcessNames.Contains(procLower))
                        score += 30;
                }
            }

            if ((tok.StartsWith("проводник", StringComparison.Ordinal) || tok == "explorer") && cls == "CabinetWClass")
                score += 80;
        }

        return score;
    }

    private static List<string> ExtractAppQueryTokens(string text, bool stripFilePaths)
    {
        string cleaned = text.ToLowerInvariant();
        if (stripFilePaths)
        {
            // Strip explicit Windows drive paths (e.g. D:\Тервер\...) so destination folder names aren't confused with source app names
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[a-zа-я]:\\[^\s,"";'<>|]*", " ");
        }

        var result = new List<string>(12);
        var sb = new StringBuilder();
        foreach (char ch in cleaned)
        {
            if (char.IsLetterOrDigit(ch) || ch is '+' or '#' or '-' or '_')
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0)
            {
                FlushToken(sb, result);
            }
        }
        if (sb.Length > 0) FlushToken(sb, result);
        return result;

        static void FlushToken(StringBuilder b, List<string> list)
        {
            string tok = b.ToString().Trim('-', '_');
            b.Clear();
            if (tok.Length >= 3 && !PromptStopWords.Contains(tok) && !list.Contains(tok))
                list.Add(tok);
        }
    }

    public static bool TryFocusWindowByQuery(string? query, out string matchedDescription)
    {
        matchedDescription = string.Empty;
        if (string.IsNullOrWhiteSpace(query))
            return false;

        string q = query.Trim().ToLowerInvariant();
        List<string> tokens = ExtractAppQueryTokens(q, stripFilePaths: false);
        if (tokens.Count == 0 && q.Length >= 2)
            tokens.Add(q);

        IntPtr bestHwnd = IntPtr.Zero;
        int bestScore = 0;
        string bestDesc = string.Empty;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsCurrentProcessOrHelperWindow(hWnd))
                return true;

            string title = GetWindowTitle(hWnd).Trim();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager")
                return true;

            string cls = GetWindowClassName(hWnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
                return true;

            bool iconic = IsIconic(hWnd);
            if (!iconic && GetWindowRect(hWnd, out var wr))
            {
                if ((wr.Right - wr.Left) < 80 || (wr.Bottom - wr.Top) < 60)
                    return true;
            }

            string proc = GetWindowProcessName(hWnd);
            int score = ScoreWindowAgainstTokens(title.ToLowerInvariant(), proc.ToLowerInvariant(), cls, q, tokens);
            if (score > 0 && !iconic) score += 10;

            if (score > bestScore)
            {
                bestScore = score;
                bestHwnd = hWnd;
                bestDesc = string.IsNullOrEmpty(proc) ? title : $"{title} ({proc})";
            }
            return true;
        }, IntPtr.Zero);

        if (bestHwnd == IntPtr.Zero || bestScore <= 0)
            return false;

        BringWindowToFrontReliable(bestHwnd);
        matchedDescription = bestDesc;
        return true;
    }

    public static bool TryAutoFocusMentionedWindowFromPrompt(string? userPrompt, out string focusedDescription)
    {
        focusedDescription = string.Empty;
        if (string.IsNullOrWhiteSpace(userPrompt))
            return false;

        // Only auto-raise when Aegis itself currently holds foreground focus (because user just typed in Aegis)
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && !IsCurrentProcessOrHelperWindow(fg))
            return false;

        List<string> tokens = ExtractAppQueryTokens(userPrompt, stripFilePaths: true);
        if (tokens.Count == 0)
            return false;

        IntPtr bestHwnd = IntPtr.Zero;
        int bestScore = 0;
        string bestDesc = string.Empty;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsCurrentProcessOrHelperWindow(hWnd))
                return true;

            string title = GetWindowTitle(hWnd).Trim();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager")
                return true;

            string cls = GetWindowClassName(hWnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
                return true;

            bool iconic = IsIconic(hWnd);
            if (!iconic && GetWindowRect(hWnd, out var wr))
            {
                if ((wr.Right - wr.Left) < 100 || (wr.Bottom - wr.Top) < 80)
                    return true;
            }

            string proc = GetWindowProcessName(hWnd);
            int score = ScoreWindowAgainstTokens(title.ToLowerInvariant(), proc.ToLowerInvariant(), cls, string.Empty, tokens);
            if (score >= 45)
            {
                if (!iconic) score += 10;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestHwnd = hWnd;
                    bestDesc = string.IsNullOrEmpty(proc) ? title : $"{title} ({proc})";
                }
            }
            return true;
        }, IntPtr.Zero);

        if (bestHwnd == IntPtr.Zero || bestScore < 45)
            return false;

        BringWindowToFrontReliable(bestHwnd);
        focusedDescription = bestDesc;
        return true;
    }

    private static IntPtr FindTopmostNonAegisWindow()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd) || IsCurrentProcessOrHelperWindow(hWnd))
                return true;

            string cls = GetWindowClassName(hWnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
                return true;

            string title = GetWindowTitle(hWnd).Trim();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager")
                return true;

            if (!GetWindowRect(hWnd, out var wr) || (wr.Right - wr.Left) < 100 || (wr.Bottom - wr.Top) < 80)
                return true;

            found = hWnd;
            return false;
        }, IntPtr.Zero);
        return found;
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

            var sb = new StringBuilder(3072);
            sb.AppendLine("[Live Windows Screen UI Map — Browser DOM + Exact Coordinates 0..1000]");

            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || IsCurrentProcessOrHelperWindow(fg))
            {
                IntPtr topTarget = FindTopmostNonAegisWindow();
                if (topTarget != IntPtr.Zero)
                    fg = topTarget;
            }

            if (fg != IntPtr.Zero && !IsCurrentProcessOrHelperWindow(fg) && GetWindowRect(fg, out var fgRect))
            {
                string fgTitle = GetWindowTitle(fg);
                string fgProc = GetWindowProcessName(fg);
                var (fcx, fcy) = NormalizeCenter(fgRect);
                string procSuffix = string.IsNullOrEmpty(fgProc) ? string.Empty : $" (app: {fgProc})";
                sb.AppendLine($"Active Window: \"{fgTitle}\"{procSuffix} center=({fcx},{fcy})");

                // 1. Fast time-bounded Windows UI Automation DOM/Accessibility scan (captures Chrome/Edge/Telegram/YouTube/Web Quizzes/WPF/Electron buttons, photos, links, inputs & text!)
                int uiaCount = 0;
                if (!IsLikelySensitiveTitle(fgTitle))
                {
                    string uiaBlock = TryExtractUiAutomationMap(fg, fgRect, vx, vy, vw, vh, out uiaCount);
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
            sb.AppendLine("Visible Open Windows (use focus_window to switch cleanly without clicking taskbar):");
            EnumWindows((hWnd, _) =>
            {
                if (topCount >= 12) return false;
                if (!IsWindowVisible(hWnd) || IsCurrentProcessOrHelperWindow(hWnd)) return true;
                string title = GetWindowTitle(hWnd).Trim();
                if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;
                string cls = GetWindowClassName(hWnd);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return true;
                if (!GetWindowRect(hWnd, out var wr)) return true;
                if ((wr.Right - wr.Left) < 40 || (wr.Bottom - wr.Top) < 30) return true;

                string proc = GetWindowProcessName(hWnd);
                if (title.Length > 70) title = title[..67] + "...";
                var (wx, wy) = NormalizeCenter(wr);
                string procTag = string.IsNullOrEmpty(proc) ? string.Empty : $" [{proc}]";
                sb.AppendLine($"  - \"{title}\"{procTag} center=({wx},{wy})");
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

    private static string TryExtractUiAutomationMap(IntPtr fgHwnd, RECT fgRect, int vx, int vy, int vw, int vh, out int extractedCount)
    {
        extractedCount = 0;
        try
        {
            var task = Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var highPriorityLines = new List<string>(48);
                var normalLines = new List<string>(64);
                var sidebarChatLines = new List<string>(12);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var seenPhotoBuckets = new HashSet<string>(StringComparer.Ordinal);

                AutomationElement? root = AutomationElement.FromHandle(fgHwnd);
                if (root is null) return new List<string>();

                int winLeft = fgRect.Left;
                int winWidth = Math.Max(100, fgRect.Right - fgRect.Left);
                int winHeight = Math.Max(100, fgRect.Bottom - fgRect.Top);
                double leftSidebarCutoffX = winLeft + winWidth * 0.35;

                // 1. Fast universal photo/media/thumbnail & scrollable container scan across ANY desktop or web application (WPF, Win32, Qt, Electron, Browsers, Viewers, Office, IDEs)
                try
                {
                    AutomationElement? contentContainer = root.FindFirst(
                        TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)) ?? root;

                    if (sw.ElapsedMilliseconds < 150)
                    {
                        var cRect = contentContainer.Current.BoundingRectangle;
                        double cTop = cRect.IsEmpty ? fgRect.Top + 48 : cRect.Top;
                        double cBottom = cRect.IsEmpty ? fgRect.Bottom : cRect.Bottom;
                        double cW = cRect.IsEmpty ? winWidth : Math.Max(100, cRect.Width);
                        double cH = cRect.IsEmpty ? winHeight : Math.Max(100, cRect.Height);

                        AutomationElementCollection imgs = contentContainer.FindAll(
                            TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image));

                        int offscreenAbove = 0;
                        int offscreenBelow = 0;
                        int onscreenPhotos = 0;

                        foreach (AutomationElement img in imgs)
                        {
                            if (sw.ElapsedMilliseconds > 185) break;
                            try
                            {
                                var ir = img.Current.BoundingRectangle;
                                if (ir.IsEmpty || ir.Width < 68 || ir.Height < 68) continue;
                                if (ir.Width >= cW * 0.90 && ir.Height >= cH * 0.80) continue;

                                bool inViewportY = ir.Bottom > cTop + 8 && ir.Top < cBottom - 8;
                                if (!img.Current.IsOffscreen && inViewportY)
                                {
                                    double cxRaw = (ir.Left + ir.Width * 0.5 - vx) / vw * 1000.0;
                                    double cyRaw = (ir.Top + ir.Height * 0.5 - vy) / vh * 1000.0;
                                    if (cxRaw is >= -5 and <= 1005 && cyRaw is >= -5 and <= 1005)
                                    {
                                        int nx = Math.Clamp((int)Math.Round(cxRaw), 0, 1000);
                                        int ny = Math.Clamp((int)Math.Round(cyRaw), 0, 1000);
                                        string bucket = $"{nx / 24}:{ny / 24}";
                                        if (seenPhotoBuckets.Add(bucket) && onscreenPhotos < 18)
                                        {
                                            string imgName = (img.Current.Name ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
                                            if (string.IsNullOrWhiteSpace(imgName)) imgName = "Image / Media item";
                                            if (imgName.Length > 60) imgName = imgName[..57] + "...";
                                            highPriorityLines.Add($"  • [Image {(int)ir.Width}x{(int)ir.Height}] \"{imgName}\" at ({nx},{ny})");
                                            onscreenPhotos++;
                                        }
                                    }
                                }
                                else if (ir.Left >= leftSidebarCutoffX - 30)
                                {
                                    if (ir.Bottom <= cTop + 12) offscreenAbove++;
                                    else if (ir.Top >= cBottom - 12) offscreenBelow++;
                                }
                            }
                            catch { }
                        }

                        int scrollTargetNx = Math.Clamp((int)Math.Round((winLeft + winWidth * 0.64 - vx) / vw * 1000.0), 0, 1000);
                        int scrollTargetNy = Math.Clamp((int)Math.Round((fgRect.Top + winHeight * 0.50 - vy) / vh * 1000.0), 0, 1000);

                        if (offscreenBelow > 0)
                        {
                            highPriorityLines.Add($"  • [OffscreenContentBelow] \"{offscreenBelow} image/media item(s) exist BELOW current view in active workspace — call scroll_at(x={scrollTargetNx}, y={scrollTargetNy}, direction='down', magnitude=7) to reveal them\" at ({scrollTargetNx},{scrollTargetNy})");
                        }
                        if (offscreenAbove > 0)
                        {
                            highPriorityLines.Add($"  • [OffscreenContentAbove] \"{offscreenAbove} image/media item(s) exist ABOVE current view in active workspace — call scroll_at(x={scrollTargetNx}, y={scrollTargetNy}, direction='up', magnitude=7) to reveal them\" at ({scrollTargetNx},{scrollTargetNy})");
                        }
                    }
                }
                catch { }

                // 2. Breadth-first interactive controls & text scan across the active window
                var queue = new Queue<(AutomationElement El, int Depth)>();
                queue.Enqueue((root, 0));
                int visited = 0;

                while (queue.Count > 0 && (highPriorityLines.Count + normalLines.Count) < 88 && visited < 1350 && sw.ElapsedMilliseconds < 310)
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
                                        string clsName = info.ClassName ?? string.Empty;
                                        string? roleTag = MapControlTypeShort(info.ControlType);
                                        string label = (info.Name ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();

                                        if (string.IsNullOrEmpty(label) && info.ControlType == ControlType.Edit)
                                        {
                                            label = info.AutomationId ?? "Input";
                                        }

                                        // Detect custom clickable media containers in web messengers (e.g. div.media-inner / Album / Photo)
                                        if (roleTag is null &&
                                            rect.Width >= 68 && rect.Height >= 68 &&
                                            rect.Width < winWidth * 0.88 && rect.Height < winHeight * 0.80 &&
                                            (clsName.Contains("media-inner", StringComparison.OrdinalIgnoreCase) ||
                                             clsName.Contains("media-photo", StringComparison.OrdinalIgnoreCase) ||
                                             clsName.Contains("Album", StringComparison.Ordinal)))
                                        {
                                            string bucket = $"{nx / 24}:{ny / 24}";
                                            if (seenPhotoBuckets.Add(bucket))
                                            {
                                                highPriorityLines.Add($"  • [Photo {(int)rect.Width}x{(int)rect.Height}] \"{(string.IsNullOrWhiteSpace(label) ? "Photo / Media item" : label)}\" at ({nx},{ny})");
                                            }
                                        }
                                        else if (roleTag == "Photo")
                                        {
                                            if (rect.Width >= 68 && rect.Height >= 68 && rect.Width < winWidth * 0.88 && rect.Height < winHeight * 0.80)
                                            {
                                                string bucket = $"{nx / 24}:{ny / 24}";
                                                if (seenPhotoBuckets.Add(bucket))
                                                {
                                                    string pName = string.IsNullOrWhiteSpace(label) ? "Photo / Image" : label;
                                                    if (pName.Length > 60) pName = pName[..57] + "...";
                                                    highPriorityLines.Add($"  • [Photo {(int)rect.Width}x{(int)rect.Height}] \"{pName}\" at ({nx},{ny})");
                                                }
                                            }
                                        }
                                        else if (roleTag is not null && (!string.IsNullOrWhiteSpace(label) || info.ControlType == ControlType.Edit || info.ControlType == ControlType.CheckBox || info.ControlType == ControlType.RadioButton))
                                        {
                                            if (label.Length > 75) label = label[..72] + "...";
                                            string stateBadge = TryReadSelectionOrToggleBadge(el, info.ControlType);

                                            bool isLeftSidebarNavRow =
                                                winWidth >= 520 &&
                                                rect.Right <= leftSidebarCutoffX + 24 &&
                                                rect.Height <= 96 &&
                                                (info.ControlType == ControlType.ListItem ||
                                                 info.ControlType == ControlType.TreeItem ||
                                                 clsName.Contains("ListItem", StringComparison.OrdinalIgnoreCase) ||
                                                 clsName.Contains("TreeItem", StringComparison.OrdinalIgnoreCase) ||
                                                 clsName.Contains("sidebar", StringComparison.OrdinalIgnoreCase) ||
                                                 clsName.Contains("nav", StringComparison.OrdinalIgnoreCase) ||
                                                 clsName.Contains("fullName", StringComparison.OrdinalIgnoreCase) ||
                                                 clsName.Contains("chat-item", StringComparison.OrdinalIgnoreCase));

                                            string effectiveRole = isLeftSidebarNavRow ? "LeftSidebarNav" : (roleTag + stateBadge);
                                            string dedupKey = $"{effectiveRole}:{label}:{nx / 8}:{ny / 8}";
                                            if (seen.Add(dedupKey))
                                            {
                                                string line = $"  • [{effectiveRole}] \"{label}\" at ({nx},{ny})";
                                                bool isActionPriority =
                                                    info.ControlType == ControlType.MenuItem ||
                                                    label.Contains("Download", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Скачать", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Save", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Сохран", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Close", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Закрыть", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Next", StringComparison.OrdinalIgnoreCase) ||
                                                    label.Contains("Previous", StringComparison.OrdinalIgnoreCase);

                                                if (isActionPriority)
                                                    highPriorityLines.Add(line);
                                                else if (isLeftSidebarNavRow)
                                                {
                                                    if (sidebarChatLines.Count < 8)
                                                        sidebarChatLines.Add(line);
                                                }
                                                else
                                                {
                                                    normalLines.Add(line);
                                                }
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

                    if (depth < 16 && sw.ElapsedMilliseconds < 295)
                    {
                        try
                        {
                            AutomationElement? child = TreeWalker.ControlViewWalker.GetFirstChild(el);
                            int siblings = 0;
                            while (child is not null && siblings < 65 && sw.ElapsedMilliseconds < 300)
                            {
                                queue.Enqueue((child, depth + 1));
                                siblings++;
                                child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                            }
                        }
                        catch { }
                    }
                }

                var combined = new List<string>(highPriorityLines.Count + normalLines.Count + sidebarChatLines.Count);
                combined.AddRange(highPriorityLines);
                combined.AddRange(normalLines);
                combined.AddRange(sidebarChatLines);
                return combined;
            });

            if (task.Wait(350) && task.Result.Count > 0)
            {
                extractedCount = task.Result.Count;
                return "Interactive Elements & Visible Media/Text on Active Screen:\n" + string.Join("\n", task.Result);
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
        if (ct == ControlType.TreeItem) return "TreeItem";
        if (ct == ControlType.DataItem) return "Row";
        if (ct == ControlType.Slider) return "Slider";
        if (ct == ControlType.SplitButton) return "Button";
        if (ct == ControlType.Image) return "Photo";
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
