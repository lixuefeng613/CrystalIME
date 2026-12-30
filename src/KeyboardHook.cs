using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CrystalIME
{
    public sealed class KeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;

        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_MBUTTON = 0x04;
        private const int VK_XBUTTON1 = 0x05;
        private const int VK_XBUTTON2 = 0x06;

        private const int VK_CAPITAL = 0x14;
        private const int VK_SPACE = 0x20;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private readonly Action<Action> _uiDispatch;
        private readonly LowLevelKeyboardProc _hookProc;
        private IntPtr _hookId;

        private bool _lShiftDown;
        private bool _rShiftDown;
        private bool _lCtrlDown;
        private bool _rCtrlDown;
        private bool _lAltDown;
        private bool _rAltDown;
        private bool _lWinDown;
        private bool _rWinDown;

        private int _activeShiftVk;
        private bool _shiftAlone;
        private bool _shiftRepeated;
        private bool _ctrlShiftPending;
        private bool _altShiftPending;
        private bool _spaceSwitchFired;
        private bool _capsDown;

        public event Action ImeSwitchTriggered;
        public event Action CapsLockTriggered;

        public KeyboardHook(Action<Action> uiDispatch)
        {
            _uiDispatch = uiDispatch;
            _hookProc = HookCallback;
        }

        public void Install()
        {
            if (_hookId != IntPtr.Zero)
            {
                return;
            }

            IntPtr moduleHandle;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                moduleHandle = GetModuleHandle(curModule.ModuleName);
            }

            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool isUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);

                if (isDown || isUp)
                {
                    int vk = Marshal.ReadInt32(lParam);
                    ProcessKeyEvent(vk, isDown);
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private void ProcessKeyEvent(int vk, bool isDown)
        {
            if (isDown)
            {
                HandleKeyDown(vk);
            }
            else
            {
                HandleKeyUp(vk);
            }
        }

        private void HandleKeyDown(int vk)
        {
            if (vk == VK_LSHIFT || vk == VK_RSHIFT)
            {
                ReconcileStuckModifiers();
                bool alreadyDown = (vk == VK_LSHIFT) ? _lShiftDown : _rShiftDown;
                if (vk == VK_LSHIFT) _lShiftDown = true;
                else _rShiftDown = true;

                // 过滤长按 Shift 时的 auto-repeat，并标记不再视为单击切换
                if (alreadyDown)
                {
                    if (vk == _activeShiftVk)
                    {
                        _shiftRepeated = true;
                        _shiftAlone = false;
                    }
                    return;
                }

                bool otherShiftDown = (vk == VK_LSHIFT) ? _rShiftDown : _lShiftDown;
                bool ctrlDown = IsCtrlDown();
                bool altDown = IsAltDown();
                bool winDown = IsWinDown();

                if (ctrlDown && !altDown && !winDown && !otherShiftDown)
                {
                    _shiftAlone = false;
                    _ctrlShiftPending = true;
                    _altShiftPending = false;
                }
                else if (altDown && !ctrlDown && !winDown && !otherShiftDown)
                {
                    _shiftAlone = false;
                    _altShiftPending = true;
                    _ctrlShiftPending = false;
                }
                else if (!ctrlDown && !altDown && !winDown && !otherShiftDown)
                {
                    bool mouseDown = FlushAndCheckMouseDown();
                    _activeShiftVk = vk;
                    _shiftRepeated = false;
                    _shiftAlone = !mouseDown;
                    _ctrlShiftPending = false;
                    _altShiftPending = false;
                }
                else
                {
                    _shiftAlone = false;
                    _ctrlShiftPending = false;
                    _altShiftPending = false;
                }
                return;
            }

            if (vk == VK_LCONTROL || vk == VK_RCONTROL)
            {
                ReconcileStuckModifiers();
                bool alreadyDown = (vk == VK_LCONTROL) ? _lCtrlDown : _rCtrlDown;
                if (vk == VK_LCONTROL) _lCtrlDown = true;
                else _rCtrlDown = true;

                if (!alreadyDown)
                {
                    _shiftAlone = false;
                    if ((_lShiftDown || _rShiftDown) && !IsAltDown() && !IsWinDown())
                    {
                        _ctrlShiftPending = true;
                        _altShiftPending = false;
                    }
                    else
                    {
                        _ctrlShiftPending = false;
                        _altShiftPending = false;
                    }
                }
                return;
            }

            if (vk == VK_LMENU || vk == VK_RMENU)
            {
                ReconcileStuckModifiers();
                bool alreadyDown = (vk == VK_LMENU) ? _lAltDown : _rAltDown;
                if (vk == VK_LMENU) _lAltDown = true;
                else _rAltDown = true;

                if (!alreadyDown)
                {
                    _shiftAlone = false;
                    if ((_lShiftDown || _rShiftDown) && !IsCtrlDown() && !IsWinDown())
                    {
                        _altShiftPending = true;
                        _ctrlShiftPending = false;
                    }
                    else
                    {
                        _altShiftPending = false;
                        _ctrlShiftPending = false;
                    }
                }
                return;
            }

            if (vk == VK_LWIN || vk == VK_RWIN)
            {
                ReconcileStuckModifiers();
                if (vk == VK_LWIN) _lWinDown = true;
                else _rWinDown = true;

                _shiftAlone = false;
                _ctrlShiftPending = false;
                _altShiftPending = false;
                return;
            }

            // 任何非修饰键按下都会取消 Shift 单击与 Ctrl/Alt+Shift 判定
            _shiftAlone = false;
            _ctrlShiftPending = false;
            _altShiftPending = false;

            if (vk == VK_CAPITAL)
            {
                if (!_capsDown)
                {
                    _capsDown = true;
                }
                return;
            }

            if (vk == VK_SPACE)
            {
                if (_spaceSwitchFired && !IsAsyncKeyDown(VK_SPACE))
                {
                    _spaceSwitchFired = false;
                }

                if (!_spaceSwitchFired)
                {
                    ReconcileStuckModifiers();
                    bool ctrlDown = IsCtrlDown();
                    bool altDown = IsAltDown() || IsAsyncKeyDown(VK_LMENU) || IsAsyncKeyDown(VK_RMENU);
                    bool winDown = IsWinDown();
                    bool shiftDown = IsShiftDown() || IsAsyncKeyDown(VK_LSHIFT) || IsAsyncKeyDown(VK_RSHIFT);

                    if (!shiftDown && !altDown && ((ctrlDown && !winDown) || (winDown && !ctrlDown)))
                    {
                        _spaceSwitchFired = true;
                        RaiseImeSwitch();
                    }
                }
                return;
            }
        }

        private void HandleKeyUp(int vk)
        {
            if (vk == VK_LSHIFT || vk == VK_RSHIFT)
            {
                if (vk == VK_LSHIFT) _lShiftDown = false;
                else _rShiftDown = false;

                if (_ctrlShiftPending)
                {
                    _ctrlShiftPending = false;
                    _altShiftPending = false;
                    _shiftAlone = false;
                    _activeShiftVk = 0;
                    _shiftRepeated = false;
                    RaiseImeSwitch();
                    return;
                }

                if (_altShiftPending)
                {
                    _altShiftPending = false;
                    _ctrlShiftPending = false;
                    _shiftAlone = false;
                    _activeShiftVk = 0;
                    _shiftRepeated = false;
                    RaiseImeSwitch();
                    return;
                }

                ReconcileStuckModifiers();

                bool canFireSolo = _shiftAlone
                    && vk == _activeShiftVk
                    && !_shiftRepeated
                    && !IsCtrlDown()
                    && !IsAltDown()
                    && !IsWinDown()
                    && !_lShiftDown
                    && !_rShiftDown
                    && !HasMouseBeenPressedSinceDown();

                _shiftAlone = false;
                _activeShiftVk = 0;
                _shiftRepeated = false;

                if (canFireSolo)
                {
                    RaiseImeSwitch();
                }
                return;
            }

            if (vk == VK_LCONTROL || vk == VK_RCONTROL)
            {
                if (vk == VK_LCONTROL) _lCtrlDown = false;
                else _rCtrlDown = false;

                if (_ctrlShiftPending)
                {
                    _ctrlShiftPending = false;
                    RaiseImeSwitch();
                }
                return;
            }

            if (vk == VK_LMENU || vk == VK_RMENU)
            {
                if (vk == VK_LMENU) _lAltDown = false;
                else _rAltDown = false;

                if (_altShiftPending)
                {
                    _altShiftPending = false;
                    RaiseImeSwitch();
                }
                return;
            }

            if (vk == VK_LWIN || vk == VK_RWIN)
            {
                if (vk == VK_LWIN) _lWinDown = false;
                else _rWinDown = false;
                return;
            }

            if (vk == VK_SPACE)
            {
                _spaceSwitchFired = false;
                return;
            }

            if (vk == VK_CAPITAL)
            {
                if (_capsDown)
                {
                    _capsDown = false;
                    RaiseCapsLock();
                }
            }
        }

        private void ReconcileStuckModifiers()
        {
            if (_lShiftDown && !IsAsyncKeyDown(VK_LSHIFT)) _lShiftDown = false;
            if (_rShiftDown && !IsAsyncKeyDown(VK_RSHIFT)) _rShiftDown = false;
            if (_lWinDown && !IsAsyncKeyDown(VK_LWIN)) _lWinDown = false;
            if (_rWinDown && !IsAsyncKeyDown(VK_RWIN)) _rWinDown = false;
            if (_lCtrlDown && !IsAsyncKeyDown(VK_LCONTROL)) _lCtrlDown = false;
            if (_rCtrlDown && !IsAsyncKeyDown(VK_RCONTROL)) _rCtrlDown = false;
            if (_lAltDown && !IsAsyncKeyDown(VK_LMENU)) _lAltDown = false;
            if (_rAltDown && !IsAsyncKeyDown(VK_RMENU)) _rAltDown = false;
        }

        private bool IsShiftDown()
        {
            return _lShiftDown || _rShiftDown;
        }

        private bool IsCtrlDown()
        {
            return _lCtrlDown || _rCtrlDown;
        }

        private bool IsAltDown()
        {
            return _lAltDown || _rAltDown;
        }

        private bool IsWinDown()
        {
            return _lWinDown || _rWinDown;
        }

        private static bool IsAsyncKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private static bool FlushAndCheckMouseDown()
        {
            // 读取一次 GetAsyncKeyState 顺便清除历史按键状态位(0x0001)，仅返回当前是否按下
            int l = GetAsyncKeyState(VK_LBUTTON);
            int r = GetAsyncKeyState(VK_RBUTTON);
            int m = GetAsyncKeyState(VK_MBUTTON);
            int x1 = GetAsyncKeyState(VK_XBUTTON1);
            int x2 = GetAsyncKeyState(VK_XBUTTON2);
            return ((l | r | m | x1 | x2) & 0x8000) != 0;
        }

        private static bool HasMouseBeenPressedSinceDown()
        {
            int l = GetAsyncKeyState(VK_LBUTTON);
            int r = GetAsyncKeyState(VK_RBUTTON);
            int m = GetAsyncKeyState(VK_MBUTTON);
            int x1 = GetAsyncKeyState(VK_XBUTTON1);
            int x2 = GetAsyncKeyState(VK_XBUTTON2);
            return ((l | r | m | x1 | x2) & 0x8001) != 0;
        }

        private void RaiseImeSwitch()
        {
            Action handler = ImeSwitchTriggered;
            if (handler == null)
            {
                return;
            }
            if (_uiDispatch != null)
            {
                _uiDispatch(handler);
            }
            else
            {
                handler();
            }
        }

        private void RaiseCapsLock()
        {
            Action handler = CapsLockTriggered;
            if (handler == null)
            {
                return;
            }
            if (_uiDispatch != null)
            {
                _uiDispatch(handler);
            }
            else
            {
                handler();
            }
        }

        public void Dispose()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }
    }
}
