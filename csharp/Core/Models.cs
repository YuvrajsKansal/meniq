using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json.Serialization;

namespace OpenPixel.Core
{
    public static class DipMetrics
    {
        public const float PillW = 264.0f;
        public const float PillH = 42.0f;
        public const float RecPillW = 292.0f;
        public const float CardW = 456.0f;
        public const float CardWTerminal = 640.0f;
        public const float CardWGitHub = 680.0f;
        public const float FlareR = 14.0f;
        public const float TopOffsetIsland = 8.0f;
        public const float TopOffsetNotch = 0.0f;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct DpiPoint { public int X; public int Y; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(DpiPoint pt, uint dwFlags);

        [System.Runtime.InteropServices.DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public static float GetMonitorDpiScale(Rectangle monitorBounds)
        {
            try
            {
                var center = new DpiPoint
                {
                    X = monitorBounds.Left + monitorBounds.Width / 2,
                    Y = monitorBounds.Top + monitorBounds.Height / 2
                };
                IntPtr hMon = MonitorFromPoint(center, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out _) == 0 && dx >= 72)
                    return Math.Clamp(dx / 96.0f, 1.0f, 3.0f);
            }
            catch { }
            try
            {
                using var probe = Graphics.FromHwnd(IntPtr.Zero);
                return Math.Clamp(probe.DpiX / 96.0f, 1.0f, 3.0f);
            }
            catch { return 1.0f; }
        }

        public static void GetTargetDisplayWorkDip(int monitorIndex, out float workW, out float workH, out float dpiScale)
        {
            dpiScale = 1.0f;
            Rectangle area = new(0, 0, 1366, 768);
            try
            {
                var screens = System.Windows.Forms.Screen.AllScreens;
                if (screens.Length > 0)
                {
                    int idx = Math.Clamp(monitorIndex, 0, screens.Length - 1);
                    area = screens[idx].Bounds;
                }
                else if (System.Windows.Forms.Screen.PrimaryScreen != null)
                {
                    area = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                }
                dpiScale = GetMonitorDpiScale(area);
            }
            catch { }
            workW = Math.Clamp(area.Width / dpiScale, 960.0f, 5120.0f);
            workH = Math.Clamp(area.Height / dpiScale, 540.0f, 2880.0f);
        }

        public static void ComputeOptimalBaseline(
            float workW, float workH,
            out float pillW, out float pillH,
            out float openW, out float openH)
        {
            pillW = Math.Clamp(workW * 0.168f, 244.0f, 286.0f);
            pillH = Math.Clamp(workH * 0.044f, 40.0f, 44.0f);
            openW = Math.Clamp(workW * 0.34f, 480.0f, 540.0f);
            openH = Math.Clamp(workH * 0.24f, 172.0f, 268.0f);
        }

        public const float HMusic = 180.0f;
        public const float HChat = 184.0f;
        public const float HShelf = 224.0f;
        public const float HLauncher = 204.0f;
        public const float HCalls = 192.0f;
        public const float HWidgets = 252.0f;
        public const float HClipboard = 240.0f;
        public const float HControls = 258.0f;
        public const float HNotifications = 274.0f;
        public const float HWeb = 262.0f;
        public const float HTerminal = 402.0f;
        public const float HGitHub = 296.0f;
        public const float HAiChat = 356.0f;
        public const float HAiUsage = 320.0f;
        public const float HDiscord = 282.0f;
        public const float HFiles = 318.0f;
        public const float HWallpapers = 316.0f;
        public const float HMemory = 336.0f;
    }

    public enum IslandShape { Island = 0, Notch = 1 }
    public enum EdgePlacement { TopCenter = 0, LeftEdge = 1, RightEdge = 2 }
    public enum TaskbarAutoHideMode { AlwaysVisible = 0, SmartIntellihide = 1, AlwaysAutoHide = 2 }
    public enum TaskbarDockStyle { DockedGlassBar = 0, FloatingPill = 1 }

    public enum SurfaceTheme
    {
        LiquidGlass = 0,
        CandyGlass = 1,
        Acrylic = 2,
        Black = 3,
        PureBlack = 4,
        Graphite = 5,
        PureWhite = 6,
        Rose = 7,
        Lavender = 8,
        Peach = 9,
        Sakura = 10
    }

    public enum ProgressBarStyle
    {
        Wave = 0,
        Pixels = 1,
        Comet = 2,
        SongShape = 3,
        Simple = 4,
        Hearts = 5
    }

    public enum VisualizerStyle { Pixels = 0, Bars = 1 }
    public enum CardBackgroundMode { AlbumColours = 0, Plain = 1 }
    public enum MotionSpeed { Calm = 0, Normal = 1, Quick = 2 }

    public enum RestingInfoMode
    {
        MediaOnly = 0,
        Time = 1,
        Date = 2,
        Weather = 3,
        Battery = 4,
        CpuTemp = 5,
        NextEvent = 6,
        PixelPet = 7
    }

    public enum PanelId
    {
        Music = 0,
        Web = 1,
        Notifications = 2,
        Chat = 3,
        Shelf = 4,
        Clipboard = 5,
        Widgets = 6,
        Controls = 7,
        Launcher = 8,
        Calls = 9,
        PhoneDeck = 10,
        Terminal = 11,
        GitHub = 12,
        AiChat = 13,
        AiUsage = 14,
        Discord = 15,
        Files = 16,
        Wallpapers = 17,
        Memory = 18
    }

    public enum ClipboardCategory
    {
        All = 0,
        Text = 1,
        Links = 2,
        Images = 3,
        Files = 4,
        Snippets = 5
    }

    public enum SettingsCategory
    {
        General = 0,
        Accessibility = 1,
        Appearance = 2,
        Island = 3,
        Taskbar = 4,
        Panels = 5,
        Widgets = 6,
        Wallpaper = 7,
        Calls = 8,
        Streaming = 9,
        Gaming = 10,
        AiAgents = 11,
        Tools = 12,
        Keys = 13,
        About = 14,
        Lyrics = 15
    }

    public enum GameOverlayMode
    {
        OffHideCompletely = 0,
        SlimStrip = 1,
        Normal = 2
    }

