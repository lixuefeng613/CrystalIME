using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CrystalIME
{
    public sealed class TrayController : IDisposable
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "CrystalIME";

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly string _configPath;
        private readonly Action<HudSnapshot> _onTestState;
        private readonly Action<string> _onThemeSelected;
        private readonly Action<bool> _onShowCapsChanged;
        private readonly Action _onReloadConfig;
        private readonly Action _onExit;

        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Icon _trayIcon;

        private readonly ToolStripMenuItem _themeAutoItem;
        private readonly ToolStripMenuItem _themeDarkItem;
        private readonly ToolStripMenuItem _themeLightItem;
        private readonly ToolStripMenuItem _showCapsItem;
        private readonly ToolStripMenuItem _autoStartItem;

        private AppConfig _config;
        private bool _disposed;

        public TrayController(
            AppConfig config,
            string configPath,
            Action<HudSnapshot> onTestState,
            Action<string> onThemeSelected,
            Action<bool> onShowCapsChanged,
            Action onReloadConfig,
            Action onExit)
        {
            _config = (config != null) ? config.Clone() : new AppConfig();
            _configPath = configPath;
            _onTestState = onTestState;
            _onThemeSelected = onThemeSelected;
            _onShowCapsChanged = onShowCapsChanged;
            _onReloadConfig = onReloadConfig;
            _onExit = onExit;

            _menu = new ContextMenuStrip();

            ToolStripMenuItem testMenu = new ToolStripMenuItem("测试弹出");
            ToolStripMenuItem testZhLower = new ToolStripMenuItem("中文 · 小写");
            testZhLower.Click += OnTestZhLowerClick;
            ToolStripMenuItem testEnLower = new ToolStripMenuItem("英文 · 小写");
            testEnLower.Click += OnTestEnLowerClick;
            ToolStripMenuItem testZhUpper = new ToolStripMenuItem("中文 · 大写");
            testZhUpper.Click += OnTestZhUpperClick;
            ToolStripMenuItem testEnUpper = new ToolStripMenuItem("英文 · 大写");
            testEnUpper.Click += OnTestEnUpperClick;
            testMenu.DropDownItems.Add(testZhLower);
            testMenu.DropDownItems.Add(testEnLower);
            testMenu.DropDownItems.Add(testZhUpper);
            testMenu.DropDownItems.Add(testEnUpper);

            ToolStripMenuItem themeMenu = new ToolStripMenuItem("玻璃主题");
            _themeAutoItem = new ToolStripMenuItem("自动适应背景");
            _themeAutoItem.Click += OnThemeAutoClick;
            _themeDarkItem = new ToolStripMenuItem("深色水晶");
            _themeDarkItem.Click += OnThemeDarkClick;
            _themeLightItem = new ToolStripMenuItem("浅色水晶");
            _themeLightItem.Click += OnThemeLightClick;
            themeMenu.DropDownItems.Add(_themeAutoItem);
            themeMenu.DropDownItems.Add(_themeDarkItem);
            themeMenu.DropDownItems.Add(_themeLightItem);

            _showCapsItem = new ToolStripMenuItem("按 CapsLock 时弹出");
            _showCapsItem.Click += OnShowCapsClick;

            _autoStartItem = new ToolStripMenuItem("开机自启动");
            _autoStartItem.Click += OnAutoStartClick;

            ToolStripMenuItem openConfigItem = new ToolStripMenuItem("打开配置文件");
            openConfigItem.Click += OnOpenConfigClick;

            ToolStripMenuItem reloadConfigItem = new ToolStripMenuItem("重新加载配置");
            reloadConfigItem.Click += OnReloadConfigClick;

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += OnExitClick;

            _menu.Items.Add(testMenu);
            _menu.Items.Add(themeMenu);
            _menu.Items.Add(_showCapsItem);
            _menu.Items.Add(_autoStartItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(openConfigItem);
            _menu.Items.Add(reloadConfigItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);
            _menu.Opening += OnMenuOpening;

            _trayIcon = CreateCrystalIcon();
            _notifyIcon = new NotifyIcon();
            _notifyIcon.Icon = _trayIcon;
            _notifyIcon.Text = "CrystalIME - 输入法状态提示";
            _notifyIcon.ContextMenuStrip = _menu;
            _notifyIcon.Visible = true;

            SyncCheckStates();
        }

        public void UpdateConfig(AppConfig config)
        {
            if (config == null)
            {
                return;
            }
            _config = config.Clone();
            SyncCheckStates();
        }

        private void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SyncCheckStates();
        }

        private void SyncCheckStates()
        {
            string theme = string.IsNullOrEmpty(_config.Theme) ? "auto" : _config.Theme.ToLowerInvariant();
            _themeAutoItem.Checked = (theme == "auto");
            _themeDarkItem.Checked = (theme == "dark");
            _themeLightItem.Checked = (theme == "light");
            _showCapsItem.Checked = _config.ShowCapsLock;
            _autoStartItem.Checked = IsAutoStartEnabled();
        }

        private void OnTestZhLowerClick(object sender, EventArgs e)
        {
            if (_onTestState != null) _onTestState(new HudSnapshot(true, false, false));
        }

        private void OnTestEnLowerClick(object sender, EventArgs e)
        {
            if (_onTestState != null) _onTestState(new HudSnapshot(false, false, false));
        }

        private void OnTestZhUpperClick(object sender, EventArgs e)
        {
            if (_onTestState != null) _onTestState(new HudSnapshot(true, true, true));
        }

        private void OnTestEnUpperClick(object sender, EventArgs e)
        {
            if (_onTestState != null) _onTestState(new HudSnapshot(false, true, true));
        }

        private void OnThemeAutoClick(object sender, EventArgs e)
        {
            if (_onThemeSelected != null) _onThemeSelected("auto");
        }

        private void OnThemeDarkClick(object sender, EventArgs e)
        {
            if (_onThemeSelected != null) _onThemeSelected("dark");
        }

        private void OnThemeLightClick(object sender, EventArgs e)
        {
            if (_onThemeSelected != null) _onThemeSelected("light");
        }

        private void OnShowCapsClick(object sender, EventArgs e)
        {
            bool next = !_config.ShowCapsLock;
            if (_onShowCapsChanged != null) _onShowCapsChanged(next);
        }

        private void OnAutoStartClick(object sender, EventArgs e)
        {
            bool target = !IsAutoStartEnabled();
            SetAutoStartEnabled(target);
            _autoStartItem.Checked = IsAutoStartEnabled();
        }

        private void OnOpenConfigClick(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_configPath))
            {
                return;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _configPath;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
                try
                {
                    Process.Start("notepad.exe", "\"" + _configPath + "\"");
                }
                catch
                {
                    // 忽略无法启动默认编辑器时的异常
                }
            }
        }

        private void OnReloadConfigClick(object sender, EventArgs e)
        {
            if (_onReloadConfig != null) _onReloadConfig();
        }

        private void OnExitClick(object sender, EventArgs e)
        {
            if (_onExit != null) _onExit();
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetAutoStartEnabled(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        return;
                    }
                    if (enable)
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(RunValueName, "\"" + exePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
                // 注册表写入受限时保持界面状态一致即可
            }
        }

        private static Icon CreateCrystalIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    RectangleF bodyRect = new RectangleF(1.5f, 1.5f, 29f, 29f);
                    using (GraphicsPath path = CreateRoundedRect(bodyRect, 8f))
                    {
                        using (LinearGradientBrush bg = new LinearGradientBrush(
                            bodyRect,
                            Color.FromArgb(245, 22, 42, 68),
                            Color.FromArgb(235, 11, 20, 36),
                            LinearGradientMode.ForwardDiagonal))
                        {
                            g.FillPath(bg, path);
                        }

                        GraphicsState gState = g.Save();
                        g.SetClip(path);

                        using (LinearGradientBrush glow = new LinearGradientBrush(
                            new RectangleF(0f, 0f, 32f, 20f),
                            Color.FromArgb(135, 56, 189, 248),
                            Color.FromArgb(0, 56, 189, 248),
                            LinearGradientMode.Vertical))
                        {
                            g.FillEllipse(glow, -2f, -6f, 36f, 26f);
                        }

                        using (LinearGradientBrush topHighlight = new LinearGradientBrush(
                            new RectangleF(2f, 2f, 28f, 10f),
                            Color.FromArgb(110, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255),
                            LinearGradientMode.Vertical))
                        {
                            g.FillRectangle(topHighlight, 2f, 2f, 28f, 8f);
                        }

                        g.Restore(gState);

                        using (Pen border = new Pen(Color.FromArgb(165, 186, 230, 253), 1.3f))
                        {
                            g.DrawPath(border, path);
                        }
                    }

                    using (Font font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;

                        RectangleF textRect = new RectangleF(0f, 1f, 32f, 31f);
                        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(120, 56, 189, 248)))
                        {
                            g.DrawString("中", font, shadow, new RectangleF(0f, 1.8f, 32f, 31f), sf);
                        }
                        using (SolidBrush fg = new SolidBrush(Color.FromArgb(250, 235, 248, 255)))
                        {
                            g.DrawString("中", font, fg, textRect, sf);
                        }
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tempIcon = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tempIcon.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Dispose();
            }
        }
    }
}
