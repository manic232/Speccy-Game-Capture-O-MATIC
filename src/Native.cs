using System;
using System.Runtime.InteropServices;

namespace SpeccyCapture
{
    // Windows API calls used by the app.
    static class Native
    {
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_PRIVATE = 0x20000;
        public const uint MEM_IMAGE = 0x1000000;
        public const uint PAGE_GUARD = 0x100;
        public const uint PAGE_WRITABLE = 0x04 | 0x40; // read/write, execute/read/write (not copy-on-write)
        public const uint PAGE_READABLE = 0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80;

        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        public static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MEMORY_BASIC_INFORMATION info, IntPtr length);

        [DllImport("kernel32.dll")]
        public static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr bytesRead);

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd, minX, minY, maxX, maxY;
            public int left, top, right, bottom; // when neither minimised nor maximised
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

        [DllImport("user32.dll")]
        static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);

        // Sets where a minimised window goes when it's opened, and leaves it minimised.
        public static void SetPlacementWhenOpened(IntPtr hWnd, System.Drawing.Rectangle bounds, bool maximized)
        {
            const int SW_SHOWMINNOACTIVE = 7, WPF_RESTORETOMAXIMIZED = 2;
            var p = new WINDOWPLACEMENT();
            p.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
            if (!GetWindowPlacement(hWnd, ref p)) return;
            // These positions count from the corner of the main screen's working area, which isn't
            // the corner of the screen if the taskbar is at the top or left.
            System.Drawing.Rectangle screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds, work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            bounds.Offset(screen.X - work.X, screen.Y - work.Y);
            p.left = bounds.Left; p.top = bounds.Top; p.right = bounds.Right; p.bottom = bounds.Bottom;
            p.showCmd = SW_SHOWMINNOACTIVE;
            p.flags = maximized ? WPF_RESTORETOMAXIMIZED : 0;
            SetWindowPlacement(hWnd, ref p);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);

        // True if the process has a standard dialog box (such as a confirmation prompt) open.
        public static bool HasDialogOpen(int processId)
        {
            bool found = false;
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != processId || !IsWindowVisible(h)) return true;
                var name = new System.Text.StringBuilder(64);
                GetClassName(h, name, name.Capacity);
                if (name.ToString() == "#32770") { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint period);
    }
}