    public enum WidgetType
    {
        DayClock = 0,
        Clock = 1,
        WorldClock = 2,
        MinimalWeather = 3,
        Calendar = 4,
        TodoList = 5,
        Photos = 6,
        Batteries = 7,
        FocusTimer = 8,
        PcStats = 9,
        AnalogClock = 10,
        PlainWeather = 11,
        CustomTile = 12,
        StockPrices = 13,
        NowPlaying = 14,
        FlipClock = 15,
        NetSpeed = 16,
        Countdown = 17,
        DailyQuote = 18,
        OnlineFriends = 19,
        MinimalClock = 20,
        VinylPlayer = 21,
        AlbumCard = 22,
        LyricsCard = 23,
        IosBatteryRings = 24,
        IosSmartStack = 25,
        IosWeatherSky = 26,
        IosActivityRings = 27,
        IosCalendarCountdown = 28,
        IosWorldClock = 29,
        IosPhotosMemory = 30,
        IosNowPlaying = 31
    }

    public enum TopPopupType
    {
        None = 0,
        Volume = 1,
        Brightness = 2,
        MicMute = 3,
        LockKey = 4,
        ColorPicker = 5,
        AgentNudge = 6,
        Reminder = 7,
        Notice = 8,
        Usb = 9,
        Charging = 10,
        Wifi = 11,
        Bluetooth = 12,
        VerificationCode = 13
    }

    public sealed class ThemeSpec
    {
        public string Name { get; init; } = "";
        public Color Fill { get; init; }
        public Color Edge { get; init; }
        public Color Accent { get; init; }
        public Color TextPrimary { get; init; }
        public Color TextMuted { get; init; }
        public Color TextFaint { get; init; }
        public ProgressBarStyle DefaultBar { get; init; }
        public bool IsGlass { get; init; }
        public bool IsLight { get; init; }

        public static float RelativeLuminance(Color c)
        {
            static float Lin(float v) => (v <= 0.03928f) ? (v / 12.92f) : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
            return 0.2126f * Lin(c.R / 255f) + 0.7152f * Lin(c.G / 255f) + 0.0722f * Lin(c.B / 255f);
        }

        public static Color AdaptiveInkForBackground(Color bg)
        {
            return RelativeLuminance(bg) > 0.42f
                ? Color.FromArgb(255, 12, 12, 14)     // --ink: #0C0C0E
                : Color.FromArgb(255, 239, 237, 232); // --paper: #EFEDE8
        }

        // Soft themes animate ambient particles; used to decide when the 60 fps
        // island loop has to keep running.
        public static bool HasAmbience(SurfaceTheme t) =>
            t == SurfaceTheme.Rose || t == SurfaceTheme.Lavender ||
            t == SurfaceTheme.Peach || t == SurfaceTheme.Sakura;

        private static Color LerpColor(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)MathF.Round(a.A + (b.A - a.A) * t),
                (int)MathF.Round(a.R + (b.R - a.R) * t),
                (int)MathF.Round(a.G + (b.G - a.G) * t),
                (int)MathF.Round(a.B + (b.B - a.B) * t));
        }

        // Blends two surfaces so a theme switch cross-fades instead of hard-cutting.
        public static ThemeSpec Lerp(ThemeSpec a, ThemeSpec b, float t)
        {
            if (t >= 0.999f || ReferenceEquals(a, b)) return b;
            if (t <= 0.001f) return a;
            return new ThemeSpec
            {
                Name = t < 0.5f ? a.Name : b.Name,
                Fill = LerpColor(a.Fill, b.Fill, t),
                Edge = LerpColor(a.Edge, b.Edge, t),
                Accent = LerpColor(a.Accent, b.Accent, t),
                TextPrimary = LerpColor(a.TextPrimary, b.TextPrimary, t),
                TextMuted = LerpColor(a.TextMuted, b.TextMuted, t),
                TextFaint = LerpColor(a.TextFaint, b.TextFaint, t),
                DefaultBar = t < 0.5f ? a.DefaultBar : b.DefaultBar,
                IsGlass = t < 0.5f ? a.IsGlass : b.IsGlass,
                IsLight = t < 0.5f ? a.IsLight : b.IsLight
            };
        }

