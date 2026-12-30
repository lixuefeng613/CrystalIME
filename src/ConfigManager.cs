using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace CrystalIME
{
    public sealed class ConfigManager : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const int DebounceMs = 250;
        private const int SelfSaveIgnoreMs = 900;

        private readonly string _configDir;
        private readonly string _configPath;
        private readonly Action<Action> _uiDispatch;
        private readonly object _sync = new object();

        private FileSystemWatcher _watcher;
        private Timer _debounceTimer;
        private long _ignoreUntilUtcTicks;
        private bool _disposed;

        public event Action<AppConfig> ConfigChanged;

        public string ConfigPath
        {
            get { return _configPath; }
        }

        public ConfigManager() : this(null)
        {
        }

        public ConfigManager(Action<Action> uiDispatch)
        {
            _configDir = AppDomain.CurrentDomain.BaseDirectory;
            _configPath = Path.Combine(_configDir, "config.ini");
            _uiDispatch = uiDispatch;
        }

        public AppConfig Load()
        {
            if (!File.Exists(_configPath))
            {
                AppConfig defaults = new AppConfig();
                Save(defaults);
                return defaults;
            }

            string text = ReadFileWithRetry(_configPath);
            if (text == null)
            {
                return new AppConfig();
            }

            AppConfig cfg = ParseIni(text);
            Clamp(cfg);
            return cfg;
        }

        public void Save(AppConfig cfg)
        {
            if (cfg == null)
            {
                throw new ArgumentNullException("cfg");
            }

            AppConfig safe = cfg.Clone();
            Clamp(safe);

            string content = FormatIni(safe);
            lock (_sync)
            {
                Interlocked.Exchange(ref _ignoreUntilUtcTicks, DateTime.UtcNow.AddMilliseconds(SelfSaveIgnoreMs).Ticks);
                try
                {
                    if (!Directory.Exists(_configDir))
                    {
                        Directory.CreateDirectory(_configDir);
                    }
                    File.WriteAllText(_configPath, content, Utf8NoBom);
                }
                finally
                {
                    Interlocked.Exchange(ref _ignoreUntilUtcTicks, DateTime.UtcNow.AddMilliseconds(SelfSaveIgnoreMs).Ticks);
                }
            }
        }

        public void StartWatching()
        {
            lock (_sync)
            {
                if (_disposed || _watcher != null)
                {
                    return;
                }

                if (!Directory.Exists(_configDir))
                {
                    return;
                }

                _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);

                FileSystemWatcher watcher = new FileSystemWatcher(_configDir);
                watcher.Filter = "*.*";
                watcher.IncludeSubdirectories = false;
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime;
                watcher.Changed += OnFileChanged;
                watcher.Created += OnFileChanged;
                watcher.Renamed += OnFileRenamed;
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
        }

        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            if (!IsTargetFile(e.FullPath) && !IsTargetFile(e.Name))
            {
                return;
            }
            ScheduleReload();
        }

        private void OnFileRenamed(object sender, RenamedEventArgs e)
        {
            if (!IsTargetFile(e.FullPath) && !IsTargetFile(e.Name) && !IsTargetFile(e.OldFullPath) && !IsTargetFile(e.OldName))
            {
                return;
            }
            ScheduleReload();
        }

        private bool IsTargetFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string fileName = Path.GetFileName(path);
            return string.Equals(fileName, "config.ini", StringComparison.OrdinalIgnoreCase);
        }

        private void ScheduleReload()
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _ignoreUntilUtcTicks))
            {
                return;
            }

            lock (_sync)
            {
                if (_disposed || _debounceTimer == null)
                {
                    return;
                }
                _debounceTimer.Change(DebounceMs, Timeout.Infinite);
            }
        }

        private void OnDebounceElapsed(object state)
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _ignoreUntilUtcTicks))
            {
                return;
            }

            bool isDisposed;
            lock (_sync)
            {
                isDisposed = _disposed;
            }
            if (isDisposed || !File.Exists(_configPath))
            {
                return;
            }

            string text = ReadFileWithRetry(_configPath);
            if (text == null)
            {
                return;
            }

            AppConfig reloaded = ParseIni(text);
            Clamp(reloaded);

            Action<AppConfig> handler = ConfigChanged;
            if (handler == null)
            {
                return;
            }

            if (_uiDispatch != null)
            {
                _uiDispatch(delegate
                {
                    Action<AppConfig> currentHandler = ConfigChanged;
                    if (currentHandler != null)
                    {
                        currentHandler(reloaded);
                    }
                });
            }
            else
            {
                handler(reloaded);
            }
        }

        private static string ReadFileWithRetry(string path)
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader sr = new StreamReader(fs, Utf8NoBom, true))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (IOException)
                {
                    if (i < 3)
                    {
                        Thread.Sleep(40);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    if (i < 3)
                    {
                        Thread.Sleep(40);
                    }
                }
            }
            return null;
        }

        private static AppConfig ParseIni(string text)
        {
            AppConfig cfg = new AppConfig();
            string currentSection = string.Empty;

            using (StringReader reader = new StringReader(text))
            {
                string rawLine;
                while ((rawLine = reader.ReadLine()) != null)
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    {
                        continue;
                    }

                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        currentSection = line.Substring(1, line.Length - 2).Trim();
                        continue;
                    }

                    if (currentSection.Length > 0 && !string.Equals(currentSection, "Settings", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int eqIndex = line.IndexOf('=');
                    if (eqIndex <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, eqIndex).Trim();
                    string val = line.Substring(eqIndex + 1).Trim();

                    ApplyKeyValue(cfg, key, val);
                }
            }

            return cfg;
        }

        private static void ApplyKeyValue(AppConfig cfg, string key, string val)
        {
            string lowerKey = key.ToLowerInvariant();
            int intVal;
            double dblVal;
            bool boolVal;

            switch (lowerKey)
            {
                case "theme":
                    cfg.Theme = val;
                    break;
                case "glassopacity":
                    if (TryParseDouble(val, out dblVal)) cfg.GlassOpacity = dblVal;
                    break;
                case "blurradius":
                    if (TryParseInt(val, out intVal)) cfg.BlurRadius = intVal;
                    break;
                case "scale":
                    if (TryParseDouble(val, out dblVal)) cfg.Scale = dblVal;
                    break;
                case "tilesize":
                    if (TryParseInt(val, out intVal)) cfg.TileSize = intVal;
                    break;
                case "cornerradius":
                    if (TryParseInt(val, out intVal)) cfg.CornerRadius = intVal;
                    break;
                case "durationms":
                    if (TryParseInt(val, out intVal)) cfg.DurationMs = intVal;
                    break;
                case "offsety":
                    if (TryParseInt(val, out intVal)) cfg.OffsetY = intVal;
                    break;
                case "showcapslock":
                    if (TryParseBool(val, out boolVal)) cfg.ShowCapsLock = boolVal;
                    break;
                case "enablesheen":
                    if (TryParseBool(val, out boolVal)) cfg.EnableSheen = boolVal;
                    break;
                case "enableblur":
                    if (TryParseBool(val, out boolVal)) cfg.EnableBlur = boolVal;
                    break;
                case "chinesetext":
                    if (!string.IsNullOrEmpty(val)) cfg.ChineseText = val;
                    break;
                case "englishtext":
                    if (!string.IsNullOrEmpty(val)) cfg.EnglishText = val;
                    break;
                case "capsontext":
                    if (!string.IsNullOrEmpty(val)) cfg.CapsOnText = val;
                    break;
                case "capsofftext":
                    if (!string.IsNullOrEmpty(val)) cfg.CapsOffText = val;
                    break;
                case "chinesecolor":
                    if (!string.IsNullOrEmpty(val)) cfg.ChineseColor = val;
                    break;
                case "englishcolor":
                    if (!string.IsNullOrEmpty(val)) cfg.EnglishColor = val;
                    break;
                case "capsoncolor":
                    if (!string.IsNullOrEmpty(val)) cfg.CapsOnColor = val;
                    break;
                case "capsoffcolor":
                    if (!string.IsNullOrEmpty(val)) cfg.CapsOffColor = val;
                    break;
            }
        }

        public static void Clamp(AppConfig cfg)
        {
            if (cfg == null)
            {
                return;
            }

            string theme = string.IsNullOrEmpty(cfg.Theme) ? "auto" : cfg.Theme.Trim().ToLowerInvariant();
            if (theme != "auto" && theme != "dark" && theme != "light")
            {
                theme = "auto";
            }
            cfg.Theme = theme;

            cfg.GlassOpacity = ClampDouble(cfg.GlassOpacity, 0.15, 0.85, 0.36);
            cfg.BlurRadius = ClampInt(cfg.BlurRadius, 4, 30);
            cfg.Scale = ClampDouble(cfg.Scale, 0.6, 2.0, 1.0);
            cfg.TileSize = ClampInt(cfg.TileSize, 72, 180);
            cfg.CornerRadius = ClampInt(cfg.CornerRadius, 8, 50);
            cfg.DurationMs = ClampInt(cfg.DurationMs, 300, 3000);
            cfg.OffsetY = ClampInt(cfg.OffsetY, -400, 400);

            AppConfig defaults = new AppConfig();
            if (string.IsNullOrEmpty(cfg.ChineseText)) cfg.ChineseText = defaults.ChineseText;
            if (string.IsNullOrEmpty(cfg.EnglishText)) cfg.EnglishText = defaults.EnglishText;
            if (string.IsNullOrEmpty(cfg.CapsOnText)) cfg.CapsOnText = defaults.CapsOnText;
            if (string.IsNullOrEmpty(cfg.CapsOffText)) cfg.CapsOffText = defaults.CapsOffText;

            cfg.ChineseColor = NormalizeHexColor(cfg.ChineseColor, defaults.ChineseColor);
            cfg.EnglishColor = NormalizeHexColor(cfg.EnglishColor, defaults.EnglishColor);
            cfg.CapsOnColor = NormalizeHexColor(cfg.CapsOnColor, defaults.CapsOnColor);
            cfg.CapsOffColor = NormalizeHexColor(cfg.CapsOffColor, defaults.CapsOffColor);
        }

        private static string NormalizeHexColor(string value, string fallback)
        {
            if (string.IsNullOrEmpty(value))
            {
                return fallback;
            }
            string s = value.Trim();
            if (s.Length == 7 && s[0] == '#')
            {
                for (int i = 1; i < 7; i++)
                {
                    char c = s[i];
                    bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                    if (!isHex)
                    {
                        return fallback;
                    }
                }
                return s.ToUpperInvariant();
            }
            return fallback;
        }

        private static bool TryParseInt(string s, out int value)
        {
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseDouble(string s, out double value)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseBool(string s, out bool value)
        {
            string lower = s.Trim().ToLowerInvariant();
            if (lower == "true" || lower == "1" || lower == "yes" || lower == "on")
            {
                value = true;
                return true;
            }
            if (lower == "false" || lower == "0" || lower == "no" || lower == "off")
            {
                value = false;
                return true;
            }
            value = false;
            return false;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double ClampDouble(double value, double min, double max, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static string FormatIni(AppConfig cfg)
        {
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine("; CrystalIME 配置文件（保存后自动热重载，无需重启）");
            sb.AppendLine("[Settings]");
            sb.AppendLine("; 玻璃主题: auto（自动适应背景亮度） / dark（深色水晶） / light（浅色水晶）");
            sb.AppendLine("Theme=" + cfg.Theme);
            sb.AppendLine("; 玻璃不透明度 (0.15 ~ 0.85)");
            sb.AppendLine("GlassOpacity=" + cfg.GlassOpacity.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("; 磨砂模糊半径 (4 ~ 30)");
            sb.AppendLine("BlurRadius=" + cfg.BlurRadius.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 整体缩放倍率 (0.6 ~ 2.0)");
            sb.AppendLine("Scale=" + cfg.Scale.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("; 方砖基础边长像素 (72 ~ 180)");
            sb.AppendLine("TileSize=" + cfg.TileSize.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 圆角半径像素 (8 ~ 50)");
            sb.AppendLine("CornerRadius=" + cfg.CornerRadius.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 稳态停留时长毫秒 (300 ~ 3000)");
            sb.AppendLine("DurationMs=" + cfg.DurationMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 垂直偏移像素，正值向下，负值向上 (-400 ~ 400)");
            sb.AppendLine("OffsetY=" + cfg.OffsetY.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 是否显示大写锁定 (CapsLock) 切换提示 (true / false)");
            sb.AppendLine("ShowCapsLock=" + (cfg.ShowCapsLock ? "true" : "false"));
            sb.AppendLine("; 是否启用斜向玻璃扫光动效 (true / false)");
            sb.AppendLine("EnableSheen=" + (cfg.EnableSheen ? "true" : "false"));
            sb.AppendLine("; 是否启用实时背景透底磨砂模糊 (true / false)");
            sb.AppendLine("EnableBlur=" + (cfg.EnableBlur ? "true" : "false"));
            sb.AppendLine();
            sb.AppendLine("; 状态文案（纯中文双态显示）");
            sb.AppendLine("ChineseText=" + cfg.ChineseText);
            sb.AppendLine("EnglishText=" + cfg.EnglishText);
            sb.AppendLine("CapsOnText=" + cfg.CapsOnText);
            sb.AppendLine("CapsOffText=" + cfg.CapsOffText);
            sb.AppendLine();
            sb.AppendLine("; 状态主题色（十六进制）");
            sb.AppendLine("ChineseColor=" + cfg.ChineseColor);
            sb.AppendLine("EnglishColor=" + cfg.EnglishColor);
            sb.AppendLine("CapsOnColor=" + cfg.CapsOnColor);
            sb.AppendLine("CapsOffColor=" + cfg.CapsOffColor);
            return sb.ToString();
        }

        public void Dispose()
        {
            FileSystemWatcher watcherToDispose;
            Timer timerToDispose;

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                watcherToDispose = _watcher;
                _watcher = null;
                timerToDispose = _debounceTimer;
                _debounceTimer = null;
            }

            if (watcherToDispose != null)
            {
                watcherToDispose.EnableRaisingEvents = false;
                watcherToDispose.Changed -= OnFileChanged;
                watcherToDispose.Created -= OnFileChanged;
                watcherToDispose.Renamed -= OnFileRenamed;
                watcherToDispose.Dispose();
            }

            if (timerToDispose != null)
            {
                timerToDispose.Dispose();
            }
        }
    }
}
