using System;
using System.Runtime.InteropServices;

namespace CrystalIME
{
    public static class ImeDetector
    {
        private const uint WM_IME_CONTROL = 0x0283;
        private const int IMC_GETCONVERSIONMODE = 0x0001;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint TimeoutMs = 80;
        private const int VK_CAPITAL = 0x14;
        private const int IME_CMODE_NATIVE = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        public static bool QueryIsChinese()
        {
            IntPtr fgHwnd = GetForegroundWindow();
            if (fgHwnd == IntPtr.Zero)
            {
                return false;
            }

            uint fgPid;
            uint tid = GetWindowThreadProcessId(fgHwnd, out fgPid);
            if (tid == 0)
            {
                return false;
            }

            IntPtr focusHwnd = fgHwnd;
            GUITHREADINFO gui = new GUITHREADINFO();
            gui.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(tid, ref gui) && gui.hwndFocus != IntPtr.Zero)
            {
                focusHwnd = gui.hwndFocus;
            }

            uint layoutTid = tid;
            if (focusHwnd != fgHwnd)
            {
                uint focusPid;
                uint focusTid = GetWindowThreadProcessId(focusHwnd, out focusPid);
                if (focusTid != 0)
                {
                    layoutTid = focusTid;
                }
            }

            IntPtr hkl = GetKeyboardLayout(layoutTid);
            int langId = unchecked((int)hkl.ToInt64()) & 0xFFFF;
            int primaryLang = langId & 0x3FF;

            // 中文 (0x04)、日文 (0x11)、韩文 (0x12) 之外的布局直接判定英文
            if (primaryLang != 0x04 && primaryLang != 0x11 && primaryLang != 0x12)
            {
                return false;
            }

            IntPtr imeWnd = ImmGetDefaultIMEWnd(focusHwnd);
            if (imeWnd == IntPtr.Zero && focusHwnd != fgHwnd)
            {
                imeWnd = ImmGetDefaultIMEWnd(fgHwnd);
            }
            if (imeWnd == IntPtr.Zero)
            {
                return false;
            }

            IntPtr openStatus;
            IntPtr openOk = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_GETOPENSTATUS),
                IntPtr.Zero,
                SMTO_ABORTIFHUNG,
                TimeoutMs,
                out openStatus);

            IntPtr convMode;
            IntPtr convOk = SendMessageTimeout(
                imeWnd,
                WM_IME_CONTROL,
                new IntPtr(IMC_GETCONVERSIONMODE),
                IntPtr.Zero,
                SMTO_ABORTIFHUNG,
                TimeoutMs,
                out convMode);

            if (openOk != IntPtr.Zero && openStatus.ToInt64() == 0)
            {
                return false;
            }

            if (convOk != IntPtr.Zero && (convMode.ToInt64() & IME_CMODE_NATIVE) != 0)
            {
                return true;
            }

            return false;
        }

        public static bool IsCapsLockOn()
        {
            return (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
        }
    }
}