        private static readonly ThemeSpec[] Specs = new[]
        {
            // 0: Liquid Glass (Obsidian optical glass — crystal clear, zero milky glare)
            new ThemeSpec
            {
                Name = "Liquid Glass",
                Fill = Color.FromArgb(118, 8, 10, 15),
                Edge = Color.FromArgb(52, 255, 255, 255),
                Accent = Color.FromArgb(255, 255, 255, 255),
                TextPrimary = Color.FromArgb(255, 244, 242, 238),
                TextMuted = Color.FromArgb(255, 206, 203, 196),
                TextFaint = Color.FromArgb(255, 162, 160, 154),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = true,
                IsLight = false
            },
            // 1: Candy glass
            new ThemeSpec
            {
                Name = "Candy glass",
                Fill = Color.FromArgb(148, 42, 16, 48),
                Edge = Color.FromArgb(88, 255, 198, 236),
                Accent = Color.FromArgb(255, 255, 158, 207),
                TextPrimary = Color.FromArgb(255, 248, 242, 246),
                TextMuted = Color.FromArgb(255, 225, 195, 218),
                TextFaint = Color.FromArgb(255, 180, 148, 172),
                DefaultBar = ProgressBarStyle.Hearts,
                IsGlass = true,
                IsLight = false
            },
            // 2: Windows 11 Frosted Obsidian Acrylic
            new ThemeSpec
            {
                Name = "Acrylic",
                Fill = Color.FromArgb(184, 11, 14, 21),
                Edge = Color.FromArgb(46, 255, 255, 255),
                Accent = Color.FromArgb(255, 255, 255, 255),
                TextPrimary = Color.FromArgb(255, 244, 242, 238),
                TextMuted = Color.FromArgb(255, 204, 201, 194),
                TextFaint = Color.FromArgb(255, 156, 154, 148),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = true,
                IsLight = false
            },
            // 3: Black (Deep charcoal matte — distinct from Pure Black)
            new ThemeSpec
            {
                Name = "Black",
                Fill = Color.FromArgb(255, 16, 17, 21),
                Edge = Color.FromArgb(28, 255, 255, 255),
                Accent = Color.FromArgb(255, 255, 255, 255),
                TextPrimary = Color.FromArgb(255, 244, 242, 238),
                TextMuted = Color.FromArgb(255, 204, 201, 194),
                TextFaint = Color.FromArgb(255, 156, 154, 148),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            },
            // 4: Pure black (OLED)
            new ThemeSpec
            {
                Name = "Pure black",
                Fill = Color.FromArgb(255, 0, 0, 0),
                Edge = Color.FromArgb(14, 255, 255, 255),
                Accent = Color.FromArgb(255, 255, 255, 255),
                TextPrimary = Color.FromArgb(255, 244, 242, 238),
                TextMuted = Color.FromArgb(255, 204, 201, 194),
                TextFaint = Color.FromArgb(255, 156, 154, 148),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            },
            // 5: Graphite (Machined Slate)
            new ThemeSpec
            {
                Name = "Graphite",
                Fill = Color.FromArgb(255, 42, 45, 54),
                Edge = Color.FromArgb(40, 255, 255, 255),
                Accent = Color.FromArgb(255, 255, 255, 255),
                TextPrimary = Color.FromArgb(255, 244, 242, 238),
                TextMuted = Color.FromArgb(255, 204, 201, 194),
                TextFaint = Color.FromArgb(255, 156, 154, 148),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            },
            // 6: Pure white
            new ThemeSpec
            {
                Name = "Pure white",
                Fill = Color.FromArgb(255, 247, 247, 245),
                Edge = Color.FromArgb(32, 12, 12, 14),
                Accent = Color.FromArgb(255, 12, 12, 14),
                TextPrimary = Color.FromArgb(255, 12, 12, 14),
                TextMuted = Color.FromArgb(255, 78, 78, 84),
                TextFaint = Color.FromArgb(255, 128, 128, 134),
                DefaultBar = ProgressBarStyle.Simple,
                IsGlass = false,
                IsLight = true
            },
            // 7: Rosé
            new ThemeSpec
            {
                Name = "Ros\u00E9",
                Fill = Color.FromArgb(255, 58, 23, 43),
                Edge = Color.FromArgb(76, 232, 180, 160),
                Accent = Color.FromArgb(255, 255, 143, 177),
                TextPrimary = Color.FromArgb(255, 239, 237, 232),
                TextMuted = Color.FromArgb(255, 224, 190, 202),
                TextFaint = Color.FromArgb(255, 170, 132, 146),
                DefaultBar = ProgressBarStyle.Hearts,
                IsGlass = false,
                IsLight = false
            },
            // 8: Lavender
            new ThemeSpec
            {
                Name = "Lavender",
                Fill = Color.FromArgb(255, 39, 29, 64),
                Edge = Color.FromArgb(76, 195, 166, 255),
                Accent = Color.FromArgb(255, 195, 166, 255),
                TextPrimary = Color.FromArgb(255, 239, 237, 232),
                TextMuted = Color.FromArgb(255, 205, 194, 230),
                TextFaint = Color.FromArgb(255, 150, 138, 178),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            },
            // 9: Peach
            new ThemeSpec
            {
                Name = "Peach",
                Fill = Color.FromArgb(255, 58, 34, 28),
                Edge = Color.FromArgb(76, 255, 200, 168),
                Accent = Color.FromArgb(255, 255, 179, 138),
                TextPrimary = Color.FromArgb(255, 239, 237, 232),
                TextMuted = Color.FromArgb(255, 228, 196, 180),
                TextFaint = Color.FromArgb(255, 172, 140, 126),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            },
            // 10: Sakura
            new ThemeSpec
            {
                Name = "Sakura",
                Fill = Color.FromArgb(255, 44, 21, 34),
                Edge = Color.FromArgb(76, 255, 196, 210),
                Accent = Color.FromArgb(255, 255, 183, 197),
                TextPrimary = Color.FromArgb(255, 239, 237, 232),
                TextMuted = Color.FromArgb(255, 226, 192, 202),
                TextFaint = Color.FromArgb(255, 168, 134, 144),
                DefaultBar = ProgressBarStyle.Wave,
                IsGlass = false,
                IsLight = false
            }
        };

        public static ThemeSpec Get(SurfaceTheme t)
        {
            int idx = (int)t;
            if (idx < 0 || idx >= Specs.Length) idx = 0;
            return Specs[idx];
        }

        public static float GetExpandedHeight(PanelId id) => id switch
        {
            PanelId.Music => DipMetrics.HMusic,
            PanelId.Web => DipMetrics.HWeb,
            PanelId.Notifications => DipMetrics.HNotifications,
            PanelId.Chat => DipMetrics.HChat,
            PanelId.Shelf => DipMetrics.HShelf,
            PanelId.Clipboard => DipMetrics.HClipboard,
            PanelId.Widgets => DipMetrics.HWidgets,
            PanelId.Controls => DipMetrics.HControls,
            PanelId.Launcher => DipMetrics.HLauncher,
            PanelId.Calls => DipMetrics.HCalls,
            PanelId.PhoneDeck => 230.0f,
            PanelId.Terminal => DipMetrics.HTerminal,
            PanelId.GitHub => DipMetrics.HGitHub,
            PanelId.AiChat => DipMetrics.HAiChat,
            PanelId.AiUsage => DipMetrics.HAiUsage,
            PanelId.Discord => DipMetrics.HDiscord,
            PanelId.Files => DipMetrics.HFiles,
            PanelId.Wallpapers => DipMetrics.HWallpapers,
            PanelId.Memory => DipMetrics.HMemory,
            _ => DipMetrics.HMusic
        };

