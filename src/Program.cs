using System;
using System.Threading;
using System.Windows.Forms;

namespace CrystalIME
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\CrystalIME_SingleInstance_Mutex";

        [STAThread]
        private static void Main(string[] args)
        {
            NativeMethods.EnableDpiAwareness();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (CrystalAppContext context = new CrystalAppContext(args))
                {
                    Application.Run(context);
                }
            }
        }
    }

    internal sealed class CrystalAppContext : ApplicationContext
    {
        private const int ImeFirstDelayMs = 55;
        private const int ImeRecheckDelayMs = 90;
        private const int CapsDelayMs = 30;
        private const int StartupTestDelayMs = 120;

        private readonly Control _uiInvoker;
        private readonly ConfigManager _configManager;
        private readonly CrystalTileHud _hud;
        private readonly KeyboardHook _hook;
        private readonly TrayController _tray;

        private readonly System.Windows.Forms.Timer _imeTimer;
        private readonly System.Windows.Forms.Timer _capsTimer;
        private System.Windows.Forms.Timer _startupTestTimer;

        private AppConfig _config;
        private bool? _lastKnownIsChinese;
        private bool? _isChineseBeforeSwitch;
        private int _imeCheckPhase;
        private int _switchGeneration;
        private bool _disposed;

        public CrystalAppContext(string[] args)
        {
            _uiInvoker = new Control();
            IntPtr dummyHandle = _uiInvoker.Handle;
            if (dummyHandle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to create UI message window.");
            }

            _configManager = new ConfigManager(DispatchToUi);
            _config = _configManager.Load();
            _lastKnownIsChinese = ImeDetector.QueryIsChinese();

            _hud = new CrystalTileHud(_config);

            _imeTimer = new System.Windows.Forms.Timer();
            _imeTimer.Tick += OnImeTimerTick;

            _capsTimer = new System.Windows.Forms.Timer();
            _capsTimer.Interval = CapsDelayMs;
            _capsTimer.Tick += OnCapsTimerTick;

            _tray = new TrayController(
                _config,
                _configManager.ConfigPath,
                OnTestState,
                OnThemeSelected,
                OnShowCapsChanged,
                OnReloadConfig,
                OnExitRequested);

            _configManager.ConfigChanged += OnConfigChanged;
            _configManager.StartWatching();

            _hook = new KeyboardHook(DispatchToUi);
            _hook.ImeSwitchTriggered += OnImeSwitchTriggered;
            _hook.CapsLockTriggered += OnCapsLockTriggered;
            _hook.Install();

            ScheduleStartupTestIfNeeded(args);
        }

        private void ScheduleStartupTestIfNeeded(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return;
            }

            HudSnapshot? target = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--test-zh", StringComparison.OrdinalIgnoreCase))
                {
                    target = new HudSnapshot(true, false, false);
                    break;
                }
                if (string.Equals(arg, "--test-en", StringComparison.OrdinalIgnoreCase))
                {
                    target = new HudSnapshot(false, false, false);
                    break;
                }
                if (string.Equals(arg, "--test-zh-caps", StringComparison.OrdinalIgnoreCase))
                {
                    target = new HudSnapshot(true, true, true);
                    break;
                }
                if (string.Equals(arg, "--test-en-caps", StringComparison.OrdinalIgnoreCase))
                {
                    target = new HudSnapshot(false, true, true);
                    break;
                }
            }

            if (!target.HasValue)
            {
                return;
            }

            HudSnapshot testSnapshot = target.Value;
            _startupTestTimer = new System.Windows.Forms.Timer();
            _startupTestTimer.Interval = StartupTestDelayMs;
            _startupTestTimer.Tick += delegate
            {
                _startupTestTimer.Stop();
                _startupTestTimer.Dispose();
                _startupTestTimer = null;
                if (!_disposed)
                {
                    _hud.ShowState(testSnapshot);
                }
            };
            _startupTestTimer.Start();
        }

        private void DispatchToUi(Action action)
        {
            if (_disposed || action == null)
            {
                return;
            }

            if (_uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated)
            {
                return;
            }

            try
            {
                _uiInvoker.BeginInvoke(action);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnImeSwitchTriggered()
        {
            if (_disposed)
            {
                return;
            }

            // 如果上一次还在等待复查，则沿用已确认状态作为触发前参考
            _isChineseBeforeSwitch = _lastKnownIsChinese;
            _switchGeneration++;
            _imeCheckPhase = 1;

            _imeTimer.Stop();
            _imeTimer.Interval = ImeFirstDelayMs;
            _imeTimer.Start();
        }

        private void OnImeTimerTick(object sender, EventArgs e)
        {
            _imeTimer.Stop();
            if (_disposed)
            {
                return;
            }

            int gen = _switchGeneration;
            bool isZh = ImeDetector.QueryIsChinese();
            bool isCaps = ImeDetector.IsCapsLockOn();
            if (gen != _switchGeneration || _disposed)
            {
                return;
            }

            if (_imeCheckPhase == 1)
            {
                _hud.ShowState(new HudSnapshot(isZh, isCaps, false));

                // 搜狗/微软拼音偶发切换延迟：若与触发前状态一致，追加一次 +90ms 的单次复查
                if (_isChineseBeforeSwitch.HasValue && isZh == _isChineseBeforeSwitch.Value)
                {
                    _imeCheckPhase = 2;
                    _imeTimer.Interval = ImeRecheckDelayMs;
                    _imeTimer.Start();
                }
                else
                {
                    _imeCheckPhase = 0;
                    _lastKnownIsChinese = isZh;
                }
            }
            else if (_imeCheckPhase == 2)
            {
                _imeCheckPhase = 0;
                if (!_isChineseBeforeSwitch.HasValue || isZh != _isChineseBeforeSwitch.Value)
                {
                    _hud.ShowState(new HudSnapshot(isZh, isCaps, false));
                }
                _lastKnownIsChinese = isZh;
            }
        }

        private void OnCapsLockTriggered()
        {
            if (_disposed || !_config.ShowCapsLock)
            {
                return;
            }

            _capsTimer.Stop();
            _capsTimer.Interval = CapsDelayMs;
            _capsTimer.Start();
        }

        private void OnCapsTimerTick(object sender, EventArgs e)
        {
            _capsTimer.Stop();
            if (_disposed || !_config.ShowCapsLock)
            {
                return;
            }

            bool isZh = ImeDetector.QueryIsChinese();
            bool isCaps = ImeDetector.IsCapsLockOn();
            _lastKnownIsChinese = isZh;
            _hud.ShowState(new HudSnapshot(isZh, isCaps, true));
        }

        private void OnTestState(HudSnapshot snapshot)
        {
            if (_disposed)
            {
                return;
            }
            _hud.ShowState(snapshot);
        }

        private void OnThemeSelected(string theme)
        {
            if (_disposed)
            {
                return;
            }
            _config.Theme = theme;
            ConfigManager.Clamp(_config);
            _configManager.Save(_config);
            ApplyConfig(_config);
        }

        private void OnShowCapsChanged(bool showCaps)
        {
            if (_disposed)
            {
                return;
            }
            _config.ShowCapsLock = showCaps;
            _configManager.Save(_config);
            ApplyConfig(_config);
        }

        private void OnReloadConfig()
        {
            if (_disposed)
            {
                return;
            }
            AppConfig loaded = _configManager.Load();
            ApplyConfig(loaded);
        }

        private void OnConfigChanged(AppConfig reloaded)
        {
            if (_disposed || reloaded == null)
            {
                return;
            }
            ApplyConfig(reloaded);
        }

        private void ApplyConfig(AppConfig cfg)
        {
            _config = cfg.Clone();
            _hud.UpdateConfig(_config);
            _tray.UpdateConfig(_config);
        }

        private void OnExitRequested()
        {
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _disposed = true;

                _imeTimer.Stop();
                _imeTimer.Tick -= OnImeTimerTick;
                _imeTimer.Dispose();

                _capsTimer.Stop();
                _capsTimer.Tick -= OnCapsTimerTick;
                _capsTimer.Dispose();

                if (_startupTestTimer != null)
                {
                    _startupTestTimer.Stop();
                    _startupTestTimer.Dispose();
                    _startupTestTimer = null;
                }

                _hook.ImeSwitchTriggered -= OnImeSwitchTriggered;
                _hook.CapsLockTriggered -= OnCapsLockTriggered;
                _hook.Dispose();

                _configManager.ConfigChanged -= OnConfigChanged;
                _configManager.Dispose();

                _tray.Dispose();
                _hud.HideImmediate();
                _hud.Dispose();
                _uiInvoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
