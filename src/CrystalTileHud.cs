using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace CrystalIME
{
    public sealed class CrystalTileHud : IDisposable
    {
        private sealed class LayeredHudWindow : NativeWindow
        {
            public void EnsureCreated()
            {
                if (Handle != IntPtr.Zero)
                {
                    return;
                }

                CreateParams cp = new CreateParams();
                cp.Caption = "CrystalIME_HUD";
                cp.Style = NativeMethods.WS_POPUP;
                cp.ExStyle = NativeMethods.WS_EX_LAYERED
                    | NativeMethods.WS_EX_TRANSPARENT
                    | NativeMethods.WS_EX_TOPMOST
                    | NativeMethods.WS_EX_TOOLWINDOW
                    | NativeMethods.WS_EX_NOACTIVATE;
                cp.X = 0;
                cp.Y = 0;
                cp.Width = 1;
                cp.Height = 1;
                CreateHandle(cp);
            }
        }

        private struct HudMetrics
        {
            public IntPtr MonitorHandle;
            public double Scale;
            public int TileSize;
            public float CornerRadius;
            public int Margin;
            public int CanvasWidth;
            public int CanvasHeight;
            public int WindowX;
            public int WindowY;
            public Rectangle TileScreenRect;
            public int ScaledBlurRadius;
        }

        private struct StateVisual
        {
            public string LangText;
            public Color LangAccent;
            public string CapsText;
            public Color CapsOnColor;
            public Color CapsOffColor;
            public bool IsCapsOn;
            public bool TriggeredByCaps;
        }

        private const double EnterDurationMs = 240.0;
        private const double FadeInDurationMs = 150.0;
        private const double SheenStartMs = 60.0;
        private const double SheenEndMs = 560.0;
        private const double CapsPopEndMs = 310.0;
        private const double ExitDurationMs = 220.0;
        private const double AutoLightLuminanceThreshold = 145.0;
        private const int FrameIntervalMs = 16;

        private const float DesignTileSize = 114.0f;

        private readonly LayeredHudWindow _window;
        private readonly Timer _timer;
        private readonly Stopwatch _stopwatch;

        private AppConfig _config;
        private HudSnapshot _currentSnapshot;
        private HudMetrics _metrics;
        private GlassBackdrop _backdrop;
        private Bitmap _cachedShadowBitmap;
        private int _shadowCanvasW;
        private int _shadowCanvasH;
        private int _shadowTileSize;
        private float _shadowCornerRadius;
        private bool _shadowIsDark;
        private double _shadowScale;
        private bool _visible;
        private bool _isDarkTheme;
        private bool _staticFrameRendered;
        private bool _disposed;

        private readonly string _cjkFontName;
        private readonly string _latinFontName;

        public CrystalTileHud(AppConfig config)
        {
            _config = config != null ? config.Clone() : new AppConfig();
            _cjkFontName = ResolveFirstInstalledFont(
                new string[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" });
            _latinFontName = ResolveFirstInstalledFont(
                new string[] { "Segoe UI Variable Display", "Segoe UI", "Microsoft YaHei UI" });

            _window = new LayeredHudWindow();
            _window.EnsureCreated();

            _stopwatch = new Stopwatch();
            _timer = new Timer();
            _timer.Interval = FrameIntervalMs;
            _timer.Tick += OnAnimationTick;
        }

        public void UpdateConfig(AppConfig config)
        {
            if (_disposed)
            {
                return;
            }

            _config = config != null ? config.Clone() : new AppConfig();
            _staticFrameRendered = false;

            if (_visible)
            {
                HudMetrics newMetrics = ComputeMetrics();
                ReleaseBackdrop();
                if (_window.Handle != IntPtr.Zero)
                {
                    NativeMethods.ShowWindow(_window.Handle, NativeMethods.SW_HIDE);
                    _visible = false;
                }
                _metrics = newMetrics;
                CaptureBackdropIfNeeded();
                ResolveTheme();

                double elapsed = _stopwatch.Elapsed.TotalMilliseconds;
                double holdEnd = EnterDurationMs + GetHoldDurationMs();
                if (elapsed >= holdEnd + ExitDurationMs)
                {
                    return;
                }

                RenderAndPush(elapsed);
                EnsureShownTopmost();
                _timer.Interval = FrameIntervalMs;
                if (!_timer.Enabled)
                {
                    _timer.Start();
                }
            }
            else
            {
                ReleaseBackdrop();
            }
        }

        public void ShowState(HudSnapshot snapshot)
        {
            if (_disposed)
            {
                return;
            }

            _currentSnapshot = snapshot;
            _window.EnsureCreated();

            HudMetrics targetMetrics = ComputeMetrics();
            bool rectChanged = !_visible
                || targetMetrics.MonitorHandle != _metrics.MonitorHandle
                || targetMetrics.TileScreenRect != _metrics.TileScreenRect;

            if (rectChanged)
            {
                if (_visible)
                {
                    // 先隐藏再截图，避免把旧 HUD 截入背景造成重影。
                    NativeMethods.ShowWindow(_window.Handle, NativeMethods.SW_HIDE);
                    _visible = false;
                }
                _metrics = targetMetrics;
                ReleaseBackdrop();
                CaptureBackdropIfNeeded();
                ResolveTheme();
            }
            else
            {
                // 同位置连续快速触发时复用模糊背景，保持丝滑无闪烁。
                _metrics = targetMetrics;
                if (_backdrop == null)
                {
                    CaptureBackdropIfNeeded();
                }
                ResolveTheme();
            }

            _staticFrameRendered = false;
            _stopwatch.Reset();
            _stopwatch.Start();

            RenderAndPush(0.0);
            EnsureShownTopmost();

            _timer.Interval = FrameIntervalMs;
            if (!_timer.Enabled)
            {
                _timer.Start();
            }
        }

        public void HideImmediate()
        {
            if (_disposed)
            {
                return;
            }

            _timer.Stop();
            _stopwatch.Stop();
            _staticFrameRendered = false;

            if (_visible && _window.Handle != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(_window.Handle, NativeMethods.SW_HIDE);
            }
            _visible = false;
            ReleaseBackdrop();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            _timer.Stop();
            _timer.Tick -= OnAnimationTick;
            _timer.Dispose();

            _stopwatch.Stop();
            ReleaseBackdrop();
            ReleaseShadowCache();

            if (_window.Handle != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(_window.Handle, NativeMethods.SW_HIDE);
                _window.DestroyHandle();
            }
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            if (_disposed || !_visible)
            {
                _timer.Stop();
                return;
            }

            double t = _stopwatch.Elapsed.TotalMilliseconds;
            double holdEnd = EnterDurationMs + GetHoldDurationMs();
            double totalMs = holdEnd + ExitDurationMs;

            if (t >= totalMs)
            {
                HideImmediate();
                return;
            }

            double activeEnd = Math.Max(EnterDurationMs, CapsPopEndMs);
            if (_config.EnableSheen)
            {
                activeEnd = Math.Max(activeEnd, SheenEndMs);
            }

            if (t >= activeEnd && t < holdEnd)
            {
                if (!_staticFrameRendered)
                {
                    RenderAndPush(t);
                    _staticFrameRendered = true;
                }

                // 静帧阶段长间隔休眠直到淡出开始，零多余唤醒。
                int remaining = (int)Math.Ceiling(holdEnd - t);
                if (remaining > FrameIntervalMs)
                {
                    _timer.Interval = Math.Min(remaining, 2000);
                }
                else
                {
                    _timer.Interval = FrameIntervalMs;
                }
                return;
            }

            if (_timer.Interval != FrameIntervalMs)
            {
                _timer.Interval = FrameIntervalMs;
            }

            _staticFrameRendered = false;
            RenderAndPush(t);
        }

        private void CaptureBackdropIfNeeded()
        {
            bool needLuminance = string.Equals(_config.Theme, "auto", StringComparison.OrdinalIgnoreCase);
            if (!_config.EnableBlur && !needLuminance)
            {
                _backdrop = null;
                return;
            }

            _backdrop = GlassBlur.CaptureAndBlur(
                _metrics.TileScreenRect,
                _metrics.ScaledBlurRadius,
                1.25,
                _config.EnableBlur);
        }

        private void ReleaseBackdrop()
        {
            if (_backdrop != null)
            {
                _backdrop.Dispose();
                _backdrop = null;
            }
        }

        private void ReleaseShadowCache()
        {
            if (_cachedShadowBitmap != null)
            {
                _cachedShadowBitmap.Dispose();
                _cachedShadowBitmap = null;
            }
        }

        private void EnsureShadowCache()
        {
            bool matches = _cachedShadowBitmap != null
                && _shadowCanvasW == _metrics.CanvasWidth
                && _shadowCanvasH == _metrics.CanvasHeight
                && _shadowTileSize == _metrics.TileSize
                && Math.Abs(_shadowCornerRadius - _metrics.CornerRadius) < 0.1f
                && _shadowIsDark == _isDarkTheme
                && Math.Abs(_shadowScale - _metrics.Scale) < 0.005;

            if (matches)
            {
                return;
            }

            ReleaseShadowCache();
            _cachedShadowBitmap = GlassBlur.CreateSoftRoundedShadow(
                _metrics.CanvasWidth,
                _metrics.CanvasHeight,
                _metrics.TileSize,
                _metrics.CornerRadius,
                (float)_metrics.Scale,
                _isDarkTheme);
            _shadowCanvasW = _metrics.CanvasWidth;
            _shadowCanvasH = _metrics.CanvasHeight;
            _shadowTileSize = _metrics.TileSize;
            _shadowCornerRadius = _metrics.CornerRadius;
            _shadowIsDark = _isDarkTheme;
            _shadowScale = _metrics.Scale;
        }

        private void ResolveTheme()
        {
            string theme = _config.Theme != null ? _config.Theme.Trim().ToLowerInvariant() : "auto";
            if (theme == "dark")
            {
                _isDarkTheme = true;
            }
            else if (theme == "light")
            {
                _isDarkTheme = false;
            }
            else
            {
                double lum = (_backdrop != null) ? _backdrop.AverageLuminance : 32.0;
                _isDarkTheme = lum < AutoLightLuminanceThreshold;
            }
        }

        private double GetHoldDurationMs()
        {
            int d = _config.DurationMs;
            if (d < 300) d = 300;
            if (d > 3000) d = 3000;
            return d;
        }

        private HudMetrics ComputeMetrics()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            IntPtr hMon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);

            NativeMethods.MONITORINFO mi = new NativeMethods.MONITORINFO();
            mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.MONITORINFO));

            Rectangle workRect;
            if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi))
            {
                workRect = new Rectangle(
                    mi.rcWork.Left,
                    mi.rcWork.Top,
                    mi.rcWork.Width,
                    mi.rcWork.Height);
            }
            else
            {
                workRect = Screen.PrimaryScreen.WorkingArea;
            }

            uint dpi = NativeMethods.GetDpiForMonitorSafe(hMon);
            double dpiScale = dpi / 96.0;
            double userScale = ClampDouble(_config.Scale, 0.6, 2.0);
            double scale = dpiScale * userScale;

            int baseTile = ClampInt(_config.TileSize, 72, 180);
            int baseCorner = ClampInt(_config.CornerRadius, 8, 50);
            int baseOffsetY = ClampInt(_config.OffsetY, -400, 400);
            int baseBlur = ClampInt(_config.BlurRadius, 4, 30);

            int tileSize = Math.Max(48, (int)Math.Round(baseTile * scale));
            float cornerRadius = (float)Math.Min(tileSize * 0.5 - 1.0, baseCorner * scale);
            // 留足宽 margin 使高斯阴影在画布边缘前完全归零无裁切边。
            int margin = Math.Max(36, (int)Math.Ceiling(42.0 * scale));

            int canvasW = tileSize + margin * 2;
            int canvasH = tileSize + margin * 2;

            int winX = workRect.Left + (workRect.Width - canvasW) / 2;
            int winY = workRect.Top + (workRect.Height - canvasH) / 2 + (int)Math.Round(baseOffsetY * scale);

            HudMetrics m = new HudMetrics();
            m.MonitorHandle = hMon;
            m.Scale = scale;
            m.TileSize = tileSize;
            m.CornerRadius = cornerRadius;
            m.Margin = margin;
            m.CanvasWidth = canvasW;
            m.CanvasHeight = canvasH;
            m.WindowX = winX;
            m.WindowY = winY;
            m.TileScreenRect = new Rectangle(winX + margin, winY + margin, tileSize, tileSize);
            m.ScaledBlurRadius = Math.Max(4, Math.Min(32, (int)Math.Round(baseBlur * scale)));
            return m;
        }

        private void EnsureShownTopmost()
        {
            if (_window.Handle == IntPtr.Zero)
            {
                return;
            }

            if (!_visible)
            {
                NativeMethods.ShowWindow(_window.Handle, NativeMethods.SW_SHOWNOACTIVATE);
                _visible = true;
            }

            NativeMethods.SetWindowPos(
                _window.Handle,
                NativeMethods.HWND_TOPMOST,
                _metrics.WindowX,
                _metrics.WindowY,
                _metrics.CanvasWidth,
                _metrics.CanvasHeight,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        private void RenderAndPush(double elapsedMs)
        {
            if (_window.Handle == IntPtr.Zero || _metrics.CanvasWidth <= 0 || _metrics.CanvasHeight <= 0)
            {
                return;
            }

            double holdEnd = EnterDurationMs + GetHoldDurationMs();
            StateVisual visual = GetStateVisual(_currentSnapshot);

            float s = (float)_metrics.Scale;
            float tileScale = 1.0f;
            float tileOffsetY = 0.0f;
            float masterAlpha = 1.0f;
            float glyphScale = 1.0f;
            float glyphOffsetY = 0.0f;
            float capsuleAlpha = 1.0f;
            float capsuleScale = 1.0f;
            float capsuleOffsetY = 0.0f;
            float auraScale = 1.0f;
            float auraStrength = 1.0f;

            // 方砖整体弹性入场
            if (elapsedMs < EnterDurationMs)
            {
                double p = Clamp01(elapsedMs / EnterDurationMs);
                tileScale = (float)(0.80 + 0.20 * EaseOutBack(p, 1.45));
                tileOffsetY = (float)((1.0 - EaseOutCubic(p)) * 10.0 * s);
            }

            if (elapsedMs < FadeInDurationMs)
            {
                double p = Clamp01(elapsedMs / FadeInDurationMs);
                masterAlpha = (float)EaseOutQuad(p);
            }

            if (visual.TriggeredByCaps)
            {
                // 按 CapsLock 触发：上方语言主字标稳健浮现，下方胶囊弹性强调缩放 0.84 -> 1.08 -> 1.0
                if (elapsedMs < 240.0)
                {
                    double gp = Clamp01((elapsedMs - 16.0) / 224.0);
                    glyphScale = (float)(0.94 + 0.06 * EaseOutCubic(gp));
                    glyphOffsetY = (float)((1.0 - EaseOutCubic(gp)) * 4.0 * s);
                }

                if (elapsedMs < CapsPopEndMs)
                {
                    double cp = Clamp01((elapsedMs - 18.0) / (CapsPopEndMs - 18.0));
                    capsuleAlpha = (float)EaseOutQuad(Clamp01(cp * 1.45));
                    capsuleScale = ComputeCapsEmphasisScale(cp);
                    capsuleOffsetY = (float)((1.0 - EaseOutCubic(cp)) * 3.0 * s);
                }
            }
            else
            {
                // 按 Shift 切中英：上方主字标错帧上浮弹出，下方胶囊柔和同步显现
                if (elapsedMs < 260.0)
                {
                    double gp = Clamp01((elapsedMs - 28.0) / 232.0);
                    glyphScale = (float)(0.86 + 0.14 * EaseOutBack(gp, 1.25));
                    glyphOffsetY = (float)((1.0 - EaseOutCubic(gp)) * 8.0 * s);
                }

                if (elapsedMs < 280.0)
                {
                    double sp = Clamp01((elapsedMs - 50.0) / 230.0);
                    capsuleAlpha = (float)EaseOutQuad(sp);
                    capsuleOffsetY = (float)((1.0 - EaseOutCubic(sp)) * 5.0 * s);
                }
            }

            // 背光呼吸
            if (elapsedMs < 460.0)
            {
                double bp = Clamp01(elapsedMs / 460.0);
                double wave = Math.Sin(bp * Math.PI);
                auraScale = (float)(0.92 + 0.16 * wave);
                auraStrength = (float)(0.74 + 0.40 * wave);
            }

            // 28° 斜向流光扫掠
            float sheenProgress = -1.0f;
            if (_config.EnableSheen && elapsedMs >= SheenStartMs && elapsedMs <= SheenEndMs)
            {
                double shp = Clamp01((elapsedMs - SheenStartMs) / (SheenEndMs - SheenStartMs));
                sheenProgress = (float)EaseInOutCubic(shp);
            }

            // 三次方平滑淡出
            if (elapsedMs >= holdEnd)
            {
                double ep = Clamp01((elapsedMs - holdEnd) / ExitDurationMs);
                double ease = EaseInCubic(ep);
                masterAlpha = (float)(1.0 - ease);
                tileScale = (float)(1.0 - 0.07 * ease);
                tileOffsetY = (float)(4.0 * s * ease);
            }

            if (masterAlpha <= 0.002f)
            {
                PushEmptyFrame();
                return;
            }

            using (Bitmap canvas = new Bitmap(_metrics.CanvasWidth, _metrics.CanvasHeight, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;

                    float cx = _metrics.CanvasWidth * 0.5f;
                    float cy = _metrics.CanvasHeight * 0.5f + tileOffsetY;
                    float tileW = _metrics.TileSize * tileScale;
                    float tileH = tileW;
                    float cornerR = _metrics.CornerRadius * tileScale;
                    float tileRatio = tileW / DesignTileSize;

                    RectangleF tileRect = new RectangleF(
                        cx - tileW * 0.5f,
                        cy - tileH * 0.5f,
                        tileW,
                        tileH);

                    using (GraphicsPath tilePath = CreateRoundedRectPath(tileRect, cornerR))
                    {
                        // Layer 1: SDF 浮点高斯双层缓存软阴影 + 底部折射光斑
                        EnsureShadowCache();
                        DrawDropShadow(g, cx, cy, tileW, tileH, tileScale, s, visual);

                        // Layer 2~4b: 离屏合成后以 TextureBrush + FillPath 抗锯齿圆角遮罩输出
                        int layerPad = 4;
                        int layerX = (int)Math.Floor(tileRect.X) - layerPad;
                        int layerY = (int)Math.Floor(tileRect.Y) - layerPad;
                        int layerW = (int)Math.Ceiling(tileRect.Right) - layerX + layerPad;
                        int layerH = (int)Math.Ceiling(tileRect.Bottom) - layerY + layerPad;

                        using (Bitmap tileLayer = new Bitmap(layerW, layerH, PixelFormat.Format32bppPArgb))
                        {
                            using (Graphics tg = Graphics.FromImage(tileLayer))
                            {
                                tg.Clear(Color.Transparent);
                                tg.SmoothingMode = SmoothingMode.HighQuality;
                                tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                tg.CompositingQuality = CompositingQuality.HighQuality;
                                tg.TranslateTransform(-layerX, -layerY);

                                RectangleF bleedRect = RectangleF.Inflate(tileRect, 3.0f, 3.0f);
                                DrawGlassBody(tg, bleedRect, visual);

                                // Layer 3: 中上主语言背光 + 大写态下部暖琥珀次背光（双色通透水晶折射）
                                DrawBacklightAura(tg, tileRect, visual, auraScale, auraStrength);

                                // Layer 5 (压在玻璃边之下): 28° 斜向玻璃流光扫掠
                                if (sheenProgress >= 0.0f)
                                {
                                    DrawSpecularSheen(tg, tileRect, sheenProgress);
                                }

                                // Layer 4b: 顶部折射亮弧与底部微光反射
                                DrawInnerRefractions(tg, tileRect, cornerR, s * tileScale, visual);
                            }

                            using (TextureBrush tb = new TextureBrush(tileLayer, WrapMode.Clamp))
                            {
                                tb.TranslateTransform(layerX, layerY);
                                g.FillPath(tb, tilePath);
                            }
                        }

                        // Layer 4a: 双层镜面折光玻璃边
                        DrawGlassBorders(g, tileRect, cornerR, s * tileScale, visual);

                        // Layer 6: 纯中文双态排版（上半区超大「中」/「英」 + 下半区「大写」/「小写」胶囊）
                        DrawLanguageGlyph(g, tileRect, visual, tileRatio, glyphScale, glyphOffsetY * tileScale);
                        DrawCapsCapsule(g, tileRect, visual, tileRatio, capsuleAlpha, capsuleScale, capsuleOffsetY * tileScale);
                    }
                }

                byte alphaByte = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(masterAlpha * 255.0f)));
                PushLayeredBitmap(canvas, alphaByte);
            }
        }

        private void DrawDropShadow(
            Graphics g,
            float cx,
            float cy,
            float tileW,
            float tileH,
            float tileScale,
            float s,
            StateVisual visual)
        {
            if (_cachedShadowBitmap != null)
            {
                float sw = _metrics.CanvasWidth * tileScale;
                float sh = _metrics.CanvasHeight * tileScale;
                RectangleF sRect = new RectangleF(cx - sw * 0.5f, cy - sh * 0.5f, sw, sh);
                g.DrawImage(
                    _cachedShadowBitmap,
                    sRect,
                    new RectangleF(0f, 0f, _cachedShadowBitmap.Width, _cachedShadowBitmap.Height),
                    GraphicsUnit.Pixel);
            }

            if (_isDarkTheme)
            {
                Color causticColor = visual.IsCapsOn
                    ? BlendColor(visual.LangAccent, visual.CapsOnColor, 0.58f)
                    : visual.LangAccent;

                float rx = tileW * 0.62f;
                float ry = tileH * 0.42f;
                float glowCy = cy + tileH * 0.34f + 4f * s;
                RectangleF causticRect = new RectangleF(cx - rx, glowCy - ry, rx * 2f, ry * 2f);
                using (GraphicsPath cpath = new GraphicsPath())
                {
                    cpath.AddEllipse(causticRect);
                    using (PathGradientBrush pgb = new PathGradientBrush(cpath))
                    {
                        pgb.CenterPoint = new PointF(cx, glowCy);
                        pgb.CenterColor = Color.FromArgb(visual.IsCapsOn ? 30 : 24, causticColor.R, causticColor.G, causticColor.B);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, causticColor.R, causticColor.G, causticColor.B) };
                        pgb.FocusScales = new PointF(0.18f, 0.12f);
                        g.FillPath(pgb, cpath);
                    }
                }
            }
        }

        private void DrawGlassBody(Graphics g, RectangleF tileRect, StateVisual visual)
        {
            bool hasBlur = _config.EnableBlur && _backdrop != null && _backdrop.IsValid;
            if (hasBlur)
            {
                using (ImageAttributes attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    Rectangle destInt = new Rectangle(
                        (int)Math.Floor(tileRect.X),
                        (int)Math.Floor(tileRect.Y),
                        (int)Math.Ceiling(tileRect.Width) + 1,
                        (int)Math.Ceiling(tileRect.Height) + 1);
                    Bitmap bmp = _backdrop.BlurredBitmap;
                    g.DrawImage(
                        bmp,
                        destInt,
                        0,
                        0,
                        bmp.Width,
                        bmp.Height,
                        GraphicsUnit.Pixel,
                        attrs);
                }
            }

            double baseOpacity = ClampDouble(_config.GlassOpacity, 0.15, 0.85);
            if (!hasBlur)
            {
                baseOpacity = Math.Max(baseOpacity, _isDarkTheme ? 0.74 : 0.80);
            }

            Color cTop;
            Color cMid;
            Color cBot;

            if (_isDarkTheme)
            {
                int aTop = ClampAlpha(baseOpacity * 0.90);
                int aMid = ClampAlpha(baseOpacity * 1.06);
                int aBot = ClampAlpha(baseOpacity * 1.24);
                cTop = Color.FromArgb(aTop, 36, 46, 68);
                cMid = Color.FromArgb(aMid, 16, 22, 36);
                cBot = Color.FromArgb(aBot, 9, 13, 24);
            }
            else
            {
                int aTop = ClampAlpha(baseOpacity * 1.50);
                int aMid = ClampAlpha(baseOpacity * 1.30);
                int aBot = ClampAlpha(baseOpacity * 1.40);
                cTop = Color.FromArgb(aTop, 255, 255, 255);
                cMid = Color.FromArgb(aMid, 242, 247, 255);
                cBot = Color.FromArgb(aBot, 222, 232, 246);
            }

            using (LinearGradientBrush tint = new LinearGradientBrush(
                tileRect,
                cTop,
                cBot,
                LinearGradientMode.ForwardDiagonal))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new Color[] { cTop, cMid, cBot };
                cb.Positions = new float[] { 0.0f, 0.48f, 1.0f };
                tint.InterpolationColors = cb;
                g.FillRectangle(tint, tileRect);
            }

            // 顶部冷白高光渐变过渡至底部微染色（大写态柔和融入琥珀暖色）
            Color botVeilColor = visual.IsCapsOn
                ? BlendColor(visual.LangAccent, visual.CapsOnColor, 0.72f)
                : visual.LangAccent;
            using (LinearGradientBrush veil = new LinearGradientBrush(
                tileRect,
                Color.FromArgb(_isDarkTheme ? 26 : 65, 255, 255, 255),
                Color.FromArgb(_isDarkTheme ? 24 : 18, botVeilColor.R, botVeilColor.G, botVeilColor.B),
                LinearGradientMode.Vertical))
            {
                ColorBlend vcb = new ColorBlend(3);
                vcb.Colors = new Color[]
                {
                    Color.FromArgb(_isDarkTheme ? 28 : 70, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    Color.FromArgb(_isDarkTheme ? (visual.IsCapsOn ? 32 : 20) : (visual.IsCapsOn ? 26 : 15), botVeilColor.R, botVeilColor.G, botVeilColor.B)
                };
                vcb.Positions = new float[] { 0.0f, 0.44f, 1.0f };
                veil.InterpolationColors = vcb;
                g.FillRectangle(veil, tileRect);
            }
        }

        private void DrawBacklightAura(
            Graphics g,
            RectangleF tileRect,
            StateVisual visual,
            float auraScale,
            float auraStrength)
        {
            // 中上主语言背光光晕（天青 / 翠绿）
            float cx = tileRect.X + tileRect.Width * 0.5f;
            float cy = tileRect.Y + tileRect.Height * 0.37f;
            float rx = tileRect.Width * 0.58f * auraScale;
            float ry = tileRect.Height * 0.52f * auraScale;

            RectangleF auraRect = new RectangleF(cx - rx, cy - ry, rx * 2f, ry * 2f);
            using (GraphicsPath auraPath = new GraphicsPath())
            {
                auraPath.AddEllipse(auraRect);
                using (PathGradientBrush pgb = new PathGradientBrush(auraPath))
                {
                    int peakAlpha = _isDarkTheme
                        ? ClampAlpha((86.0 / 255.0) * auraStrength)
                        : ClampAlpha((64.0 / 255.0) * auraStrength);
                    pgb.CenterPoint = new PointF(cx, cy);
                    pgb.CenterColor = Color.FromArgb(peakAlpha, visual.LangAccent.R, visual.LangAccent.G, visual.LangAccent.B);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, visual.LangAccent.R, visual.LangAccent.G, visual.LangAccent.B) };
                    pgb.FocusScales = new PointF(0.14f, 0.14f);
                    g.FillPath(pgb, auraPath);
                }
            }

            // 大写态下部叠加暖琥珀次光晕，形成双色通透水晶折射感
            if (visual.IsCapsOn)
            {
                float acx = tileRect.X + tileRect.Width * 0.5f;
                float acy = tileRect.Y + tileRect.Height * 0.84f;
                float arx = tileRect.Width * 0.58f * (0.94f + 0.06f * auraScale);
                float ary = tileRect.Height * 0.38f * (0.94f + 0.06f * auraScale);

                RectangleF amberRect = new RectangleF(acx - arx, acy - ary, arx * 2f, ary * 2f);
                using (GraphicsPath amberPath = new GraphicsPath())
                {
                    amberPath.AddEllipse(amberRect);
                    using (PathGradientBrush apgb = new PathGradientBrush(amberPath))
                    {
                        int amberAlpha = _isDarkTheme
                            ? ClampAlpha((74.0 / 255.0) * auraStrength)
                            : ClampAlpha((68.0 / 255.0) * auraStrength);
                        apgb.CenterPoint = new PointF(acx, acy);
                        apgb.CenterColor = Color.FromArgb(amberAlpha, visual.CapsOnColor.R, visual.CapsOnColor.G, visual.CapsOnColor.B);
                        apgb.SurroundColors = new Color[] { Color.FromArgb(0, visual.CapsOnColor.R, visual.CapsOnColor.G, visual.CapsOnColor.B) };
                        apgb.FocusScales = new PointF(0.22f, 0.14f);
                        g.FillPath(apgb, amberPath);
                    }
                }
            }
        }

        private void DrawSpecularSheen(Graphics g, RectangleF tileRect, float progress)
        {
            float w = tileRect.Width;
            float h = tileRect.Height;
            float bandW = w * 0.56f;
            float centerX = (-1.10f + 2.20f * progress) * w;

            GraphicsState saved = g.Save();
            g.TranslateTransform(tileRect.X + w * 0.5f, tileRect.Y + h * 0.5f);
            g.RotateTransform(-28.0f);

            RectangleF bandRect = new RectangleF(centerX - bandW * 0.5f, -h * 1.15f, bandW, h * 2.3f);
            int peak = _isDarkTheme ? 74 : 112;
            int soft = _isDarkTheme ? 24 : 40;

            using (LinearGradientBrush sheen = new LinearGradientBrush(
                bandRect,
                Color.FromArgb(0, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                LinearGradientMode.Horizontal))
            {
                ColorBlend cb = new ColorBlend(5);
                cb.Colors = new Color[]
                {
                    Color.FromArgb(0, 255, 255, 255),
                    Color.FromArgb(soft, 240, 248, 255),
                    Color.FromArgb(peak, 255, 255, 255),
                    Color.FromArgb(soft, 240, 248, 255),
                    Color.FromArgb(0, 255, 255, 255)
                };
                cb.Positions = new float[] { 0.0f, 0.30f, 0.50f, 0.70f, 1.0f };
                sheen.InterpolationColors = cb;
                g.FillRectangle(sheen, bandRect);
            }

            g.Restore(saved);
        }

        private void DrawInnerRefractions(
            Graphics g,
            RectangleF tileRect,
            float cornerR,
            float s,
            StateVisual visual)
        {
            // 顶部弧形通透高光带
            float glossH = tileRect.Height * 0.24f;
            RectangleF glossRect = new RectangleF(tileRect.X, tileRect.Y, tileRect.Width, glossH);
            using (LinearGradientBrush topGloss = new LinearGradientBrush(
                glossRect,
                Color.FromArgb(_isDarkTheme ? 48 : 115, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(topGloss, glossRect);
            }

            // 顶部折射亮弧细线
            RectangleF topArcRect = new RectangleF(
                tileRect.X + 0.8f * s,
                tileRect.Y + 0.8f * s,
                tileRect.Width - 1.6f * s,
                tileRect.Height - 1.6f * s);
            float topArcR = Math.Max(2f, cornerR - 0.8f * s);

            using (GraphicsPath topLinePath = new GraphicsPath())
            {
                float d = topArcR * 2f;
                topLinePath.AddArc(topArcRect.Left, topArcRect.Top, d, d, 195f, 75f);
                topLinePath.AddArc(topArcRect.Right - d, topArcRect.Top, d, d, 270f, 75f);

                using (LinearGradientBrush topPenBrush = new LinearGradientBrush(
                    new PointF(topArcRect.Left, topArcRect.Top),
                    new PointF(topArcRect.Right, topArcRect.Top),
                    Color.FromArgb(0, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255)))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(_isDarkTheme ? 15 : 50, 255, 255, 255),
                        Color.FromArgb(_isDarkTheme ? 185 : 245, 255, 255, 255),
                        Color.FromArgb(_isDarkTheme ? 15 : 50, 255, 255, 255)
                    };
                    cb.Positions = new float[] { 0.0f, 0.5f, 1.0f };
                    topPenBrush.InterpolationColors = cb;

                    using (Pen topPen = new Pen(topPenBrush, Math.Max(1.0f, 1.35f * s)))
                    {
                        topPen.StartCap = LineCap.Round;
                        topPen.EndCap = LineCap.Round;
                        g.DrawPath(topPen, topLinePath);
                    }
                }
            }

            // 底部微光反射（大写态微微融入暖琥珀折光）
            float botY = tileRect.Bottom - 1.25f * s;
            float insetX = Math.Max(cornerR * 0.72f, 12f * s);
            if (tileRect.Width > insetX * 2.2f)
            {
                PointF bLeft = new PointF(tileRect.Left + insetX, botY);
                PointF bRight = new PointF(tileRect.Right - insetX, botY);
                Color refTint = visual.IsCapsOn ? visual.CapsOnColor : visual.LangAccent;
                using (LinearGradientBrush botBrush = new LinearGradientBrush(
                    bLeft,
                    bRight,
                    Color.FromArgb(0, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255)))
                {
                    Color midColor = _isDarkTheme
                        ? Color.FromArgb(
                            visual.IsCapsOn ? 112 : 52,
                            BlendChannel(255, refTint.R, visual.IsCapsOn ? 0.72f : 0.45f),
                            BlendChannel(255, refTint.G, visual.IsCapsOn ? 0.72f : 0.45f),
                            BlendChannel(255, refTint.B, visual.IsCapsOn ? 0.72f : 0.45f))
                        : Color.FromArgb(
                            visual.IsCapsOn ? 140 : 95,
                            BlendChannel(255, refTint.R, visual.IsCapsOn ? 0.65f : 0.0f),
                            BlendChannel(255, refTint.G, visual.IsCapsOn ? 0.65f : 0.0f),
                            BlendChannel(255, refTint.B, visual.IsCapsOn ? 0.65f : 0.0f));
                    ColorBlend bcb = new ColorBlend(3);
                    bcb.Colors = new Color[]
                    {
                        Color.FromArgb(0, 255, 255, 255),
                        midColor,
                        Color.FromArgb(0, 255, 255, 255)
                    };
                    bcb.Positions = new float[] { 0.0f, 0.5f, 1.0f };
                    botBrush.InterpolationColors = bcb;
                    using (Pen botPen = new Pen(botBrush, Math.Max(1.0f, (visual.IsCapsOn ? 1.45f : 1.1f) * s)))
                    {
                        botPen.StartCap = LineCap.Round;
                        botPen.EndCap = LineCap.Round;
                        g.DrawLine(botPen, bLeft, bRight);
                    }
                }
            }
        }

        private void DrawGlassBorders(Graphics g, RectangleF tileRect, float cornerR, float s, StateVisual visual)
        {
            float half = 0.5f;
            RectangleF outerRect = new RectangleF(
                tileRect.X + half,
                tileRect.Y + half,
                tileRect.Width - 1.0f,
                tileRect.Height - 1.0f);
            float outerR = Math.Max(2f, cornerR - half);

            float innerInset = Math.Max(1.3f, 1.4f * s);
            RectangleF innerRect = new RectangleF(
                tileRect.X + innerInset,
                tileRect.Y + innerInset,
                tileRect.Width - innerInset * 2f,
                tileRect.Height - innerInset * 2f);
            float innerR = Math.Max(2f, cornerR - innerInset);

            if (_isDarkTheme)
            {
                Color botRim = visual.IsCapsOn
                    ? Color.FromArgb(106, BlendChannel(255, visual.CapsOnColor.R, 0.62f), BlendChannel(255, visual.CapsOnColor.G, 0.62f), BlendChannel(255, visual.CapsOnColor.B, 0.62f))
                    : Color.FromArgb(72, 255, 255, 255);

                using (GraphicsPath outerPath = CreateRoundedRectPath(outerRect, outerR))
                using (LinearGradientBrush borderBrush = new LinearGradientBrush(
                    outerRect,
                    Color.FromArgb(152, 255, 255, 255),
                    botRim,
                    LinearGradientMode.ForwardDiagonal))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(154, 255, 255, 255),
                        Color.FromArgb(54, 203, 213, 225),
                        botRim
                    };
                    cb.Positions = new float[] { 0.0f, 0.52f, 1.0f };
                    borderBrush.InterpolationColors = cb;
                    using (Pen outerPen = new Pen(borderBrush, Math.Max(1.0f, 1.05f * s)))
                    {
                        g.DrawPath(outerPen, outerPath);
                    }
                }

                using (GraphicsPath innerPath = CreateRoundedRectPath(innerRect, innerR))
                using (Pen innerPen = new Pen(Color.FromArgb(28, 255, 255, 255), Math.Max(0.8f, 0.85f * s)))
                {
                    g.DrawPath(innerPen, innerPath);
                }
            }
            else
            {
                Color outerBorderColor = visual.IsCapsOn
                    ? Color.FromArgb(62, BlendChannel(15, visual.CapsOnColor.R, 0.42f), BlendChannel(23, visual.CapsOnColor.G, 0.35f), BlendChannel(42, visual.CapsOnColor.B, 0.12f))
                    : Color.FromArgb(44, 15, 23, 42);

                using (GraphicsPath outerPath = CreateRoundedRectPath(outerRect, outerR))
                using (Pen outerPen = new Pen(outerBorderColor, Math.Max(1.0f, 1.0f * s)))
                {
                    g.DrawPath(outerPen, outerPath);
                }

                using (GraphicsPath innerPath = CreateRoundedRectPath(innerRect, innerR))
                using (LinearGradientBrush innerBrush = new LinearGradientBrush(
                    innerRect,
                    Color.FromArgb(228, 255, 255, 255),
                    Color.FromArgb(118, 255, 255, 255),
                    LinearGradientMode.ForwardDiagonal))
                using (Pen innerPen = new Pen(innerBrush, Math.Max(1.0f, 1.15f * s)))
                {
                    g.DrawPath(innerPen, innerPath);
                }
            }
        }

        private void DrawLanguageGlyph(
            Graphics g,
            RectangleF tileRect,
            StateVisual visual,
            float ratio,
            float glyphScale,
            float glyphOffsetY)
        {
            string glyph = visual.LangText;
            if (string.IsNullOrEmpty(glyph))
            {
                return;
            }

            string fontName = ContainsCjk(glyph) ? _cjkFontName : _latinFontName;
            float baseEm = 42.0f * ratio;
            float emSize = Math.Max(18.0f, baseEm);

            using (FontFamily family = CreateSafeFontFamily(fontName))
            {
                FontStyle style = family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;

                using (GraphicsPath path = new GraphicsPath())
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                    path.AddString(glyph, family, (int)style, emSize, new PointF(0f, 0f), sf);

                    RectangleF bounds = path.GetBounds();
                    if (bounds.Width <= 0.1f || bounds.Height <= 0.1f)
                    {
                        return;
                    }

                    // 自定义多字主标时等比自适应收缩，确保不侵占下方胶囊空间。
                    float maxGlyphW = tileRect.Width * 0.72f;
                    float maxGlyphH = tileRect.Height * 0.44f;
                    float fit = 1.0f;
                    if (bounds.Width > maxGlyphW)
                    {
                        fit = Math.Min(fit, maxGlyphW / bounds.Width);
                    }
                    if (bounds.Height > maxGlyphH)
                    {
                        fit = Math.Min(fit, maxGlyphH / bounds.Height);
                    }

                    float totalScale = fit * glyphScale;
                    float targetCx = tileRect.X + tileRect.Width * 0.5f;
                    float targetCy = tileRect.Y + tileRect.Height * 0.39f + glyphOffsetY;

                    using (Matrix m = new Matrix())
                    {
                        m.Translate(-bounds.X - bounds.Width * 0.5f, -bounds.Y - bounds.Height * 0.5f);
                        m.Scale(totalScale, totalScale, MatrixOrder.Append);
                        m.Translate(targetCx, targetCy, MatrixOrder.Append);
                        path.Transform(m);
                    }

                    // 柔和同色柔光虚影
                    float[] glowWidths = new float[] { 7.8f, 4.4f, 2.0f };
                    int[] glowAlphas = _isDarkTheme
                        ? new int[] { 20, 34, 48 }
                        : new int[] { 15, 24, 30 };

                    for (int i = 0; i < glowWidths.Length; i++)
                    {
                        Color gc = _isDarkTheme
                            ? Color.FromArgb(glowAlphas[i], visual.LangAccent.R, visual.LangAccent.G, visual.LangAccent.B)
                            : Color.FromArgb(glowAlphas[i], 255, 255, 255);
                        using (Pen gp = new Pen(gc, glowWidths[i] * ratio))
                        {
                            gp.LineJoin = LineJoin.Round;
                            gp.StartCap = LineCap.Round;
                            gp.EndCap = LineCap.Round;
                            g.DrawPath(gp, path);
                        }
                    }

                    // 深色模式下主字标微投影增加水晶悬浮层次
                    if (_isDarkTheme)
                    {
                        using (Matrix sm = new Matrix())
                        {
                            sm.Translate(0f, 1.6f * ratio);
                            using (GraphicsPath shadowPath = (GraphicsPath)path.Clone())
                            {
                                shadowPath.Transform(sm);
                                using (SolidBrush sb = new SolidBrush(Color.FromArgb(74, 2, 6, 23)))
                                {
                                    g.FillPath(sb, shadowPath);
                                }
                            }
                        }
                    }

                    // 高对比通透纵向渐变填充
                    RectangleF finalBounds = path.GetBounds();
                    finalBounds.Inflate(1f, 1f);
                    Color topFill;
                    Color botFill;

                    if (_isDarkTheme)
                    {
                        topFill = BlendColor(Color.FromArgb(255, 255, 255), visual.LangAccent, 0.24f);
                        botFill = BlendColor(Color.FromArgb(241, 245, 249), visual.LangAccent, 0.50f);
                    }
                    else
                    {
                        topFill = DarkenTowardSlate(visual.LangAccent, 0.22f);
                        botFill = DarkenTowardSlate(visual.LangAccent, 0.44f);
                    }

                    using (LinearGradientBrush fg = new LinearGradientBrush(
                        finalBounds,
                        topFill,
                        botFill,
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(fg, path);
                    }
                }
            }
        }

        private void DrawCapsCapsule(
            Graphics g,
            RectangleF tileRect,
            StateVisual visual,
            float ratio,
            float capsuleAlpha,
            float capsuleScale,
            float capsuleOffsetY)
        {
            string text = visual.CapsText;
            if (string.IsNullOrEmpty(text) || capsuleAlpha <= 0.01f)
            {
                return;
            }

            text = text.Trim();
            if (text.Length == 0)
            {
                return;
            }

            float capH = Math.Max(14.0f, 22.0f * ratio);
            float fontSize = Math.Max(8.5f, 11.5f * ratio);
            float minCapW = 58.0f * ratio;
            float maxCapW = tileRect.Width * 0.82f;

            string fontName = ContainsCjk(text) ? _cjkFontName : _latinFontName;

            using (FontFamily family = CreateSafeFontFamily(fontName))
            {
                FontStyle style = family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;

                float iconW = visual.IsCapsOn ? (7.2f * ratio) : (4.5f * ratio);
                float iconGap = visual.IsCapsOn ? (4.4f * ratio) : (5.0f * ratio);
                float padLeft = visual.IsCapsOn ? (9.0f * ratio) : (10.0f * ratio);
                float padRight = visual.IsCapsOn ? (9.5f * ratio) : (10.5f * ratio);

                RectangleF textInkBounds;
                float textWidth = MeasureTextInkWidth(g, family, style, fontSize, text, out textInkBounds);

                // 自定义较长文字（如 4+ 字）时微缩字号确保稳妥放入胶囊内
                float maxTextW = Math.Max(12.0f, maxCapW - padLeft - iconW - iconGap - padRight);
                if (textWidth > maxTextW)
                {
                    float shrink = maxTextW / textWidth;
                    fontSize = Math.Max(7.0f, fontSize * shrink);
                    textWidth = MeasureTextInkWidth(g, family, style, fontSize, text, out textInkBounds);
                }

                float contentW = iconW + iconGap + textWidth;
                float capW = Math.Min(maxCapW, Math.Max(minCapW, padLeft + contentW + padRight));
                float capR = capH * 0.5f;

                float centerX = tileRect.X + tileRect.Width * 0.5f;
                float centerY = tileRect.Y + tileRect.Height * 0.765f + capsuleOffsetY;

                GraphicsState saved = g.Save();
                g.TranslateTransform(centerX, centerY);
                if (Math.Abs(capsuleScale - 1.0f) > 0.001f)
                {
                    g.ScaleTransform(capsuleScale, capsuleScale);
                }

                RectangleF capRect = new RectangleF(-capW * 0.5f, -capH * 0.5f, capW, capH);

                if (visual.IsCapsOn)
                {
                    DrawCapsOnCapsule(g, capRect, capR, ratio, visual, capsuleAlpha, family, style, fontSize, text, textInkBounds, iconW, iconGap, contentW);
                }
                else
                {
                    DrawCapsOffCapsule(g, capRect, capR, ratio, visual, capsuleAlpha, family, style, fontSize, text, textInkBounds, iconW, iconGap, contentW);
                }

                g.Restore(saved);
            }
        }

        private void DrawCapsOffCapsule(
            Graphics g,
            RectangleF capRect,
            float capR,
            float ratio,
            StateVisual visual,
            float alphaFactor,
            FontFamily family,
            FontStyle style,
            float fontSize,
            string text,
            RectangleF textInkBounds,
            float dotSize,
            float iconGap,
            float contentW)
        {
            using (GraphicsPath capPath = CreateRoundedRectPath(capRect, capR))
            {
                Color bgColor = _isDarkTheme
                    ? Color.FromArgb(ClampAlpha(0.12 * alphaFactor), 255, 255, 255)
                    : Color.FromArgb(ClampAlpha(0.08 * alphaFactor), 15, 23, 42);
                using (SolidBrush bgBrush = new SolidBrush(bgColor))
                {
                    g.FillPath(bgBrush, capPath);
                }

                Color borderColor = _isDarkTheme
                    ? Color.FromArgb(ClampAlpha(0.20 * alphaFactor), 255, 255, 255)
                    : Color.FromArgb(ClampAlpha(0.12 * alphaFactor), 15, 23, 42);
                using (Pen borderPen = new Pen(borderColor, Math.Max(0.85f, 1.0f * ratio)))
                {
                    g.DrawPath(borderPen, capPath);
                }
            }

            float contentLeft = -contentW * 0.5f;

            // 小巧柔和状态点（淡淡融合语言色，保持克制安静）
            Color dotBase = _isDarkTheme
                ? BlendColor(visual.CapsOffColor, visual.LangAccent, 0.28f)
                : BlendColor(visual.CapsOffColor, visual.LangAccent, 0.36f);
            if (!_isDarkTheme)
            {
                dotBase = DarkenTowardSlate(dotBase, 0.16f);
            }
            Color dotColor = Color.FromArgb(ClampAlpha((_isDarkTheme ? 0.85 : 0.80) * alphaFactor), dotBase.R, dotBase.G, dotBase.B);

            float dotY = -dotSize * 0.5f;
            using (SolidBrush dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, contentLeft, dotY, dotSize, dotSize);
            }

            Color textColor = _isDarkTheme
                ? Color.FromArgb(ClampAlpha(0.90 * alphaFactor), 241, 245, 249)
                : Color.FromArgb(ClampAlpha(0.88 * alphaFactor), 30, 41, 59);

            float textLeft = contentLeft + dotSize + iconGap;
            DrawCenteredCapsuleText(g, family, style, fontSize, text, textInkBounds, textLeft, 0.0f, textColor);
        }

        private void DrawCapsOnCapsule(
            Graphics g,
            RectangleF capRect,
            float capR,
            float ratio,
            StateVisual visual,
            float alphaFactor,
            FontFamily family,
            FontStyle style,
            float fontSize,
            string text,
            RectangleF textInkBounds,
            float arrowW,
            float iconGap,
            float contentW)
        {
            // 胶囊下方柔和暖金外发光
            float glowPadX = 11.0f * ratio;
            float glowPadY = 8.0f * ratio;
            RectangleF glowRect = new RectangleF(
                capRect.X - glowPadX,
                capRect.Y - glowPadY * 0.55f + 2.5f * ratio,
                capRect.Width + glowPadX * 2f,
                capRect.Height + glowPadY * 1.9f);
            using (GraphicsPath glowPath = new GraphicsPath())
            {
                glowPath.AddEllipse(glowRect);
                using (PathGradientBrush gpb = new PathGradientBrush(glowPath))
                {
                    int peak = ClampAlpha((_isDarkTheme ? 0.34 : 0.28) * alphaFactor);
                    gpb.CenterPoint = new PointF(0f, capRect.Bottom * 0.35f + 1.5f * ratio);
                    gpb.CenterColor = Color.FromArgb(peak, visual.CapsOnColor.R, visual.CapsOnColor.G, visual.CapsOnColor.B);
                    gpb.SurroundColors = new Color[] { Color.FromArgb(0, visual.CapsOnColor.R, visual.CapsOnColor.G, visual.CapsOnColor.B) };
                    gpb.FocusScales = new PointF(0.45f, 0.25f);
                    g.FillPath(gpb, glowPath);
                }
            }

            // 暖金高亮渐变主体
            Color goldTop = BlendColor(visual.CapsOnColor, Color.FromArgb(255, 251, 200), 0.30f);
            Color goldBot = BlendColor(visual.CapsOnColor, Color.FromArgb(217, 119, 6), 0.34f);

            using (GraphicsPath capPath = CreateRoundedRectPath(capRect, capR))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    capRect,
                    Color.FromArgb(ClampAlpha(0.98 * alphaFactor), goldTop.R, goldTop.G, goldTop.B),
                    Color.FromArgb(ClampAlpha(0.98 * alphaFactor), goldBot.R, goldBot.G, goldBot.B),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(fill, capPath);
                }

                // 顶部极细腻微亮高光弧
                RectangleF hiRect = new RectangleF(
                    capRect.X + 0.8f * ratio,
                    capRect.Y + 0.8f * ratio,
                    capRect.Width - 1.6f * ratio,
                    capRect.Height - 1.6f * ratio);
                float hiR = Math.Max(2f, capR - 0.8f * ratio);
                using (GraphicsPath hiPath = new GraphicsPath())
                {
                    float hd = hiR * 2f;
                    hiPath.AddArc(hiRect.Left, hiRect.Top, hd, hd, 195f, 75f);
                    hiPath.AddArc(hiRect.Right - hd, hiRect.Top, hd, hd, 270f, 75f);
                    using (LinearGradientBrush hiBrush = new LinearGradientBrush(
                        new PointF(hiRect.Left, hiRect.Top),
                        new PointF(hiRect.Right, hiRect.Top),
                        Color.FromArgb(0, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255)))
                    {
                        ColorBlend hcb = new ColorBlend(3);
                        hcb.Colors = new Color[]
                        {
                            Color.FromArgb(ClampAlpha(0.10 * alphaFactor), 255, 255, 255),
                            Color.FromArgb(ClampAlpha(0.68 * alphaFactor), 255, 255, 255),
                            Color.FromArgb(ClampAlpha(0.10 * alphaFactor), 255, 255, 255)
                        };
                        hcb.Positions = new float[] { 0.0f, 0.5f, 1.0f };
                        hiBrush.InterpolationColors = hcb;
                        using (Pen hiPen = new Pen(hiBrush, Math.Max(0.9f, 1.05f * ratio)))
                        {
                            hiPen.StartCap = LineCap.Round;
                            hiPen.EndCap = LineCap.Round;
                            g.DrawPath(hiPen, hiPath);
                        }
                    }
                }

                // 精致轮廓细边（浅色底略压深，深色底微亮琥珀）
                Color rimColor = _isDarkTheme
                    ? Color.FromArgb(ClampAlpha(0.32 * alphaFactor), 255, 247, 214)
                    : Color.FromArgb(ClampAlpha(0.28 * alphaFactor), 146, 64, 14);
                using (Pen rimPen = new Pen(rimColor, Math.Max(0.8f, 0.85f * ratio)))
                {
                    g.DrawPath(rimPen, capPath);
                }
            }

            // 高对比深琥珀棕 #3B1F04 矢量小上箭头 + 纯中文「大写」
            Color inkColor = Color.FromArgb(ClampAlpha(0.98 * alphaFactor), 59, 31, 4);
            float contentLeft = -contentW * 0.5f;
            float arrowH = 7.6f * ratio;

            DrawCapsArrowIcon(g, contentLeft, -arrowH * 0.5f, arrowW, arrowH, inkColor);

            float textLeft = contentLeft + arrowW + iconGap;
            DrawCenteredCapsuleText(g, family, style, fontSize, text, textInkBounds, textLeft, 0.0f, inkColor);
        }

        private static void DrawCapsArrowIcon(
            Graphics g,
            float left,
            float top,
            float width,
            float height,
            Color color)
        {
            // 极简抗锯齿实心上箭头 + 底横条（CapsLock 经典图标造型）
            float cx = left + width * 0.5f;
            float headBottom = top + height * 0.56f;
            float stemHalfW = width * 0.22f;
            float stemBottom = top + height * 0.74f;
            float barTop = top + height * 0.83f;
            float barBottom = top + height;
            float barHalfW = width * 0.34f;

            PointF[] arrowPoly = new PointF[]
            {
                new PointF(cx, top),
                new PointF(left + width, headBottom),
                new PointF(cx + stemHalfW, headBottom),
                new PointF(cx + stemHalfW, stemBottom),
                new PointF(cx - stemHalfW, stemBottom),
                new PointF(cx - stemHalfW, headBottom),
                new PointF(left, headBottom)
            };

            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPolygon(brush, arrowPoly);
                g.FillRectangle(brush, cx - barHalfW, barTop, barHalfW * 2f, Math.Max(1.0f, barBottom - barTop));
            }
        }

        private static float MeasureTextInkWidth(
            Graphics g,
            FontFamily family,
            FontStyle style,
            float fontSize,
            string text,
            out RectangleF inkBounds)
        {
            using (GraphicsPath path = new GraphicsPath())
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                path.AddString(text, family, (int)style, fontSize, new PointF(0f, 0f), sf);
                inkBounds = path.GetBounds();
                return Math.Max(0f, inkBounds.Width);
            }
        }

        private static void DrawCenteredCapsuleText(
            Graphics g,
            FontFamily family,
            FontStyle style,
            float fontSize,
            string text,
            RectangleF inkBounds,
            float targetLeft,
            float targetCenterY,
            Color color)
        {
            // 使用 DrawString + 墨迹边界精确偏移，兼顾小字号笔画饱满度与像素级居中。
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (Font font = new Font(family, fontSize, style, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            using (SolidBrush brush = new SolidBrush(color))
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                float drawX = targetLeft - inkBounds.X;
                float drawY = targetCenterY - (inkBounds.Y + inkBounds.Height * 0.5f);
                g.DrawString(text, font, brush, drawX, drawY, sf);
            }
        }

        private static float ComputeCapsEmphasisScale(double p)
        {
            // 0.84 -> 1.08 -> 1.0 弹性强调缩放
            if (p <= 0.0) return 0.84f;
            if (p >= 1.0) return 1.0f;

            const double peakAt = 0.54;
            if (p < peakAt)
            {
                double t = p / peakAt;
                return (float)(0.84 + 0.24 * EaseOutCubic(t));
            }
            else
            {
                double t = (p - peakAt) / (1.0 - peakAt);
                return (float)(1.08 - 0.08 * EaseInOutCubic(t));
            }
        }

        private void PushEmptyFrame()
        {
            using (Bitmap empty = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
            {
                PushLayeredBitmap(empty, 0);
            }
        }

        private void PushLayeredBitmap(Bitmap bitmap, byte sourceConstantAlpha)
        {
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                return;
            }

            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                memDc = NativeMethods.CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero)
                {
                    return;
                }

                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                NativeMethods.POINT ptSrc = new NativeMethods.POINT(0, 0);
                NativeMethods.POINT ptDst = new NativeMethods.POINT(_metrics.WindowX, _metrics.WindowY);
                NativeMethods.SIZE size = new NativeMethods.SIZE(bitmap.Width, bitmap.Height);

                NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
                blend.BlendOp = NativeMethods.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = sourceConstantAlpha;
                blend.AlphaFormat = NativeMethods.AC_SRC_ALPHA;

                NativeMethods.UpdateLayeredWindow(
                    _window.Handle,
                    screenDc,
                    ref ptDst,
                    ref size,
                    memDc,
                    ref ptSrc,
                    0,
                    ref blend,
                    NativeMethods.ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, oldBitmap);
                }
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(hBitmap);
                }
                if (memDc != IntPtr.Zero)
                {
                    NativeMethods.DeleteDC(memDc);
                }
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private StateVisual GetStateVisual(HudSnapshot snapshot)
        {
            StateVisual v = new StateVisual();
            if (snapshot.IsChinese)
            {
                v.LangText = Fallback(_config.ChineseText, "中");
                v.LangAccent = ParseHexColor(_config.ChineseColor, Color.FromArgb(56, 189, 248));
            }
            else
            {
                v.LangText = Fallback(_config.EnglishText, "英");
                v.LangAccent = ParseHexColor(_config.EnglishColor, Color.FromArgb(52, 211, 153));
            }

            v.IsCapsOn = snapshot.IsCapsOn;
            v.TriggeredByCaps = snapshot.TriggeredByCaps;
            v.CapsText = snapshot.IsCapsOn
                ? Fallback(_config.CapsOnText, "大写")
                : Fallback(_config.CapsOffText, "小写");
            v.CapsOnColor = ParseHexColor(_config.CapsOnColor, Color.FromArgb(251, 191, 36));
            v.CapsOffColor = ParseHexColor(_config.CapsOffColor, Color.FromArgb(148, 163, 184));
            return v;
        }

        private static bool ContainsCjk(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= 0x2E80 && ch <= 0xDFFF) return true;
                if (ch >= 0xF900 && ch <= 0xFAFF) return true;
                if (ch >= 0xFF00 && ch <= 0xFFEF) return true;
            }
            return false;
        }

        private static string ResolveFirstInstalledFont(string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    using (FontFamily ff = new FontFamily(candidates[i]))
                    {
                        return ff.Name;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
            return FontFamily.GenericSansSerif.Name;
        }

        private static FontFamily CreateSafeFontFamily(string fontName)
        {
            try
            {
                return new FontFamily(fontName);
            }
            catch (ArgumentException)
            {
                return new FontFamily(FontFamily.GenericSansSerif.Name);
            }
        }

        private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Max(0.5f, Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f));
            float d = r * 2f;

            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static Color ParseHexColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex))
            {
                return fallback;
            }

            string s = hex.Trim();
            if (s.StartsWith("#"))
            {
                s = s.Substring(1);
            }

            if (s.Length == 6)
            {
                int rgb;
                if (int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                {
                    return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
                }
            }
            else if (s.Length == 8)
            {
                uint argb;
                if (uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb))
                {
                    return Color.FromArgb(
                        (int)((argb >> 24) & 0xFF),
                        (int)((argb >> 16) & 0xFF),
                        (int)((argb >> 8) & 0xFF),
                        (int)(argb & 0xFF));
                }
            }

            return fallback;
        }

        private static Color BlendColor(Color a, Color b, float t)
        {
            return Color.FromArgb(
                a.A,
                BlendChannel(a.R, b.R, t),
                BlendChannel(a.G, b.G, t),
                BlendChannel(a.B, b.B, t));
        }

        private static Color DarkenTowardSlate(Color c, float amount)
        {
            return Color.FromArgb(
                255,
                BlendChannel(c.R, 15, amount),
                BlendChannel(c.G, 23, amount),
                BlendChannel(c.B, 42, amount));
        }

        private static int BlendChannel(int a, int b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            int v = (int)Math.Round(a + (b - a) * t);
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        private static string Fallback(string value, string defaultValue)
        {
            return string.IsNullOrEmpty(value) ? defaultValue : value;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }

        private static int ClampAlpha(double ratio)
        {
            int a = (int)Math.Round(ratio * 255.0);
            if (a < 0) return 0;
            if (a > 255) return 255;
            return a;
        }

        private static double EaseOutQuad(double t)
        {
            return 1.0 - (1.0 - t) * (1.0 - t);
        }

        private static double EaseOutCubic(double t)
        {
            double inv = 1.0 - t;
            return 1.0 - inv * inv * inv;
        }

        private static double EaseInCubic(double t)
        {
            return t * t * t;
        }

        private static double EaseInOutCubic(double t)
        {
            if (t < 0.5)
            {
                return 4.0 * t * t * t;
            }
            double f = -2.0 * t + 2.0;
            return 1.0 - (f * f * f) * 0.5;
        }

        private static double EaseOutBack(double t, double overshoot)
        {
            double c3 = overshoot + 1.0;
            double x = t - 1.0;
            return 1.0 + c3 * x * x * x + overshoot * x * x;
        }
    }
}