        /// <summary>
        /// Computes dynamic expanded notch height for the current state (eliminating empty voids in dynamic panels like GitHub).
        /// </summary>
        public static float ComputeDynamicGitHubHeight(bool showReposView, bool hasUser, bool loadingInitial, bool hasError, int repoCount, int pinnedCount)
        {
            if (string.IsNullOrWhiteSpace(hasUser ? "u" : "") || !hasUser)
                return 252.0f;
            if (showReposView)
            {
                if (loadingInitial || repoCount == 0) return 240.0f;
                int rows = Math.Min(4, repoCount);
                return Math.Clamp(116.0f + rows * 43.0f, 200.0f, 304.0f);
            }
            if (hasError)
                return 256.0f;
            // Graph view: compact when no pinned repos are rendered below stats, expanded when pinned strip is shown
            return pinnedCount > 0 ? 296.0f : 250.0f;
        }
    }

    // ========================================================================
    // Domain Models (ZERO PLACEHOLDERS — Clean Idle Defaults)
    // ========================================================================
    public enum LyricsPresetId
    {
        AppleLiquidGlass = 0,
        KineticPop = 1,
        EditorialMinimal = 2,
        RetroCrtSynth = 3,
        AmbientDream = 4,
        PosterBold = 5,
        FloatingMinimal = 6
    }

    public enum LyricsTextTransform
    {
        None = 0,
        Uppercase = 1,
        TitleCase = 2
    }

    public enum LyricsDisplayScriptMode
    {
        OriginalOnly = 0,
        OriginalAndRomanized = 1,
        OriginalAndTranslated = 2,
        OriginalBoth = 3
    }

    public enum LyricsLayoutTemplate
    {
        LeftArtRightLyrics = 0,
        RightArtLeftLyrics = 1,
        LyricsOnly = 2,
        AlbumArtOnly = 3,
        CompactStrip = 4
    }

    public enum LyricsAlignment
    {
        Left = 0,
        Center = 1,
        Right = 2
    }

    public sealed class LyricSyllable
    {
        public double StartSec { get; set; }
        public double EndSec { get; set; }
        public string Text { get; set; } = "";
        public int StartIndex { get; set; }
    }

    public sealed class LyricLine
    {
        public double TimestampSec { get; set; }
        public double EndSec { get; set; } = -1.0;
        public string Text { get; set; } = "";
        public string Translation { get; set; } = "";
        public string Romanization { get; set; } = "";
        public bool HasRealSyllables { get; set; } = false;
        public bool IsBackgroundVocal { get; set; } = false;
        public string AgentId { get; set; } = "";
        public List<LyricSyllable> Syllables { get; set; } = new();
    }

    public enum LyricsWindowLayerMode
    {
        DesktopBehindApps = 0,
        WallpaperLayer = 1,
        AlwaysOnTop = 2
    }

    public sealed class LyricsStudioSettings
    {
        public LyricsPresetId Preset { get; set; } = LyricsPresetId.AppleLiquidGlass;
        public LyricsLayoutTemplate FullscreenLayout { get; set; } = LyricsLayoutTemplate.LeftArtRightLyrics;
        public LyricsLayoutTemplate FloatingLayout { get; set; } = LyricsLayoutTemplate.CompactStrip;
        public LyricsWindowLayerMode WindowLayerMode { get; set; } = LyricsWindowLayerMode.DesktopBehindApps;

        public bool FloatingEnabled { get; set; } = false;
        public bool FloatingClickThrough { get; set; } = false;
        public bool FloatingLocked { get; set; } = false;
        public int FloatingX { get; set; } = -1;
        public int FloatingY { get; set; } = -1;
        public int FloatingW { get; set; } = 520;
        public int FloatingH { get; set; } = 210;
        public bool DesktopLayerLyricsEnabled { get; set; } = false;

        public float AlbumArtCornerRadius { get; set; } = 22.0f;
        public float AlbumArtGlowIntensity { get; set; } = 0.65f;
        public bool AlbumArtTilt3D { get; set; } = true;
        public bool DynamicCoverTransitions { get; set; } = true;

        public string FontFamily { get; set; } = "Segoe UI";
        public int FontWeight { get; set; } = 700; // 400=Reg, 600=Semi, 700=Bold, 900=Black
        public string SecondaryFontFamily { get; set; } = "Segoe UI";
        public int SecondaryFontWeight { get; set; } = 500;
        public bool Italic { get; set; } = false;
        public LyricsTextTransform TextTransform { get; set; } = LyricsTextTransform.None;
        public bool GradientTextFill { get; set; } = false;
        public int GradientTextEndArgb { get; set; } = unchecked((int)0xFF8FB8FF);
        public float FontSize { get; set; } = 32.0f;
        public float LetterSpacing { get; set; } = 0.0f;
        public float LineSpacing { get; set; } = 1.38f;
        public LyricsAlignment Alignment { get; set; } = LyricsAlignment.Left;
        public int ActiveColorArgb { get; set; } = 0;   // 0 = pure white / accent
        public int InactiveColorArgb { get; set; } = 0; // 0 = white @ 42%
        public float ActiveScale { get; set; } = 1.12f;
        public float TextShadowRadius { get; set; } = 8.0f;
        public float TextStrokeWidth { get; set; } = 0.0f;
        public float GlowRadius { get; set; } = 10.0f;
        public bool ShowTranslation { get; set; } = true;
        public bool ShowRomanization { get; set; } = false;
        public LyricsDisplayScriptMode DisplayScriptMode { get; set; } = LyricsDisplayScriptMode.OriginalAndTranslated;

        public void ApplyDisplayScriptMode(LyricsDisplayScriptMode mode)
        {
            DisplayScriptMode = mode;
            ShowRomanization = mode == LyricsDisplayScriptMode.OriginalAndRomanized || mode == LyricsDisplayScriptMode.OriginalBoth;
            ShowTranslation = mode == LyricsDisplayScriptMode.OriginalAndTranslated || mode == LyricsDisplayScriptMode.OriginalBoth;
        }

        public bool SyllableKaraokeEnabled { get; set; } = true;
        public bool LongNoteGlowEnabled { get; set; } = true;
        public float SpringStiffness { get; set; } = 140.0f;
        public float SpringDamping { get; set; } = 20.0f;
        public float DistanceBlurIntensity { get; set; } = 5.0f;
        public float DistanceFadeStrength { get; set; } = 0.72f;
        public float PerspectiveTiltFan { get; set; } = 0.0f;

        public bool FluidGradientEnabled { get; set; } = true;
        public float FluidSpeed { get; set; } = 1.0f;
        public bool ChameleonPaletteMode { get; set; } = true;
        public float FogParticlesIntensity { get; set; } = 0.25f;
        public float AudioReactiveIntensity { get; set; } = 0.55f;
        public bool ShowAudioSpectrum { get; set; } = true;

        public bool CrtEnabled { get; set; } = false;
        public float CrtCurvature { get; set; } = 0.14f;
        public float CrtScanlines { get; set; } = 0.45f;
        public float PhosphorMask { get; set; } = 0.30f;
        public float PixelateSize { get; set; } = 0.0f;
        public int PaletteQuantizeLevels { get; set; } = 0;

        public bool HideWhenPaused { get; set; } = false;
        public float HidePausedDelaySec { get; set; } = 4.0f;
        public bool PauseInFullscreenGames { get; set; } = true;
        public bool BatterySaverMode { get; set; } = true;
        public int MaxFpsAC { get; set; } = 60;
        public int MaxFpsBattery { get; set; } = 30;

        public List<string> LocalLyricsFolders { get; set; } = new();
        public Dictionary<string, int> TrackOffsetMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public int GetTrackOffsetMs(string trackKey)
        {
            if (string.IsNullOrEmpty(trackKey) || TrackOffsetMs == null) return 0;
            return TrackOffsetMs.TryGetValue(trackKey, out int v) ? Math.Clamp(v, -500, 500) : 0;
        }

        public void SetTrackOffsetMs(string trackKey, int offsetMs)
        {
            if (string.IsNullOrEmpty(trackKey)) return;
            TrackOffsetMs ??= new(StringComparer.OrdinalIgnoreCase);
            int clamped = Math.Clamp(offsetMs, -500, 500);
            if (clamped == 0) TrackOffsetMs.Remove(trackKey);
            else
            {
                if (TrackOffsetMs.Count > 256) TrackOffsetMs.Clear();
                TrackOffsetMs[trackKey] = clamped;
            }
        }

        public void ApplyPreset(LyricsPresetId preset)
        {
            Preset = preset;
            switch (preset)
            {
                case LyricsPresetId.AppleLiquidGlass:
                    FontFamily = "Segoe UI"; FontWeight = 700; Italic = false; FontSize = 32.0f;
                    LetterSpacing = 0.0f; LineSpacing = 1.38f; Alignment = LyricsAlignment.Left;
                    ActiveColorArgb = 0; InactiveColorArgb = 0; ActiveScale = 1.12f;
                    TextShadowRadius = 6.0f; TextStrokeWidth = 0.0f; GlowRadius = 10.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = true;
                    DistanceBlurIntensity = 5.0f; DistanceFadeStrength = 0.72f; PerspectiveTiltFan = 0.0f;
                    FluidGradientEnabled = true; FluidSpeed = 1.0f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.15f; AudioReactiveIntensity = 0.50f; ShowAudioSpectrum = true;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 22.0f; AlbumArtGlowIntensity = 0.65f; AlbumArtTilt3D = true;
                    break;

                case LyricsPresetId.KineticPop:
                    FontFamily = "Impact"; FontWeight = 900; Italic = false; FontSize = 38.0f;
                    LetterSpacing = 0.6f; LineSpacing = 1.28f; Alignment = LyricsAlignment.Center;
                    ActiveColorArgb = unchecked((int)0xFFFFF04A); InactiveColorArgb = unchecked((int)0x66FFFFFF);
                    ActiveScale = 1.24f; TextShadowRadius = 10.0f; TextStrokeWidth = 1.6f; GlowRadius = 14.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = true;
                    DistanceBlurIntensity = 1.5f; DistanceFadeStrength = 0.85f; PerspectiveTiltFan = 0.35f;
                    FluidGradientEnabled = true; FluidSpeed = 1.55f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.0f; AudioReactiveIntensity = 0.90f; ShowAudioSpectrum = true;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 14.0f; AlbumArtGlowIntensity = 0.95f; AlbumArtTilt3D = true;
                    break;

                case LyricsPresetId.EditorialMinimal:
                    FontFamily = "Georgia"; FontWeight = 400; Italic = true; FontSize = 30.0f;
                    LetterSpacing = 0.3f; LineSpacing = 1.56f; Alignment = LyricsAlignment.Left;
                    ActiveColorArgb = unchecked((int)0xFFF8F4EC); InactiveColorArgb = unchecked((int)0x48E8E2D8);
                    ActiveScale = 1.06f; TextShadowRadius = 2.0f; TextStrokeWidth = 0.0f; GlowRadius = 2.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = false;
                    DistanceBlurIntensity = 2.0f; DistanceFadeStrength = 0.65f; PerspectiveTiltFan = 0.0f;
                    FluidGradientEnabled = true; FluidSpeed = 0.45f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.0f; AudioReactiveIntensity = 0.20f; ShowAudioSpectrum = false;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 12.0f; AlbumArtGlowIntensity = 0.30f; AlbumArtTilt3D = false;
                    break;

                case LyricsPresetId.RetroCrtSynth:
                    FontFamily = "Consolas"; FontWeight = 700; Italic = false; FontSize = 29.0f;
                    LetterSpacing = 1.2f; LineSpacing = 1.36f; Alignment = LyricsAlignment.Left;
                    ActiveColorArgb = unchecked((int)0xFF66FFE8); InactiveColorArgb = unchecked((int)0x5575D6C8);
                    ActiveScale = 1.12f; TextShadowRadius = 4.0f; TextStrokeWidth = 0.0f; GlowRadius = 18.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = true;
                    DistanceBlurIntensity = 2.5f; DistanceFadeStrength = 0.70f; PerspectiveTiltFan = 0.15f;
                    FluidGradientEnabled = true; FluidSpeed = 1.1f; ChameleonPaletteMode = false;
                    FogParticlesIntensity = 0.25f; AudioReactiveIntensity = 0.85f; ShowAudioSpectrum = true;
                    CrtEnabled = true; CrtCurvature = 0.16f; CrtScanlines = 0.55f; PhosphorMask = 0.38f;
                    PixelateSize = 0.0f; PaletteQuantizeLevels = 24;
                    AlbumArtCornerRadius = 10.0f; AlbumArtGlowIntensity = 0.85f; AlbumArtTilt3D = false;
                    break;

                case LyricsPresetId.AmbientDream:
                    FontFamily = "Segoe UI"; FontWeight = 600; SecondaryFontFamily = "Segoe UI"; SecondaryFontWeight = 400; Italic = false; FontSize = 31.0f;
                    TextTransform = LyricsTextTransform.None; GradientTextFill = true; GradientTextEndArgb = unchecked((int)0xFF9CD4FF);
                    LetterSpacing = 0.4f; LineSpacing = 1.48f; Alignment = LyricsAlignment.Center;
                    ActiveColorArgb = 0; InactiveColorArgb = 0; ActiveScale = 1.14f;
                    TextShadowRadius = 12.0f; TextStrokeWidth = 0.0f; GlowRadius = 20.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = true;
                    DistanceBlurIntensity = 6.5f; DistanceFadeStrength = 0.78f; PerspectiveTiltFan = 0.25f;
                    FluidGradientEnabled = true; FluidSpeed = 0.75f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.75f; AudioReactiveIntensity = 0.65f; ShowAudioSpectrum = true;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 26.0f; AlbumArtGlowIntensity = 0.90f; AlbumArtTilt3D = true;
                    break;

                case LyricsPresetId.PosterBold:
                    FontFamily = "Segoe UI"; FontWeight = 900; SecondaryFontFamily = "Segoe UI"; SecondaryFontWeight = 600; Italic = false; FontSize = 40.0f;
                    TextTransform = LyricsTextTransform.Uppercase; GradientTextFill = true; GradientTextEndArgb = unchecked((int)0xFFFF88B8);
                    LetterSpacing = 0.8f; LineSpacing = 1.24f; Alignment = LyricsAlignment.Left;
                    ActiveColorArgb = unchecked((int)0xFFFFFFFF); InactiveColorArgb = unchecked((int)0x55FFFFFF);
                    ActiveScale = 1.18f; TextShadowRadius = 10.0f; TextStrokeWidth = 1.2f; GlowRadius = 12.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = true;
                    DistanceBlurIntensity = 2.0f; DistanceFadeStrength = 0.80f; PerspectiveTiltFan = 0.12f;
                    FluidGradientEnabled = true; FluidSpeed = 1.15f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.15f; AudioReactiveIntensity = 0.75f; ShowAudioSpectrum = true;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 16.0f; AlbumArtGlowIntensity = 0.85f; AlbumArtTilt3D = true;
                    break;

                case LyricsPresetId.FloatingMinimal:
                    FontFamily = "Inter"; FontWeight = 600; SecondaryFontFamily = "Inter"; SecondaryFontWeight = 400; Italic = false; FontSize = 24.0f;
                    TextTransform = LyricsTextTransform.None; GradientTextFill = false;
                    LetterSpacing = 0.1f; LineSpacing = 1.36f; Alignment = LyricsAlignment.Center;
                    ActiveColorArgb = unchecked((int)0xFFF8F9FC); InactiveColorArgb = unchecked((int)0x62E6E9F2);
                    ActiveScale = 1.08f; TextShadowRadius = 8.0f; TextStrokeWidth = 0.0f; GlowRadius = 6.0f;
                    SyllableKaraokeEnabled = true; LongNoteGlowEnabled = false;
                    DistanceBlurIntensity = 3.0f; DistanceFadeStrength = 0.75f; PerspectiveTiltFan = 0.0f;
                    FluidGradientEnabled = false; FluidSpeed = 0.5f; ChameleonPaletteMode = true;
                    FogParticlesIntensity = 0.0f; AudioReactiveIntensity = 0.25f; ShowAudioSpectrum = false;
                    CrtEnabled = false; PixelateSize = 0.0f; PaletteQuantizeLevels = 0;
                    AlbumArtCornerRadius = 16.0f; AlbumArtGlowIntensity = 0.40f; AlbumArtTilt3D = false;
                    break;
            }
        }
    }

    public sealed class MediaSessionState
    {
        public bool HasSession { get; set; } = false; // Strictly false when nothing plays!
        public bool IsPlaying { get; set; } = false;
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Album { get; set; } = "";
        public string SourceAppId { get; set; } = "";
        public string SourceAppName { get; set; } = "";
        public double PositionSec { get; set; } = 0.0;
        public double DurationSec { get; set; } = 0.0;
        [JsonIgnore] public long PositionSampleTicks { get; set; } = 0;
        [JsonIgnore] public double AnchorPosSec { get; set; } = 0.0;
        [JsonIgnore] public long AnchorTicks { get; set; } = 0;
        [JsonIgnore] public double ClockRate { get; set; } = 1.0;
        [JsonIgnore] public string SmtcAnchorSignature { get; set; } = "";
        [JsonIgnore] public double MonotonicPosSec { get; set; } = 0.0;
        [JsonIgnore] public string LastClockTrackKey { get; set; } = "";
        public Color DominantColor { get; set; } = Color.FromArgb(255, 78, 179, 255);
        public Color SecondaryColor { get; set; } = Color.FromArgb(255, 26, 122, 240);
        [JsonIgnore] public Bitmap AlbumArt { get; set; }
        [JsonIgnore] public Bitmap SourceAppIcon { get; set; }
        public List<LyricLine> Lyrics { get; set; } = new();
        public int ActiveLyricIndex { get; set; } = -1;
        public string LyricsTrackKey { get; set; } = "";
        public string LyricsProviderName { get; set; } = "";
        public bool LyricsHasTranslation { get; set; } = false;
        public bool LyricsHasRomanization { get; set; } = false;
        public bool LyricsFetching { get; set; } = false;

        public void ResetClock(double posSec, bool isPlaying, string anchorSig = "", string trackKey = "")
        {
            double clamped = DurationSec > 0.1 ? Math.Clamp(posSec, 0.0, DurationSec) : Math.Max(0.0, posSec);
            AnchorPosSec = clamped;
            AnchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            PositionSampleTicks = AnchorTicks;
            ClockRate = 1.0;
            MonotonicPosSec = clamped;
            PositionSec = clamped;
            if (!string.IsNullOrEmpty(anchorSig)) SmtcAnchorSignature = anchorSig;
            if (!string.IsNullOrEmpty(trackKey)) LastClockTrackKey = trackKey;
        }

        public double AdvanceMonotonicClock()
        {
            if (!HasSession)
            {
                ClockRate = 1.0;
                return PositionSec;
            }
            if (!IsPlaying)
            {
                ClockRate = 1.0;
                double frozen = DurationSec > 0.1 ? Math.Clamp(MonotonicPosSec, 0.0, DurationSec) : Math.Max(0.0, MonotonicPosSec);
                PositionSec = frozen;
                return frozen;
            }
            if (AnchorTicks == 0)
            {
                AnchorPosSec = MonotonicPosSec;
                AnchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                PositionSampleTicks = AnchorTicks;
            }
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(AnchorTicks).TotalSeconds;
            if (elapsed < 0.0) elapsed = 0.0;
            double est = AnchorPosSec + elapsed * ClockRate;
            if (DurationSec > 0.1) est = Math.Clamp(est, 0.0, DurationSec);
            // Strict forward-only monotonic progression while playing on the same track
            if (est >= MonotonicPosSec)
            {
                MonotonicPosSec = est;
            }
            else
            {
                est = MonotonicPosSec;
            }
            PositionSec = est;
            return est;
        }

        public void NudgeOrSnapFromSmtc(double smtcPosSec, double durationSec, bool isPlaying, string anchorSig, string trackKey, bool trackChanged, bool playStateChanged)
        {
            DurationSec = durationSec;
            IsPlaying = isPlaying;

            bool keyChanged = trackChanged || !string.Equals(LastClockTrackKey, trackKey, StringComparison.Ordinal);
            if (keyChanged || !isPlaying || AnchorTicks == 0 || playStateChanged)
            {
                if (keyChanged)
                {
                    ResetClock(smtcPosSec, isPlaying, anchorSig, trackKey);
                    return;
                }
                if (!isPlaying)
                {
                    // Pause: keep whichever is newer if SMTC jumped >1.8s (user sought while paused), else freeze cleanly
                    double cur = MonotonicPosSec;
                    double target = Math.Abs(smtcPosSec - cur) > 1.8 ? smtcPosSec : cur;
                    ResetClock(target, false, anchorSig, trackKey);
                    return;
                }
                // Resumed playing: continue monotonically unless SMTC indicates explicit seek (>1.8s)
                double baseResume = Math.Abs(smtcPosSec - MonotonicPosSec) > 1.8 ? smtcPosSec : MonotonicPosSec;
                ResetClock(baseResume, true, anchorSig, trackKey);
                return;
            }

            // Ignore completely unchanged/stale SMTC timeline packets
            if (!string.IsNullOrEmpty(anchorSig) && string.Equals(SmtcAnchorSignature, anchorSig, StringComparison.Ordinal))
            {
                AdvanceMonotonicClock();
                return;
            }
            SmtcAnchorSignature = anchorSig ?? "";

            double curClock = AdvanceMonotonicClock();
            double drift = smtcPosSec - curClock;

            // Real seek (>1.8s jump either forward or backward): hard snap cleanly
            if (Math.Abs(drift) > 1.8)
            {
                ResetClock(smtcPosSec, true, anchorSig, trackKey);
                return;
            }

            // Small lag behind real forward clock: ignore backwards jitter, gently nudge 0.95x..1.05x
            if (Math.Abs(drift) <= 0.15)
            {
                AnchorPosSec = curClock;
                AnchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                PositionSampleTicks = AnchorTicks;
                ClockRate = 1.0;
                return;
            }

            AnchorPosSec = curClock;
            AnchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            PositionSampleTicks = AnchorTicks;
            // Catch up smoothly over ~10s without ever reversing direction
            ClockRate = Math.Clamp(1.0 + drift * 0.12, 0.95, 1.05);
        }

        public double GetInterpolatedPositionSec(int offsetMs = 0)
        {
            double pos = AdvanceMonotonicClock();
            int latMs = GlobalAppState.Instance?.Settings?.SmtcAudioLatencyCompensationMs ?? -150;
            pos += (offsetMs + latMs) / 1000.0;
            if (DurationSec > 0.5)
                pos = Math.Clamp(pos, 0.0, DurationSec);
            else if (pos < 0.0)
                pos = 0.0;
            return pos;
        }
    }

    public sealed class AudioEndpointInfo
    {
        public string Id { get; set; } = "";
        public string FriendlyName { get; set; } = "";
        public string DeviceDesc { get; set; } = "";
        public string ShortName { get; set; } = "";
        public uint FormFactor { get; set; } = 0;
        public string IconName { get; set; } = "volume-2";
        public bool IsDefaultConsole { get; set; }
        public bool IsDefaultMultimedia { get; set; }
        public bool IsDefaultCommunications { get; set; }
        public bool IsActive => IsDefaultConsole || IsDefaultMultimedia;
    }

    public sealed class PinnedWebSite
    {
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public Color BadgeColor { get; set; } = Color.FromArgb(255, 26, 122, 240);
    }

    public sealed class NotificationItem
    {
        public long Id { get; set; }
        public string AppName { get; set; } = "";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public string TimeStr { get; set; } = "";
        public string RelativeStr { get; set; } = "";
        public Color AccentColor { get; set; } = Color.FromArgb(255, 58, 130, 247);
        public int ProcessId { get; set; } = 0;
        public string TargetUrl { get; set; } = "";
    }

    public sealed class AgentSessionItem
    {
        public string AgentType { get; set; } = ""; // "Free Buff", "Claude Code", "Codex", "Antigravity", "Hermes", "Custom"
        public string Workspace { get; set; } = "Local PC";
        public string CurrentStep { get; set; } = "";
        public string Status { get; set; } = "Working"; // "Working", "Almost done", "Needs input", "Done"
        public int ProgressPercent { get; set; } = -1;
        public bool IsAlmostDone { get; set; } = false;
        public bool NeedsInput { get; set; } = false;
        public int ProcessId { get; set; } = 0;
        public long UpdatedMs { get; set; }
        public string Source { get; set; } = "api";
        public string FilePath { get; set; } = "";
    }

    public sealed class ChatMessageItem
    {
        public string Platform { get; set; } = "Twitch";
        public string Username { get; set; } = "";
        public string Message { get; set; } = "";
        public Color UserColor { get; set; } = Color.FromArgb(255, 168, 112, 255);
    }

    public enum ShelfItemOrigin
    {
        LocalPcReference = 0,
        PhoneUpload = 1,
        BrowserDownload = 2,
        ScreenshotSnip = 3
    }

    public sealed class ShelfFileItem
    {
        public string FullPath { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string Extension { get; set; } = "";
        public long FileSize { get; set; }
        public bool IsImage { get; set; }
        public bool Selected { get; set; }
        public ShelfItemOrigin Origin { get; set; } = ShelfItemOrigin.LocalPcReference;
        public long AddedUtcMs { get; set; }
    }

    public sealed class ClipboardEntry
    {
        public long Id { get; set; }
        public ClipboardCategory Category { get; set; } = ClipboardCategory.Text;
        public string Text { get; set; } = "";
        public string Preview { get; set; } = "";
        public string SourceInfo { get; set; } = "Clipboard";
        public string OcrText { get; set; } = "";
        public bool IsCurrent { get; set; }
        public bool IsPinned { get; set; }
        public long TimestampMs { get; set; }
        public string ImagePath { get; set; } = "";
        public List<string> FilePaths { get; set; } = new();
    }

    public sealed class TodoItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
    }

    public sealed class ReminderItem
    {
        public long Id { get; set; }
        public string Title { get; set; } = "";
        public long DueTimestampMs { get; set; }
        public long DueUnixMs { get; set; } = 0;
        public string RepeatRule { get; set; } = "None";
        public bool Triggered { get; set; }
        public bool Completed { get; set; }
    }

    public sealed class CustomTileData
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Value { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public Color Accent { get; set; } = Color.FromArgb(255, 78, 179, 255);
    }

    public sealed class LauncherSlot
    {
        public string Label { get; set; } = "+ Add";
        public string TargetPath { get; set; } = "";
        public string IconPath { get; set; } = "";
        public Color BadgeColor { get; set; } = Color.FromArgb(255, 64, 156, 255);
    }

    public sealed class LauncherSlotConfig
    {
        public string Label { get; set; } = "+ Add";
        public string TargetPath { get; set; } = "";
        public string IconPath { get; set; } = "";
        public int BadgeColorArgb { get; set; } = Color.FromArgb(255, 64, 156, 255).ToArgb();
    }

    public sealed class PairedDeckDevice
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Model { get; set; } = "Android";
        public string OsVersion { get; set; } = "Android";
        public string AppVersion { get; set; } = "1.0.5";
        public string IpAddress { get; set; } = "";
        public string KeyFingerprint { get; set; } = "";
        public string AuthToken { get; set; } = "";
        public long PairedAtMs { get; set; }
        [JsonIgnore] public long LastSeenMs { get; set; } = 0;
    }

    public sealed class HardwareTelemetry
    {
        public float Fps { get; set; } = 0.0f;
        public bool FpsAvailable { get; set; } = false;
        public float CpuPercent { get; set; } = 0.0f;
        public float CpuTempC { get; set; } = 0.0f;
        public bool CpuTempAvailable { get; set; } = false; // Never fake motherboard temps on desktops!
        public float GpuPercent { get; set; } = 0.0f;
        public bool GpuPercentAvailable { get; set; } = false;
        public float GpuTempC { get; set; } = 0.0f;
        public bool GpuTempAvailable { get; set; } = false;
        public float RamPercent { get; set; } = 0.0f;
        public float StoragePercent { get; set; } = 0.0f;
        public float NetDownKbps { get; set; } = 0.0f;
        public float NetUpKbps { get; set; } = 0.0f;
        public int BatteryPercent { get; set; } = 100;
        public bool HasBattery { get; set; } = false;
        public bool IsCharging { get; set; } = true;
        public int BatteryLifeTimeSec { get; set; } = -1;
        public int BatteryFullChargeTimeSec { get; set; } = -1;
        public bool BatterySaverOn { get; set; } = false;
        public bool IsFullyCharged { get; set; } = false;
        public int BatteryRateMw { get; set; } = 0;
    }

    public sealed class PrivacySensorState
    {
        public bool MicActive { get; set; }
        public string MicAppName { get; set; } = "";
        public string MicExe { get; set; } = "";
        public int MicPid { get; set; }
        public long MicCallStartMs { get; set; }

        public bool CamActive { get; set; }
        public string CamAppName { get; set; } = "";

        public bool ScreenActive { get; set; }
        public string ScreenAppName { get; set; } = "";
    }

    public sealed class WeatherHourlySlot
    {
        public string HourLabel { get; set; } = "";
        public int TempC { get; set; }
        public string Condition { get; set; } = "Fair";
        public bool IsNight { get; set; }
    }

    public sealed class BluetoothBatteryDevice
    {
        public string Name { get; set; } = "";
        public int Percent { get; set; } = -1;
        public bool Charging { get; set; }
        public string IconKind { get; set; } = "bluetooth"; // "laptop", "iphone", "headphones", "mouse", "keyboard", "gamepad", "bluetooth"
    }

    public sealed class CountdownEventRecord
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "Milestone";
        public string TargetIso { get; set; } = ""; // yyyy-MM-ddTHH:mm
        public string ColorHex { get; set; } = "#0A84FF";
    }

    public sealed class WorldClockZoneRecord
    {
        public string Code { get; set; } = "TYO";
        public string City { get; set; } = "Tokyo";
        public string TimeZoneId { get; set; } = "Tokyo Standard Time";
        public double FallbackOffsetHours { get; set; } = 9.0;
    }
}
