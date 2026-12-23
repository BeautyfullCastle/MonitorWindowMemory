using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MWM
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    /// <summary>한 창의 식별자와 저장 시점의 배치입니다.</summary>
    public class WindowInfo
    {
        const int FieldCount = 12;

        /// <summary>창 핸들입니다. 같은 로그인 세션 안에서만 유효합니다.</summary>
        public long Handle;
        /// <summary>창을 소유한 프로세스 ID 입니다. 핸들 재사용으로 다른 창에 적용되는 것을 막는 데 씁니다.</summary>
        public uint Pid;
        /// <summary>GetWindowPlacement 결과입니다. rcNormalPosition 은 작업 영역 좌표입니다.</summary>
        public WINDOWPLACEMENT Placement;
        /// <summary>GetWindowRect 결과입니다. 최대화 창이 어느 모니터에 있는지 비교하는 데 씁니다.</summary>
        public RECT Rect;

        /// <summary>상태 파일 한 줄로 직렬화합니다.</summary>
        public string ToLine()
        {
            RECT normal = Placement.rcNormalPosition;
            return string.Join(",", new long[] {
                Handle, Pid, Placement.flags, Placement.showCmd,
                normal.Left, normal.Top, normal.Right, normal.Bottom,
                Rect.Left, Rect.Top, Rect.Right, Rect.Bottom });
        }

        /// <summary><see cref="ToLine"/> 형식의 한 줄을 복원합니다.</summary>
        /// <returns>필드 개수가 맞지 않으면 null 입니다. 숫자가 아니면 <see cref="FormatException"/> 이 발생합니다.</returns>
        public static WindowInfo Parse(string line)
        {
            string[] fields = line.Split(',');
            if (fields.Length != FieldCount) return null;
            int[] n = new int[FieldCount];
            for (int i = 2; i < FieldCount; i++) n[i] = int.Parse(fields[i]);
            WindowInfo window = new WindowInfo();
            window.Handle = long.Parse(fields[0]);
            window.Pid = uint.Parse(fields[1]);
            window.Placement.flags = n[2];
            window.Placement.showCmd = n[3];
            window.Placement.rcNormalPosition = new RECT { Left = n[4], Top = n[5], Right = n[6], Bottom = n[7] };
            window.Rect = new RECT { Left = n[8], Top = n[9], Right = n[10], Bottom = n[11] };
            return window;
        }
    }

    public static class Native
    {
        const int SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
        const int DWMWA_CLOAKED = 14;
        const uint MONITORINFOF_PRIMARY = 1;
        const int ClassNameMax = 256;
        static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        static readonly uint SelfPid = (uint)Process.GetCurrentProcess().Id;
        static readonly int PlacementSize = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
        static readonly HashSet<string> ShellClasses = new HashSet<string> { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO monitor);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

        /// <summary>현재 전경 창의 핸들을 반환합니다.</summary>
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        /// <summary>지정한 창을 전경으로 되돌립니다. OS 가 전경 전환을 막으면 false 를 반환합니다.</summary>
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>현재 스레드를 Per-Monitor V2 DPI 인식으로 전환해 실제 픽셀 좌표를 다루게 합니다.</summary>
        /// <returns>전환에 성공하면 true 입니다. Windows 10 1703 미만이면 false 입니다.</returns>
        public static bool EnableDpi()
        {
            try { return SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) != IntPtr.Zero; }
            catch (EntryPointNotFoundException) { return false; }
        }

        /// <summary>연결된 모니터의 위치, 해상도, 주 모니터 여부를 좌표 순으로 이어 붙인 문자열을 반환합니다.</summary>
        /// <remarks>DISPLAYn 번호는 재연결 때마다 바뀔 수 있어 시그니처에 넣지 않습니다.</remarks>
        public static string GetSignature()
        {
            SortedDictionary<long, string> parts = new SortedDictionary<long, string>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMonitor, IntPtr hdc, ref RECT clip, IntPtr data)
            {
                MONITORINFO monitor = new MONITORINFO();
                monitor.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfo(hMonitor, ref monitor)) return true;
                RECT bounds = monitor.rcMonitor;
                string primary = (monitor.dwFlags & MONITORINFOF_PRIMARY) != 0 ? "P" : "";
                parts[((long)bounds.Left << 32) + bounds.Top] = string.Format("{0},{1},{2}x{3}{4}",
                    bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, primary);
                return true;
            }, IntPtr.Zero);
            return string.Join("|", parts.Values);
        }

        /// <summary>복구 대상이 될 수 있는 최상위 창의 현재 배치를 수집합니다.</summary>
        /// <remarks>보이지 않거나, 제목이 없거나, 다른 가상 데스크톱에 숨겨진(cloaked) 창과 셸 창, 자기 자신은 제외합니다.</remarks>
        public static List<WindowInfo> GetWindows()
        {
            List<WindowInfo> windows = new List<WindowInfo>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                WindowInfo window = Capture(hWnd);
                if (window != null) windows.Add(window);
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        static WindowInfo Capture(IntPtr hWnd)
        {
            if (!IsWindowVisible(hWnd) || GetWindowTextLength(hWnd) == 0 || IsCloaked(hWnd)) return null;
            StringBuilder name = new StringBuilder(ClassNameMax);
            GetClassName(hWnd, name, name.Capacity);
            if (ShellClasses.Contains(name.ToString())) return null;
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid == SelfPid) return null;

            WindowInfo window = new WindowInfo();
            window.Handle = hWnd.ToInt64();
            window.Pid = pid;
            window.Placement.length = PlacementSize;
            if (!GetWindowPlacement(hWnd, ref window.Placement) || !GetWindowRect(hWnd, out window.Rect)) return null;
            return window;
        }

        static bool IsCloaked(IntPtr hWnd)
        {
            int cloaked;
            return DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0;
        }

        /// <summary>창이 저장된 배치와 다르면 저장된 배치로 되돌립니다.</summary>
        /// <param name="saved">같은 모니터 구성에서 저장된 배치입니다. HWND 와 PID 가 모두 현재 창과 일치해야 적용됩니다.</param>
        /// <returns>창을 실제로 옮겼으면 true 입니다. 최대화 창을 복구하면 그 창이 활성화됩니다.</returns>
        public static bool Restore(WindowInfo saved)
        {
            IntPtr hWnd = new IntPtr(saved.Handle);
            WINDOWPLACEMENT current;
            if (!Differs(hWnd, saved, out current)) return false;

            WINDOWPLACEMENT target = saved.Placement;
            target.length = PlacementSize;
            target.ptMinPosition = current.ptMinPosition;
            target.ptMaxPosition = current.ptMaxPosition;
            bool maximize = target.showCmd == SW_SHOWMAXIMIZED;
            // 최대화 창은 대상 모니터에서 일반 상태로 먼저 놓아야 그 모니터 기준으로 다시 최대화됨
            if (maximize || target.showCmd == SW_SHOWNORMAL) target.showCmd = SW_SHOWNOACTIVATE;
            else if (target.showCmd == SW_SHOWMINIMIZED) target.showCmd = SW_SHOWMINNOACTIVE;
            if (IsZoomed(hWnd)) Unzoom(hWnd, current);
            if (!SetWindowPlacement(hWnd, ref target)) return false;
            if (maximize) ShowWindow(hWnd, SW_SHOWMAXIMIZED);
            return true;
        }

        static bool Differs(IntPtr hWnd, WindowInfo saved, out WINDOWPLACEMENT current)
        {
            current = new WINDOWPLACEMENT();
            current.length = PlacementSize;
            if (!IsWindow(hWnd) || IsHungAppWindow(hWnd)) return false;
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid != saved.Pid) return false;
            RECT rect;
            if (!GetWindowPlacement(hWnd, ref current) || !GetWindowRect(hWnd, out rect)) return false;
            return current.showCmd != saved.Placement.showCmd
                || !Same(current.rcNormalPosition, saved.Placement.rcNormalPosition)
                || !Same(rect, saved.Rect);
        }

        // 최대화를 푸는 SetWindowPlacement 는 rcNormalPosition 을 무시하므로 제자리에서 먼저 풀어 둠
        static void Unzoom(IntPtr hWnd, WINDOWPLACEMENT current)
        {
            current.flags = 0;
            current.showCmd = SW_SHOWNORMAL;
            SetWindowPlacement(hWnd, ref current);
        }

        static bool Same(RECT a, RECT b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }
    }

    /// <summary>디스플레이 변경과 절전 진입/복귀 브로드캐스트를 받아 플래그로 남기는 숨김 최상위 창입니다.</summary>
    /// <remarks>메시지 전용 창(HWND_MESSAGE)은 브로드캐스트를 못 받으므로 일반 최상위 창으로 만듭니다.<br/>플래그는 읽는 쪽에서 false 로 되돌립니다.</remarks>
    public class EventWindow : NativeWindow
    {
        const int WM_DISPLAYCHANGE = 0x007E, WM_POWERBROADCAST = 0x0218;
        const int PBT_APMSUSPEND = 0x4, PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12;

        /// <summary>WM_DISPLAYCHANGE 를 받으면 true 가 됩니다.</summary>
        public bool DisplayChanged;
        /// <summary>절전 진입 직전 알림을 받으면 true 가 됩니다.</summary>
        public bool Suspending;
        /// <summary>절전 복귀 알림을 받으면 true 가 됩니다.</summary>
        public bool Resumed;

        /// <summary>숨김 창 핸들을 만듭니다. 메시지 루프가 도는 스레드에서 생성해야 합니다.</summary>
        public EventWindow() { CreateHandle(new CreateParams()); }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_DISPLAYCHANGE) DisplayChanged = true;
            else if (message.Msg == WM_POWERBROADCAST) OnPower(message.WParam.ToInt32());
            base.WndProc(ref message);
        }

        void OnPower(int code)
        {
            if (code == PBT_APMSUSPEND) Suspending = true;
            else if (code == PBT_APMRESUMESUSPEND || code == PBT_APMRESUMEAUTOMATIC) Resumed = true;
        }
    }
}
