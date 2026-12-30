using System;

namespace CrystalIME
{
    public struct HudSnapshot
    {
        public bool IsChinese;
        public bool IsCapsOn;
        public bool TriggeredByCaps;

        public HudSnapshot(bool isChinese, bool isCapsOn, bool triggeredByCaps)
        {
            IsChinese = isChinese;
            IsCapsOn = isCapsOn;
            TriggeredByCaps = triggeredByCaps;
        }
    }

    public sealed class AppConfig
    {
        public string Theme { get; set; }
        public double GlassOpacity { get; set; }
        public int BlurRadius { get; set; }
        public double Scale { get; set; }
        public int TileSize { get; set; }
        public int CornerRadius { get; set; }
        public int DurationMs { get; set; }
        public int OffsetY { get; set; }
        public bool ShowCapsLock { get; set; }
        public bool EnableSheen { get; set; }
        public bool EnableBlur { get; set; }

        public string ChineseText { get; set; }
        public string EnglishText { get; set; }
        public string CapsOnText { get; set; }
        public string CapsOffText { get; set; }

        public string ChineseColor { get; set; }
        public string EnglishColor { get; set; }
        public string CapsOnColor { get; set; }
        public string CapsOffColor { get; set; }

        public AppConfig()
        {
            Theme = "auto";
            GlassOpacity = 0.36;
            BlurRadius = 14;
            Scale = 1.0;
            TileSize = 114;
            CornerRadius = 28;
            DurationMs = 800;
            OffsetY = 0;
            ShowCapsLock = true;
            EnableSheen = true;
            EnableBlur = true;

            ChineseText = "中";
            EnglishText = "英";
            CapsOnText = "大写";
            CapsOffText = "小写";

            ChineseColor = "#38BDF8";
            EnglishColor = "#34D399";
            CapsOnColor = "#FBBF24";
            CapsOffColor = "#94A3B8";
        }

        public AppConfig Clone()
        {
            AppConfig copy = new AppConfig();
            copy.Theme = Theme;
            copy.GlassOpacity = GlassOpacity;
            copy.BlurRadius = BlurRadius;
            copy.Scale = Scale;
            copy.TileSize = TileSize;
            copy.CornerRadius = CornerRadius;
            copy.DurationMs = DurationMs;
            copy.OffsetY = OffsetY;
            copy.ShowCapsLock = ShowCapsLock;
            copy.EnableSheen = EnableSheen;
            copy.EnableBlur = EnableBlur;

            copy.ChineseText = ChineseText;
            copy.EnglishText = EnglishText;
            copy.CapsOnText = CapsOnText;
            copy.CapsOffText = CapsOffText;

            copy.ChineseColor = ChineseColor;
            copy.EnglishColor = EnglishColor;
            copy.CapsOnColor = CapsOnColor;
            copy.CapsOffColor = CapsOffColor;

            return copy;
        }
    }
}
