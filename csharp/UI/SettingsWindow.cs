using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    // ========================================================================
    // OpenPixel Settings - a calm, spacious menu:
    // - Inter typeface (bundled) with a single consistent type scale
    // - Animated navigation pill, hover fades, sliding segmented pills,
    //   springing toggle knobs, eased scrolling and a content fade/slide
    // - Every visible control is wired to real behaviour
    // ========================================================================
    public sealed partial class SettingsWindow : Form
    {
        private const float UiScaleBase = 1.15f;
        private const float RailWidth = 228.0f;
        private const float ContentLeft = 262.0f;
        private const float TopBarHeight = 46.0f;
        private const float HeaderBottom = 114.0f;
        private const float ViewTop = 122.0f;
        private const float ViewBottomPad = 18.0f;

        // Scales row heights cleanly whenever the user increases Font size (TextScale > 100%)
        private float UiScale => Math.Max(1.0f, Math.Clamp(_state.Settings.TextScale, 0.80f, 1.50f));
        private float SegH => 46.0f + (UiScale - 1.0f) * 24.0f;
        private float ToggleRowH => 52.0f + (UiScale - 1.0f) * 32.0f;
        private float SliderH => 34.0f + (UiScale - 1.0f) * 14.0f;
        private const float HairH = 14.0f;

        private readonly GlobalAppState _state;
        private readonly Action _onSettingsChanged;
        private readonly Action _onOpenIslandPreview;
        private readonly Action _onOpenOnboarding;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly DwmGlassBackingForm _dwmBacking = new();
        private EventHandler _displayChangedHandler;

        private bool _langDropdownOpen = false;
        private RectangleF _langAnchorRect = RectangleF.Empty;
        private Bitmap _wheelBitmap;
        private RectangleF _wheelRect = RectangleF.Empty;
        private RectangleF _valBarRect = RectangleF.Empty;
        private bool _draggingWheel = false;
        private bool _draggingValBar = false;
        private float _wheelHue = 0.0f;
        private float _wheelSat = 0.0f;
        private float _wheelVal = 1.0f;
        private int _wheelSyncArgb = 0;

        private static readonly (string Code, string Label)[] LanguageOptions =
        {
            ("system", "Same as Windows"),
            ("en",     "English"),
            ("es",     "Espa\u00F1ol"),
            ("fr",     "Fran\u00E7ais"),
            ("de",     "Deutsch"),
            ("pt",     "Portugu\u00EAs"),
            ("ja",     "\u65E5\u672C\u8A9E"),
            ("zh",     "\u4E2D\u6587"),
            ("ar",     "\u0627\u0644\u0639\u0631\u0628\u064A\u0629")
        };

        private static string AppVersionString => $"{AppVersion.Value} \u00B7 #{AppVersion.GitHash}";

        private float _uiScale = UiScaleBase;
        private float LogicalWidth => Width / _uiScale;
        private float LogicalHeight => Height / _uiScale;

        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;
        private float _scrollShown = 0.0f;
        private float _scrollTarget = 0.0f;
        private float _previewTimeSec = 0.0f;
        private float _previewOpenAnim = 1.0f;
        private float _maxScroll = 0.0f;

        private bool _draggingTitlebar = false;
        private int _dragOffX, _dragOffY;
        private string _iosGallerySize = "medium";

        private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 350 };
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 45 };
        private DwmVSyncPacer _settingsPacer;
        private float _settingsMonitorHz = 60.0f;
        private IntPtr _settingsHwnd;
        private const int WM_APP_SETTINGS_TICK = 0x8000 + 21;
        private readonly Spring _scrollSpring = new(0.0f);
        private readonly Spring _navSpring = new(0.0f);
        private long _lastAnimTicks;
        private readonly System.Windows.Forms.Timer _studioSyncTimer = new() { Interval = 24 };
        private bool _studioSyncPending = false;
        private long _lastAnimMs;
        private bool _savePending = false;
        private bool _rendering = false;
        private bool _repaintQueued = false;

        // Cached composited window backdrop (glass blur + scrim + sheen + borders)
        // so scrolling and hover animations blit in <0.5ms instead of re-blurring/re-blending the full window.
        private Bitmap _bgCacheBitmap;
        private long _bgCacheSig = -1;
        private Rectangle _bgCacheBounds = Rectangle.Empty;
        private SurfaceTheme _bgCacheTheme = (SurfaceTheme)(-1);
        private float _bgCacheBlur = -1.0f;
        private float _bgCacheScale = -1.0f;
        private long _bgCacheMs = 0;
        private long _bgCacheSceneEpoch = -1;
        private long _bgCacheWallpaperGen = -1;
        private long _lastPreviewAnimMs = 0;

        // Animated state
        private float _navY = 0.0f;
        private float _navTargetY = 0.0f;
        private float _contentFade = 1.0f;
        private float _windowReveal = 1.0f;
        private float _scrollBarFade = 0.0f;
        private bool _draggingScrollbar;
        private float _scrollBarDragOffsetY;
        private RectangleF _scrollTrackRect;
        private RectangleF _scrollThumbRect;
        private bool _searchFocused;
        private long _lastSearchPaintMs;
        private long _lastSearchKeystrokeMs;
        private static readonly RectangleF SearchFieldRect = new(12, 50, RailWidth - 24, 32);
        private readonly Dictionary<string, float> _toggleValue = new();
        private readonly Dictionary<string, float> _toggleTarget = new();
        private readonly Dictionary<string, float> _segValue = new();
        private readonly Dictionary<string, float> _segTarget = new();
        private readonly Dictionary<string, float> _hoverValue = new();
        private readonly Dictionary<string, float> _hoverTarget = new();
        private readonly Dictionary<string, float> _sliderVis = new();
        private readonly Dictionary<string, float> _sliderTarget = new();
        private bool _isDraggingSettingSlider;
        private long _lastDragSyncMs;
        private readonly List<(SettingsCategory Cat, string Label, string Icon)> _visibleCats = new();
        private DesktopWidgetForm _widgetPreviewForm;
        private readonly HashSet<WidgetType> _failedDesktopPreviews = new();
        private LyricsStudioRenderer _lyricsPreviewRenderer;
        private string _storageBlockedPath = "";
        private string _storageBlockedMsg = "";
        private Action _storageBlockedRetry = null;
        private SKSurface _lyricsPreviewSurf;
        private Bitmap _lyricsPreviewBmp;
        private int _lyricsPreviewW, _lyricsPreviewH;
        private string[] _installedFontFamilies;
        private int _fontPickerScroll;
        private bool _fontPickerOpen;
        private string _fontSearchFilter = "";
        private long _lastLyricsPreviewRenderMs;

        private static readonly (SettingsCategory Cat, string Label, string Icon)[] Categories =
        {
            (SettingsCategory.General,    "Home",           "home"),
            (SettingsCategory.Appearance, "Appearance",     "palette"),
            (SettingsCategory.Island,     "Notch & Island", "island"),
            (SettingsCategory.Taskbar,    "Taskbar",        "taskbar"),
            (SettingsCategory.Widgets,    "Widgets",        "gauge"),
            (SettingsCategory.Wallpaper,  "Wallpapers",     "image"),
            (SettingsCategory.Lyrics,     "Lyrics & Audio", "music"),
            (SettingsCategory.Tools,      "System & Phone", "sliders-horizontal")
        };

        private static SettingsCategory EffectiveRailCategory(SettingsCategory cat) => cat switch
        {
            SettingsCategory.Panels or SettingsCategory.Calls or SettingsCategory.Streaming
                or SettingsCategory.Gaming or SettingsCategory.AiAgents => SettingsCategory.Island,
            SettingsCategory.Keys or SettingsCategory.Accessibility or SettingsCategory.About => SettingsCategory.Tools,
            _ => cat
        };

        private void SelectSettingsCategoryFromSearch(SettingsCategory destCat)
        {
            switch (destCat)
            {
                case SettingsCategory.Panels:    _islandSubTab = 1; destCat = SettingsCategory.Island; break;
                case SettingsCategory.Calls:     _islandSubTab = 2; destCat = SettingsCategory.Island; break;
                case SettingsCategory.Streaming:
                case SettingsCategory.Gaming:    _islandSubTab = 3; destCat = SettingsCategory.Island; break;
                case SettingsCategory.AiAgents:  _islandSubTab = 4; destCat = SettingsCategory.Island; break;
                case SettingsCategory.Keys:          _systemSubTab = 1; destCat = SettingsCategory.Tools; break;
                case SettingsCategory.Accessibility: _systemSubTab = 2; destCat = SettingsCategory.Tools; break;
                case SettingsCategory.About:         _systemSubTab = 3; destCat = SettingsCategory.Tools; break;
            }
            _state.ActiveSettingsCat = destCat;
        }

        private readonly record struct SearchSettingItem(
            string Title, string Description, SettingsCategory Cat, string Keywords);

        private static readonly SearchSettingItem[] SearchCatalog =
        {
            // General
            new("Language", "Choose the display language for meniq", SettingsCategory.General, "language locale english spanish french german"),
            new("Run at startup", "Start meniq automatically when signing in to Windows", SettingsCategory.General, "startup boot autostart launch windows login"),
            new("Draw with the processor", "Software rendering fallback if GPU driver causes black box or flicker", SettingsCategory.General, "cpu processor software render black box flicker gpu"),
            new("Easy Snap (Window Zones)", "Drag any window + hold Shift to snap into custom per-monitor zones", SettingsCategory.General, "easy snap window zones tiling shift layout spacing gap"),

            // Appearance
            new("Shape (Island / Notch)", "Floating island or notch joined to the top edge", SettingsCategory.Appearance, "shape island notch pill style"),
            new("Size & Open size", "Adjust the resting pill size and expanded open notch size", SettingsCategory.Appearance, "size pill open width height scale"),
            new("Idle length & Idle width", "Customize the length and thickness of the slim idle strip (or hide it)", SettingsCategory.Appearance, "idle length width thickness slim line hidden bar"),
            new("Font size", "Scale text across meniq (80% – 140%)", SettingsCategory.Appearance, "font size text scale bigger smaller readability"),
            new("Motion speed", "Fluid, balanced, or battery saver spring animations", SettingsCategory.Appearance, "motion animation speed fluid balanced battery"),
            new("Theme & Surface (Liquid Glass / Acrylic)", "Switch between Liquid Glass, Candy Glass, Acrylic, Pure Black, Soft themes", SettingsCategory.Appearance, "theme surface liquid glass acrylic candy frosted dark light rose lavender peach sakura"),
            new("Glass blur", "Adjust Liquid Glass & Acrylic backdrop blur intensity", SettingsCategory.Appearance, "glass blur radius transparency frosted"),
            new("Accent color & Sync to audio", "Pick a custom accent color or tint UI to match playing music", SettingsCategory.Appearance, "accent color palette sync audio music tint"),
            new("Card background & Corners", "Album colors vs plain surface and corner roundness", SettingsCategory.Appearance, "card background corners radius roundness"),
            new("Music visuals (Progress bar & Visualizer)", "Customize scrub bar animation and closed-pill equaliser style", SettingsCategory.Appearance, "music visuals progress bar wave pixels comet visualizer equalizer"),

            // Notch & Island
            new("Auto-hide notch", "Keep normal pill on desktop and collapse to slim strip over maximized apps", SettingsCategory.Island, "auto hide autohide slim strip collapse idle maximized"),
            new("When the island opens (Last tab / Music)", "Reopen onto the last-viewed tab or always open on Music", SettingsCategory.Island, "reopen last tab music open behavior"),
            new("Edge & Monitor placement", "Choose Top centre / Left / Right edge, target display, or follow cursor", SettingsCategory.Island, "edge monitor display multi monitor follow cursor placement"),
            new("Hover open delay", "How long to hover before the notch expands", SettingsCategory.Island, "hover delay open speed sensitivity"),
            new("Tab scroll speed", "Customize mouse scroll-wheel speed across notch tabs", SettingsCategory.Island, "tab scroll speed wheel sensitivity"),
            new("Show clock when idle", "Toggle the live clock on or off in the resting idle notch", SettingsCategory.Island, "clock time idle resting hide show"),
            new("Show song title in closed island", "Display track name between cover art and equalizer bars", SettingsCategory.Island, "song title track name closed pill"),
            new("Show live lyrics on resting notch", "Display synced Spotify lyrics directly on the resting notch", SettingsCategory.Island, "lyrics spotify resting notch live"),
            new("Screenshot mode & Privacy", "Lock notch open (Ctrl+Alt+P), mockup music, or hide from screenshots/OBS", SettingsCategory.Island, "screenshot privacy hide obs discord lock open mockup"),
            new("Customize Notch Tabs (Reorder & Hide)", "Show, hide, and drag-reorder tabs in the notch navigation bar (Alt+1-9 / Ctrl+Tab)", SettingsCategory.Island, "customize notch tabs modules reorder hide show drag calendar focus weather todo ram storage terminal"),

            // Notifications
            new("Notifications in the island", "Show incoming Windows & phone notifications in the notch", SettingsCategory.Panels, "notifications alerts banner popup toast"),
            new("Clock timestamps in notifications", "Show exact time (14:32) instead of relative time", SettingsCategory.Panels, "timestamps clock time notifications"),
            new("Volume in the island", "Show volume level OSD popup in the top notch", SettingsCategory.Panels, "volume osd sound audio popup"),
            new("Clipboard history", "Keep local history of copied text & verification codes", SettingsCategory.Panels, "clipboard history copy paste otp"),
            new("Excluded notification apps", "Block notifications from specific apps (Discord, Chrome, Slack...)", SettingsCategory.Panels, "exclude block mute apps notifications"),

            // Taskbar
            new("meniq bottom taskbar", "Custom Liquid Glass taskbar with Start, pinned apps, tray overflow & clock", SettingsCategory.Taskbar, "taskbar bottom bar dock tray overflow arrow"),
            new("Taskbar size", "Scale the bottom taskbar dock independently from notch size", SettingsCategory.Taskbar, "taskbar size scale height dock resize"),
            new("Auto-hide taskbar when maximized", "Hide custom taskbar behind maximized windows", SettingsCategory.Taskbar, "taskbar auto hide maximized"),
            new("Show on every monitor & Window previews", "Multi-monitor taskbar, per-screen apps, hover previews, Win+1-9 shortcuts", SettingsCategory.Taskbar, "taskbar monitor previews win number shortcut"),
            new("Show battery percentage next to icon", "Display exact battery percentage inline beside the taskbar battery indicator", SettingsCategory.Taskbar, "battery percentage inline taskbar power clock date format"),

            // Widgets
            new("Desktop widgets", "Day clock, minimal clock, vinyl player, album card, lyrics, calendar, focus, weather, stats, todo, batteries", SettingsCategory.Widgets, "widgets desktop clock vinyl album lyrics calendar focus weather stats todo world clock photos batteries"),
            new("Widget style & color wheel", "Resize desktop widgets and pick global or per-widget colors", SettingsCategory.Widgets, "widget style color wheel hex size outline"),

            // Templates & Wallpaper
            new("1-Click Desktop Templates", "Apply Editorial Minimal, Matchday, Focus & Code, Music Sanctuary, Vision Glass, or Pure Clean", SettingsCategory.Wallpaper, "templates desktop layout preset export import auratemplate undo"),
            new("Built-in Live Shaders & Wallpapers", "GPU-light Aurora, Obsidian, Carbon, Sunset, Ocean, Album Chameleon shaders & crisp WebP backdrops", SettingsCategory.Wallpaper, "built-in shader aurora obsidian webp wallpaper procedural"),
            new("Desktop wallpaper picker", "Carousel picker for images & videos with per-monitor screen selector", SettingsCategory.Wallpaper, "wallpaper picker folder carousel monitor screen per screen"),
            new("Play a live video wallpaper", "Hardware-accelerated looping MP4/MOV/MKV/WebM wallpaper across all monitors", SettingsCategory.Wallpaper, "live video wallpaper mp4 mkv mov webm openplayer multi monitor"),
            new("Pause wallpaper under maximized windows", "Automatically pause live video when covered by a maximized window or game", SettingsCategory.Wallpaper, "pause video wallpaper covered maximized battery cpu gpu"),
            new("Wallpaper colors (Hue, Saturation, Brightness, Contrast)", "Live color grading sliders for your video wallpaper", SettingsCategory.Wallpaper, "hue saturation brightness contrast color grading wallpaper"),

            // Lyrics Studio
            new("Lyrics Studio & Aesthetic Presets", "Apple Liquid Glass, Kinetic Pop, Editorial, Retro CRT, Ambient Dream lyrics presets", SettingsCategory.Lyrics, "lyrics studio presets apple kinetic retro crt dream"),
            new("Floating Lyrics & Desktop Layer", "Transparent movable canvas, click-through ghost mode, behind-icons WorkerW mode", SettingsCategory.Lyrics, "floating lyrics desktop wallpaper transparent click through lock"),
            new("Syllable Sync, Fonts & Shaders", "TTML/YRC syllable sweep, any Windows font, CRT scanlines, fluid gradient & audio spectrum", SettingsCategory.Lyrics, "ttml lrc font size weight blur glow crt scanline curvature fluid shader audio spectrum beat offset"),

            // Calls
            new("Global mic mute notice & voice waveform", "Ctrl+Alt+M mute banner and curved voice wave bar along the notch", SettingsCategory.Calls, "microphone mic mute voice waveform discord call"),

            // Streaming
            new("Stream chat drawer & OBS recording pill", "Movable Twitch/YouTube chat overlay and live OBS recording timer", SettingsCategory.Streaming, "stream twitch youtube chat obs recording"),

            // Gaming
            new("Fullscreen game overlay & FPS strip", "Show compact telemetry/FPS strip or hide meniq completely in games", SettingsCategory.Gaming, "gaming fps overlay fullscreen strip"),

            // AI Agents
            new("Coding agent monitor (AI tokens)", "Track Claude Code, Codex, and Antigravity live & all-time token usage", SettingsCategory.AiAgents, "ai agents claude codex antigravity tokens usage tracker"),

            // Phone & Tools
            new("PC Deck & Phone App (Android & iOS)", "Wireless Wi-Fi remote, QR pairing for Android APK & iOS Web App, OTP sync", SettingsCategory.Tools, "phone deck android ios iphone qr pair wifi otp sms"),
            new("Stream Deck keys (Phone Apps)", "Configure 6 quick-launch app slots for your phone remote", SettingsCategory.Tools, "stream deck launcher keys phone apps"),
            new("Radial File Converter", "GTA-style radial wheel to convert images, audio, and video files", SettingsCategory.Tools, "radial file converter png jpg webp mp3 mp4"),

            // Shortcuts
            new("Quick Start launcher (Alt + Space)", "Raycast-style Rust command palette for apps, math, units & clipboard", SettingsCategory.Keys, "quick start raycast launcher alt space calculator"),
            new("Global shortcuts", "Customize keyboard hotkeys for meniq actions", SettingsCategory.Keys, "shortcuts hotkeys keybindings keyboard"),

            // Accessibility
            new("Higher contrast & Reduce motion", "Stronger borders, snap transitions without spring bounce, notice duration", SettingsCategory.Accessibility, "accessibility contrast reduce motion notice duration"),

            // Storage & Downloads
            new("Storage & Downloads folders", "Custom folders for Captures, Saved Phone Drops & Templates (avoids Defender popups)", SettingsCategory.General, "storage downloads folder directory captures phone drops templates defender controlled folder access"),
            new("Version, Diagnostics & Setup", "Export diagnostics or rerun welcome setup", SettingsCategory.About, "about version diagnostics onboarding")
        };

        private static string CategoryLabelFor(SettingsCategory cat)
        {
            var found = Array.Find(Categories, c => c.Cat == cat);
            return string.IsNullOrEmpty(found.Label) ? cat.ToString() : found.Label;
        }

        private static string SearchKeywordsFor(SettingsCategory cat)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in SearchCatalog)
            {
                if (item.Cat == cat)
                {
                    sb.Append(item.Title).Append(' ').Append(item.Description).Append(' ').Append(item.Keywords).Append(' ');
                }
            }
            return sb.ToString();
        }

        private static readonly Color[] AccentChoices =
        {
            Color.FromArgb(255, 88, 166, 255), Color.FromArgb(255, 156, 113, 255),
            Color.FromArgb(255, 255, 105, 180), Color.FromArgb(255, 255, 159, 67),
            Color.FromArgb(255, 48, 209, 88), Color.FromArgb(255, 245, 245, 247)
        };

        public SettingsWindow(GlobalAppState state, Action onSettingsChanged, Action onOpenIslandPreview = null, Action onOpenOnboarding = null)
        {
            _state = state;
            _onSettingsChanged = onSettingsChanged;
            _onOpenIslandPreview = onOpenIslandPreview;
            _onOpenOnboarding = onOpenOnboarding;
            Text = $"meniq {AutoUpdater.CurrentVersion} Settings";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            try { Icon = BrandLogo.WindowIcon() ?? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? ""); } catch { }
            TopMost = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            _saveTimer.Tick += (_, _) => FlushPendingSave();
            _animTimer.Tick += (_, _) => StepAnimations();
            _studioSyncTimer.Tick += (_, _) =>
            {
                _studioSyncTimer.Stop();
                if (!_studioSyncPending || IsDisposed) return;
                _studioSyncPending = false;
                LyricsWindowManager.SyncAll(_state);
            };

            Rectangle work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 768);
            RefreshUiScaleFromMonitor();

            int w = Math.Min(Math.Max((int)(860 * (_uiScale / UiScaleBase)), 680), (int)(work.Width * 0.90f));
            int h = Math.Min(Math.Max((int)(620 * (_uiScale / UiScaleBase)), 500), (int)(work.Height * 0.88f));
            Bounds = new Rectangle(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);

            _displayChangedHandler = (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        RefreshUiScaleFromMonitor();
                        _bgCacheBounds = Rectangle.Empty;
                        _bgCacheSceneEpoch = -1;
                        if (Visible) RequestRender();
                    }));
                }
                catch { }
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += _displayChangedHandler;
            SetupDragDropHandlers();
        }

        private void RefreshUiScaleFromMonitor()
        {
            float dpi = 1.0f;
            try
            {
                using var probe = Graphics.FromHwnd(IsHandleCreated ? Handle : IntPtr.Zero);
                dpi = Math.Clamp(probe.DpiX / 96.0f, 1.0f, 2.5f);
            }
            catch { }
            _uiScale = Math.Min(UiScaleBase * dpi, 4.0f);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            RefreshUiScaleFromMonitor();
            _bgCacheBounds = Rectangle.Empty;
            _bgCacheSceneEpoch = -1;
            if (Visible) RequestRender();
        }

        private bool WantsSettingsHardwareDwmGlass(AppSettings s) => false;

        private static uint GetSettingsDwmTint(AppSettings s) => s.Theme switch
        {
            SurfaceTheme.CandyGlass => DwmGlassBackingForm.PackAbgr(166, 30, 12, 34),
            SurfaceTheme.Acrylic    => DwmGlassBackingForm.PackAbgr(182, 14, 17, 24),
            _                       => DwmGlassBackingForm.PackAbgr(164, 10, 12, 18)
        };

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                return cp;
            }
        }

        private bool _swallowing = false;
        private Rectangle _normalBounds = Rectangle.Empty;
        private readonly List<(PanelId Pid, RectangleF GripRect, RectangleF RowRect, int OrderPos, string Name, string Sub)> _moduleDragSlots = new();
        private PanelId? _dragModulePid;
        private float _dragModuleOffsetY;
        private float _dragModuleCurY;
        private float _dragModuleTargetY;
        private string _dragModuleName = "";
        private string _dragModuleSub = "";

        public void DismissWithSwallow()
        {
            FlushPendingSave();
            _langDropdownOpen = false;
            _draggingTitlebar = false;
            _draggingScrollbar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _dragModulePid = null;
            Cursor = Cursors.Default;
            _renderer.ClearActiveDrag();
            if (Capture) Capture = false;
            if (!Visible) return;
            if (!_swallowing && Width >= 600 && Height >= 400) _normalBounds = Bounds;
            if (_state.Settings.ReduceMotion)
            {
                _swallowing = false;
                Hide();
                return;
            }
            _swallowing = true;
            _lastAnimMs = Environment.TickCount64;
            if (!_animTimer.Enabled) _animTimer.Start();
        }

        private DwmVSyncPacer EnsureSettingsPacer()
        {
            if (_settingsHwnd == IntPtr.Zero && IsHandleCreated)
                _settingsHwnd = Handle;
            return _settingsPacer ??= new DwmVSyncPacer(
                "MeniqSettingsVsyncPump",
                WM_APP_SETTINGS_TICK,
                () => PowerAndDisplayProfile.IsBatterySaverActiveForEffects(_state)
                    ? Math.Min(_settingsMonitorHz, 60.0f)
                    : _settingsMonitorHz);
        }

        private void WakeSettingsAnimation()
        {
            if (IsDisposed || !Visible) return;
            if (_settingsHwnd == IntPtr.Zero && IsHandleCreated)
                _settingsHwnd = Handle;
            if (_settingsMonitorHz <= 0.0f || MathF.Abs(_settingsMonitorHz - 60.0f) < 0.1f)
                _settingsMonitorHz = DisplayRefreshProfile.GetMonitorHz(_settingsHwnd);
            DwmVSyncPacer pacer = EnsureSettingsPacer();
            if (!_state.Settings.ReduceMotion)
                pacer.Wake(_settingsHwnd);
            if (!_animTimer.Enabled)
            {
                _lastAnimTicks = Stopwatch.GetTimestamp();
                _animTimer.Interval = pacer.IsAwake ? 45 : PowerAndDisplayProfile.GetAdaptiveTimerIntervalMs(_state);
                _animTimer.Start();
            }
        }

        private void StopSettingsAnimation()
        {
            _settingsPacer?.Sleep();
            if (_animTimer.Enabled) _animTimer.Stop();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_APP_SETTINGS_TICK)
            {
                _settingsPacer?.AckTick();
                if (!IsDisposed && Visible && _settingsPacer?.IsAwake == true)
                    StepAnimations();
                m.Result = IntPtr.Zero;
                return;
            }
            const int WM_DISPLAYCHANGE = 0x007E;
            const int WM_DPICHANGED = 0x02E0;
            const int WM_POWERBROADCAST = 0x0218;
            const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
            if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DPICHANGED ||
                (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_APMPOWERSTATUSCHANGE))
            {
                if (IsHandleCreated)
                    _settingsMonitorHz = DisplayRefreshProfile.GetMonitorHz(Handle);
            }
            base.WndProc(ref m);
        }

        public void ToggleVisibility()
        {
            if (Visible && !_swallowing) DismissWithSwallow();
            else
            {
                _swallowing = false;
                _draggingTitlebar = false;
                _draggingScrollbar = false;
                _draggingWheel = false;
                _draggingValBar = false;
                _dragModulePid = null;
                Cursor = Cursors.Default;
                _renderer.ClearActiveDrag();
                if (!_normalBounds.IsEmpty && _normalBounds.Width >= 600 && _normalBounds.Height >= 400)
                    Bounds = _normalBounds;
                else if (Width >= 600 && Height >= 400)
                    _normalBounds = Bounds;

                if (_state.Settings.ReduceMotion)
                {
                    _windowReveal = 1.0f;
                    _contentFade = 1.0f;
                }
                else
                {
                    _windowReveal = 0.0f;
                    _contentFade = 0.0f;
                    if (!_normalBounds.IsEmpty)
                        Location = new Point(_normalBounds.Left, _normalBounds.Top + 14);
                }
                _bgCacheBounds = Rectangle.Empty;
                _bgCacheSceneEpoch = -1;
                _lastAnimMs = Environment.TickCount64;
                Show();
                Activate();
                if (!_animTimer.Enabled) _animTimer.Start();
                RenderNow();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            _draggingTitlebar = false;
            _draggingScrollbar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            if (_dragModulePid.HasValue)
            {
                _dragModulePid = null;
                Cursor = Cursors.Default;
                RequestRender();
            }
            _renderer.ClearActiveDrag();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            bool needRepaint = _searchFocused || _langDropdownOpen;
            _searchFocused = false;
            _langDropdownOpen = false;
            _draggingTitlebar = false;
            _draggingScrollbar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _renderer.ClearActiveDrag();
            if (Capture) Capture = false;
            _mouseX = -1000.0f;
            _mouseY = -1000.0f;
            if (needRepaint) RequestRender();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!Visible) return;
            WallpaperSyncService.RequestFreshCheckIfStale();
            _bgCacheBounds = Rectangle.Empty;
            _bgCacheSceneEpoch = -1;
            _bgCacheWallpaperGen = -1;
            RequestRender();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) _searchFocused = false;
            if (Visible)
            {
                WallpaperSyncService.RequestFreshCheckIfStale();
                _bgCacheBitmap?.Dispose();
                _bgCacheBitmap = null;
                _bgCacheBounds = Rectangle.Empty;
                _bgCacheSceneEpoch = -1;
                _bgCacheWallpaperGen = -1;
                _lastAnimMs = 0;
                _lastAnimTicks = 0;
                WakeSettingsAnimation();
                RenderNow();
            }
            else
            {
                _dwmBacking.HideBacking();
                StopSettingsAnimation();
                FlushPendingSave();
                _bgCacheBitmap?.Dispose();
                _bgCacheBitmap = null;
                _wheelBitmap?.Dispose();
                _wheelBitmap = null;
                _lyricsPreviewSurf?.Dispose();
                _lyricsPreviewSurf = null;
                _lyricsPreviewBmp?.Dispose();
                _lyricsPreviewBmp = null;
                _lyricsPreviewRenderer?.Dispose();
                _lyricsPreviewRenderer = null;
                _installedFontFamilies = null;
                _renderer.TrimIdleMemory();
                MemoryTrimmer.RequestDelayedOptimizedTrim(600);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                DismissWithSwallow();
                return;
            }
            base.OnFormClosing(e);
        }

        private int _recordingShortcutIdx = -1;

        private string GetShortcutValue(int idx) => idx switch
        {
            0 => _state.Settings.HotkeyOpenIsland,
            1 => _state.Settings.HotkeyPlayPause,
            2 => _state.Settings.HotkeyMuteMic,
            3 => _state.Settings.HotkeyHideIsland,
            4 => _state.Settings.HotkeyScreenshot,
            5 => _state.Settings.HotkeyColorPicker,
            6 => string.IsNullOrWhiteSpace(_state.Settings.HotkeyQuickStart) ? "Alt+Space" : _state.Settings.HotkeyQuickStart,
            _ => "Ctrl+Alt+N"
        };

        private void SetShortcutValue(int idx, string val)
        {
            switch (idx)
            {
                case 0: _state.Settings.HotkeyOpenIsland = val; break;
                case 1: _state.Settings.HotkeyPlayPause = val; break;
                case 2: _state.Settings.HotkeyMuteMic = val; break;
                case 3: _state.Settings.HotkeyHideIsland = val; break;
                case 4: _state.Settings.HotkeyScreenshot = val; break;
                case 5: _state.Settings.HotkeyColorPicker = val; break;
                case 6: _state.Settings.HotkeyQuickStart = val; break;
            }
            NotifyChanged();
            IslandMainForm.ReRegisterGlobalHotkeys();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_recordingShortcutIdx >= 0)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _recordingShortcutIdx = -1;
                    RequestRender();
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.Menu || e.KeyCode == Keys.ShiftKey ||
                    e.KeyCode == Keys.LControlKey || e.KeyCode == Keys.RControlKey ||
                    e.KeyCode == Keys.LShiftKey || e.KeyCode == Keys.RShiftKey ||
                    e.KeyCode == Keys.LMenu || e.KeyCode == Keys.RMenu ||
                    e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin)
                {
                    e.Handled = true;
                    return;
                }
                var parts = new List<string>();
                if (e.Control) parts.Add("Ctrl");
                if (e.Alt) parts.Add("Alt");
                if (e.Shift) parts.Add("Shift");
                parts.Add(e.KeyCode.ToString());
                string combo = string.Join("+", parts);
                int idx = _recordingShortcutIdx;
                _recordingShortcutIdx = -1;
                SetShortcutValue(idx, combo);
                RequestRender();
                e.Handled = true;
                return;
            }
            if ((e.Control && e.KeyCode == Keys.F))
            {
                _searchFocused = true;
                _lastSearchPaintMs = 0;
                _lastAnimMs = Environment.TickCount64;
                if (!_animTimer.Enabled) _animTimer.Start();
                RequestRender();
                e.Handled = true;
                return;
            }
            if ((e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && string.IsNullOrEmpty(_state.SettingsSearchQuery))
            {
                SettingsCategory railCat = EffectiveRailCategory(_state.ActiveSettingsCat);
                int curIdx = Array.FindIndex(Categories, c => c.Cat == railCat);
                if (curIdx >= 0)
                {
                    int nextIdx = Math.Clamp(curIdx + (e.KeyCode == Keys.Down ? 1 : -1), 0, Categories.Length - 1);
                    if (nextIdx != curIdx)
                    {
                        _langDropdownOpen = false;
                        _state.ActiveSettingsCat = Categories[nextIdx].Cat;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        _contentFade = _state.Settings.ReduceMotion ? 1.0f : 0.0f;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RequestRender();
                        e.Handled = true;
                        return;
                    }
                }
            }
            if (e.KeyCode == Keys.Escape)
            {
                if (!string.IsNullOrEmpty(_state.SettingsSearchQuery))
                {
                    _state.SettingsSearchQuery = "";
                    _searchFocused = false;
                    _lastAnimMs = Environment.TickCount64;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    RequestRender();
                }
                else
                {
                    _searchFocused = false;
                    DismissWithSwallow();
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Back && !string.IsNullOrEmpty(_state.SettingsSearchQuery))
            {
                _searchFocused = true;
                _lastSearchKeystrokeMs = Environment.TickCount64;
                _lastAnimMs = _lastSearchKeystrokeMs;
                if (!_animTimer.Enabled) _animTimer.Start();
                _state.SettingsSearchQuery = _state.SettingsSearchQuery.Substring(0, _state.SettingsSearchQuery.Length - 1);
                _scrollTarget = 0.0f;
                _scrollShown = 0.0f;
                RequestRender();
                e.Handled = true;
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar)) return;
            if (_state.SettingsSearchQuery.Length >= 24) return;
            // Typing anywhere in Settings goes to search. Showing the focused pulse
            // makes that keyboard capture obvious instead of silently filtering.
            _searchFocused = true;
            _lastSearchPaintMs = 0;
            _lastSearchKeystrokeMs = Environment.TickCount64;
            _lastAnimMs = _lastSearchKeystrokeMs;
            if (!_animTimer.Enabled) _animTimer.Start();
            _state.SettingsSearchQuery += e.KeyChar;
            _scrollTarget = 0.0f;
            _scrollShown = 0.0f;
            RequestRender();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float delta = -(e.Delta / 120.0f) * 86.0f;
            if (_state.Settings.ReverseScrolling) delta = -delta;
            _scrollTarget = Math.Clamp(_scrollTarget + delta, 0.0f, Math.Max(0.0f, _maxScroll));
            _scrollSpring.SetTarget(_scrollTarget, _state.Settings.ReduceMotion);
            WakeSettingsAnimation();
        }

        private void NotifyChanged()
        {
            _savePending = true;
            _saveTimer.Stop();
            _saveTimer.Start();
            if (_isDraggingSettingSlider)
            {
                // Keep slider drags running at full native Hz by coalescing downstream cross-window sync
                // (~35ms) and skipping redundant BeginInvoke RenderNow() double-paints while dragging.
                long nowMs = Environment.TickCount64;
                if (nowMs - _lastDragSyncMs >= 35)
                {
                    _lastDragSyncMs = nowMs;
                    _onSettingsChanged?.Invoke();
                }
                return;
            }
            _onSettingsChanged?.Invoke();
            RequestRender();
        }

        private void FlushPendingSave()
        {
            _saveTimer.Stop();
            if (!_savePending) return;
            _savePending = false;
            ConfigManager.SaveAtomic(_state);
        }

        private bool _repaintScheduled;

        // Toggles used to paint the whole panel synchronously, so every click paid
        // for a full Liquid Glass capture. Coalesce bursts of changes into one
        // paint on the next message loop turn instead.
        private void RequestRender()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            if (_rendering) { _repaintQueued = true; return; }
            if (_repaintScheduled) return;
            _repaintScheduled = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _repaintScheduled = false;
                    if (!IsDisposed && Visible) RenderNow();
                }));
            }
            catch
            {
                _repaintScheduled = false;
            }
        }

        private void ScheduleRepaint()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() => { if (!IsDisposed) RenderNow(); }));
            }
            catch { }
        }

        public bool SaveSnapshotPng(string path) => _renderer.SaveSurfacePng(path);

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (_rendering) { _repaintQueued = true; return; }
            _rendering = true;
            try { RenderFrame(); }
            catch { /* A failed GDI+ frame must never take down the app. */ }
            finally
            {
                _rendering = false;
                if (_repaintQueued)
                {
                    _repaintQueued = false;
                    ScheduleRepaint();
                }
            }
        }

        // --------------------------------------------------------------------
        // Animation clock
        // --------------------------------------------------------------------
        private static float Approach(float value, float target, float dt, float rate)
            => value + (target - value) * (1.0f - MathF.Exp(-rate * dt));

        private static bool EaseMap(Dictionary<string, float> values, Dictionary<string, float> targets, float dt, float rate)
        {
            bool moved = false;
            foreach (var pair in targets)
            {
                if (!values.TryGetValue(pair.Key, out float current)) current = pair.Value;
                float target = pair.Value;
                float next = current + (target - current) * Math.Min(1.0f, dt * rate);
                if (MathF.Abs(next - target) < 0.004f)
                {
                    next = target;
                    moved |= MathF.Abs(current - target) > 0.0001f;
                }
                else moved = true;
                values[pair.Key] = next;
            }
            return moved;
        }

        private void StepAnimations()
        {
            if (!Visible)
            {
                StopSettingsAnimation();
                return;
            }

            long nowTicks = Stopwatch.GetTimestamp();
            float dt = _lastAnimTicks > 0
                ? Math.Clamp((float)Stopwatch.GetElapsedTime(_lastAnimTicks, nowTicks).TotalSeconds, 0.001f, 0.025f)
                : 0.016f;
            _lastAnimTicks = nowTicks;
            long now = Environment.TickCount64;

            bool moved = false;
            bool red = _state.Settings.ReduceMotion;

            _navSpring.SetTarget(_navTargetY, red);
            if (_navSpring.Step(dt, in SpringPresets.Panel, 1.0f, red)) moved = true;
            _navY = _navSpring.Value;

            float revealTarget = _swallowing ? 0.0f : 1.0f;
            float revealRate = _swallowing ? 14.5f : 9.5f;
            float reveal = Approach(_windowReveal, revealTarget, dt, revealRate);
            if (MathF.Abs(reveal - revealTarget) > 0.012f) moved = true;
            else reveal = revealTarget;
            _windowReveal = reveal;

            if (!_normalBounds.IsEmpty && !_draggingTitlebar)
            {
                float inv = 1.0f - Math.Clamp(_windowReveal, 0.0f, 1.0f);
                int slideY = _normalBounds.Top + (int)MathF.Round(inv * inv * 14.0f);
                if (Top != slideY) Location = new Point(_normalBounds.Left, slideY);
            }

            if (_swallowing && _windowReveal <= 0.015f)
            {
                _swallowing = false;
                if (!_normalBounds.IsEmpty) Bounds = _normalBounds;
                Hide();
                return;
            }

            if (_contentFade < 1.0f)
            {
                _contentFade = Math.Min(1.0f, _contentFade + dt * 3.8f);
                moved = true;
            }

            if (_dragModulePid.HasValue)
            {
                float nextDragY = Approach(_dragModuleCurY, _dragModuleTargetY, dt, 18.0f);
                if (MathF.Abs(nextDragY - _dragModuleTargetY) > 0.2f) moved = true;
                else nextDragY = _dragModuleTargetY;
                _dragModuleCurY = nextDragY;
            }

            _scrollSpring.SetTarget(_scrollTarget, red);
            if (_scrollSpring.Step(dt, in SpringPresets.Scroll, 1.0f, red)) moved = true;
            _scrollShown = _scrollSpring.Value;

            float barFadeTarget = _maxScroll > 1.0f && _scrollShown > 0.5f ? 1.0f : 0.35f;
            _scrollBarFade = Approach(_scrollBarFade, barFadeTarget, dt, 9.0f);

            moved |= EaseMap(_toggleValue, _toggleTarget, dt, 11.5f);
            moved |= EaseMap(_segValue, _segTarget, dt, 12.5f);
            moved |= EaseMap(_hoverValue, _hoverTarget, dt, 14.0f);
            moved |= EaseMap(_sliderVis, _sliderTarget, dt, 26.0f);

            // Browser-style caret blink (~530ms cycle) without excessive repaints
            if (_searchFocused && now - _lastSearchPaintMs >= 260)
            {
                _lastSearchPaintMs = now;
                moved = true;
            }

            if (_state.ActiveSettingsCat == SettingsCategory.Appearance)
            {
                float openTarget = _previewResting ? 0.0f : 1.0f;
                float nextOpen = Approach(_previewOpenAnim, openTarget, dt, _state.Settings.ReduceMotion ? 40.0f : 14.0f);
                if (MathF.Abs(nextOpen - openTarget) > 0.004f) moved = true; else nextOpen = openTarget;
                _previewOpenAnim = nextOpen;

                bool activeScrolling = MathF.Abs(_scrollTarget - _scrollShown) > 0.6f || MathF.Abs(_scrollSpring.Velocity) > 1.5f;
                if (!activeScrolling && !_state.Settings.ReduceMotion && (_previewPlaying || _state.Media.IsPlaying) && !_previewResting)
                {
                    _previewTimeSec += dt;
                    if (_previewPlaying && !_state.Media.HasSession)
                    {
                        _previewProgress += dt * 0.018f;
                        if (_previewProgress > 1.0f) _previewProgress = 0.0f;
                    }
                    if (now - _lastPreviewAnimMs >= 80)
                    {
                        _lastPreviewAnimMs = now;
                        moved = true;
                    }
                }
            }

            if (moved)
            {
                WakeSettingsAnimation();
                RenderNow();
            }
            else if (!(_state.ActiveSettingsCat == SettingsCategory.Appearance && !_state.Settings.ReduceMotion && (_previewPlaying || _state.Media.IsPlaying) && !_previewResting) && !_searchFocused)
                StopSettingsAnimation();
        }

        private float GetToggle(string key, bool value)
        {
            float target = value ? 1.0f : 0.0f;
            if (!_toggleTarget.ContainsKey(key)) { _toggleTarget[key] = target; _toggleValue[key] = target; }
            return _toggleValue.TryGetValue(key, out float v) ? v : target;
        }

        private float GetSeg(string key, int index)
        {
            if (!_segTarget.ContainsKey(key)) { _segTarget[key] = index; _segValue[key] = index; }
            return _segValue.TryGetValue(key, out float v) ? v : index;
        }

        private float GetHover(string key, bool hovered)
        {
            _hoverTarget[key] = hovered ? 1.0f : 0.0f;
            if (!_hoverValue.ContainsKey(key)) _hoverValue[key] = 0.0f;
            return _hoverValue[key];
        }

        private static Color Mix(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private static ThemeSpec FadedSurface(ThemeSpec theme, float alpha)
        {
            if (alpha >= 0.999f) return theme;
            var bg = new ThemeSpec
            {
                Name = theme.Name,
                Fill = theme.Fill,
                Edge = theme.Fill,
                Accent = theme.Fill,
                TextPrimary = theme.Fill,
                TextMuted = theme.Fill,
                TextFaint = theme.Fill,
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
            return ThemeSpec.Lerp(bg, theme, alpha);
        }

        private static ThemeSpec SettingsSurfaceTheme(ThemeSpec theme)
        {
            if (!theme.IsGlass) return theme;
            return new ThemeSpec
            {
                Name = theme.Name,
                Fill = Color.FromArgb(242, theme.Fill.R, theme.Fill.G, theme.Fill.B),
                Edge = theme.Edge,
                Accent = theme.Accent,
                TextPrimary = theme.TextPrimary,
                TextMuted = theme.TextMuted,
                TextFaint = theme.TextFaint,
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
        }

        // --------------------------------------------------------------------
        // Frame
        // --------------------------------------------------------------------
        private void RenderFrame()
        {
            lock (_state.SyncRoot)
            {
                if (!_renderer.BeginLayeredFrame(Width, Height, _uiScale)) return;
                _renderer.ClearHitRegions();

                float LW = LogicalWidth;
                float LH = LogicalHeight;
                var s = _state.Settings;
                ThemeSpec islandTheme = _state.CurrentTheme;
                ThemeSpec theme = SettingsSurfaceTheme(islandTheme);

                Color cardBg = theme.IsLight ? Color.FromArgb(14, 12, 12, 14) : Color.FromArgb(17, 255, 255, 255);
                Color cardBg2 = theme.IsLight ? Color.FromArgb(9, 12, 12, 14) : Color.FromArgb(10, 255, 255, 255);
                Color hairline = theme.IsLight ? Color.FromArgb(26, 12, 12, 14) : Color.FromArgb(24, 255, 255, 255);

                float clampedScroll = Math.Clamp(_scrollShown, 0.0f, Math.Max(0.0f, _maxScroll));
                if (MathF.Abs(clampedScroll - _scrollShown) > 0.01f)
                {
                    _scrollShown = clampedScroll;
                    _scrollSpring.Snap(clampedScroll);
                }

                // Window frame adopting the active global theme (Pure black, Pure white, Candy glass tint, Rosé/Lavender/Peach/Sakura, etc.)
                var frame = new RectangleF(0.5f, 0.5f, LW - 1.0f, LH - 1.0f);
                Color winFill = s.Theme switch
                {
                    SurfaceTheme.PureBlack => Color.FromArgb(255, 0, 0, 0),
                    SurfaceTheme.Black => Color.FromArgb(255, 16, 17, 21),
                    SurfaceTheme.PureWhite => Color.FromArgb(255, 246, 246, 244),
                    SurfaceTheme.Graphite => Color.FromArgb(255, 38, 41, 49),
                    SurfaceTheme.CandyGlass => Color.FromArgb(255, 30, 14, 34),
                    SurfaceTheme.Acrylic => Color.FromArgb(255, 14, 17, 24),
                    SurfaceTheme.Rose => Color.FromArgb(255, 34, 15, 24),
                    SurfaceTheme.Lavender => Color.FromArgb(255, 22, 18, 36),
                    SurfaceTheme.Peach => Color.FromArgb(255, 34, 21, 16),
                    SurfaceTheme.Sakura => Color.FromArgb(255, 33, 16, 25),
                    _ => Color.FromArgb(255, 13, 15, 20)
                };
                Color railDivider = theme.IsLight ? Color.FromArgb(255, 224, 224, 226) : Color.FromArgb(32, 255, 255, 255);
                Color outerEdge = s.Theme == SurfaceTheme.CandyGlass
                    ? Color.FromArgb(145, 255, 158, 207)
                    : (theme.IsLight ? Color.FromArgb(255, 210, 210, 214) : Color.FromArgb(255, 34, 34, 38));
                long frameStartTs = Stopwatch.GetTimestamp();
                bool animatingWindow = _swallowing || _windowReveal < 0.99f || _dragModulePid.HasValue;
                bool wantsHwGlass = false;
                bool wantsSoftBlur = false;

                long bgSig = HashCode.Combine(
                    HashCode.Combine(Width, Height, (int)MathF.Round(_uiScale * 100.0f), (int)s.Theme, (int)MathF.Round(s.GlassBlurRadius * 10.0f)),
                    HashCode.Combine(Left, Top, WallpaperSyncService.CurrentGeneration, SkiaLiquidGlass.SceneEpoch),
                    HashCode.Combine(wantsHwGlass, wantsSoftBlur, animatingWindow, s.HideFromScreenshots));

                if (wantsHwGlass && IsHandleCreated && Visible)
                {
                    long sig = ((long)Width & 0xFFFL)
                             | (((long)Height & 0xFFFL) << 12)
                             | ((long)MathF.Round(_uiScale * 100.0f) << 24)
                             | ((long)s.Theme << 36);
                    _dwmBacking.SyncBehindRounded(Handle, Bounds, 12.0f * _uiScale, GetSettingsDwmTint(s), s.HideFromScreenshots, sig);
                }
                else
                {
                    _dwmBacking.HideBacking();
                }

                bool blittedCachedBackdrop = false;
                if (!animatingWindow && _bgCacheBitmap != null && _bgCacheBitmap.Width == Width && _bgCacheBitmap.Height == Height && _bgCacheSig == bgSig)
                {
                    var cacheState = _renderer.G.Save();
                    _renderer.G.ResetTransform();
                    _renderer.G.CompositingMode = CompositingMode.SourceCopy;
                    _renderer.G.DrawImageUnscaled(_bgCacheBitmap, 0, 0);
                    _renderer.G.Restore(cacheState);
                    blittedCachedBackdrop = true;
                }

                if (!blittedCachedBackdrop)
                {
                    if (wantsHwGlass && IsHandleCreated && Visible)
                    {
                        float blur01 = Math.Clamp(s.GlassBlurRadius / 40.0f, 0.0f, 1.0f);
                        Color veilTint = s.Theme == SurfaceTheme.CandyGlass
                            ? Color.FromArgb((int)MathF.Round(56 + 44 * blur01), 30, 12, 34)
                            : (s.Theme == SurfaceTheme.Acrylic
                                ? Color.FromArgb((int)MathF.Round(70 + 50 * blur01), 13, 15, 22)
                                : Color.FromArgb((int)MathF.Round(48 + 46 * blur01), 10, 12, 18));
                        using (var gp = CreateRoundedPath(frame, 12))
                        {
                            var hwClipState = _renderer.G.Save();
                            _renderer.G.SetClip(gp, CombineMode.Replace);
                            _renderer.RenderBlurBackdrop(Bounds, 0, 0, LW, LH, s.GlassBlurRadius, veilTint);
                            _renderer.G.Restore(hwClipState);
                        }
                        using (var topSheen = new LinearGradientBrush(
                            new RectangleF(frame.X, frame.Y, frame.Width, Math.Min(64.0f, frame.Height * 0.2f)),
                            Color.FromArgb(14, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90.0f))
                        {
                            using var gp = CreateRoundedPath(frame, 12);
                            var prev = _renderer.G.Save();
                            _renderer.G.SetClip(gp, CombineMode.Intersect);
                            _renderer.G.FillRectangle(topSheen, frame.X, frame.Y, frame.Width, 64.0f);
                            _renderer.G.Restore(prev);
                        }
                        _renderer.DrawRoundedRect(
                            new RectangleF(frame.X + 1, frame.Y + 1, frame.Width - 2, frame.Height - 2), 11,
                            Color.FromArgb(28, 255, 255, 255), 1.0f);
                        _renderer.DrawRoundedRect(frame, 12, outerEdge, 1.0f);
                    }
                    else
                    {
                        float effectiveBlur = Math.Clamp(s.GlassBlurRadius, 0.0f, 40.0f);
                        bool drewSettingsBlur = false;
                        if (wantsSoftBlur)
                        {
                            using var gp = CreateRoundedPath(frame, 12);
                            var blurClipState = _renderer.G.Save();
                            _renderer.G.SetClip(gp, CombineMode.Replace);
                            float blur01 = Math.Clamp(effectiveBlur / 40.0f, 0.0f, 1.0f);
                            bool isSoftTint = s.Theme == SurfaceTheme.Rose || s.Theme == SurfaceTheme.Lavender ||
                                              s.Theme == SurfaceTheme.Peach || s.Theme == SurfaceTheme.Sakura;
                            Color tf = ThemeSpec.Get(s.Theme).Fill;
                            Color blurTint = s.Theme == SurfaceTheme.CandyGlass
                                ? Color.FromArgb((int)(96 + 56 * blur01), 36, 12, 40)
                                : (s.Theme == SurfaceTheme.Acrylic
                                    ? Color.FromArgb((int)(122 + 64 * blur01), 11, 14, 21)
                                    : (isSoftTint
                                        ? Color.FromArgb((int)(64 + 62 * blur01), tf.R, tf.G, tf.B)
                                        : Color.FromArgb((int)(78 + 70 * blur01), 8, 10, 15)));
                            drewSettingsBlur = _renderer.RenderBlurBackdrop(
                                Bounds, 0, 0, LW, LH,
                                effectiveBlur, blurTint);
                            _renderer.G.Restore(blurClipState);
                        }
                        if (!drewSettingsBlur)
                        {
                            _renderer.FillRoundedRect(frame, 12, winFill);
                            if (s.Theme == SurfaceTheme.CandyGlass)
                            {
                                using var candyGlow = new LinearGradientBrush(frame,
                                    Color.FromArgb(46, 225, 85, 165), Color.FromArgb(16, 120, 45, 155), LinearGradientMode.ForwardDiagonal);
                                using var gp = CreateRoundedPath(frame, 12);
                                _renderer.G.FillPath(candyGlow, gp);
                            }
                        }
                        if (drewSettingsBlur)
                        {
                            _renderer.DrawRoundedRect(
                                new RectangleF(frame.X + 1, frame.Y + 1, frame.Width - 2, frame.Height - 2), 11,
                                Color.FromArgb(24, 255, 255, 255), 1.0f);
                        }
                        _renderer.DrawRoundedRect(frame, 12, outerEdge, 1.0f);
                    }

                    if (!animatingWindow && Width > 8 && Height > 8)
                    {
                        if (_bgCacheBitmap == null || _bgCacheBitmap.Width != Width || _bgCacheBitmap.Height != Height)
                        {
                            _bgCacheBitmap?.Dispose();
                            _bgCacheBitmap = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        }
                        if (_renderer.CopySurfaceTo(_bgCacheBitmap))
                            _bgCacheSig = bgSig;
                    }
                }

                // Top chrome bar: brand mark badge + bold meniq + mono version + close X
                DrawTopBarBadge(new RectangleF(18, 12, 22, 22));
                _renderer.DrawTextStr("meniq", new RectangleF(48, 10, 82, 26), 13.0f, true, Color.FromArgb(255, 245, 245, 247));
                _renderer.DrawTextStr(AppVersionString, new RectangleF(108, 12, 160, 24), 9.0f, false, Color.FromArgb(255, 132, 132, 140), mono: true);

                var closeBtn = new RectangleF(LW - 38, 10, 26, 26);
                float closeHover = GetHover("btn-close", _renderer.IsHovered(closeBtn, _mouseX, _mouseY));
                if (closeHover > 0.01f)
                    _renderer.FillRoundedRect(closeBtn, 7, Color.FromArgb((int)(34 * closeHover), 255, 255, 255));
                DrawCloseGlyph(closeBtn, Mix(Color.FromArgb(255, 158, 158, 164), Color.White, closeHover));
                _renderer.AddHitRegion("settings-close", closeBtn, DismissWithSwallow);

                // Rounded pill search field at the top of the left rail (clean standard caret, no pulsing cursor animation)
                RectangleF searchBox = SearchFieldRect;
                bool searchHover = _renderer.IsHovered(searchBox, _mouseX, _mouseY);
                bool hasQuery = !string.IsNullOrEmpty(_state.SettingsSearchQuery);
                _renderer.FillRoundedRect(searchBox, 16, _searchFocused
                    ? Color.FromArgb(255, 22, 22, 26)
                    : Color.FromArgb(255, 16, 16, 18));
                _renderer.DrawRoundedRect(searchBox, 16,
                    _searchFocused ? theme.Accent : (searchHover ? Color.FromArgb(255, 68, 68, 74) : Color.FromArgb(255, 42, 42, 46)),
                    _searchFocused ? 1.2f : 1.0f);
                _renderer.DrawLucideIcon("search", searchBox.X + 16, searchBox.Y + 16, 11.0f,
                    _searchFocused ? theme.TextPrimary : Color.FromArgb(255, 130, 130, 136), 1.4f);
                string dispSearch = hasQuery ? _state.SettingsSearchQuery : "Search settings";
                var searchTextRect = new RectangleF(searchBox.X + 30, searchBox.Y, searchBox.Width - 38, searchBox.Height);
                _renderer.DrawTextStr(dispSearch,
                    searchTextRect,
                    10.2f, false, hasQuery
                        ? Color.FromArgb(255, 240, 240, 242)
                        : Color.FromArgb(255, 130, 130, 136));
                if (_searchFocused)
                {
                    long sinceKey = Environment.TickCount64 - _lastSearchKeystrokeMs;
                    bool caretVisible = sinceKey < 450 || (((sinceKey - 450) / 530) % 2 == 0);
                    if (caretVisible)
                    {
                        float caretX = hasQuery
                            ? Math.Min(searchBox.Right - 9.0f, _renderer.MeasureTextEndX(_state.SettingsSearchQuery, searchTextRect, 10.2f, false, false) + 1.0f)
                            : searchBox.X + 30.5f;
                        _renderer.FillRoundedRect(
                            new RectangleF(caretX, searchBox.Y + 8.5f, 1.3f, 15.0f), 0.65f,
                            Color.FromArgb(235, theme.TextPrimary));
                    }
                }
                _renderer.AddHitRegion("settings-search-focus", searchBox, () =>
                {
                    _searchFocused = true;
                    _lastSearchKeystrokeMs = Environment.TickCount64;
                    _lastSearchPaintMs = 0;
                    if (!_animTimer.Enabled) _animTimer.Start();
                    RequestRender();
                });
                if (hasQuery)
                {
                    var clrRect = new RectangleF(searchBox.Right - 24, searchBox.Y + 4, 20, 24);
                    bool clrHov = _renderer.IsHovered(clrRect, _mouseX, _mouseY);
                    _renderer.DrawTextStr("\u2715", clrRect, 8.8f, true, clrHov ? theme.TextPrimary : Color.FromArgb(255, 145, 145, 152), hAlign: StringAlignment.Center);
                    _renderer.AddHitRegion("settings-search-clear", clrRect, () =>
                    {
                        _state.SettingsSearchQuery = "";
                        _searchFocused = false;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        _scrollSpring.Snap(0.0f);
                        RequestRender();
                    });
                }

                // Filter the rail live across tab names AND setting keywords
                _visibleCats.Clear();
                string query = (_state.SettingsSearchQuery ?? "").Trim();
                SettingsCategory railActiveCat = EffectiveRailCategory(_state.ActiveSettingsCat);
                if (railActiveCat != _state.ActiveSettingsCat)
                    SelectSettingsCategoryFromSearch(_state.ActiveSettingsCat);
                foreach (var entry in Categories)
                {
                    bool kwMatch = SearchKeywordsFor(entry.Cat).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!kwMatch && entry.Cat == SettingsCategory.Island)
                    {
                        kwMatch = (SearchKeywordsFor(SettingsCategory.Panels) + SearchKeywordsFor(SettingsCategory.Calls) +
                                   SearchKeywordsFor(SettingsCategory.Streaming) + SearchKeywordsFor(SettingsCategory.Gaming) +
                                   SearchKeywordsFor(SettingsCategory.AiAgents)).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    else if (!kwMatch && entry.Cat == SettingsCategory.Tools)
                    {
                        kwMatch = (SearchKeywordsFor(SettingsCategory.Keys) + SearchKeywordsFor(SettingsCategory.Accessibility) +
                                   SearchKeywordsFor(SettingsCategory.About)).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    if (query.Length == 0 ||
                        entry.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        kwMatch)
                    {
                        _visibleCats.Add(entry);
                    }
                }

                float navTop = 96.0f;
                float navStep = Math.Clamp((LH - navTop - 56.0f) / Math.Max(1, _visibleCats.Count), 30.0f, 38.0f);
                float navH = navStep - 4.0f;

                // Slide the highlight pill to the active row
                int activeIndex = _visibleCats.FindIndex(c => c.Cat == EffectiveRailCategory(_state.ActiveSettingsCat));
                if (activeIndex >= 0) _navTargetY = navTop + activeIndex * navStep;
                if (_navY <= 0.0f && activeIndex >= 0) { _navY = _navTargetY; _navSpring.Snap(_navTargetY); }

                if (activeIndex >= 0)
                {
                    var pill = new RectangleF(12, _navY, RailWidth - 24, navH);
                    Color activePillFill = theme.IsLight ? Color.FromArgb(22, 12, 12, 14) : Color.FromArgb(26, 255, 255, 255);
                    _renderer.FillRoundedRect(pill, 8, activePillFill);
                    // Small 4x4 square dot on the right edge of the active item (themed accent on soft/candy themes)
                    Color dotCol = s.Theme == SurfaceTheme.CandyGlass ? Color.FromArgb(255, 255, 128, 184) : theme.TextPrimary;
                    using var dotBrush = new SolidBrush(dotCol);
                    _renderer.G.FillRectangle(dotBrush, pill.Right - 14.0f, pill.Y + (navH - 4.0f) * 0.5f, 4.0f, 4.0f);
                }

                for (int i = 0; i < _visibleCats.Count; ++i)
                {
                    var (cat, label, icon) = _visibleCats[i];
                    float rowY = navTop + i * navStep;
                    var row = new RectangleF(12, rowY, RailWidth - 24, navH);
                    bool hov = _renderer.IsHovered(row, _mouseX, _mouseY);
                    SettingsCategory effectiveCur = EffectiveRailCategory(_state.ActiveSettingsCat);
                    float hoverT = GetHover($"cat-{cat}", hov && cat != effectiveCur);
                    if (hoverT > 0.01f) _renderer.FillRoundedRect(row, 8, Color.FromArgb((int)(16 * hoverT), 255, 255, 255));

                    bool active = cat == effectiveCur;
                    float lift = active ? 0.0f : hoverT;
                    Color rowText = active
                        ? Color.FromArgb(255, 245, 245, 247)
                        : Mix(Color.FromArgb(255, 168, 168, 174), Color.FromArgb(255, 240, 240, 242), lift);
                    float iconHoverScale = active ? 1.0f : (1.0f + 0.04f * hoverT);
                    DrawSidebarIcon(icon, row.X + 18, row.Y + navH * 0.5f, 12.5f * iconHoverScale, rowText);
                    _renderer.DrawTextStr(label, new RectangleF(row.X + 36, row.Y, row.Width - 52, navH), 11.0f, active, rowText);

                    var capCat = cat;
                    _renderer.AddHitRegion($"cat-{i}", row, () =>
                    {
                        _langDropdownOpen = false;
                        if (_state.ActiveSettingsCat == capCat) return;
                        _state.ActiveSettingsCat = capCat;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        _scrollSpring.Snap(0.0f);
                        _contentFade = _state.Settings.ReduceMotion ? 1.0f : 0.0f;
                        _lastAnimMs = Environment.TickCount64;
                        WakeSettingsAnimation();
                        RenderNow();
                    });
                }

                if (_visibleCats.Count == 0)
                {
                    _renderer.DrawTextStr("No matches", new RectangleF(20, navTop, RailWidth - 32, 24), 10.5f, false, Color.FromArgb(255, 120, 120, 126));
                }

                // Subtle vertical border between left rail and content
                _renderer.DrawLine(RailWidth, TopBarHeight + 2, RailWidth, LH - 2, railDivider, 1.0f);

                // ---- Content -------------------------------------------------
                float paneX = ContentLeft;
                float paneW = LW - paneX - 32.0f;
                if (paneW < 120.0f) paneW = 120.0f;

                var contentTheme = FadedSurface(theme, _contentFade);
                float fadeOffset = (1.0f - _contentFade) * 6.0f;

                bool searchActive = !string.IsNullOrWhiteSpace(query);
                bool appearancePage = !searchActive && _state.ActiveSettingsCat == SettingsCategory.Appearance;
                if (appearancePage)
                    RenderAppearancePreview(paneX, Math.Max(160.0f, paneW - 48.0f), 54.0f, islandTheme, s);

                var (_, titleLabel, _) = Array.Find(Categories, c => c.Cat == EffectiveRailCategory(_state.ActiveSettingsCat));
                float titleTop = appearancePage ? 208.0f : 54.0f;
                float viewTop = appearancePage ? 282.0f : ViewTop;
                _renderer.DrawTextStr(searchActive ? "SEARCH RESULTS" : "SETTINGS", new RectangleF(paneX, titleTop - fadeOffset, 240, 14), 8.2f, false, Color.FromArgb(255, 116, 116, 122), mono: true);
                _renderer.DrawTextStr(searchActive ? $"\"{query}\"" : (titleLabel ?? "Settings"), new RectangleF(paneX, titleTop + 16 - fadeOffset, 420, 36), 22.0f, true, Color.FromArgb(255, 245, 245, 247));

                float viewBottom = LH - ViewBottomPad;
                float viewH = Math.Max(40.0f, viewBottom - viewTop);

                var clipState = _renderer.G.Save();
                _renderer.G.SetClip(new RectangleF(paneX - 8, viewTop, paneW + 26, viewH), CombineMode.Intersect);

                float py = viewTop - _scrollShown + fadeOffset;
                _viewTop = viewTop;
                _viewBottom = viewBottom;
                _langAnchorRect = RectangleF.Empty;
                _wheelRect = RectangleF.Empty;
                _valBarRect = RectangleF.Empty;

                if (searchActive)
                {
                    string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    int matchCount = 0;
                    foreach (var item in SearchCatalog)
                    {
                        bool allMatch = true;
                        string catLbl = CategoryLabelFor(item.Cat);
                        foreach (string t in terms)
                        {
                            if (item.Title.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                item.Description.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                item.Keywords.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                                catLbl.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                allMatch = false;
                                break;
                            }
                        }
                        if (!allMatch) continue;
                        matchCount++;
                        float rowH = 62.0f;
                        var rowRect = new RectangleF(paneX, py, paneW, rowH);
                        bool hov = _renderer.IsHovered(rowRect, _mouseX, _mouseY);
                        _renderer.FillRoundedRect(rowRect, 12.0f, hov ? Color.FromArgb(255, 28, 28, 34) : cardBg);
                        _renderer.DrawRoundedRect(rowRect, 12.0f, hov ? theme.Accent : hairline, 1.0f);

                        var badgeRect = new RectangleF(rowRect.Right - 118, py + 18, 104, 24);
                        _renderer.FillRoundedRect(badgeRect, 12.0f, Color.FromArgb(32, theme.Accent.R, theme.Accent.G, theme.Accent.B));
                        _renderer.DrawTextStr(catLbl, badgeRect, 8.6f, true, theme.Accent, hAlign: StringAlignment.Center);

                        _renderer.DrawTextStr(item.Title, new RectangleF(paneX + 14, py + 11, paneW - 144, 20), 11.2f, true, contentTheme.TextPrimary);
                        _renderer.DrawTextStr(item.Description, new RectangleF(paneX + 14, py + 32, paneW - 144, 20), 9.4f, false, contentTheme.TextMuted);

                        if (ControlVisible(rowRect))
                        {
                            SettingsCategory destCat = item.Cat;
                            _renderer.AddHitRegion($"sres-{matchCount}", rowRect, () =>
                            {
                                _state.SettingsSearchQuery = "";
                                _searchFocused = false;
                                SelectSettingsCategoryFromSearch(destCat);
                                _scrollTarget = 0.0f;
                                _scrollShown = 0.0f;
                                _contentFade = 0.0f;
                                if (!_animTimer.Enabled) _animTimer.Start();
                                RequestRender();
                            });
                        }
                        py += rowH + 8.0f;
                    }
                    if (matchCount == 0)
                    {
                        _renderer.DrawTextStr("No settings matched your search. Try \"video\", \"clock\", \"blur\", \"taskbar\", \"ios\", or \"shortcuts\".",
                            new RectangleF(paneX, py + 8, paneW, 44), 10.2f, false, contentTheme.TextMuted, noWrap: false);
                        py += 56.0f;
                    }
                }
                else
                switch (_state.ActiveSettingsCat)
                {
                    case SettingsCategory.Appearance:
                    {
                        DipMetrics.GetTargetDisplayWorkDip(s.MonitorIndex, out float dispW, out float dispH, out _);
                        DipMetrics.ComputeOptimalBaseline(dispW, dispH, out float optPillW, out _, out float optOpenW, out _);

                        Section("APPEARANCE", paneX, ref py, contentTheme);
                        // The card has to measure every row it actually draws.
                        float surfaceH = CardHeight(
                            SegH, SliderH, SliderH, SliderH, SliderH, SliderH, SliderH, 38.0f, SegH, HairH,   // shape, notch size, open size, taskbar size, idle length, idle width, font, reset, motion
                            22.0f, 64.0f, 82.0f,                           // Surface title, copy, theme pills
                            SliderH, SegH,                                 // glass blur, accent palette
                            24.0f, 48.0f, 78.0f,                           // Font title, copy, font pills
                            SegH, HairH, SliderH);                         // card background, corners
                        Card(py, surfaceH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Shape", "Floating pill or bezel cutout", paneX + 16, ref cy, paneW - 32,
                            new[] { "Island", "Notch" }, (int)s.Shape, "shape", contentTheme, idx =>
                            {
                                s.Shape = (IslandShape)idx;
                                _state.NotchSpring.SetTarget(s.Shape == IslandShape.Notch ? 100.0f : 0.0f, s.ReduceMotion);
                                _state.SnapNextGeometryFrame = true;
                                NotifyChanged();
                            });
                        int curPillPx = (int)MathF.Round(optPillW * Math.Clamp(s.PillSizePercent / 100.0f, 0.70f, 1.40f));
                        int curOpenPx = (int)MathF.Round(optOpenW * Math.Clamp(s.OpenSizePercent / 100.0f, 0.70f, 1.50f));
                        float tbPct = Math.Clamp(s.TaskbarSizePercent <= 0.1f ? 100.0f : s.TaskbarSizePercent, 70.0f, 135.0f);
                        int curTbPx = (int)MathF.Round(54.0f * (tbPct / 100.0f) * 1.08f);
                        Slider("Notch size", $"{(int)s.PillSizePercent}% \u00B7 {curPillPx}px", paneX + 16, ref cy, paneW - 32,
                            (s.PillSizePercent - 70.0f) / 70.0f, "pillsize", contentTheme,
                            n => { s.PillSizePercent = Math.Clamp(70.0f + n * 70.0f, 70.0f, 140.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        Slider("Notch open size", $"{(int)s.OpenSizePercent}% \u00B7 {curOpenPx}px", paneX + 16, ref cy, paneW - 32,
                            (s.OpenSizePercent - 70.0f) / 80.0f, "opensize", contentTheme,
                            n => { s.OpenSizePercent = Math.Clamp(70.0f + n * 80.0f, 70.0f, 150.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        Slider("Taskbar size", $"{(int)Math.Round(tbPct)}% \u00B7 {curTbPx}px", paneX + 16, ref cy, paneW - 32,
                            (tbPct - 70.0f) / 65.0f, "tbsize", contentTheme,
                            n =>
                            {
                                s.TaskbarSizePercent = Math.Clamp(70.0f + n * 65.0f, 70.0f, 135.0f);
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        string idleLenLabel = s.IdleNotchLengthPercent <= 0.5f ? "Hidden" : $"{(int)Math.Round(s.IdleNotchLengthPercent)}%";
                        Slider("Idle length", idleLenLabel, paneX + 16, ref cy, paneW - 32,
                            Math.Clamp(s.IdleNotchLengthPercent / 150.0f, 0.0f, 1.0f), "idlelen", contentTheme,
                            n => { float v = n * 150.0f; s.IdleNotchLengthPercent = v < 4.0f ? 0.0f : Math.Clamp(v, 0.0f, 150.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        string idleWidthLabel = s.IdleNotchWidthPercent <= 0.5f ? "Hidden" : $"{(int)Math.Round(s.IdleNotchWidthPercent)}%";
                        Slider("Idle width", idleWidthLabel, paneX + 16, ref cy, paneW - 32,
                            Math.Clamp(s.IdleNotchWidthPercent / 250.0f, 0.0f, 1.0f), "idlewidth", contentTheme,
                            n => { float v = n * 250.0f; s.IdleNotchWidthPercent = v < 4.0f ? 0.0f : Math.Clamp(v, 0.0f, 250.0f); _state.SnapNextGeometryFrame = true; NotifyChanged(); });
                        Slider("Font size", $"{(int)Math.Round(s.TextScale * 100.0f)}%", paneX + 16, ref cy, paneW - 32,
                            (s.TextScale - 0.80f) / 0.60f, "textsize", contentTheme,
                            n => { s.TextScale = Math.Clamp(0.80f + n * 0.60f, 0.80f, 1.40f); NotifyChanged(); });

                        // Screen-aware optimal baseline reset action
                        var optInfoR = new RectangleF(paneX + 16, cy + 5.0f, Math.Max(100.0f, paneW - 220.0f), 26.0f);
                        _renderer.DrawTextStr($"Tuned for {MathF.Round(dispW)} \u00D7 {MathF.Round(dispH)} DIP screen", optInfoR, 9.2f, false, contentTheme.TextMuted);
                        var optBtn = new RectangleF(paneX + paneW - 196.0f, cy + 4.0f, 180.0f, 26.0f);
                        float optHov = GetHover("reset-disp-opt", _renderer.IsHovered(optBtn, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(optBtn, 9.0f, Color.FromArgb((int)(22 + 24 * optHov), 255, 255, 255));
                        _renderer.DrawRoundedRect(optBtn, 9.0f, Mix(hairline, theme.Accent, optHov * 0.6f), 1.0f);
                        _renderer.DrawTextStr("Reset to Optimal for Display", optBtn, 8.8f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(optBtn))
                        {
                            _renderer.AddHitRegion("reset-display-opt", optBtn, () =>
                            {
                                s.PillSizePercent = 100.0f;
                                s.TaskbarSizePercent = 100.0f;
                                s.OpenSizePercent = 100.0f;
                                s.IdleNotchLengthPercent = 100.0f;
                                s.IdleNotchWidthPercent = 100.0f;
                                s.TextScale = 1.0f;
                                s.CornerRadiusScale = 1.0f;
                                s.TopEdgeDistanceDip = 0.0f;
                                _state.SnapNextGeometryFrame = true;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        }
                        cy += 38.0f;
                        int motionIndex = s.MotionSpeed switch
                        {
                            MotionSpeed.Quick => 0,
                            MotionSpeed.Normal => 1,
                            _ => 2
                        };
                        Segmented("Motion", "Fluid, balanced or lower-power movement", paneX + 16, ref cy, paneW - 32,
                            new[] { "Fluid", "Balanced", "Battery saver" }, motionIndex, "motionfeel", contentTheme,
                            idx =>
                            {
                                s.MotionSpeed = idx switch
                                {
                                    0 => MotionSpeed.Quick,
                                    1 => MotionSpeed.Normal,
                                    _ => MotionSpeed.Calm
                                };
                                NotifyChanged();
                            });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;

                        // Exact 11 Surface Theme pills in 2 rows matching image_8
                        _renderer.DrawTextStr("Surface", new RectangleF(paneX + 16, cy, paneW - 32, 20), 11.4f, true, contentTheme.TextPrimary);
                        cy += 22.0f;
                        if (IsRowVisible(cy, 62.0f))
                        {
                            _renderer.DrawTextStr(
                                "Glass bends and softly blurs what's behind the island; Graphite is a lighter black; Acrylic lets the desktop show through; Pure black is true OLED black. Ros\u00E9, Lavender, Peach, Sakura and Candy glass are soft themes.",
                                new RectangleF(paneX + 16, cy, paneW - 32, 60), 9.2f, false, contentTheme.TextMuted, vAlign: StringAlignment.Near, noWrap: false);
                        }
                        cy += 64.0f;

                        (string Label, SurfaceTheme Theme)[] allThemes =
                        {
                            ("Black", SurfaceTheme.Black),
                            ("Pure black", SurfaceTheme.PureBlack),
                            ("Pure white", SurfaceTheme.PureWhite),
                            ("Graphite", SurfaceTheme.Graphite),
                            ("Glass", SurfaceTheme.LiquidGlass),
                            ("Acrylic", SurfaceTheme.Acrylic),
                            ("Ros\u00E9", SurfaceTheme.Rose),
                            ("Lavender", SurfaceTheme.Lavender),
                            ("Peach", SurfaceTheme.Peach),
                            ("Sakura", SurfaceTheme.Sakura),
                            ("Candy glass", SurfaceTheme.CandyGlass)
                        };

                        float themeBoxH = MeasureWrappedThemeBoxHeight(allThemes, paneW - 32 - 12);
                        var themeBox = new RectangleF(paneX + 16, cy, paneW - 32, themeBoxH);
                        _renderer.FillRoundedRect(themeBox, 12, Color.FromArgb(20, 255, 255, 255));
                        _renderer.DrawRoundedRect(themeBox, 12, hairline, 1.0f);
                        DrawWrappedThemePills(allThemes, themeBox.X + 8, themeBox.Y + 7, themeBox.Width - 16, s.Theme, contentTheme, chosen =>
                        {
                            _state.QueueTheme(chosen);
                            _state.CommitPendingParametersOnRenderTick();
                            OpenPixel.Rendering.SkiaLiquidGlass.NotifySceneChanged();
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            AuxiliaryWindows.RequestTaskbarGlassWake();
                            IslandMainForm.ActiveInstance?.RequestGlassRefresh();
                            NotifyChanged();
                        });
                        cy += themeBoxH + 10.0f;

                        // Glass blur slider (0%-100%, default 50%)
                        int blurPct = Math.Clamp((int)MathF.Round((s.GlassBlurRadius / 40.0f) * 100.0f), 0, 100);
                        Slider("Glass blur", $"{blurPct}%", paneX + 16, ref cy, paneW - 32, blurPct / 100.0f, "blur", contentTheme, n =>
                        {
                            _state.QueueBlurRadius(n * 40.0f);
                            _state.CommitPendingParametersOnRenderTick();
                            OpenPixel.Rendering.SkiaLiquidGlass.NotifySceneChanged();
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            AuxiliaryWindows.RequestTaskbarGlassWake();
                            IslandMainForm.ActiveInstance?.RequestGlassRefresh();
                            NotifyChanged();
                        });

                        // Accent color picker
                        AccentPalette(paneX + 16, ref cy, paneW - 32, contentTheme, s.AccentColorArgb, argb =>
                        {
                            s.AccentColorArgb = argb;
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            NotifyChanged();
                        });

                        // Font selector (6 fonts: Geist default, Inter, Roboto, Noto Sans, Manrope, Nunito)
                        _renderer.DrawTextStr("Font", new RectangleF(paneX + 16, cy + 4, paneW - 32, 20), 11.4f, true, contentTheme.TextPrimary);
                        cy += 24.0f;
                        if (IsRowVisible(cy, 46.0f))
                        {
                            _renderer.DrawTextStr(
                                "Typeface used for the island, taskbar, and Settings. Supports all meniq scripts with tabular numerals.",
                                new RectangleF(paneX + 16, cy, paneW - 32, 44), 9.2f, false, contentTheme.TextMuted, vAlign: StringAlignment.Near, noWrap: false);
                        }
                        cy += 48.0f;
                        var fontBox = new RectangleF(paneX + 16, cy, Math.Min(paneW - 32, 360.0f), 68.0f);
                        _renderer.FillRoundedRect(fontBox, 12, Color.FromArgb(20, 255, 255, 255));
                        _renderer.DrawRoundedRect(fontBox, 12, hairline, 1.0f);
                        DrawFontPillRow(new[] { (0, "Geist"), (1, "Inter"), (2, "Roboto"), (3, "Noto Sans") },
                            fontBox.X + 6, fontBox.Y + 6, s.FontIndex, contentTheme, idx =>
                            {
                                s.FontIndex = idx;
                                UiFonts.EnsureFontAvailable(idx, () =>
                                {
                                    try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => { RenderNow(); _onSettingsChanged?.Invoke(); })); } catch { }
                                });
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        DrawFontPillRow(new[] { (4, "Manrope"), (5, "Nunito") },
                            fontBox.X + 6, fontBox.Y + 36, s.FontIndex, contentTheme, idx =>
                            {
                                s.FontIndex = idx;
                                UiFonts.EnsureFontAvailable(idx, () =>
                                {
                                    try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => { RenderNow(); _onSettingsChanged?.Invoke(); })); } catch { }
                                });
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        cy += 78.0f;

                        Segmented("Card background", "Use album colors or a plain surface", paneX + 16, ref cy, paneW - 32,
                            new[] { "Album art", "Plain" }, (int)s.CardBackground, "cardbackground", contentTheme,
                            idx => { s.CardBackground = (CardBackgroundMode)idx; NotifyChanged(); });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;
                        Slider("Corners", $"{(int)(s.CornerRadiusScale * 100)}%", paneX + 16, ref cy, paneW - 32, (s.CornerRadiusScale - 0.15f) / 0.85f, "corners", contentTheme, n =>
                        {
                            _state.QueueCornerRadiusScale(0.15f + n * 0.85f);
                            _state.CommitPendingParametersOnRenderTick();
                            NotifyChanged();
                        });
                        py += surfaceH + 20.0f;

                        ToggleCard("Sync UI colors to playing audio", "Tints buttons, accents, and sub-colors to match your current song", paneX, ref py, paneW,
                            s.SyncThemeToAudioColor, "syncaudiocol", cardBg, hairline, contentTheme,
                            () => { s.SyncThemeToAudioColor = !s.SyncThemeToAudioColor; NotifyChanged(); });

                        ToggleCard("Live Behind-Window Blur (Higher RAM/CPU)", "Captures open desktop windows behind glass (off uses zero-capture translucent wallpaper glass)", paneX, ref py, paneW,
                            s.LiveBehindWindowBlur, "livebehindblur", cardBg, hairline, contentTheme,
                            () =>
                            {
                                s.LiveBehindWindowBlur = !s.LiveBehindWindowBlur;
                                SkiaLiquidGlass.NotifySceneChanged();
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                AuxiliaryWindows.RequestTaskbarGlassWake();
                                IslandMainForm.ActiveInstance?.RequestGlassRefresh();
                                NotifyChanged();
                            });

                        Section("MUSIC VISUALS", paneX, ref py, contentTheme);
                        float visualsH = CardHeight(SegH, SegH);
                        Card(py, visualsH, paneX, paneW, cardBg, hairline);
                        cy = py + 14.0f;
                        Segmented("Progress bar", "Scrub bar animation", paneX + 16, ref cy, paneW - 32,
                            new[] { "Wave", "Pixels", "Comet", "Shape", "Simple", "Hearts" }, (int)s.ProgressBar, "bar", contentTheme,
                            idx => { s.ProgressBar = (OpenPixel.Core.ProgressBarStyle)idx; NotifyChanged(); });
                        Segmented("Visualizer", "Closed pill equaliser style", paneX + 16, ref cy, paneW - 32,
                            new[] { "Pixels", "Bars" }, (int)s.Visualizer, "viz", contentTheme,
                            idx => { s.Visualizer = (VisualizerStyle)idx; NotifyChanged(); });
                        py += visualsH + 20.0f;
                        break;
                    }

                    case SettingsCategory.Island:
                    {
                        _islandSubTab = DrawStudioSubTabs(
                            new[] { "Behavior & Tabs", "Notifications", "Calls & Mic", "Streaming & Gaming", "AI Agents" },
                            _islandSubTab, "isub", paneX, ref py, paneW, contentTheme);
                        if (_islandSubTab == 1) goto case SettingsCategory.Panels;
                        if (_islandSubTab == 2) goto case SettingsCategory.Calls;
                        if (_islandSubTab == 3) goto case SettingsCategory.Streaming;
                        if (_islandSubTab == 4) goto case SettingsCategory.AiAgents;

                        Section("BEHAVIOR", paneX, ref py, contentTheme);
                        ToggleCard("Auto-hide notch", "Stays in normal pill mode on your desktop and collapses to the slim idle line over maximized/fullscreen apps.", paneX, ref py, paneW,
                            s.NotchAutoHide, "notch_autohide", cardBg, hairline, contentTheme, () =>
                            {
                                s.NotchAutoHide = !s.NotchAutoHide;
                                s.SlimStripUnderMaximized = s.NotchAutoHide;
                                NotifyChanged();
                            });
                        ToggleCard("Reopen onto last-viewed tab", "On restores the tab you were last viewing; off always opens onto Music.", paneX, ref py, paneW,
                            s.ReopenOnLastTab, "lasttab", cardBg, hairline, contentTheme, () =>
                            {
                                s.ReopenOnLastTab = !s.ReopenOnLastTab;
                                NotifyChanged();
                            });

                        Section("PLACEMENT & IDLE DISPLAY", paneX, ref py, contentTheme);
                        float placementH = CardHeight(SegH, SegH, SegH, ToggleRowH, SliderH, SliderH, ToggleRowH, ToggleRowH, ToggleRowH);
                        Card(py, placementH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Edge", "Top centre or a side edge", paneX + 16, ref cy, paneW - 32,
                            new[] { "Top centre", "Left edge", "Right edge" }, (int)s.Edge, "edge", contentTheme,
                            idx => { s.Edge = (EdgePlacement)idx; NotifyChanged(); });
                        Screen[] allDisplays = Screen.AllScreens;
                        int dispCount = Math.Max(1, allDisplays.Length);
                        string[] dispLabels = new string[dispCount];
                        for (int di = 0; di < dispCount; ++di) dispLabels[di] = di == 0 ? "Primary" : $"Display {di + 1}";
                        Segmented("Monitor", $"Display that hosts the island ({dispCount} detected)", paneX + 16, ref cy, paneW - 32,
                            dispLabels, Math.Clamp(s.MonitorIndex, 0, dispCount - 1), "monitor", contentTheme,
                            idx => { s.MonitorIndex = idx; NotifyChanged(); });
                        ToggleRow("Follow cursor across monitors", "Automatically moves the notch to whichever display your mouse is on", paneX + 16, ref cy, paneW - 32,
                            s.FollowActiveMonitor, "followmon", contentTheme, () => { s.FollowActiveMonitor = !s.FollowActiveMonitor; NotifyChanged(); });
                        Slider("Hover open delay", $"{s.HoverOpenDelaySec:F2}s", paneX + 16, ref cy, paneW - 32,
                            s.HoverOpenDelaySec / 1.5f, "hoverdelay", contentTheme,
                            n => { s.HoverOpenDelaySec = Math.Clamp(MathF.Round(n * 15.0f) / 10.0f, 0.0f, 1.5f); NotifyChanged(); });
                        Slider("Tab scroll speed", $"{s.TabScrollSpeed:F2}x", paneX + 16, ref cy, paneW - 32,
                            Math.Clamp((s.TabScrollSpeed - 0.25f) / 1.75f, 0.0f, 1.0f), "tabscrollspeed", contentTheme,
                            n => { s.TabScrollSpeed = Math.Clamp(MathF.Round((0.25f + n * 1.75f) * 20.0f) / 20.0f, 0.25f, 2.0f); NotifyChanged(); });
                        ToggleRow("Show clock when idle", "Display the live time in the resting notch", paneX + 16, ref cy, paneW - 32,
                            s.ShowIdleClock, "idleclock", contentTheme,
                            () => { s.ShowIdleClock = !s.ShowIdleClock; NotifyChanged(); });
                        ToggleRow("Show song title in the closed island", "Track name between cover and bars", paneX + 16, ref cy, paneW - 32,
                            s.ShowSongTitleInClosedPill, "songtitle", contentTheme,
                            () => { s.ShowSongTitleInClosedPill = !s.ShowSongTitleInClosedPill; NotifyChanged(); });
                        ToggleRow("Show live lyrics on resting notch", "Always-On required · rises up smoothly with synced Spotify lyrics", paneX + 16, ref cy, paneW - 32,
                            s.ShowLyricsOnRestingNotch, "restinglyrics", contentTheme,
                            () =>
                            {
                                s.ShowLyricsOnRestingNotch = !s.ShowLyricsOnRestingNotch;
                                if (s.ShowLyricsOnRestingNotch)
                                {
                                    // Always-On resting notch must be enabled for live resting lyrics
                                    s.NotchAutoHide = false;
                                }
                                NotifyChanged();
                            });
                        string normComp = NotchCompanionRenderer.NormalizeId(s.NotchCompanionId);
                        int compIdx = Array.FindIndex(NotchCompanionRenderer.Choices, c => c.Id == normComp);
                        if (compIdx < 0) compIdx = 1;
                        Segmented("Notch companion", "Animated desk companion on the resting desktop notch (click to pet, 0% GPU when covered)",
                            paneX + 16, ref cy, paneW - 32,
                            new[] { "Off", "Cat", "Dog", "Bunny", "Fox", "Bot" }, compIdx, "notchcompanion", contentTheme, idx =>
                            {
                                s.NotchCompanionId = NotchCompanionRenderer.Choices[Math.Clamp(idx, 0, NotchCompanionRenderer.Choices.Length - 1)].Id;
                                NotifyChanged();
                            });
                        py += placementH + 20.0f;

                        Section("SCREENSHOT & PRIVACY", paneX, ref py, contentTheme);
                        ToggleCard("Lock notch open (Screenshot mode · Ctrl+Alt+P)", "Keeps the notch open without going to idling until turned off. Everything stays visible in screenshots, OBS, and Discord with Liquid Glass active.", paneX, ref py, paneW,
                            s.ScreenshotModeBypass, "shotbypass", cardBg, hairline, contentTheme, () =>
                            {
                                s.ScreenshotModeBypass = !s.ScreenshotModeBypass;
                                WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                                NotifyChanged();
                            });
                        ToggleCard("Mockup music (green visualizer for screenshots)", "Shows Static Bloom with live animated visualizer & green glow, no audio", paneX, ref py, paneW,
                            s.DemoMusicMockup, "demomusic", cardBg, hairline, contentTheme, () =>
                            {
                                s.DemoMusicMockup = !s.DemoMusicMockup;
                                WindowsSystemHooks.ApplyDemoMusicMockup(_state);
                                NotifyChanged();
                            });
                        ToggleCard("Hide from screenshots and recordings", "Optional privacy mode: hides meniq notch from screenshots, OBS, Snipping Tool & screen shares (off by default).", paneX, ref py, paneW,
                            s.HideFromScreenshots, "hideshots", cardBg, hairline, contentTheme, () =>
                            {
                                s.HideFromScreenshots = !s.HideFromScreenshots;
                                WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                                NotifyChanged();
                            });
                        ToggleCard("Also hide custom taskbar & widgets in screenshots", "Excludes bottom taskbar, desktop widgets & floating lyrics when Hide from screenshots is enabled.", paneX, ref py, paneW,
                            s.HideTaskbarAndWidgetsInScreenshots, "hidetaskbarwidgets", cardBg, hairline, contentTheme, () =>
                            {
                                s.HideTaskbarAndWidgetsInScreenshots = !s.HideTaskbarAndWidgetsInScreenshots;
                                WindowsSystemHooks.ApplyCaptureAffinityToOwnedWindows(_state);
                                NotifyChanged();
                            });

                        py += 8.0f;
                        Section("CUSTOMIZE NOTCH TABS (REORDER & HIDE)", paneX, ref py, contentTheme);
                        var modLookup = new Dictionary<PanelId, (string Name, string Sub)>
                        {
                            [PanelId.Music]         = ("Music",         "Now playing controls, album art & synced lyrics"),
                            [PanelId.Web]           = ("Web",           "Quick web search & shortcuts"),
                            [PanelId.Notifications] = ("Notifications", "Windows notifications & coding agent alerts"),
                            [PanelId.Chat]          = ("Chat",          "Live stream chat feed"),
                            [PanelId.Shelf]         = ("Shelf",         "Drag-and-drop file tray & recent captures"),
                            [PanelId.Clipboard]     = ("Clipboard",     "Clipboard history & pinned snippets"),
                            [PanelId.Widgets]       = ("Widgets",       "Clock, calendar, weather, timer & stats"),
                            [PanelId.Controls]      = ("Controls",      "Audio, brightness & system toggles"),
                            [PanelId.Launcher]      = ("Launcher",      "Pinned apps & quick launch grid"),
                            [PanelId.PhoneDeck]     = ("Phone Deck",    "QR pairing & phone companion"),
                            [PanelId.Calls]         = ("Mic",           "Microphone mute, level meter & calls"),
                            [PanelId.Memory]        = ("RAM Optimizer", "Live memory usage, per-app trim & deep RAM cleaner"),
                            [PanelId.Terminal]      = ("Terminal",      "Expanded inline command shell"),
                            [PanelId.GitHub]        = ("GitHub",        "Full-year contribution graph & pinned repos"),
                            [PanelId.AiChat]        = ("AI Assistant",  "Direct local AI chat"),
                            [PanelId.AiUsage]       = ("AI Usage",      "Token & usage monitor for installed AI tools"),
                            [PanelId.Discord]       = ("Discord",       "Discord voice & call status"),
                            [PanelId.Files]         = ("File Converter","Convert images & PDFs locally"),
                            [PanelId.Wallpapers]    = ("Wallpapers",    "Quick wallpaper controls & desktop picker")
                        };

                        // Build display order: enabled modules in their exact user order first, then disabled modules
                        s.PanelOrder ??= new List<PanelId>(AppSettings.DefaultPanelOrder);
                        var orderedPids = new List<PanelId>();
                        foreach (var pid in s.PanelOrder)
                            if (modLookup.ContainsKey(pid) && !orderedPids.Contains(pid)) orderedPids.Add(pid);
                        foreach (var pid in AppSettings.AllConfigurablePanels)
                            if (modLookup.ContainsKey(pid) && !orderedPids.Contains(pid)) orderedPids.Add(pid);

                        _moduleDragSlots.Clear();

                        for (int mi = 0; mi < orderedPids.Count; mi++)
                        {
                            PanelId capPid = orderedPids[mi];
                            var info = modLookup[capPid];
                            int orderPos = s.PanelOrder.IndexOf(capPid);
                            bool on = orderPos >= 0;
                            float rowH = 52.0f;
                            var rowRect = new RectangleF(paneX, py, paneW, rowH);
                            var gripRect = new RectangleF(paneX, py + 8.0f, 24.0f, rowH - 16.0f);

                            if (on)
                            {
                                _moduleDragSlots.Add((capPid, gripRect, rowRect, orderPos, info.Name, info.Sub));
                            }

                            if (IsRowVisible(py, rowH + 8.0f))
                            {
                                bool isBeingDragged = _dragModulePid.HasValue && _dragModulePid.Value == capPid;
                                float hover = GetHover($"ftog-mod-{capPid}", !isBeingDragged && _renderer.IsHovered(rowRect, _mouseX, _mouseY));

                                if (isBeingDragged)
                                {
                                    // Subtle drop-slot placeholder while the user drags this module smoothly
                                    _renderer.FillRoundedRect(new RectangleF(paneX, py + 2.0f, paneW, rowH - 4.0f), 10.0f,
                                        Color.FromArgb(18, theme.Accent.R, theme.Accent.G, theme.Accent.B));
                                    _renderer.DrawRoundedRect(new RectangleF(paneX, py + 2.0f, paneW, rowH - 4.0f), 10.0f,
                                        Color.FromArgb(72, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.0f);
                                }
                                else
                                {
                                    if (hover > 0.01f)
                                        _renderer.FillRoundedRect(new RectangleF(paneX - 4.0f, py + 2.0f, paneW + 8.0f, rowH - 4.0f), 9.0f,
                                            Color.FromArgb((int)(14 * hover), 255, 255, 255));

                                    // 6-dot drag grip handle (⋮⋮) for picking up & reordering enabled modules
                                    float textLeft = paneX;
                                    if (on)
                                    {
                                        bool gripHov = _renderer.IsHovered(gripRect, _mouseX, _mouseY);
                                        Color dotCol = Color.FromArgb(gripHov ? 230 : (int)(110 + 75 * hover), 255, 255, 255);
                                        float gx0 = paneX + 6.0f;
                                        float gy0 = py + rowH * 0.5f - 6.0f;
                                        for (int dr = 0; dr < 3; ++dr)
                                        {
                                            for (int dc = 0; dc < 2; ++dc)
                                            {
                                                _renderer.FillCircle(gx0 + dc * 5.2f, gy0 + dr * 5.5f, 1.35f, dotCol);
                                            }
                                        }
                                        textLeft = paneX + 24.0f;
                                    }

                                    float rightPad = (on ? 126.0f : 74.0f) + (textLeft - paneX);
                                    string nameDisp = (on && orderPos >= 0 && orderPos < 9) ? $"{info.Name}  (Alt+{orderPos + 1})" : info.Name;
                                    _renderer.DrawTextStr(nameDisp, new RectangleF(textLeft, py + 6, paneW - rightPad, 20), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
                                    _renderer.DrawTextStr(info.Sub, new RectangleF(textLeft, py + 28, paneW - rightPad, 18), 9.3f, false, Color.FromArgb(255, 152, 152, 158));

                                    if (on)
                                    {
                                        // Up / Down reorder buttons for enabled modules
                                        var upBtn = new RectangleF(paneX + paneW - 114.0f, py + 13.0f, 26.0f, 24.0f);
                                        var dnBtn = new RectangleF(paneX + paneW - 84.0f, py + 13.0f, 26.0f, 24.0f);
                                        bool canUp = orderPos > 0;
                                        bool canDn = orderPos < s.PanelOrder.Count - 1;
                                        _renderer.FillRoundedRect(upBtn, 6, Color.FromArgb(canUp ? 28 : 12, 255, 255, 255));
                                        _renderer.DrawTextStr("↑", upBtn, 10.5f, true, Color.FromArgb(canUp ? 235 : 80, 255, 255, 255), hAlign: StringAlignment.Center);
                                        _renderer.FillRoundedRect(dnBtn, 6, Color.FromArgb(canDn ? 28 : 12, 255, 255, 255));
                                        _renderer.DrawTextStr("↓", dnBtn, 10.5f, true, Color.FromArgb(canDn ? 235 : 80, 255, 255, 255), hAlign: StringAlignment.Center);
                                        if (ControlVisible(upBtn) && canUp)
                                        {
                                            int pos = orderPos;
                                            _renderer.AddHitRegion($"mod-up-{capPid}", upBtn, () =>
                                            {
                                                (s.PanelOrder[pos - 1], s.PanelOrder[pos]) = (s.PanelOrder[pos], s.PanelOrder[pos - 1]);
                                                NotifyChanged();
                                            });
                                        }
                                        if (ControlVisible(dnBtn) && canDn)
                                        {
                                            int pos = orderPos;
                                            _renderer.AddHitRegion($"mod-dn-{capPid}", dnBtn, () =>
                                            {
                                                (s.PanelOrder[pos + 1], s.PanelOrder[pos]) = (s.PanelOrder[pos], s.PanelOrder[pos + 1]);
                                                NotifyChanged();
                                            });
                                        }
                                    }

                                    const float swW = 46.0f, swH = 26.0f;
                                    var swRect = new RectangleF(paneX + paneW - swW, py + 12.0f, swW, swH);
                                    DrawSwitch(swRect.X, swRect.Y, swW, swH, GetToggle($"mod-{capPid}", on), hover, contentTheme, true);
                                    if (ControlVisible(swRect))
                                    {
                                        _renderer.AddHitRegion($"mod-tog-{capPid}", swRect, () =>
                                        {
                                            if (s.PanelOrder.Contains(capPid))
                                            {
                                                if (s.PanelOrder.Count <= 1) return; // Always keep at least one visible notch tab
                                                s.PanelOrder.RemoveAll(p => p == capPid);
                                                if (_state.ActivePanel == capPid && s.PanelOrder.Count > 0)
                                                    _state.SelectPanel(s.PanelOrder[0]);
                                            }
                                            else
                                            {
                                                s.PanelOrder.Add(capPid);
                                            }
                                            _toggleTarget[$"mod-{capPid}"] = s.PanelOrder.Contains(capPid) ? 1.0f : 0.0f;
                                            _state.TabBarEnsureVisible = true;
                                            ConfigManager.SaveAtomic(_state);
                                            NotifyChanged();
                                        });
                                    }
                                }
                                _renderer.DrawLine(paneX, py + rowH, paneX + paneW, py + rowH, Color.FromArgb(255, 30, 30, 32), 1.0f);
                            }
                            py += rowH + 8.0f;
                        }

                        // Render the picked-up module floating smoothly over the list with elevated glass highlight
                        if (_dragModulePid.HasValue)
                        {
                            var floatRect = new RectangleF(paneX - 4.0f, _dragModuleCurY, paneW + 8.0f, 52.0f);
                            _renderer.FillRoundedRect(new RectangleF(floatRect.X + 2.0f, floatRect.Y + 4.0f, floatRect.Width, floatRect.Height), 11.0f,
                                Color.FromArgb(95, 0, 0, 0));
                            _renderer.FillRoundedRect(floatRect, 11.0f, Color.FromArgb(242, 26, 28, 34));
                            _renderer.DrawRoundedRect(floatRect, 11.0f, Color.FromArgb(165, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.25f);
                            float gx0 = floatRect.X + 10.0f;
                            float gy0 = floatRect.Y + 20.0f;
                            for (int dr = 0; dr < 3; ++dr)
                                for (int dc = 0; dc < 2; ++dc)
                                    _renderer.FillCircle(gx0 + dc * 5.2f, gy0 + dr * 5.5f, 1.45f, theme.Accent);
                            _renderer.DrawTextStr(_dragModuleName, new RectangleF(floatRect.X + 28.0f, floatRect.Y + 6.0f, floatRect.Width - 100.0f, 20.0f),
                                11.4f, true, Color.White);
                            _renderer.DrawTextStr(_dragModuleSub, new RectangleF(floatRect.X + 28.0f, floatRect.Y + 28.0f, floatRect.Width - 100.0f, 18.0f),
                                9.3f, false, Color.FromArgb(255, 178, 182, 192));
                        }
                        SmallButton("Reset notch tabs to defaults", paneX, py + 4.0f, 224.0f, contentTheme, () =>
                        {
                            s.PanelOrder = new List<PanelId>(AppSettings.DefaultPanelOrder);
                            if (!s.PanelOrder.Contains(_state.ActivePanel)) _state.SelectPanel(PanelId.Music);
                            _state.TabBarEnsureVisible = true;
                            NotifyChanged();
                        });
                        py += 48.0f;

                        Section("DOWNLOADS & FILE SHELF", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Auto-catch browser downloads in notch",
                            "Watches your Downloads folder and pops completed files into the Shelf ready to drag (ignores .crdownload/.part temp files).",
                            paneX, ref py, paneW, s.AutoCatchDownloads, "dl-autocatch", contentTheme, 64.0f, true,
                            () =>
                            {
                                s.AutoCatchDownloads = !s.AutoCatchDownloads;
                                DownloadsWatcherService.Restart(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Auto-catch screenshots in notch",
                            "Captures Win+Shift+S / PrintScreen images into %LOCALAPPDATA%\\meniq\\TempSnips as draggable Shelf cards (auto-cleaned on Clear).",
                            paneX, ref py, paneW, s.AutoCatchScreenshots, "snip-autocatch", contentTheme, 64.0f, true,
                            () =>
                            {
                                s.AutoCatchScreenshots = !s.AutoCatchScreenshots;
                                NotifyChanged();
                            });

                        {
                            int[] limits = { 3, 5, 6, 8, 10, 12, 0 };
                            string[] limitLabels = { "3", "5", "6", "8", "10", "12", "All" };
                            int curIdx = Array.IndexOf(limits, s.NotchFileLimit);
                            if (curIdx < 0) curIdx = 2; // default 6
                            Segmented(
                                "Notch file limit (FIFO)",
                                "When exceeded by new downloads, only the oldest caught download leaves the notch UI — real files stay safe on disk.",
                                paneX, ref py, paneW, limitLabels, curIdx, "dl-fifo-limit", contentTheme, idx =>
                                {
                                    s.NotchFileLimit = limits[idx];
                                    NotifyChanged();
                                });
                        }

                        StoragePathRow("Watched Downloads Folder",
                            string.IsNullOrWhiteSpace(s.CustomDownloadsWatchDirectory) ? ConfigManager.GetWindowsDownloadsDirectory() : s.CustomDownloadsWatchDirectory,
                            "dl-watch-dir", paneX, ref py, paneW, contentTheme,
                            () => PickStorageDirectory("Select Custom Downloads Watch Folder", ConfigManager.GetWindowsDownloadsDirectory(), dir =>
                            {
                                s.CustomDownloadsWatchDirectory = dir;
                                DownloadsWatcherService.Restart(_state);
                                NotifyChanged();
                            }));
                        break;
                    }

                    case SettingsCategory.General:
                    {
                        RenderHomeHeroSection(paneX, ref py, paneW, s, contentTheme);
                        Section("LANGUAGE", paneX, ref py, contentTheme);
                        {
                            float leftW = paneW - 220.0f;
                            _renderer.DrawTextStr("Language", new RectangleF(paneX, py + 4, leftW, 20), 11.4f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr("The island, its notices and this window. Changes apply straight away.",
                                new RectangleF(paneX, py + 26, leftW, 34), 9.6f, false, contentTheme.TextMuted, noWrap: false);

                            float ddW = 204.0f;
                            var ddRect = new RectangleF(paneX + paneW - ddW, py + 12, ddW, 34);
                            _langAnchorRect = ddRect;
                            float ddHov = GetHover("gen-lang", _renderer.IsHovered(ddRect, _mouseX, _mouseY) || _langDropdownOpen);
                            _renderer.FillRoundedRect(ddRect, 8, Mix(Color.FromArgb(255, 16, 16, 18), Color.FromArgb(255, 24, 24, 28), ddHov));
                            _renderer.DrawRoundedRect(ddRect, 8, Mix(Color.FromArgb(255, 44, 44, 48), Color.FromArgb(255, 76, 76, 82), ddHov), 1.0f);
                            _renderer.DrawTextStr(GetLanguageDisplayLabel(s.Language),
                                new RectangleF(ddRect.X + 12, ddRect.Y, ddRect.Width - 34, ddRect.Height), 10.2f, false, contentTheme.TextPrimary);
                            DrawChevronDown(ddRect.Right - 16, ddRect.Y + ddRect.Height * 0.5f, Color.FromArgb(255, 164, 164, 170));
                            if (ControlVisible(ddRect))
                            {
                                _renderer.AddHitRegion("gen-lang", ddRect, () =>
                                {
                                    _langDropdownOpen = !_langDropdownOpen;
                                    RenderNow();
                                });
                            }
                            py += 70.0f;
                            _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                            py += 20.0f;
                        }

                        Section("GENERAL", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Run at startup",
                            "Start meniq when you sign in to Windows.",
                            paneX, ref py, paneW, s.LaunchAtStartup, "startup", contentTheme, 58.0f, true,
                            () =>
                            {
                                s.LaunchAtStartup = !s.LaunchAtStartup;
                                ConfigManager.ApplyLaunchAtStartup(s.LaunchAtStartup);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Draw with the processor",
                            "If a black box shows around the island, or it flickers, your graphics card's driver is the likely cause: the processor draws meniq instead. It uses a little more of the processor. Takes effect the next time meniq starts (quit it from the tray and open it again).",
                            paneX, ref py, paneW, s.DrawWithProcessor, "cpu", contentTheme, 96.0f, true,
                            () => { s.DrawWithProcessor = !s.DrawWithProcessor; NotifyChanged(); });

                        py += 8.0f;
                        Section("STORAGE & DOWNLOADS", paneX, ref py, contentTheme);
                        if (!string.IsNullOrEmpty(_storageBlockedMsg))
                        {
                            float warnH = 88.0f;
                            var warnR = new RectangleF(paneX, py, paneW, warnH);
                            _renderer.FillRoundedRect(warnR, 10.0f, Color.FromArgb(40, 245, 166, 35));
                            _renderer.DrawRoundedRect(warnR, 10.0f, Color.FromArgb(160, 245, 166, 35), 1.0f);
                            _renderer.DrawTextStr("Controlled Folder Access blocked: " + _storageBlockedPath,
                                new RectangleF(paneX + 12, py + 8, paneW - 24, 20), 10.0f, true, Color.FromArgb(255, 255, 210, 128));
                            _renderer.DrawTextStr(_storageBlockedMsg,
                                new RectangleF(paneX + 12, py + 28, paneW - 24, 18), 9.0f, false, contentTheme.TextMuted);
                            float wbx = paneX + 12;
                            var pickAgainR = new RectangleF(wbx, py + 50, 148, 28);
                            _renderer.FillRoundedRect(pickAgainR, 7, Color.FromArgb(52, 255, 255, 255));
                            _renderer.DrawTextStr("Pick Another Folder", pickAgainR, 9.4f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                            if (ControlVisible(pickAgainR))
                                _renderer.AddHitRegion("stor-warn-pick", pickAgainR, () => _storageBlockedRetry?.Invoke());

                            var defR = new RectangleF(wbx + 158, py + 50, 174, 28);
                            _renderer.FillRoundedRect(defR, 7, Color.FromArgb(32, 245, 166, 35));
                            _renderer.DrawTextStr("Open Defender Settings", defR, 9.4f, true, Color.FromArgb(255, 255, 214, 132), hAlign: StringAlignment.Center);
                            if (ControlVisible(defR))
                                _renderer.AddHitRegion("stor-warn-def", defR, () =>
                                {
                                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("windowsdefender://ransomwareprotection") { UseShellExecute = true }); } catch { }
                                });
                            py += warnH + 10.0f;
                        }

                        StoragePathRow("Captures & Recordings", ConfigManager.GetCapturesDirectory(s), "cap",
                            paneX, ref py, paneW, contentTheme,
                            () => PickStorageDirectory("Select Captures & Recordings Folder", ConfigManager.GetCapturesDirectory(s), dir => { s.CapturesDirectory = dir; NotifyChanged(); }));
                        StoragePathRow("Saved Phone Drops", ConfigManager.GetPhoneDropsDirectory(s), "drops",
                            paneX, ref py, paneW, contentTheme,
                            () => PickStorageDirectory("Select Saved Phone Drops Folder", ConfigManager.GetPhoneDropsDirectory(s), dir => { s.PhoneDropsDirectory = dir; NotifyChanged(); }));
                        StoragePathRow("Templates & Wallpapers", ConfigManager.GetTemplatesDirectory(s), "tpls",
                            paneX, ref py, paneW, contentTheme,
                            () => PickStorageDirectory("Select Templates & Wallpapers Folder", ConfigManager.GetTemplatesDirectory(s), dir => { s.TemplatesDirectory = dir; NotifyChanged(); }));

                        FlatToggleRow(
                            "Delete phone-received files from disk on Clear",
                            "Removes temporary Phone Shelf uploads from %LOCALAPPDATA%\\meniq\\PhoneShelf when cleared; local PC files are never deleted.",
                            paneX, ref py, paneW, s.DeletePhoneShelfOnClear, "shelf-autoclean", contentTheme, 64.0f, true,
                            () => { s.DeletePhoneShelfOnClear = !s.DeletePhoneShelfOnClear; NotifyChanged(); });

                        py += 8.0f;
                        Section("EASY SNAP (WINDOW ZONES)", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable Easy Snap",
                            "Drag any window or pulled-out browser tab and hold your shortcut key (default: Shift) to show snap zones and drop it into place. Customize layouts independently per monitor.",
                            paneX, ref py, paneW, s.EasySnapEnabled, "easysnap-en", contentTheme, 74.0f, true,
                            () => { s.EasySnapEnabled = !s.EasySnapEnabled; NotifyChanged(); });

                        // Shortcut selector row
                        {
                            _renderer.DrawTextStr("Hold shortcut while dragging", new RectangleF(paneX, py + 4, paneW, 18), 10.6f, true, contentTheme.TextPrimary);
                            py += 26.0f;
                            EasySnapShortcut[] shortcuts = { EasySnapShortcut.Shift, EasySnapShortcut.Ctrl, EasySnapShortcut.Alt, EasySnapShortcut.RightClick, EasySnapShortcut.Always };
                            float gap = 8.0f;
                            float bw = (paneW - gap * (shortcuts.Length - 1)) / shortcuts.Length;
                            for (int i = 0; i < shortcuts.Length; ++i)
                            {
                                var br = new RectangleF(paneX + i * (bw + gap), py, bw, 30.0f);
                                bool act = s.EasySnapShortcut == shortcuts[i];
                                _renderer.FillRoundedRect(br, 15.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawRoundedRect(br, 15.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 44, 44, 48), 1.0f);
                                _renderer.DrawTextStr(EasySnapService.ShortcutDisplayName(shortcuts[i]), br, 9.4f, act,
                                    act ? Color.FromArgb(255, 16, 16, 18) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                EasySnapShortcut capSc = shortcuts[i];
                                if (ControlVisible(br))
                                    _renderer.AddHitRegion($"es-sc-{i}", br, () => { s.EasySnapShortcut = capSc; NotifyChanged(); });
                            }
                            py += 44.0f;
                        }

                        // Per-monitor layout customization
                        {
                            Screen[] screens = Screen.AllScreens;
                            if (screens.Length == 0) screens = new[] { Screen.PrimaryScreen };
                            _state.EasySnapSelectedMonitorIdx = Math.Clamp(_state.EasySnapSelectedMonitorIdx, 0, screens.Length - 1);
                            Screen selScr = screens[_state.EasySnapSelectedMonitorIdx];
                            var mCfg = EasySnapService.GetOrCreateMonitorConfig(s, selScr.DeviceName);

                            _renderer.DrawTextStr("Per-monitor layout", new RectangleF(paneX, py, paneW, 18), 10.6f, true, contentTheme.TextPrimary);
                            py += 24.0f;

                            float mx = paneX;
                            for (int m = 0; m < screens.Length; ++m)
                            {
                                string mLabel = $"Monitor {m + 1} ({screens[m].Bounds.Width}×{screens[m].Bounds.Height})";
                                float mw = Math.Min(180.0f, Math.Max(120.0f, mLabel.Length * 6.4f + 20.0f));
                                var mr = new RectangleF(mx, py, mw, 28.0f);
                                bool act = m == _state.EasySnapSelectedMonitorIdx;
                                _renderer.FillRoundedRect(mr, 14.0f, act ? contentTheme.Accent : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawTextStr(mLabel, mr, 9.0f, act, act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                int capM = m;
                                if (ControlVisible(mr))
                                    _renderer.AddHitRegion($"es-mon-{m}", mr, () => { _state.EasySnapSelectedMonitorIdx = capM; EasySnapService.PreviewMonitorLayout(_state, screens[capM]); RenderNow(); });
                                mx += mw + 8.0f;
                                if (mx + 120.0f > paneX + paneW) { mx = paneX; py += 34.0f; }
                            }
                            py += 38.0f;

                            FlatToggleRow(
                                $"Enable snapping on Monitor {_state.EasySnapSelectedMonitorIdx + 1}",
                                "Turn off to disable snap zones on this specific monitor only.",
                                paneX, ref py, paneW, mCfg.Enabled, "es-mon-en", contentTheme, 56.0f, true,
                                () => { mCfg.Enabled = !mCfg.Enabled; NotifyChanged(); });

                            EasySnapLayoutPreset[] presets =
                            {
                                EasySnapLayoutPreset.PriorityGrid, EasySnapLayoutPreset.Columns2,
                                EasySnapLayoutPreset.Columns3, EasySnapLayoutPreset.Grid2x2,
                                EasySnapLayoutPreset.Rows2, EasySnapLayoutPreset.LeftMainRightStack,
                                EasySnapLayoutPreset.RightMainLeftStack, EasySnapLayoutPreset.FocusCenter
                            };
                            float pGap = 8.0f;
                            float pw = (paneW - pGap * 3.0f) / 4.0f;
                            for (int i = 0; i < presets.Length; ++i)
                            {
                                int col = i % 4, row = i / 4;
                                var pr = new RectangleF(paneX + col * (pw + pGap), py + row * 38.0f, pw, 32.0f);
                                bool act = mCfg.Layout == presets[i];
                                _renderer.FillRoundedRect(pr, 10.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 20, 20, 24));
                                _renderer.DrawRoundedRect(pr, 10.0f, act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 44, 44, 48), 1.0f);
                                _renderer.DrawTextStr(EasySnapService.PresetDisplayName(presets[i]), pr, 9.2f, act,
                                    act ? Color.FromArgb(255, 16, 16, 18) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                                EasySnapLayoutPreset capP = presets[i];
                                if (ControlVisible(pr))
                                    _renderer.AddHitRegion($"es-preset-{i}", pr, () =>
                                    {
                                        mCfg.Layout = capP;
                                        NotifyChanged();
                                        EasySnapService.PreviewMonitorLayout(_state, selScr);
                                    });
                            }
                            py += 86.0f;

                            Slider("Zone spacing", $"{mCfg.GapPx} px", paneX, ref py, paneW,
                                mCfg.GapPx / 24.0f, "es-gap", contentTheme,
                                n => { mCfg.GapPx = Math.Clamp((int)MathF.Round(n * 24.0f), 0, 24); NotifyChanged(); });
                        }
                        break;
                    }

                    case SettingsCategory.Lyrics:
                    {
                        RenderLyricsStudioSettingsPage(paneX, ref py, paneW, s, cardBg, hairline, contentTheme);
                        break;
                    }

                    case SettingsCategory.Taskbar:
                    {
                        Section("MENIQ TASKBAR", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "meniq taskbar",
                            "A notch along the bottom of your main screen in place of Windows' taskbar, in the island's look: Start, your pinned and open apps, the song playing and the timer, the tray, quick settings and the clock. Right-click an app to pin it. Windows' taskbar comes back as it was when you turn this off or meniq closes.",
                            paneX, ref py, paneW, s.BottomTaskbarEnabled, "tb-master", contentTheme, 108.0f, true,
                            () =>
                            {
                                s.BottomTaskbarEnabled = !s.BottomTaskbarEnabled;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        bool tbOn = s.BottomTaskbarEnabled;
                        FlatToggleRow(
                            "On every screen",
                            "A taskbar along the bottom of each screen, with Start, your apps, the song, the timer, quick settings and the clock. The tray icons stay on the main screen's.",
                            paneX, ref py, paneW, s.TaskbarMultiMonitor, "tb-every", contentTheme, 74.0f, tbOn,
                            () =>
                            {
                                s.TaskbarMultiMonitor = !s.TaskbarMultiMonitor;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Each screen's own apps",
                            "Each taskbar shows the apps open on its own screen, with your pins on all of them, and an app started from one opens on its screen. Off, every taskbar shows every app, as Windows' does.",
                            paneX, ref py, paneW, s.TaskbarPerScreenApps, "tb-perscreen", contentTheme, 82.0f, tbOn,
                            () =>
                            {
                                s.TaskbarPerScreenApps = !s.TaskbarPerScreenApps;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        float tbPct = Math.Clamp(s.TaskbarSizePercent <= 0.1f ? 100.0f : s.TaskbarSizePercent, 70.0f, 135.0f);
                        Slider("Taskbar size", $"{(int)MathF.Round(tbPct)}%", paneX, ref py, paneW,
                            (tbPct - 70.0f) / 65.0f, "tb-size", contentTheme, n =>
                            {
                                s.TaskbarSizePercent = Math.Clamp(MathF.Round(70.0f + n * 65.0f), 70.0f, 135.0f);
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                AuxiliaryWindows.NotifyTaskbarAutoHideChanged();
                                NotifyChanged();
                            });
                        py += 6.0f;

                        Segmented(
                            "Taskbar style",
                            "Flush glass dock along the bottom edge or detached floating pill",
                            paneX, ref py, paneW,
                            new[] { "Docked Glass", "Floating Pill" },
                            (int)s.TaskbarDockStyle,
                            "tb-dock-style", contentTheme, idx =>
                            {
                                s.TaskbarDockStyle = idx == 1 ? TaskbarDockStyle.FloatingPill : TaskbarDockStyle.DockedGlassBar;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                AuxiliaryWindows.NotifyTaskbarAutoHideChanged();
                                NotifyChanged();
                            });
                        py += 6.0f;

                        float curTbSizePct = Math.Clamp(s.TaskbarSizePercent <= 0.1f ? 100.0f : s.TaskbarSizePercent, 70.0f, 135.0f);
                        int curTbHeightPx = (int)MathF.Round(54.0f * (curTbSizePct / 100.0f) * 1.08f);
                        Slider("Taskbar size", $"{(int)Math.Round(curTbSizePct)}% \u00B7 {curTbHeightPx}px", paneX, ref py, paneW,
                            (curTbSizePct - 70.0f) / 65.0f, "tbsize-tab", contentTheme,
                            n =>
                            {
                                s.TaskbarSizePercent = Math.Clamp(70.0f + n * 65.0f, 70.0f, 135.0f);
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        py += 6.0f;

                        Segmented(
                            "Taskbar auto-hide",
                            "Always On, Smart overlap, or Always Auto-Hide",
                            paneX, ref py, paneW,
                            new[] { "Visible", "Smart", "Auto-Hide" },
                            (int)s.TaskbarAutoHideMode,
                            "tb-autohide-mode", contentTheme, idx =>
                            {
                                s.TaskbarAutoHideMode = (TaskbarAutoHideMode)Math.Clamp(idx, 0, 2);
                                s.TaskbarAutoHideMaximized = s.TaskbarAutoHideMode != TaskbarAutoHideMode.AlwaysVisible;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                AuxiliaryWindows.NotifyTaskbarAutoHideChanged();
                                NotifyChanged();
                            });
                        py += 8.0f;

                        FlatToggleRow(
                            "Compact utility chip",
                            "Show the mini Now Playing art toggle and active Focus timer right inside the taskbar.",
                            paneX, ref py, paneW, s.TaskbarShowUtilitySlot, "tb-util-slot", contentTheme, 64.0f, tbOn,
                            () =>
                            {
                                s.TaskbarShowUtilitySlot = !s.TaskbarShowUtilitySlot;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "meniq themed Start menu",
                            "Open meniq's instant translucent app launcher when clicking Start (Turn off to use Windows' built-in Start).",
                            paneX, ref py, paneW, s.UseMeniqStartMenu, "tb-start-themed", contentTheme, 68.0f, tbOn,
                            () =>
                            {
                                s.UseMeniqStartMenu = !s.UseMeniqStartMenu;
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Window previews",
                            "Rest the pointer on an app to see each of its windows live, with its title. Click one to bring it forward, or close it with its X. Clicking an app with several windows shows them so you can choose. Off, a label names the app and a click goes to its next window.",
                            paneX, ref py, paneW, s.TaskbarLiveHoverPreviews, "tb-previews", contentTheme, 96.0f, tbOn,
                            () =>
                            {
                                s.TaskbarLiveHoverPreviews = !s.TaskbarLiveHoverPreviews;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        FlatToggleRow(
                            "Windows key + number opens the taskbar's apps",
                            "Win+1 to Win+9, and Win+0, bring forward the app at that place on meniq's taskbar.",
                            paneX, ref py, paneW, s.TaskbarWinNumberHotkeys, "tb-winnum", contentTheme, 68.0f, tbOn,
                            () =>
                            {
                                s.TaskbarWinNumberHotkeys = !s.TaskbarWinNumberHotkeys;
                                NotifyChanged();
                            });

                        int trayLimitIdx = s.TaskbarInlineTrayLimit == 0 ? 0 : (s.TaskbarInlineTrayLimit < 0 ? 1 : 2);
                        Segmented(
                            "Taskbar inline tray icons",
                            "Keep mini-tray icons tucked cleanly inside the ^ drawer (None) or show pinned/up to 3 inline",
                            paneX, ref py, paneW,
                            new[] { "None", "Pinned", "Up to 3" },
                            trayLimitIdx,
                            "tb-inline-tray", contentTheme, idx =>
                            {
                                s.TaskbarInlineTrayLimit = idx == 0 ? 0 : (idx == 1 ? -1 : 3);
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        py += 6.0f;

                        Section("BATTERY & CLOCK", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Show battery percentage next to icon",
                            "Display the exact battery charge percentage beside the taskbar battery icon in addition to the detailed hover popover.",
                            paneX, ref py, paneW, s.ShowBatteryPercentOnTaskbar, "tb-batt-pct", contentTheme, 74.0f, true,
                            () =>
                            {
                                s.ShowBatteryPercentOnTaskbar = !s.ShowBatteryPercentOnTaskbar;
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });

                        string[] dateIds = { "short", "compact", "hidden" };
                        string[] dateLabels = { "Full Date", "14 Dec", "Time Only" };
                        int dateIdx = Array.IndexOf(dateIds, (s.TaskbarDateFormat ?? "short").ToLowerInvariant());
                        if (dateIdx < 0) dateIdx = 0;
                        Segmented("Clock date format", "Displayed under time", paneX, ref py, paneW,
                            dateLabels, dateIdx, "tb-datefmt", contentTheme,
                            i =>
                            {
                                s.TaskbarDateFormat = dateIds[i];
                                AuxiliaryWindows.UpdateBottomTaskbar(_state);
                                NotifyChanged();
                            });
                        py += 16.0f;
                        break;
                    }

                    case SettingsCategory.Accessibility:
                    {
                        Section("CONTRAST", paneX, ref py, contentTheme);
                        float textH = CardHeight(ToggleRowH);
                        Card(py, textH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        ToggleRow("Higher contrast", "Stronger borders and adaptive ink (adjust Font size in Appearance)", paneX + 16, ref cy, paneW - 32,
                            s.HigherContrast, "contrast", contentTheme,
                            () => { s.HigherContrast = !s.HigherContrast; NotifyChanged(); });
                        py += textH + 20.0f;

                        Section("ANIMATION ACCESSIBILITY", paneX, ref py, contentTheme);
                        float motionH = CardHeight(ToggleRowH, SliderH);
                        Card(py, motionH, paneX, paneW, cardBg, hairline);
                        cy = py + 14.0f;
                        ToggleRow("Reduce motion", "Snap transitions without spring bounce", paneX + 16, ref cy, paneW - 32,
                            s.ReduceMotion, "reducemotion", contentTheme,
                            () => { s.ReduceMotion = !s.ReduceMotion; NotifyChanged(); });
                        Slider("Notice duration", $"{s.NoticeDurationSec:F1}s", paneX + 16, ref cy, paneW - 32,
                            (s.NoticeDurationSec - 1.0f) / 9.0f, "noticedur", contentTheme,
                            n => { s.NoticeDurationSec = Math.Clamp(1.0f + n * 9.0f, 1.0f, 10.0f); NotifyChanged(); });
                        py += motionH + 20.0f;
                        break;
                    }

                    case SettingsCategory.Panels:
                    {
                        Section("NOTIFICATIONS, VOLUME & CLIPBOARD", paneX, ref py, contentTheme);
                        ToggleCard("Notifications in the island", "New notifications appear in the island and stay in one list", paneX, ref py, paneW,
                            s.NotificationsInIsland, "notifisland", cardBg, hairline, contentTheme,
                            () => { s.NotificationsInIsland = !s.NotificationsInIsland; WindowsNotificationInterceptor.SyncSuppression(s, _state); NotifyChanged(); });
                        ToggleCard("Hide default Windows notification popups", "Route all Windows app alerts to meniq Alerts tab without Windows bottom-right banners", paneX, ref py, paneW,
                            s.SuppressWindowsDefaultToasts, "notifsilent", cardBg, hairline, contentTheme,
                            () => { s.SuppressWindowsDefaultToasts = !s.SuppressWindowsDefaultToasts; WindowsNotificationInterceptor.SyncSuppression(s, _state); NotifyChanged(); });
                        ToggleCard("Clock timestamps in notifications", "Show 14:32 instead of relative time", paneX, ref py, paneW,
                            s.ClockTimestampsInNotifications, "timestamps", cardBg, hairline, contentTheme,
                            () => { s.ClockTimestampsInNotifications = !s.ClockTimestampsInNotifications; NotifyChanged(); });
                        ToggleCard("Volume in the island", "Show volume level in the island popup", paneX, ref py, paneW,
                            s.VolumeInIsland, "volisland", cardBg, hairline, contentTheme,
                            () => { s.VolumeInIsland = !s.VolumeInIsland; NotifyChanged(); });
                        ToggleCard("Clipboard history", "Remember what you copy so you can paste it again locally", paneX, ref py, paneW,
                            s.ClipboardHistoryEnabled, "cliphist", cardBg, hairline, contentTheme,
                            () => { s.ClipboardHistoryEnabled = !s.ClipboardHistoryEnabled; NotifyChanged(); });

                        py += 8.0f;
                        Section("EXCLUDED NOTIFICATION APPS", paneX, ref py, contentTheme);
                        s.ExcludedNotificationApps ??= new List<string>();
                        if (IsRowVisible(py, 44.0f))
                        {
                            _renderer.DrawTextStr("Block notifications from specific apps (e.g. Discord, Chrome, Slack)",
                                new RectangleF(paneX, py + 8, paneW - 120, 20), 9.6f, false, contentTheme.TextMuted);
                            AccentButton("+ Add app", paneX + paneW - 108, py + 2, 108, contentTheme, () =>
                            {
                                string app = TextPromptForm.Ask("Exclude notification app",
                                    "Enter the app name to mute in meniq notifications (e.g. Discord, Slack, Chrome):", "");
                                if (!string.IsNullOrWhiteSpace(app))
                                {
                                    string clean = app.Trim();
                                    if (!s.ExcludedNotificationApps.Exists(x => x.Equals(clean, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        s.ExcludedNotificationApps.Add(clean);
                                        NotifyChanged();
                                    }
                                }
                            });
                        }
                        py += 44.0f;
                        if (s.ExcludedNotificationApps.Count == 0)
                        {
                            if (IsRowVisible(py, 26.0f))
                                _renderer.DrawTextStr("No excluded apps yet — all notifications are shown.", new RectangleF(paneX, py + 2, paneW, 20), 9.4f, false, contentTheme.TextFaint);
                            py += 28.0f;
                        }
                        else
                        {
                            for (int ei = 0; ei < s.ExcludedNotificationApps.Count; ei++)
                            {
                                string exApp = s.ExcludedNotificationApps[ei];
                                if (IsRowVisible(py, 36.0f))
                                {
                                    _renderer.DrawTextStr(exApp, new RectangleF(paneX + 4, py + 6, paneW - 96, 20), 10.6f, true, contentTheme.TextPrimary);
                                    int capEi = ei;
                                    SmallButton("Remove", paneX + paneW - 84, py + 2, 80, contentTheme, () =>
                                    {
                                        if (capEi >= 0 && capEi < s.ExcludedNotificationApps.Count)
                                        {
                                            s.ExcludedNotificationApps.RemoveAt(capEi);
                                            NotifyChanged();
                                        }
                                    });
                                    _renderer.DrawLine(paneX, py + 34, paneX + paneW, py + 34, Color.FromArgb(18, 255, 255, 255), 1.0f);
                                }
                                py += 36.0f;
                            }
                        }
                        break;
                    }

                    case SettingsCategory.Widgets:
                    {
                        RenderWidgetStudioPage(paneX, ref py, paneW, s, contentTheme);
                        break;
                    }

                    case SettingsCategory.Wallpaper:
                    {
                        RenderWallpaperStudioPage(paneX, ref py, paneW, s, contentTheme);
                        break;
                    }

                    case SettingsCategory.Calls:
                    {
                        Section("MICROPHONE", paneX, ref py, contentTheme);
                        ToggleCard("Show active call indicator", "Shows live call timer and mic waveform in the resting top notch", paneX, ref py, paneW,
                            s.ShowActiveCallIndicator, "showactivecall", cardBg, hairline, contentTheme,
                            () =>
                            {
                                s.ShowActiveCallIndicator = !s.ShowActiveCallIndicator;
                                if (!s.ShowActiveCallIndicator)
                                {
                                    lock (_state.SyncRoot)
                                    {
                                        _state.Sensors.MicActive = false;
                                        _state.Sensors.MicAppName = "";
                                        _state.Sensors.MicExe = "";
                                        _state.Sensors.MicPid = 0;
                                        _state.Sensors.MicCallStartMs = 0;
                                    }
                                }
                                IslandMainForm.ActiveInstance?.RequestGlassRefresh();
                                NotifyChanged();
                            });
                        ToggleCard("Global Ctrl+Alt+M mute notice", "Red microphone banner in the top notch", paneX, ref py, paneW,
                            s.ShowGlobalMuteNotice, "micnotice", cardBg, hairline, contentTheme,
                            () => { s.ShowGlobalMuteNotice = !s.ShowGlobalMuteNotice; NotifyChanged(); });
                        ToggleCard("Top voice waveform bar", "Smooth curved voice line along the top of the notch when speaking", paneX, ref py, paneW,
                            s.ShowVoiceWaveBar, "voicewavebar", cardBg, hairline, contentTheme,
                            () => { s.ShowVoiceWaveBar = !s.ShowVoiceWaveBar; NotifyChanged(); });
                        break;
                    }

                    case SettingsCategory.Streaming:
                    {
                        Section("CHAT & CAPTURE", paneX, ref py, contentTheme);
                        ToggleCard("Movable stream chat drawer", "Live Twitch and YouTube chat overlay", paneX, ref py, paneW,
                            s.StreamChatEnabled, "streamchat", cardBg, hairline, contentTheme, () =>
                            {
                                s.StreamChatEnabled = !s.StreamChatEnabled;
                                _state.ChatDrawerVisible = s.StreamChatEnabled;
                                AuxiliaryWindows.UpdateDrawers(_state);
                                ConfigManager.SaveAtomic(_state);
                                NotifyChanged();
                            });
                        ToggleCard("OBS recording pill", "Live recording timer while OBS records", paneX, ref py, paneW,
                            s.ShowObsRecPill, "obspill", cardBg, hairline, contentTheme,
                            () => { s.ShowObsRecPill = !s.ShowObsRecPill; NotifyChanged(); });
                        if (_state.ActiveSettingsCat == SettingsCategory.Island && _islandSubTab == 3)
                        {
                            py += 10.0f;
                            goto case SettingsCategory.Gaming;
                        }
                        break;
                    }

                    case SettingsCategory.Gaming:
                    {
                        Section("FULLSCREEN GAME OVERLAY", paneX, ref py, contentTheme);
                        ToggleCard("Hide notch while gaming", "Automatically hides the notch and stops animation loops during fullscreen/borderless games (restores on Alt+Tab).", paneX, ref py, paneW,
                            s.HideNotchWhileGaming, "hidegaming", cardBg, hairline, contentTheme, () =>
                            {
                                s.HideNotchWhileGaming = !s.HideNotchWhileGaming;
                                WindowsSystemHooks.RequestUiWake();
                                NotifyChanged();
                            });
                        ToggleCard("Hide notch in all fullscreen apps", "Also hides the notch during YouTube fullscreen, VLC, or fullscreen browsers.", paneX, ref py, paneW,
                            s.HideNotchInAllFullscreenApps, "hideallfs", cardBg, hairline, contentTheme, () =>
                            {
                                s.HideNotchInAllFullscreenApps = !s.HideNotchInAllFullscreenApps;
                                WindowsSystemHooks.RequestUiWake();
                                NotifyChanged();
                            });
                        ToggleCard("Enable game overlay", "Off hides meniq completely in fullscreen games", paneX, ref py, paneW,
                            s.GameOverlayMasterEnabled, "overlay", cardBg, hairline, contentTheme, () =>
                            {
                                s.GameOverlayMasterEnabled = !s.GameOverlayMasterEnabled;
                                if (!s.GameOverlayMasterEnabled) s.GameOverlayMode = GameOverlayMode.OffHideCompletely;
                                else if (s.GameOverlayMode == GameOverlayMode.OffHideCompletely) s.GameOverlayMode = GameOverlayMode.SlimStrip;
                                NotifyChanged();
                            });

                        float modeH = CardHeight(SegH, HairH, ToggleRowH);
                        Card(py, modeH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        Segmented("Mode", "Hide, slim telemetry strip, or normal", paneX + 16, ref cy, paneW - 32,
                            new[] { "Off / Hide", "Slim strip", "Normal" }, (int)s.GameOverlayMode, "overlaymode", contentTheme, idx =>
                            {
                                s.GameOverlayMode = (GameOverlayMode)idx;
                                s.GameOverlayMasterEnabled = s.GameOverlayMode != GameOverlayMode.OffHideCompletely;
                                NotifyChanged();
                            });
                        Hairline(paneX + 16, cy, paneW - 32, hairline, contentTheme); cy += HairH;
                        ToggleRow("Strip background", "Disable for lightweight numbers only", paneX + 16, ref cy, paneW - 32,
                            s.GameStripShowBackground, "stripbg", contentTheme,
                            () => { s.GameStripShowBackground = !s.GameStripShowBackground; NotifyChanged(); });
                        py += modeH + 20.0f;
                        break;
                    }

                    case SettingsCategory.AiAgents:
                    {
                        Section("CODING AGENT MONITOR", paneX, ref py, contentTheme);
                        float agentH = CardHeight(26.0f, 50.0f, 42.0f);
                        Card(py, agentH, paneX, paneW, cardBg, hairline);
                        float cy = py + 14.0f;
                        _renderer.DrawTextStr("Claude Code, Codex, Antigravity, Hermes, OpenClaw & Free Buff", new RectangleF(paneX + 16, cy, paneW - 32, 22), 11.5f, true, contentTheme.TextPrimary);
                        cy += 26.0f;
                        _renderer.DrawTextStr("Connected via NotchAI \u00B7 Monitors local CLI agents and the loopback API.\nNotifies you when an agent finishes or needs input.",
                            new RectangleF(paneX + 16, cy, paneW - 32, 42), 10.5f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 50.0f;
                        AccentButton("Simulate AI alert", paneX + 16, cy, 180, contentTheme, () =>
                        {
                            WindowsSystemHooks.UpsertAgentSession(_state, "NotchAI", "Task ready for review", "Needs input", 94, true, true);
                            long nowMs = ConfigManager.GetTickMs();
                            lock (_state.SyncRoot)
                            {
                                _state.ToastPopupType = TopPopupType.AgentNudge;
                                _state.ToastAppName = "NotchAI";
                                _state.ToastTitle = "NotchAI finished";
                                _state.ToastSubtitle = "Task ready for review";
                                _state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                                _state.ToastIsReminder = false;
                                _state.ToastStartMs = nowMs;
                                _state.ToastExpireMs = nowMs + 3800;
                                _state.ToastActive = true;
                                _state.Notifications.Insert(0, new NotificationItem
                                {
                                    Id = nowMs,
                                    AppName = "NotchAI",
                                    Title = "NotchAI finished",
                                    Body = "Task ready for review",
                                    TimeStr = DateTime.Now.ToString(_state.Settings.Use24HourClock ? "HH:mm" : "h:mm tt"),
                                    RelativeStr = "now",
                                    AccentColor = Color.FromArgb(255, 48, 209, 88),
                                    ProcessId = 0,
                                    TargetUrl = ""
                                });
                                if (_state.Notifications.Count > 24) _state.Notifications.RemoveAt(_state.Notifications.Count - 1);
                            }
                            WindowsSystemHooks.RequestUiWake();
                            NotifyChanged();
                        });
                        py += agentH + 16.0f;
                        break;
                    }

                    case SettingsCategory.Tools:
                    {
                        _systemSubTab = DrawStudioSubTabs(
                            new[] { "Phone Link & Tools", "Shortcuts & Alt+Q", "Accessibility", "About & Updates" },
                            _systemSubTab, "ssub", paneX, ref py, paneW, contentTheme);
                        if (_systemSubTab == 1) goto case SettingsCategory.Keys;
                        if (_systemSubTab == 2) goto case SettingsCategory.Accessibility;
                        if (_systemSubTab == 3) goto case SettingsCategory.About;

                        Section("MENIQ LINK (IPHONE, CLIPBOARD & FILES)", paneX, ref py, contentTheme);
                        LocalNetworkServers.DetectPrivateNetworkAndLocalIp(_state);
                        LocalNetworkServers.EnsurePhoneLinkToken(_state);
                        int linkPort = _state.ActiveLinkPort > 0 ? _state.ActiveLinkPort : (s.PcDeckPort > 0 ? s.PcDeckPort : 47821);
                        if (_state.FirewallBlockedPort < 0)
                            MeniqTunnelAndFirewall.CheckFirewallAsync(_state, linkPort);

                        string linkUrl = LocalNetworkServers.BuildPhoneLinkUrl(_state);
                        string activeAdapter = string.IsNullOrEmpty(_state.SelectedAdapterLabel) ? "No LAN/USB adapter" : _state.SelectedAdapterLabel;
                        int wsCount = _state.ConnectedWsClients;
                        string linkStatus = !string.IsNullOrEmpty(_state.TunnelPublicUrl)
                            ? $"HTTPS Tunnel Active · {wsCount} connected"
                            : wsCount > 0
                                ? $"iPhone Connected ({wsCount}) · {activeAdapter}"
                                : $"Waiting for Scan · {activeAdapter}";

                        Card(py, 212.0f, paneX, paneW, cardBg, hairline);
                        _renderer.DrawQrCode(linkUrl, paneX + 16, py + 16, 156, Color.FromArgb(255, 12, 12, 14), Color.FromArgb(255, 240, 239, 236));
                        float mlX = paneX + 188;
                        float mlW = paneW - 204;
                        _renderer.DrawTextStr(linkStatus, new RectangleF(mlX, py + 14, mlW, 18), 9.6f, true, wsCount > 0 || !string.IsNullOrEmpty(_state.TunnelPublicUrl) ? Color.FromArgb(255, 118, 224, 158) : contentTheme.Accent, mono: true);
                        _renderer.DrawTextStr("Scan with iPhone Camera for instant copy-paste & file drop", new RectangleF(mlX, py + 34, mlW, 18), 10.2f, false, contentTheme.TextPrimary);
                        _renderer.DrawTextStr(linkUrl, new RectangleF(mlX, py + 54, mlW, 32), 8.6f, false, contentTheme.TextMuted, mono: true, noWrap: false);
                        _renderer.DrawTextStr($"Drops auto-save to Downloads\\meniq-drop · Shelf sync ON", new RectangleF(mlX, py + 86, mlW, 18), 8.8f, false, contentTheme.TextFaint);

                        float btnW = Math.Min(138.0f, (mlW - 12.0f) * 0.5f);
                        string adapterBtnTxt = _state.NetworkAdapters.Count > 1
                            ? $"Switch Net ({_state.NetworkAdapters.Count})"
                            : "Refresh Net";
                        SmallButton(adapterBtnTxt, mlX, py + 110, btnW, contentTheme, () =>
                        {
                            LocalNetworkServers.CycleSelectedNetworkAdapter(_state);
                            int np = _state.ActiveLinkPort > 0 ? _state.ActiveLinkPort : 47821;
                            MeniqTunnelAndFirewall.CheckFirewallAsync(_state, np, force: true);
                            RenderNow();
                        });
                        string tunnelBtnTxt = s.HostelTunnelEnabled
                            ? (_state.TunnelConnecting ? "Tunneling..." : "Tunnel: ON")
                            : "Hostel HTTPS";
                        SmallButton(tunnelBtnTxt, mlX + btnW + 8, py + 110, btnW, contentTheme, () =>
                        {
                            s.HostelTunnelEnabled = !s.HostelTunnelEnabled;
                            if (s.HostelTunnelEnabled) MeniqTunnelAndFirewall.StartTunnelAsync(_state);
                            else MeniqTunnelAndFirewall.StopTunnel(_state);
                            NotifyChanged();
                            RenderNow();
                        });

                        SmallButton("Copy URL", mlX, py + 146, btnW, contentTheme, () =>
                        {
                            try { Clipboard.SetText(linkUrl); } catch { }
                            lock (_state.SyncRoot)
                            {
                                long nowMs = ConfigManager.GetTickMs();
                                _state.ToastPopupType = TopPopupType.Notice;
                                _state.ToastTitle = "Copied";
                                _state.ToastSubtitle = "meniq Link URL copied";
                                _state.ToastAppName = "meniq Link";
                                _state.ToastAccent = Color.FromArgb(255, 43, 228, 234);
                                _state.ToastIsReminder = false;
                                _state.ToastStartMs = nowMs;
                                _state.ToastExpireMs = nowMs + 2800;
                                _state.ToastActive = true;
                            }
                            WindowsSystemHooks.RequestUiWake();
                            RenderNow();
                        });
                        SmallButton("Reset Token", mlX + btnW + 8, py + 146, btnW, contentTheme, () =>
                        {
                            LocalNetworkServers.RegeneratePhoneLinkToken(_state);
                            NotifyChanged();
                            RenderNow();
                        });
                        py += 220.0f;

                        if (_state.FirewallBlockedPort > 0 && string.IsNullOrEmpty(_state.TunnelPublicUrl))
                        {
                            int blockedPort = _state.FirewallBlockedPort;
                            var fwRect = new RectangleF(paneX, py, paneW, 38.0f);
                            bool fwHov = _renderer.IsHovered(fwRect, _mouseX, _mouseY);
                            _renderer.FillRoundedRect(fwRect, 10.0f, Color.FromArgb(fwHov ? 52 : 34, 245, 178, 66));
                            _renderer.DrawRoundedRect(fwRect, 10.0f, Color.FromArgb(145, 245, 178, 66), 1.0f);
                            _renderer.DrawTextStr($"Windows Firewall is blocking port {blockedPort} — Click to allow meniq Link",
                                new RectangleF(paneX + 14, py, paneW - 28, 38.0f), 9.8f, true, Color.FromArgb(255, 255, 212, 128));
                            if (ControlVisible(fwRect))
                                _renderer.AddHitRegion("fw-allow-link", fwRect, () =>
                                {
                                    MeniqTunnelAndFirewall.RequestAllowFirewallPort(_state, blockedPort);
                                    RenderNow();
                                });
                            py += 46.0f;
                        }

                        Section("PC DECK & PHONE APP", paneX, ref py, contentTheme);
                        string deckDesc = _state.IsNetworkPrivate
                            ? $"Private Wi-Fi \u00B7 {_state.LocalPrivateIp}:{s.PcDeckTlsPort} \u00B7 code {_state.ActivePairingCode}"
                            : "Switch the Windows Wi-Fi profile to Private to enable PC Deck";
                        ToggleCard("PC Deck (local Wi-Fi remote)", deckDesc, paneX, ref py, paneW,
                            s.PcDeckEnabled, "pcdeck", cardBg, hairline, contentTheme, () =>
                            {
                                if (LocalNetworkServers.DetectPrivateNetworkAndLocalIp(_state, force: true))
                                {
                                    s.PcDeckEnabled = !s.PcDeckEnabled;
                                    if (s.PcDeckEnabled) LocalNetworkServers.GenerateTwoMinutePairingCode(_state);
                                    LocalNetworkServers.ApplyDeckEnabled(_state);
                                }
                                NotifyChanged();
                            });

                        if (s.PcDeckEnabled && _state.IsNetworkPrivate)
                        {
                            Card(py, 180.0f, paneX, paneW, cardBg, hairline);
                            string qrPayload = LocalNetworkServers.BuildDeckPairingQrPayload(_state);
                            _renderer.DrawQrCode(qrPayload, paneX + 16, py + 16, 148, Color.FromArgb(255, 12, 12, 14), Color.FromArgb(255, 239, 237, 232));
                            float deckTextX = paneX + 180;
                            float deckTextW = paneW - 196;
                            _renderer.DrawTextStr($"Pairing code \u00B7 2 min", new RectangleF(deckTextX, py + 16, deckTextW, 16), 9.0f, true, contentTheme.TextFaint, mono: true);
                            _renderer.DrawTextStr(_state.ActivePairingCode, new RectangleF(deckTextX, py + 32, deckTextW, 30), 19.0f, true, contentTheme.Accent, mono: true);
                            _renderer.DrawTextStr("Scan with meniq Link on the same Wi-Fi", new RectangleF(deckTextX, py + 64, deckTextW, 18), 10.0f, false, contentTheme.TextMuted);
                            _renderer.DrawTextStr($"TLS pinned \u00B7 {_state.PairedDeckDevices.Count} phone(s)", new RectangleF(deckTextX, py + 82, deckTextW, 18), 9.5f, false, contentTheme.TextFaint);

                            SmallButton("New code", deckTextX, py + 106, 96, contentTheme, () =>
                            {
                                LocalNetworkServers.GenerateTwoMinutePairingCode(_state);
                                RenderNow();
                            });
                            SmallButton("Revoke all", deckTextX + 104, py + 106, 96, contentTheme, () =>
                            {
                                _state.PairedDeckDevices.Clear();
                                RenderNow();
                            });
                            py += 188.0f;
                        }

                        // Stream Deck App (.exe) & Custom PNG Icon Manager (synced live to Android Deck)
                        Section("STREAM DECK KEYS (PHONE APPS)", paneX, ref py, contentTheme);
                        for (int slotIdx = 0; slotIdx < 6; ++slotIdx)
                        {
                            int capSlot = slotIdx;
                            var slot = _state.LauncherSlots[slotIdx];
                            string slotLabel = !string.IsNullOrEmpty(slot.TargetPath) ? slot.Label : $"Slot {slotIdx + 1} (Empty)";
                            string slotSub = !string.IsNullOrEmpty(slot.IconPath)
                                ? $"{Path.GetFileName(slot.TargetPath)} \u00B7 Icon: {Path.GetFileName(slot.IconPath)}"
                                : (!string.IsNullOrEmpty(slot.TargetPath) ? Path.GetFileName(slot.TargetPath) : "Pick an .exe and optional .png icon");

                            _renderer.DrawTextStr(slotLabel, new RectangleF(paneX + 4, py + 4, paneW - 236, 18), 11.0f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr(slotSub, new RectangleF(paneX + 4, py + 22, paneW - 236, 15), 9.0f, false, contentTheme.TextMuted);

                            SmallButton("Pick .exe", paneX + paneW - 224, py + 7, 74, contentTheme, () =>
                            {
                                using var dlg = new OpenFileDialog
                                {
                                    Title = $"Choose app for Deck Slot {capSlot + 1}",
                                    Filter = "Apps (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All files (*.*)|*.*",
                                    CheckFileExists = true
                                };
                                if (dlg.ShowDialog() == DialogResult.OK)
                                {
                                    _state.LauncherSlots[capSlot].TargetPath = dlg.FileName;
                                    _state.LauncherSlots[capSlot].Label = Path.GetFileNameWithoutExtension(dlg.FileName);
                                    ConfigManager.SyncLauncherSlotsToSettings(_state);
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Pick .png", paneX + paneW - 144, py + 7, 74, contentTheme, () =>
                            {
                                using var dlg = new OpenFileDialog
                                {
                                    Title = $"Choose PNG icon for Deck Slot {capSlot + 1}",
                                    Filter = "PNG / Image (*.png;*.jpg;*.ico)|*.png;*.jpg;*.jpeg;*.ico|All files (*.*)|*.*",
                                    CheckFileExists = true
                                };
                                if (dlg.ShowDialog() == DialogResult.OK)
                                {
                                    _state.LauncherSlots[capSlot].IconPath = dlg.FileName;
                                    ConfigManager.SyncLauncherSlotsToSettings(_state);
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Clear", paneX + paneW - 64, py + 7, 60, contentTheme, () =>
                            {
                                _state.LauncherSlots[capSlot].TargetPath = "";
                                _state.LauncherSlots[capSlot].IconPath = "";
                                _state.LauncherSlots[capSlot].Label = "+ Add";
                                ConfigManager.SyncLauncherSlotsToSettings(_state);
                                NotifyChanged();
                            });
                            _renderer.DrawLine(paneX, py + 44, paneX + paneW, py + 44, Color.FromArgb(18, 255, 255, 255), 1.0f);
                            py += 46.0f;
                        }
                        py += 8.0f;

                        Section("RADIAL FILE CONVERTER", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable radial file converter",
                            "Select a file in Windows File Explorer and hold your shortcut to open the GTA-style conversion wheel.",
                            paneX, ref py, paneW, s.RadialConverterEnabled, "radial-conv", contentTheme, 56.0f, true, () =>
                            {
                                s.RadialConverterEnabled = !s.RadialConverterEnabled;
                                NotifyChanged();
                            });
                        string radialKey = string.IsNullOrWhiteSpace(s.HotkeyRadialConverter) ? "Fn" : s.HotkeyRadialConverter;
                        if (IsRowVisible(py, 58.0f))
                        {
                            _renderer.DrawTextStr("Hold shortcut key", new RectangleF(paneX, py + 4, paneW - 220, 20), 11.2f, true, contentTheme.TextPrimary);
                            _renderer.DrawTextStr($"Current: {radialKey} (Fn also accepts Alt+Q on laptops where Fn is hardware-locked)",
                                new RectangleF(paneX, py + 24, paneW - 220, 28), 9.2f, false, contentTheme.TextMuted, noWrap: false);
                            SmallButton("Change key", paneX + paneW - 210, py + 10, 98, contentTheme, () =>
                            {
                                string next = TextPromptForm.Ask("Radial converter shortcut",
                                    "Hold key or shortcut (e.g. Fn, Alt+Q, F8, Ctrl+Alt+C):", radialKey);
                                if (!string.IsNullOrWhiteSpace(next))
                                {
                                    s.HotkeyRadialConverter = next.Trim();
                                    NotifyChanged();
                                }
                            });
                            SmallButton("Test wheel", paneX + paneW - 104, py + 10, 100, contentTheme, () =>
                            {
                                IslandMainForm.ShowRadialConverterDemo();
                            });
                        }
                        py += 60.0f;
                        FlatSliderRow("Image output quality", "Used for JPG, JPEG, and WEBP conversions.",
                            $"{s.FileConversionQuality}%", paneX, ref py, paneW,
                            (Math.Clamp(s.FileConversionQuality, 40, 100) - 40.0f) / 60.0f, "conv-qual", contentTheme,
                            n => { s.FileConversionQuality = Math.Clamp((int)MathF.Round(40 + n * 60), 40, 100); NotifyChanged(); });
                        if (IsRowVisible(py, 44.0f))
                        {
                            string outDir = string.IsNullOrWhiteSpace(s.FileConversionOutputFolder) ? "Same folder as source file" : s.FileConversionOutputFolder;
                            string ffmpegStatus = string.IsNullOrEmpty(FileConversionService.FindFfmpeg()) ? "FFmpeg: not found (video needs winget install Gyan.FFmpeg)" : "FFmpeg: ready for video conversions";
                            _renderer.DrawTextStr("Output: " + outDir, new RectangleF(paneX, py + 2, paneW - 190, 18), 9.4f, false, contentTheme.TextPrimary);
                            _renderer.DrawTextStr(ffmpegStatus, new RectangleF(paneX, py + 21, paneW - 190, 16), 8.6f, false, contentTheme.TextMuted);
                            SmallButton("Folder", paneX + paneW - 178, py + 5, 84, contentTheme, () => FeatureActions.PickConversionOutput(_state));
                            SmallButton("Reset", paneX + paneW - 88, py + 5, 84, contentTheme, () =>
                            {
                                s.FileConversionOutputFolder = "";
                                NotifyChanged();
                            });
                        }
                        py += 48.0f;
                        break;
                    }

                    case SettingsCategory.Keys:
                    {
                        Section("QUICK START (RAYCAST-STYLE LAUNCHER)", paneX, ref py, contentTheme);
                        FlatToggleRow(
                            "Enable Quick Start",
                            "Rust-accelerated instant app launcher, calculator, unit converter, clipboard search, and window commands following your meniq theme. Default shortcut: Alt + Space.",
                            paneX, ref py, paneW, s.QuickStartEnabled, "qs-enable", contentTheme, 74.0f, true,
                            () =>
                            {
                                s.QuickStartEnabled = !s.QuickStartEnabled;
                                NotifyChanged();
                                IslandMainForm.ReRegisterGlobalHotkeys();
                            });

                        Section("GLOBAL SHORTCUTS (CLICK ANY ROW TO EDIT)", paneX, ref py, contentTheme);
                        string[] labels =
                        {
                            "Open / close island",
                            "Play / pause media",
                            "Mute microphone",
                            "Hide / show island",
                            "Screenshot",
                            "Screen color picker",
                            "Quick Start launcher"
                        };
                        float keysH = CardHeight(20.0f, labels.Length * 42.0f + 38.0f);
                        Card(py, keysH, paneX, paneW, cardBg2, hairline);
                        float ky = py + 10.0f;
                        for (int i = 0; i < labels.Length; ++i)
                        {
                            int cap = i;
                            if (i > 0) Hairline(paneX + 16, ky, paneW - 32, hairline, contentTheme);
                            var rowRect = new RectangleF(paneX + 12, ky + 3, paneW - 24, 36);
                            bool rec = _recordingShortcutIdx == i;
                            float hov = GetHover($"hk-{i}", _renderer.IsHovered(rowRect, _mouseX, _mouseY));
                            if (rec || hov > 0.01f)
                                _renderer.FillRoundedRect(rowRect, 8, rec ? Color.FromArgb(46, contentTheme.Accent.R, contentTheme.Accent.G, contentTheme.Accent.B) : Color.FromArgb((int)(16 * hov), 255, 255, 255));
                            _renderer.DrawTextStr(labels[i], new RectangleF(paneX + 20, ky + 9, paneW - 200, 24), 11.5f, false, contentTheme.TextPrimary);
                            string val = rec ? "Press keys\u2026 (Esc cancels)" : GetShortcutValue(i).Replace("+", " + ");
                            var pill = new RectangleF(paneX + paneW - 184, ky + 7, 164, 26);
                            _renderer.FillRoundedRect(pill, 8, Color.FromArgb(24, 255, 255, 255));
                            _renderer.DrawTextStr(val, pill, 10.0f, true, rec ? Color.White : contentTheme.Accent, mono: true, hAlign: StringAlignment.Center);
                            if (ControlVisible(rowRect))
                                _renderer.AddHitRegion($"hk-{i}", rowRect, () => { _recordingShortcutIdx = cap; RequestRender(); });
                            ky += 42.0f;
                        }
                        Hairline(paneX + 16, ky, paneW - 32, hairline, contentTheme);
                        _renderer.DrawTextStr("Quick launcher 1\u20136", new RectangleF(paneX + 20, ky + 8, paneW - 200, 24), 11.5f, false, contentTheme.TextMuted);
                        _renderer.DrawTextStr("Ctrl + Alt + 1..6", new RectangleF(paneX + paneW - 184, ky + 8, 164, 24), 10.0f, true, contentTheme.TextFaint, mono: true, hAlign: StringAlignment.Center);
                        py += keysH + 20.0f;
                        break;
                    }

                    case SettingsCategory.About:
                    {
                        Section($"MENIQ {AutoUpdater.CurrentVersion}", paneX, ref py, contentTheme);
                        float aboutH = CardHeight(26.0f, 56.0f, 42.0f) + 64.0f;
                        Card(py, aboutH, paneX, paneW, cardBg, hairline);
                        float cy = py + 16.0f;
                        BrandLogo.DrawWordmark(_renderer.G, new RectangleF(paneX + 16, cy, 132, 54));
                        cy += 62.0f;
                        _renderer.DrawTextStr("meniq for Windows 10 & 11", new RectangleF(paneX + 16, cy, paneW - 32, 24), 13.0f, true, contentTheme.TextPrimary);
                        cy += 26.0f;
                        _renderer.DrawTextStr("Zero accounts, zero telemetry, zero ads. Inter typeface by Rasmus Andersson (OFL).\nUpdates directly from VanshdeepSi/meniq GitHub Releases.", new RectangleF(paneX + 16, cy, paneW - 32, 44), 10.5f, false, contentTheme.TextMuted, noWrap: false);
                        cy += 56.0f;
                        AccentButton("Save diagnostic report", paneX + 16, cy, 200, contentTheme, () =>
                        {
                            WindowsSystemHooks.SaveDiagnosticReportToDesktop(_state);
                            NotifyChanged();
                        });
                        if (_onOpenOnboarding != null)
                        {
                            SmallButton("Run welcome setup", paneX + 228, cy, 160, contentTheme, () => _onOpenOnboarding());
                        }
                        py += aboutH + 16.0f;

                        Section("UPDATES (GITHUB RELEASES)", paneX, ref py, contentTheme);
                        float updH = 152.0f;
                        Card(py, updH, paneX, paneW, cardBg2, hairline);
                        float uy = py + 12.0f;
                        ToggleRow("Check for updates automatically", "Queries VanshdeepSi/meniq every 6 hours", paneX + 16, ref uy, paneW - 32,
                            s.AutoCheckUpdates, "upd-autocheck", contentTheme, () => { s.AutoCheckUpdates = !s.AutoCheckUpdates; NotifyChanged(); });
                        ToggleRow("Install updates automatically", "Restarts cleanly when a verified release finishes downloading", paneX + 16, ref uy, paneW - 32,
                            s.AutoInstallUpdates, "upd-autoinstall", contentTheme, () => { s.AutoInstallUpdates = !s.AutoInstallUpdates; NotifyChanged(); });
                        uy += 6.0f;
                        string updBtnLabel = AutoUpdater.HasStagedUpdate
                            ? $"Install v{AutoUpdater.AvailableVersion} & Restart"
                            : (AutoUpdater.IsChecking ? "Checking…" : "Check Now");
                        AccentButton(updBtnLabel, paneX + 16, uy, 210, contentTheme, () =>
                        {
                            if (AutoUpdater.HasStagedUpdate)
                                AutoUpdater.ApplyStagedUpdateAndRestart(() => { try { Application.Exit(); } catch { } });
                            else
                                _ = AutoUpdater.CheckAndDownloadAsync(_state, WindowsSystemHooks.RequestUiWake,
                                    () => { try { Application.Exit(); } catch { } },
                                    autoApply: s.AutoInstallUpdates, manualCheck: true);
                        });
                        if (!string.IsNullOrEmpty(AutoUpdater.StatusMessage))
                        {
                            _renderer.DrawTextStr(AutoUpdater.StatusMessage, new RectangleF(paneX + 240, uy + 8, paneW - 256, 20), 10.0f, false, contentTheme.TextMuted);
                        }
                        py += updH + 12.0f;
                        break;
                    }
                }

                float totalContentBottom = py + _scrollShown - fadeOffset;
                _maxScroll = Math.Max(0.0f, totalContentBottom - (viewBottom - 28.0f));
                if (_scrollTarget > _maxScroll) { _scrollTarget = _maxScroll; _scrollSpring.SetTarget(_maxScroll, _state.Settings.ReduceMotion); }
                _renderer.G.Restore(clipState);

                // Slim interactive scrollbar (click track to jump, drag thumb smoothly)
                if (_maxScroll > 1.0f)
                {
                    float trackTop = viewTop + 2.0f;
                    float trackH = viewH - 4.0f;
                    float thumbH = Math.Max(36.0f, trackH * (viewH / (viewH + _maxScroll)));
                    float thumbY = trackTop + (trackH - thumbH) * (_maxScroll <= 0.0f ? 0.0f : Math.Clamp(_scrollShown / _maxScroll, 0.0f, 1.0f));
                    _scrollTrackRect = new RectangleF(LW - 20.0f, trackTop, 18.0f, trackH);
                    _scrollThumbRect = new RectangleF(LW - 14.0f, thumbY, 6.0f, thumbH);
                    bool sbHot = _draggingScrollbar || _scrollTrackRect.Contains(_mouseX, _mouseY);
                    float drawW = sbHot ? 5.0f : 3.0f;
                    float drawX = sbHot ? (LW - 13.0f) : (LW - 12.0f);
                    int sbAlpha = sbHot ? 180 : (int)(90 * Math.Max(_scrollBarFade, 0.35f));
                    _renderer.FillRoundedRect(new RectangleF(drawX, thumbY, drawW, thumbH), drawW * 0.5f,
                        Color.FromArgb(sbAlpha, 255, 255, 255));
                }
                else
                {
                    _scrollTrackRect = RectangleF.Empty;
                    _scrollThumbRect = RectangleF.Empty;
                }

                // Floating language dropdown menu (rendered above clip)
                if (_langDropdownOpen && _state.ActiveSettingsCat == SettingsCategory.General && !_langAnchorRect.IsEmpty)
                {
                    RenderLanguageDropdownPopup(_langAnchorRect);
                }

                _renderer.EndLayeredFrame(Handle, Location, (byte)Math.Clamp((int)MathF.Round(254.0f * _windowReveal), 0, 254));
                double elapsedMs = Stopwatch.GetElapsedTime(frameStartTs).TotalMilliseconds;
                LastMeasuredScrollFrameMs = LastMeasuredScrollFrameMs <= 0.001
                    ? elapsedMs
                    : (LastMeasuredScrollFrameMs * 0.7 + elapsedMs * 0.3);
            }
        }

        private bool _previewResting = false;
        private bool _previewPlaying = true;
        private float _previewProgress = 0.46f;
        private int _previewTrackIdx = 0;
        private static readonly (string Title, string Artist)[] _previewTracks =
        {
            ("Neon Harbor", "Kavi Rao"),
            ("Midnight Glass", "Solara"),
            ("After Rain", "Milo Vance")
        };

        private void RenderAppearancePreview(float x, float w, float y, ThemeSpec theme, AppSettings settings)
        {
            // Clean obsidian smoked-glass preview stage (no baked static wallpaper behind transparent glass).
            var banner = new RectangleF(x, y, w, 144.0f);
            using (var bGrad = new LinearGradientBrush(banner, Color.FromArgb(46, 255, 255, 255), Color.FromArgb(14, 255, 255, 255), 90.0f))
            {
                using var bPath = _renderer.CreateIslandOrNotchPath(banner.X, banner.Y, banner.Width, banner.Height, 14.0f, 0.0f, EdgePlacement.TopCenter);
                _renderer.G.FillPath(bGrad, bPath);
            }
            _renderer.DrawRoundedRect(banner, 14.0f, Color.FromArgb(30, 255, 255, 255), 1.0f);

            // Smooth spring-interpolated geometry between Resting pill and Open island
            float openT = Math.Clamp(_previewOpenAnim, 0.0f, 1.0f);
            float notch = settings.Shape == IslandShape.Notch ? 1.0f : 0.0f;
            float pillW = 148.0f * Math.Clamp(settings.PillSizePercent / 100.0f, 0.8f, 1.25f);
            float pillH = 28.0f;
            float openW = Math.Min(w - 28.0f, 360.0f * Math.Clamp(settings.OpenSizePercent / 100.0f, 0.85f, 1.15f));
            float openH = 104.0f;
            float hudW = pillW + (openW - pillW) * openT;
            float hudH = pillH + (openH - pillH) * openT;
            float hudX = x + (w - hudW) * 0.5f;
            float hudY = y + (settings.Shape == IslandShape.Notch ? 0.0f : 9.0f);
            float rad = settings.Shape == IslandShape.Notch
                ? Math.Min(hudH * 0.5f, (13.0f + 9.0f * openT) * Math.Clamp(settings.CornerRadiusScale, 0.25f, 1.0f))
                : Math.Min(hudH * 0.5f, (hudH * 0.5f * (1.0f - openT) + 22.0f * openT) * Math.Clamp(settings.CornerRadiusScale, 0.25f, 1.0f));

            var hudRect = new RectangleF(hudX, hudY, hudW, hudH);
            float hudHover = GetHover("preview-hud", _renderer.IsHovered(hudRect, _mouseX, _mouseY));

            // Desktop icon silhouettes visible when resting
            if (openT < 0.75f)
            {
                int iconA = (int)((1.0f - openT) * 190);
                _renderer.FillRoundedRect(new RectangleF(x + 14, y + 20, 22, 22), 5.0f, Color.FromArgb(iconA / 2, 160, 175, 210));
                _renderer.FillRoundedRect(new RectangleF(x + 12, y + 46, 26, 3.0f), 1.5f, Color.FromArgb(iconA / 2, 220, 225, 240));
                _renderer.FillRoundedRect(new RectangleF(x + 48, y + 20, 22, 22), 5.0f, Color.FromArgb(iconA, 215, 168, 72));
                _renderer.FillRoundedRect(new RectangleF(x + 46, y + 46, 26, 3.0f), 1.5f, Color.FromArgb(iconA / 2, 220, 225, 240));
            }

            // Real-time themed & glass-blur-reactive island surface
            using GraphicsPath path = _renderer.CreateIslandOrNotchPath(hudX, hudY, hudW, hudH, rad, notch, EdgePlacement.TopCenter);
            int glassAlpha = theme.IsGlass
                ? Math.Clamp((int)(130 + (settings.GlassBlurRadius / 40.0f) * 85), 110, 225)
                : theme.Fill.A;
            Color fillCol = theme.IsGlass
                ? Color.FromArgb(glassAlpha, theme.Fill.R, theme.Fill.G, theme.Fill.B)
                : theme.Fill;
            using (var fill = new SolidBrush(fillCol)) _renderer.G.FillPath(fill, path);

            // Subtle specular glass sheen reflecting live blur/hover
            if (theme.IsGlass || settings.Theme == SurfaceTheme.Acrylic)
            {
                var sheenState = _renderer.G.Save();
                _renderer.G.SetClip(path, CombineMode.Intersect);
                using var sheen = new LinearGradientBrush(
                    new RectangleF(hudX, hudY, hudW, Math.Max(4f, hudH * 0.5f)),
                    Color.FromArgb(Math.Clamp((int)(28 + 18 * hudHover), 0, 255), 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255), 90.0f);
                _renderer.G.FillRectangle(sheen, hudX, hudY, hudW, hudH * 0.5f);
                _renderer.G.Restore(sheenState);
            }
            using (var edge = new Pen(Mix(theme.Edge, theme.Accent, hudHover * 0.35f), 1.1f)) _renderer.G.DrawPath(edge, path);

            Color activeAccent = settings.AccentColorArgb != 0 ? Color.FromArgb(settings.AccentColorArgb) : theme.Accent;
            bool isPlayingNow = _state.Media.HasSession ? _state.Media.IsPlaying : _previewPlaying;

            if (openT < 0.45f)
            {
                // Resting pill face — clicking opens the preview smoothly!
                _renderer.FillRoundedRect(new RectangleF(hudX + 10, hudY + 6, 16, 16), 4.0f, Color.FromArgb(255, 232, 92, 96));
                for (int b = 0; b < 4; ++b)
                {
                    float bh = isPlayingNow ? (4.0f + 6.0f * MathF.Abs(MathF.Sin(_previewTimeSec * 4.4f + b * 1.1f))) : 4.0f;
                    _renderer.FillRoundedRect(new RectangleF(hudX + hudW - 28 + b * 4.5f, hudY + hudH * 0.5f - bh * 0.5f, 3.0f, bh), 1.0f, activeAccent);
                }
                _renderer.AddHitRegion("preview-pill-click", hudRect, () => { _previewResting = false; RequestRender(); });
            }
            else
            {
                // Expanded interactive island card
                string[] icons = { "music", "globe", "bell", "message-circle", "folder", "clipboard", "layout-grid", "sliders-horizontal", "headphones", "settings" };
                float iconY = hudY + 14.0f;
                float iconLeft = hudX + 24.0f;
                float iconRight = hudX + hudW - 40.0f;
                float gap = (iconRight - iconLeft) / (icons.Length - 1);
                for (int i = 0; i < icons.Length; ++i)
                {
                    Color iconColor = i == 0 ? theme.TextPrimary : theme.TextFaint;
                    _renderer.DrawLucideIcon(icons[i], iconLeft + i * gap, iconY, 11.0f, iconColor, 1.4f);
                }
                _renderer.FillRoundedRect(new RectangleF(iconLeft - 2.0f, hudY + 24.0f, 4.0f, 2.5f), 1.2f, activeAccent);

                var art = new RectangleF(hudX + 18.0f, hudY + 34.0f, 46.0f, 46.0f);
                if (_state.Media.HasSession && _state.Media.AlbumArt is Bitmap albumArt)
                {
                    try { _renderer.G.DrawImage(albumArt, art); }
                    catch { _renderer.FillRoundedRect(art, 8.0f, Color.FromArgb(255, 75, 73, 102)); }
                }
                else
                {
                    using (var artGrad = new LinearGradientBrush(art, Color.FromArgb(255, 255, 106, 61), Color.FromArgb(255, 58, 15, 92), 90.0f))
                        _renderer.G.FillRectangle(artGrad, art);
                    _renderer.FillCircle(art.X + 23.0f, art.Y + 21.0f, 10.5f, Color.FromArgb(255, 255, 209, 102));
                    _renderer.FillRoundedRect(new RectangleF(art.X + 8, art.Y + 30, 30, 3), 1.5f, Color.FromArgb(255, 58, 15, 92));
                    _renderer.FillRoundedRect(new RectangleF(art.X + 11, art.Y + 36, 24, 2), 1.0f, Color.FromArgb(255, 58, 15, 92));
                }

                string title = _state.Media.HasSession && !string.IsNullOrWhiteSpace(_state.Media.Title)
                    ? _state.Media.Title : _previewTracks[_previewTrackIdx].Title;
                string artist = _state.Media.HasSession && !string.IsNullOrWhiteSpace(_state.Media.Artist)
                    ? _state.Media.Artist : _previewTracks[_previewTrackIdx].Artist;
                _renderer.DrawTextStr(title, new RectangleF(hudX + 74, hudY + 38, Math.Max(80, hudW * 0.42f), 20), 13.0f, true, theme.TextPrimary);
                _renderer.DrawTextStr(artist, new RectangleF(hudX + 74, hudY + 58, Math.Max(80, hudW * 0.42f), 17), 10.8f, false, Color.FromArgb(255, 240, 156, 174));

                float controlsX = hudX + hudW - 90.0f;
                float controlsY = hudY + 56.0f;
                var prevR = new RectangleF(controlsX - 11, controlsY - 11, 22, 22);
                var playR = new RectangleF(controlsX + 15, controlsY - 13, 26, 26);
                var nextR = new RectangleF(controlsX + 43, controlsY - 11, 22, 22);
                float pHov = GetHover("preview-play", _renderer.IsHovered(playR, _mouseX, _mouseY));
                if (pHov > 0.02f) _renderer.FillRoundedRect(playR, 8.0f, Color.FromArgb((int)(36 * pHov), 255, 255, 255));
                _renderer.DrawLucideIcon("skip-back", controlsX, controlsY, 13.5f, theme.TextMuted, 1.7f);
                _renderer.DrawLucideIcon(isPlayingNow ? "pause" : "play", controlsX + 28, controlsY, 18.0f, theme.TextPrimary, 1.9f);
                _renderer.DrawLucideIcon("skip-forward", controlsX + 54, controlsY, 13.5f, theme.TextMuted, 1.7f);
                _renderer.AddHitRegion("preview-media-previous", prevR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaPreviousTrack(_state);
                    else { _previewTrackIdx = (_previewTrackIdx + _previewTracks.Length - 1) % _previewTracks.Length; _previewProgress = 0.12f; RequestRender(); }
                });
                _renderer.AddHitRegion("preview-media-toggle", playR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaTogglePlayPause(_state);
                    else { _previewPlaying = !_previewPlaying; RequestRender(); }
                });
                _renderer.AddHitRegion("preview-media-next", nextR, () =>
                {
                    if (_state.Media.HasSession) WindowsSystemHooks.MediaNextTrack(_state);
                    else { _previewTrackIdx = (_previewTrackIdx + 1) % _previewTracks.Length; _previewProgress = 0.08f; RequestRender(); }
                });

                float progressX = hudX + 18.0f;
                float progressY = hudY + 90.0f;
                float progressW = hudW - 36.0f;
                _renderer.FillRoundedRect(new RectangleF(progressX, progressY, progressW, 3.0f), 1.5f, Color.FromArgb(48, 255, 255, 255));
                float progress = _state.Media.HasSession && _state.Media.DurationSec > 0.0
                    ? (float)Math.Clamp(_state.Media.PositionSec / _state.Media.DurationSec, 0.0, 1.0)
                    : _previewProgress;
                float fillW = Math.Clamp(progressW * progress, 4.0f, progressW);
                Color barCol = settings.AccentColorArgb != 0 ? activeAccent : Color.FromArgb(255, 255, 118, 128);
                if (settings.ProgressBar == OpenPixel.Core.ProgressBarStyle.Simple)
                {
                    _renderer.FillRoundedRect(new RectangleF(progressX, progressY, fillW, 3.0f), 1.5f, barCol);
                }
                else
                {
                    for (int i = 0; i < 22; ++i)
                    {
                        float px = progressX + fillW * i / 22.0f;
                        float py = progressY + 1.5f + (isPlayingNow ? MathF.Sin(_previewTimeSec * 3.8f + i * 0.72f) * 1.6f : 0.0f);
                        if (px <= progressX + fillW) _renderer.FillCircle(px, py, 1.6f, barCol);
                    }
                }
                _renderer.FillCircle(progressX + fillW, progressY + 1.5f, 3.5f, Color.White);
                _renderer.AddHitRegion("preview-media-seek", new RectangleF(progressX, progressY - 8.0f, progressW, 19.0f), null, norm =>
                {
                    if (_state.Media.HasSession && _state.Media.DurationSec > 0.1)
                        WindowsSystemHooks.SeekMediaPosition(_state, norm * _state.Media.DurationSec);
                    else
                    {
                        _previewProgress = Math.Clamp(norm, 0.0f, 1.0f);
                        RequestRender();
                    }
                });
            }

            _renderer.DrawTextStr("Interactive preview", new RectangleF(x + 12, y + 118, w - 134, 20), 9.6f, false, Color.FromArgb(215, 239, 237, 232));
            var pillBg = new RectangleF(x + w - 114, y + 115, 104, 23);
            _renderer.FillRoundedRect(pillBg, 11.5f, Color.FromArgb(190, 11, 11, 12));
            var restBtn = new RectangleF(pillBg.X + 2, pillBg.Y + 2, 50, 19);
            var openBtn = new RectangleF(pillBg.X + 52, pillBg.Y + 2, 50, 19);
            float slideX = restBtn.X + (openBtn.X - restBtn.X) * openT;
            _renderer.FillRoundedRect(new RectangleF(slideX, restBtn.Y, restBtn.Width, restBtn.Height), 9.5f, Color.White);

            _renderer.DrawTextStr("Resting", restBtn, 9.5f, _previewResting, _previewResting ? Color.FromArgb(255, 11, 11, 12) : Color.FromArgb(205, 239, 237, 232), hAlign: StringAlignment.Center);
            _renderer.DrawTextStr("Open", openBtn, 9.5f, !_previewResting, !_previewResting ? Color.FromArgb(255, 11, 11, 12) : Color.FromArgb(205, 239, 237, 232), hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("appearance-preview-resting", restBtn, () => { _previewResting = true; RequestRender(); });
            _renderer.AddHitRegion("appearance-preview-open", openBtn, () => { _previewResting = false; RequestRender(); });
        }

        private void AccentPalette(float x, ref float y, float w, ThemeSpec theme, int selectedArgb, Action<int> onSelect)
        {
            _renderer.DrawTextStr("Accent", new RectangleF(x, y + 2, 160, 20), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr("Highlight color across the island", new RectangleF(x, y + 20, 180, 14), 9.0f, false, theme.TextFaint);

            float left = x + 190.0f;
            var themeChip = new RectangleF(left, y + 4, 38, 24);
            bool themeSelected = selectedArgb == 0;
            _renderer.FillRoundedRect(themeChip, 12.0f, themeSelected ? theme.TextPrimary : Color.FromArgb(18, 255, 255, 255));
            _renderer.DrawTextStr("Theme", themeChip, 8.3f, true,
                themeSelected ? ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary) : theme.TextMuted,
                hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("accent-theme", themeChip, () => onSelect(0));

            for (int i = 0; i < AccentChoices.Length; ++i)
            {
                float cx = left + 54.0f + i * 27.0f;
                var swatch = new RectangleF(cx, y + 5.0f, 20.0f, 20.0f);
                bool selected = selectedArgb == AccentChoices[i].ToArgb();
                if (selected) _renderer.DrawCircle(swatch.X + 10.0f, swatch.Y + 10.0f, 9.0f, theme.TextPrimary, 1.4f);
                _renderer.FillCircle(swatch.X + 10.0f, swatch.Y + 10.0f, selected ? 6.6f : 7.5f, AccentChoices[i]);
                int color = AccentChoices[i].ToArgb();
                _renderer.AddHitRegion($"accent-color-{i}", swatch, () => onSelect(color));
            }
            y += SegH;
        }

        private float _viewTop = 0.0f;
        private float _viewBottom = 0.0f;

        private bool ControlVisible(RectangleF r) => r.Bottom >= _viewTop - 2.0f && r.Top <= _viewBottom + 2.0f;

        private static float CardHeight(params float[] rows)
        {
            float h = 28.0f;
            foreach (float row in rows) h += row;
            return h;
        }

        private static string SubtitleFor(SettingsCategory cat) => cat switch
        {
            SettingsCategory.General => "Startup, performance and input",
            SettingsCategory.Accessibility => "Readability, contrast and reduced motion",
            SettingsCategory.Appearance => "Shape, size, themes and live preview",
            SettingsCategory.Island => "Placement, hover behaviour and privacy",
            SettingsCategory.Panels => "Tab behaviour and notification detail",
            SettingsCategory.Widgets => "Desktop widgets and clock format",
            SettingsCategory.Lyrics => "Apple Liquid Glass presets, TTML syllable sync, fonts and SkSL shaders",
            SettingsCategory.Calls => "Microphone notices",
            SettingsCategory.Streaming => "Chat overlay and capture status",
            SettingsCategory.Gaming => "Fullscreen game overlay",
            SettingsCategory.AiAgents => "Local coding agent awareness",
            SettingsCategory.Tools => "PC Deck, taskbar and wallpapers",
            SettingsCategory.Keys => "Keyboard shortcuts",
            SettingsCategory.About => "Version and support",
            _ => ""
        };

        // --------------------------------------------------------------------
        // Controls
        // --------------------------------------------------------------------
        private bool IsRowVisible(float top, float height)
            => top + height >= _viewTop - 6.0f && top <= _viewBottom + 6.0f;

        private void Section(string title, float x, ref float y, ThemeSpec theme)
        {
            if (IsRowVisible(y, 28.0f))
            {
                _renderer.DrawTextStr(title, new RectangleF(x, y, 360, 14), 8.2f, false, Color.FromArgb(255, 118, 118, 124), mono: true);
                _renderer.DrawLine(x, y + 18.0f, x + (LogicalWidth - ContentLeft - 32.0f), y + 18.0f, Color.FromArgb(255, 30, 30, 32), 1.0f);
            }
            y += 28.0f;
        }

        private void FlatToggleRow(
            string title, string sub, float x, ref float y, float w,
            bool value, string key, ThemeSpec theme, float rowH, bool enabled, Action onToggle)
        {
            float scaledRowH = rowH * (1.0f + (UiScale - 1.0f) * 0.72f);
            if (!IsRowVisible(y, scaledRowH + 8.0f))
            {
                y += scaledRowH + 8.0f;
                return;
            }
            var row = new RectangleF(x, y, w, scaledRowH);
            float hover = enabled ? GetHover($"ftog-{key}", _renderer.IsHovered(row, _mouseX, _mouseY)) : 0.0f;
            if (!enabled)
            {
                _renderer.FillRoundedRect(new RectangleF(x, y + 2, w, scaledRowH - 10), 6, Color.FromArgb(255, 19, 19, 21));
            }
            Color titleCol = enabled ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 128, 128, 134);
            Color subCol = enabled ? Color.FromArgb(255, 152, 152, 158) : Color.FromArgb(255, 92, 92, 98);

            bool hasSub = !string.IsNullOrWhiteSpace(sub);
            float textW = w - 74.0f;
            float titleH = Math.Max(20.0f, 19.0f * UiScale);
            float titleY = hasSub ? y + 6 : y + (scaledRowH - titleH) * 0.5f;
            float subTop = y + 6.0f + titleH + 2.0f;
            _renderer.DrawTextStr(title, new RectangleF(x + (enabled ? 0 : 8), titleY, textW, titleH), 11.2f, true, titleCol);
            if (hasSub)
                _renderer.DrawTextStr(sub, new RectangleF(x + (enabled ? 0 : 8), subTop, textW, Math.Max(22.0f, scaledRowH - (subTop - y) - 6.0f)), 9.5f, false, subCol, noWrap: false);

            const float swW = 46.0f;
            const float swH = 26.0f;
            float swX = x + w - swW - (enabled ? 0 : 6);
            float swY = hasSub ? y + Math.Min(20.0f, (scaledRowH - swH) * 0.42f) : y + (scaledRowH - swH) * 0.5f;
            DrawSwitch(swX, swY, swW, swH, GetToggle(key, value), hover, theme, enabled);

            if (enabled && ControlVisible(row))
            {
                _renderer.AddHitRegion($"ftog-{key}", row, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                });
            }

            y += scaledRowH;
            _renderer.DrawLine(x, y, x + w, y, Color.FromArgb(255, 30, 30, 32), 1.0f);
            y += 8.0f;
        }

        private void FlatSliderRow(
            string title, string sub, string valueText, float x, ref float y, float w,
            float norm01, string key, ThemeSpec theme, Action<float> onSlide)
        {
            bool hasSub = !string.IsNullOrEmpty(sub);
            float rowH = (hasSub ? 66.0f : 44.0f) * (1.0f + (UiScale - 1.0f) * 0.6f);
            if (!IsRowVisible(y, rowH + 8.0f))
            {
                y += rowH + 8.0f;
                return;
            }
            float leftW = hasSub ? w * 0.48f : Math.Min(210.0f, 150.0f * UiScale);
            float titleH = Math.Max(20.0f, 19.0f * UiScale);

            _renderer.DrawTextStr(title, new RectangleF(x, y + (hasSub ? 6 : (rowH - titleH) * 0.5f), leftW, titleH), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
            if (hasSub)
            {
                float subTop = y + 6.0f + titleH + 2.0f;
                _renderer.DrawTextStr(sub, new RectangleF(x, subTop, leftW, Math.Max(24.0f, rowH - (subTop - y) - 4.0f)), 9.4f, false, Color.FromArgb(255, 152, 152, 158), noWrap: false);
            }

            float valW = (valueText?.Length ?? 0) > 6 ? Math.Max(92.0f, 84.0f * UiScale) : Math.Max(58.0f, 54.0f * UiScale);
            float trackX = x + leftW + 18.0f;
            float trackW = Math.Max(80.0f, w - leftW - valW - 28.0f);
            float trackY = y + rowH * 0.45f;

            string fullKey = $"fsld-{key}";
            bool isActivelyDragged = _isDraggingSettingSlider && string.Equals(_renderer.ActiveDragId, fullKey, StringComparison.Ordinal);
            var hitArea = new RectangleF(trackX - 8, trackY - 14, trackW + 16, 30);
            float hover = GetHover(fullKey, isActivelyDragged || _renderer.IsHovered(hitArea, _mouseX, _mouseY));

            float fillTarget = Math.Clamp(norm01, 0.0f, 1.0f);
            _sliderTarget[fullKey] = fillTarget;
            if (isActivelyDragged || _state.Settings.ReduceMotion || !_sliderVis.ContainsKey(fullKey))
                _sliderVis[fullKey] = fillTarget;
            float fill = Math.Clamp(_sliderVis[fullKey], 0.0f, 1.0f);

            var track = new RectangleF(trackX, trackY, trackW, 4.5f);
            _renderer.FillRoundedRect(track, 2.25f, Color.FromArgb(255, 44, 44, 48));
            if (fill > 0.001f)
            {
                _renderer.FillRoundedRect(new RectangleF(track.X, track.Y, Math.Max(4.0f, track.Width * fill), 4.5f), 2.25f, Color.FromArgb(255, 240, 240, 245));
            }

            float thumbCx = track.X + track.Width * fill;
            float thumbCy = track.Y + 2.25f;
            float pillW = 14.0f + 10.0f * hover;
            float pillH = 14.0f + 3.0f * hover;
            var thumbRect = new RectangleF(thumbCx - pillW * 0.5f, thumbCy - pillH * 0.5f, pillW, pillH);
            if (hover > 0.02f)
            {
                var haloRect = new RectangleF(thumbRect.X - 3.5f, thumbRect.Y - 3.5f, thumbRect.Width + 7.0f, thumbRect.Height + 7.0f);
                _renderer.DrawRoundedRect(haloRect, haloRect.Height * 0.5f, Color.FromArgb((int)(130 * hover), 255, 255, 255), 1.4f);
            }
            _renderer.FillRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb((int)(255 - 110 * hover), 255, 255, 255));
            if (hover > 0.02f)
            {
                _renderer.DrawRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb((int)(170 * hover), 185, 232, 255), 1.1f);
            }

            float valH = Math.Max(20.0f, 18.0f * UiScale);
            _renderer.DrawTextStr(valueText, new RectangleF(x + w - valW, trackY - valH * 0.42f, valW, valH), 10.0f, false, Color.FromArgb(255, 205, 205, 210), mono: true, hAlign: StringAlignment.Far);

            if (ControlVisible(hitArea)) _renderer.AddHitRegion(fullKey, hitArea, null, onSlide, verticalDrag: false, dragBounds: track);

            y += rowH;
            _renderer.DrawLine(x, y, x + w, y, Color.FromArgb(255, 30, 30, 32), 1.0f);
            y += 8.0f;
        }

        private void RenderDayClockColorWheelRow(float x, ref float y, float w, AppSettings s, ThemeSpec theme)
        {
            if (_wheelSyncArgb != s.DayClockAccentColorArgb)
            {
                Color c = Color.FromArgb(s.DayClockAccentColorArgb);
                RgbToHsv(c, out _wheelHue, out _wheelSat, out _wheelVal);
                _wheelSyncArgb = s.DayClockAccentColorArgb;
            }

            float wheelSize = 148.0f;
            float wheelX = x + w - wheelSize - 8.0f;
            float wheelY = y + 8.0f;
            _wheelRect = new RectangleF(wheelX, wheelY, wheelSize, wheelSize);

            float leftW = Math.Max(140.0f, wheelX - x - 24.0f);
            _renderer.DrawTextStr("Widget color", new RectangleF(x, wheelY + 46.0f, leftW, 20), 11.2f, true, Color.FromArgb(255, 245, 245, 247));
            _renderer.DrawTextStr("Applies to all widgets", new RectangleF(x, wheelY + 66.0f, leftW, 16), 8.6f, false, Color.FromArgb(255, 142, 142, 148));
            _renderer.DrawTextStr(
                "Pick anywhere on the wheel. The middle is white; the bar under it goes from black to full brightness.",
                new RectangleF(x, wheelY + 74.0f, leftW, 50), 9.5f, false, Color.FromArgb(255, 152, 152, 158), noWrap: false);

            EnsureWheelBitmap();
            if (_wheelBitmap != null)
            {
                _renderer.G.DrawImage(_wheelBitmap, _wheelRect);
            }
            _renderer.DrawRoundedRect(_wheelRect, wheelSize * 0.5f, Color.FromArgb(60, 255, 255, 255), 1.0f);

            // Draggable double-ring selector reticle
            float rad = _wheelSat * (wheelSize * 0.5f - 2.0f);
            float angleRad = _wheelHue * MathF.PI / 180.0f;
            float selX = _wheelRect.X + wheelSize * 0.5f + MathF.Cos(angleRad) * rad;
            float selY = _wheelRect.Y + wheelSize * 0.5f + MathF.Sin(angleRad) * rad;
            using (var darkPen = new Pen(Color.FromArgb(180, 0, 0, 0), 2.5f))
                _renderer.G.DrawEllipse(darkPen, selX - 6.5f, selY - 6.5f, 13.0f, 13.0f);
            using (var whitePen = new Pen(Color.White, 1.8f))
                _renderer.G.DrawEllipse(whitePen, selX - 6.5f, selY - 6.5f, 13.0f, 13.0f);

            // Brightness gradient bar below wheel
            float barY = _wheelRect.Bottom + 14.0f;
            _valBarRect = new RectangleF(wheelX, barY, wheelSize, 12.0f);
            Color fullBright = HsvToRgb(_wheelHue, _wheelSat, 1.0f);
            using (var path = CreateRoundedPath(_valBarRect, 6.0f))
            using (var brush = new LinearGradientBrush(_valBarRect, Color.Black, fullBright, LinearGradientMode.Horizontal))
            {
                _renderer.G.FillPath(brush, path);
            }
            _renderer.DrawRoundedRect(_valBarRect, 6.0f, Color.FromArgb(255, 52, 52, 58), 1.0f);

            float thumbX = _valBarRect.X + Math.Clamp(_wheelVal, 0.0f, 1.0f) * _valBarRect.Width;
            float thumbY = _valBarRect.Y + _valBarRect.Height * 0.5f;
            _renderer.FillCircle(thumbX, thumbY, 7.0f, Color.FromArgb(255, 18, 18, 20));
            using (var whitePen = new Pen(Color.White, 2.0f))
                _renderer.G.DrawEllipse(whitePen, thumbX - 6.5f, thumbY - 6.5f, 13.0f, 13.0f);

            // Live hex readout underneath
            Color cur = Color.FromArgb(s.DayClockAccentColorArgb);
            string hex = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";
            _renderer.DrawTextStr(hex, new RectangleF(wheelX, _valBarRect.Bottom + 8.0f, wheelSize, 18), 9.6f, false, Color.FromArgb(255, 220, 220, 226), mono: true, hAlign: StringAlignment.Center);

            y = _valBarRect.Bottom + 36.0f;
        }

        private void RenderIslandWidgetCardsGrid(float x, ref float y, float w, AppSettings s, ThemeSpec theme)
        {
            s.IslandWidgets ??= new List<string> { "calendar", "focus", "weather", "stats" };
            (string Id, string Title, string Desc, WidgetType? DesktopType)[] cards =
            {
                ("dayclock",     "Custom date",    "Spaced weekday, date and time on desktop or island.", WidgetType.DayClock),
                ("minimalclock", "Minimal clock",  "Pure frameless floating clock on your wallpaper — zero buttons or box.", WidgetType.MinimalClock),
                ("vinylplayer",  "Vinyl player",   "Spinning vinyl disc with album label and glass playback controls.", WidgetType.VinylPlayer),
                ("albumcard",    "Album cover",    "Square full-bleed album artwork card with bottom playback scrim.", WidgetType.AlbumCard),
                ("lyricscard",   "Live lyrics",    "Translucent floating synced lyrics card with track header & progress bar.", WidgetType.LyricsCard),
                ("nowplaying",   "Now Playing",    "Album art, song name, artist and play/pause matching your theme or song gradient.", WidgetType.NowPlaying),
                ("analogclock", "Analog clock",  "Smooth sweeping analog clock with live moving hands.", WidgetType.AnalogClock),
                ("flipclock",   "Flip clock",    "Retro split-flap digital clock cards with live seconds.", WidgetType.FlipClock),
                ("netspeed",    "Net speed",     "Live download and upload bandwidth with sparkline.", WidgetType.NetSpeed),
                ("countdown",   "Countdown",     "Live countdown to your next reminder or milestone.", WidgetType.Countdown),
                ("quote",       "Daily quote",   "Minimal aesthetic quote card — click to cycle.", WidgetType.DailyQuote),
                ("friends",     "Online friends","Live online friends across Discord, Xbox, and Steam.", WidgetType.OnlineFriends),
                ("calendar",   "Today",        "The date and current week.",                       WidgetType.Calendar),
                ("focus",      "Focus timer",  "A Pomodoro timer you start on the island.",        WidgetType.FocusTimer),
                ("weather",    "Weather",      "Now, and today's high and low.",                   WidgetType.MinimalWeather),
                ("stats",      "System stats", "CPU, GPU and memory as they move.",                WidgetType.PcStats),
                ("clock",      "Clock",        "Your time, and the time in a city you pick.",      WidgetType.WorldClock),
                ("todo",       "To do",        "A short list you tick off.",                       WidgetType.TodoList),
                ("photos",     "Photos",       "Your pictures, a new one every half minute.",      WidgetType.Photos),
                ("batteries",  "Batteries",    "This PC, headphones, mouse and more.",             WidgetType.Batteries)
            };

            const float gap = 12.0f;
            float cardW = (w - gap) * 0.5f;
            float cardH = 166.0f + (UiScale - 1.0f) * 64.0f;

            for (int i = 0; i < cards.Length; ++i)
            {
                int col = i % 2;
                int row = i / 2;
                float cx = x + col * (cardW + gap);
                float cy = y + row * (cardH + gap);
                var rect = new RectangleF(cx, cy, cardW, cardH);

                var c = cards[i];
                int orderIdx = s.IslandWidgets.IndexOf(c.Id);
                bool selected = orderIdx >= 0;
                float hov = GetHover($"wcard-{c.Id}", _renderer.IsHovered(rect, _mouseX, _mouseY));

                _renderer.FillRoundedRect(rect, 12, Color.FromArgb(255, 14, 14, 16));
                Color borderCol = selected
                    ? Color.FromArgb(255, 237, 237, 237)
                    : Mix(Color.FromArgb(255, 36, 36, 40), Color.FromArgb(255, 86, 86, 94), hov);
                _renderer.DrawRoundedRect(rect, 12, borderCol, selected ? 1.5f : 1.0f);

                // Inner widget preview surface
                var inner = new RectangleF(rect.X + 12, rect.Y + 10, rect.Width - 24, 104);
                _renderer.FillRoundedRect(inner, 10, Color.FromArgb(255, 24, 24, 27));
                _renderer.DrawRoundedRect(inner, 10, Color.FromArgb(255, 42, 42, 46), 1.0f);

                // Custom date already shows its real design. The other cards draw the
                // actual pinned desktop-widget layout instead of the island mini tile.
                string fallbackId = c.Id == "clock" ? "worldclock" : c.Id;
                bool desktopDrawn = c.DesktopType is { } desktopType && c.Id != "dayclock" &&
                                    DrawDesktopWidgetPreview(desktopType, inner);
                if (!desktopDrawn)
                {
                    // Clear a partial desktop card before falling back to the live tile.
                    _renderer.FillRoundedRect(inner, 10, Color.FromArgb(255, 24, 24, 27));
                    _renderer.DrawRoundedRect(inner, 10, Color.FromArgb(255, 42, 42, 46), 1.0f);
                    DrawWidgetPreviewMockup(fallbackId, inner, s);
                }

                // Show a subtle "TOP" pill if this widget is pinned to the notch top bar
                bool pinnedTop = s.PinnedNotchWidgets != null &&
                                 s.PinnedNotchWidgets.Exists(w => string.Equals(w, c.Id, StringComparison.OrdinalIgnoreCase));
                if (pinnedTop)
                {
                    var topBadge = new RectangleF(inner.Right - 36, inner.Top + 6, 30, 15);
                    _renderer.FillRoundedRect(topBadge, 6, theme.Accent);
                    _renderer.DrawTextStr("TOP", topBadge, 7.2f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);
                }

                // Title + description + desktop pin icon + order badge (1..4 or +)
                float footY = inner.Bottom + 8.0f;
                float titleH = Math.Max(18.0f, 18.0f * UiScale);
                float descY = footY + titleH + 2.0f;
                float descH = Math.Max(20.0f, rect.Bottom - descY - 5.0f);
                _renderer.DrawTextStr(c.Title, new RectangleF(rect.X + 12, footY, rect.Width - 78, titleH), 10.2f, true, Color.FromArgb(255, 245, 245, 247));
                _renderer.DrawTextStr(c.Desc, new RectangleF(rect.X + 12, descY, rect.Width - 24, descH), 8.6f, false, Color.FromArgb(255, 142, 142, 148), noWrap: false);

                // Register whole-card island toggle FIRST so the desktop pin button wins on click
                if (ControlVisible(rect))
                {
                    string capturedId = c.Id;
                    _renderer.AddHitRegion($"wcard-{c.Id}", rect, () =>
                    {
                        if (s.IslandWidgets.Contains(capturedId))
                        {
                            s.IslandWidgets.Remove(capturedId);
                        }
                        else
                        {
                            if (s.IslandWidgets.Count >= 4) s.IslandWidgets.RemoveAt(s.IslandWidgets.Count - 1);
                            s.IslandWidgets.Add(capturedId);
                        }
                        NotifyChanged();
                    });
                }

                // Desktop pin monitor button (registered AFTER card so it always receives clicks)
                var pinBtn = new RectangleF(rect.Right - 60, footY - 1, 22, 22);
                bool pinned = c.DesktopType.HasValue && AuxiliaryWindows.IsDesktopWidgetPinned(_state, c.DesktopType.Value);
                _renderer.DrawCircle(pinBtn.X + 11, pinBtn.Y + 11, 10.0f, pinned ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 76, 76, 82), 1.0f);
                _renderer.DrawRoundedRect(new RectangleF(pinBtn.X + 6, pinBtn.Y + 6.5f, 10, 7), 1.2f, pinned ? Color.White : Color.FromArgb(255, 168, 168, 174), 1.1f);
                if (c.DesktopType.HasValue && ControlVisible(pinBtn))
                {
                    WidgetType dt = c.DesktopType.Value;
                    _renderer.AddHitRegion($"wpin-{c.Id}", pinBtn, () =>
                    {
                        AuxiliaryWindows.ToggleDesktopWidget(_state, dt);
                        NotifyChanged();
                    });
                }

                // Order badge circle (1-4 white fill or + outline)
                var badge = new RectangleF(rect.Right - 34, footY - 1, 22, 22);
                if (selected)
                {
                    _renderer.FillCircle(badge.X + 11, badge.Y + 11, 10.5f, Color.FromArgb(255, 237, 237, 237));
                    _renderer.DrawTextStr((orderIdx + 1).ToString(), badge, 9.6f, true, Color.FromArgb(255, 16, 16, 18), hAlign: StringAlignment.Center);
                }
                else
                {
                    _renderer.DrawCircle(badge.X + 11, badge.Y + 11, 10.0f, Color.FromArgb(255, 76, 76, 82), 1.0f);
                    _renderer.DrawTextStr("+", badge, 11.0f, false, Color.FromArgb(255, 168, 168, 174), hAlign: StringAlignment.Center);
                }
            }

            int totalRows = (cards.Length + 1) / 2;
            y += totalRows * (cardH + gap) + 10.0f;
        }

        private void RenderIosWidgetGallerySection(float x, ref float y, float w, AppSettings s, ThemeSpec theme)
        {
            Section("iOS WIDGET GALLERY", x, ref y, theme);

            // Size toggle pills + Create Smart Stack CTA
            float pillY = y;
            var smBtn = new RectangleF(x, pillY, 96, 26);
            var mdBtn = new RectangleF(x + 102, pillY, 108, 26);
            bool isSm = _iosGallerySize == "small";
            _renderer.FillRoundedRect(smBtn, 13, isSm ? theme.Accent : Color.FromArgb(255, 22, 23, 27));
            _renderer.DrawTextStr("Small (2x2)", smBtn, 9.2f, true, isSm ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
            _renderer.FillRoundedRect(mdBtn, 13, !isSm ? theme.Accent : Color.FromArgb(255, 22, 23, 27));
            _renderer.DrawTextStr("Medium (4x2)", mdBtn, 9.2f, true, !isSm ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
            if (ControlVisible(smBtn)) _renderer.AddHitRegion("ios-sz-sm", smBtn, () => { _iosGallerySize = "small"; Invalidate(); });
            if (ControlVisible(mdBtn)) _renderer.AddHitRegion("ios-sz-md", mdBtn, () => { _iosGallerySize = "medium"; Invalidate(); });

            AccentButton("+ Create Smart Stack", x + w - 156, pillY, 156, theme, () =>
            {
                AuxiliaryWindows.PinOrToggleIosWidget(_state, WidgetType.IosSmartStack, _iosGallerySize,
                    new List<int>(s.DefaultSmartStackTypes ?? new List<int> { 26, 27, 28, 29 }));
                NotifyChanged();
            });
            y += 34.0f;

            (WidgetType Type, string Title, string Sub, Color Accent)[] iosCards =
            {
                (WidgetType.IosBatteryRings, "Batteries Rings", "PC, synced iPhone & Bluetooth gear", Color.FromArgb(255, 48, 209, 88)),
                (WidgetType.IosSmartStack, "Smart Stack", "Scrollable stack with side dots", Color.FromArgb(255, 10, 132, 255)),
                (WidgetType.IosWeatherSky, "Weather Sky", "Live sky gradient, UV & 5h strip", Color.FromArgb(255, 90, 200, 250)),
                (WidgetType.IosActivityRings, "Activity Rings", "Coral CPU, Lime RAM, Cyan GPU/Net", Color.FromArgb(255, 255, 45, 85)),
                (WidgetType.IosCalendarCountdown, "Calendar & Tasks", "Date grid, countdown & checklist", Color.FromArgb(255, 255, 59, 48)),
                (WidgetType.IosWorldClock, "World Clock", "Live dials with day/night faces", Color.FromArgb(255, 255, 159, 10)),
                (WidgetType.IosPhotosMemory, "Photos Memory", "Edge-to-edge cycling squircle frame", Color.FromArgb(255, 191, 90, 242)),
                (WidgetType.IosNowPlaying, "StandBy Music", "Album wash, equalizer & scrubber", Color.FromArgb(255, 255, 55, 95))
            };

            const float gap = 10.0f;
            float cardW = (w - gap) * 0.5f;
            float cardH = 66.0f + (UiScale - 1.0f) * 20.0f;
            for (int i = 0; i < iosCards.Length; ++i)
            {
                int col = i % 2, row = i / 2;
                float cx = x + col * (cardW + gap);
                float cy = y + row * (cardH + gap);
                var rc = new RectangleF(cx, cy, cardW, cardH);
                var item = iosCards[i];
                bool pinned = AuxiliaryWindows.IsDesktopWidgetPinned(_state, item.Type);
                float hov = GetHover($"iosgal-{i}", _renderer.IsHovered(rc, _mouseX, _mouseY));

                _renderer.FillRoundedRect(rc, 14, Color.FromArgb(255, 15, 16, 20));
                _renderer.DrawRoundedRect(rc, 14, pinned ? item.Accent : Mix(Color.FromArgb(255, 40, 42, 48), Color.FromArgb(255, 86, 88, 98), hov), pinned ? 1.5f : 1.0f);

                // Mini iOS Squircle preview badge on the left
                var icoBox = new RectangleF(rc.X + 10, rc.Y + (rc.Height - 44) * 0.5f, 44, 44);
                _renderer.FillRoundedRect(icoBox, 12, Color.FromArgb(46, item.Accent.R, item.Accent.G, item.Accent.B));
                _renderer.DrawRoundedRect(icoBox, 12, Color.FromArgb(110, item.Accent.R, item.Accent.G, item.Accent.B), 1.0f);
                string icoName = item.Type switch
                {
                    WidgetType.IosBatteryRings => "battery-charging",
                    WidgetType.IosSmartStack => "layers",
                    WidgetType.IosWeatherSky => "cloud-sun",
                    WidgetType.IosActivityRings => "activity",
                    WidgetType.IosCalendarCountdown => "calendar",
                    WidgetType.IosWorldClock => "clock",
                    WidgetType.IosPhotosMemory => "image",
                    _ => "music"
                };
                _renderer.DrawLucideIcon(icoName, icoBox.X + 22, icoBox.Y + 22, 19.0f, item.Accent, 1.8f);

                _renderer.DrawTextStr(item.Title, new RectangleF(icoBox.Right + 10, rc.Y + 12, rc.Width - 134, 18), 10.2f, true, theme.TextPrimary);
                _renderer.DrawTextStr(item.Sub, new RectangleF(icoBox.Right + 10, rc.Y + 32, rc.Width - 134, 24), 8.2f, false, theme.TextMuted, noWrap: false);

                var actBtn = new RectangleF(rc.Right - 64, rc.Y + (rc.Height - 24) * 0.5f, 54, 24);
                _renderer.FillRoundedRect(actBtn, 12, pinned ? item.Accent : Color.FromArgb(255, 32, 34, 40));
                _renderer.DrawTextStr(pinned ? "Pinned" : "+ Add", actBtn, 8.6f, true,
                    pinned ? ThemeSpec.AdaptiveInkForBackground(item.Accent) : Color.White, hAlign: StringAlignment.Center);

                if (ControlVisible(rc))
                {
                    WidgetType capType = item.Type;
                    _renderer.AddHitRegion($"iosgal-{i}", rc, () =>
                    {
                        AuxiliaryWindows.PinOrToggleIosWidget(_state, capType, _iosGallerySize);
                        NotifyChanged();
                    });
                }
            }
            y += ((iosCards.Length + 1) / 2) * (cardH + gap) + 8.0f;

            // Quick City & Countdown config strip
            var cfgBar = new RectangleF(x, y, w, 34.0f);
            _renderer.DrawTextStr($"City: {(string.IsNullOrWhiteSpace(s.WeatherCity) ? "Local" : s.WeatherCity)} · Countdowns: {(s.CustomCountdowns?.Count ?? 0)}",
                new RectangleF(x, y + 6, w - 216, 20), 9.4f, false, theme.TextMuted);
            SmallButton("Weather City", x + w - 210, y + 3, 98, theme, () =>
            {
                string next = TextPromptForm.Ask("Weather City", "City name for Weather Sky (or Local for auto-IP):", s.WeatherCity);
                if (!string.IsNullOrWhiteSpace(next))
                {
                    s.WeatherCity = next.Trim();
                    WeatherService.EnsureFresh(_state, force: true);
                    NotifyChanged();
                }
            });
            SmallButton("+ Countdown", x + w - 104, y + 3, 104, theme, () =>
            {
                string title = TextPromptForm.Ask("Event Countdown", "Event title (e.g. Finals, Flight, Matchday):", "");
                if (!string.IsNullOrWhiteSpace(title))
                {
                    string dtStr = TextPromptForm.Ask("Target Date", "Date (YYYY-MM-DD or YYYY-MM-DD HH:mm):", DateTime.Today.AddDays(7).ToString("yyyy-MM-dd"));
                    if (DateTime.TryParse(dtStr, out var dt))
                    {
                        s.CustomCountdowns ??= new List<CountdownEventRecord>();
                        s.CustomCountdowns.Insert(0, new CountdownEventRecord
                        {
                            Id = Guid.NewGuid().ToString("N").Substring(0, 6),
                            Title = title.Trim(),
                            TargetIso = dt.ToString("yyyy-MM-ddTHH:mm"),
                            ColorHex = "#0A84FF"
                        });
                        AuxiliaryWindows.ForceRepaintAllWidgets(_state);
                        NotifyChanged();
                    }
                }
            });
            y += 38.0f;
        }

        private float MeasureThemePillWidth(string label)
            => Math.Max(50.0f, _renderer.MeasureTextWidth(label, 9.6f, true) + 22.0f);

        private float MeasureWrappedThemeBoxHeight((string Label, SurfaceTheme Theme)[] items, float availW)
        {
            float cx = 0.0f;
            int rows = 1;
            float maxW = Math.Max(140.0f, availW - 4.0f);
            for (int i = 0; i < items.Length; ++i)
            {
                float pw = MeasureThemePillWidth(items[i].Label);
                if (cx > 0.5f && cx + pw > maxW)
                {
                    ++rows;
                    cx = 0.0f;
                }
                cx += pw + 5.0f;
            }
            return 14.0f + rows * 26.0f + Math.Max(0, rows - 1) * 6.0f;
        }

        private void DrawWrappedThemePills((string Label, SurfaceTheme Theme)[] items, float x, float y, float w, SurfaceTheme active, ThemeSpec theme, Action<SurfaceTheme> onPick)
        {
            float cx = x;
            float cy = y;
            float rightEdge = x + Math.Max(140.0f, w);
            for (int i = 0; i < items.Length; ++i)
            {
                var item = items[i];
                float pw = MeasureThemePillWidth(item.Label);
                if (cx > x + 0.5f && cx + pw > rightEdge)
                {
                    cx = x;
                    cy += 32.0f;
                }
                var pill = new RectangleF(cx, cy, pw, 26.0f);
                bool isAct = item.Theme == active;
                float hov = GetHover($"thm-{item.Theme}", _renderer.IsHovered(pill, _mouseX, _mouseY) && !isAct);
                if (isAct)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb(255, 237, 237, 237));
                }
                else if (hov > 0.01f)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb((int)(24 * hov), 255, 255, 255));
                }
                _renderer.DrawTextStr(item.Label, pill, 9.6f, isAct, isAct ? Color.FromArgb(255, 16, 16, 18) : theme.TextPrimary, hAlign: StringAlignment.Center);
                if (ControlVisible(pill))
                {
                    SurfaceTheme cap = item.Theme;
                    _renderer.AddHitRegion($"thm-{item.Theme}", pill, () => onPick(cap));
                }
                cx += pw + 5.0f;
            }
        }

        private void DrawFontPillRow((int Index, string Label)[] items, float x, float y, int activeIdx, ThemeSpec theme, Action<int> onPick)
        {
            float cx = x;
            for (int i = 0; i < items.Length; ++i)
            {
                var item = items[i];
                float pw = Math.Max(58.0f, item.Label.Length * 8.0f + 24.0f);
                var pill = new RectangleF(cx, y, pw, 26.0f);
                bool isAct = item.Index == activeIdx;
                float hov = GetHover($"fnt-{item.Index}", _renderer.IsHovered(pill, _mouseX, _mouseY) && !isAct);
                if (isAct)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb(255, 237, 237, 237));
                }
                else if (hov > 0.01f)
                {
                    _renderer.FillRoundedRect(pill, 13.0f, Color.FromArgb((int)(24 * hov), 255, 255, 255));
                }
                _renderer.DrawTextStr(item.Label, pill, 9.8f, isAct, isAct ? Color.FromArgb(255, 16, 16, 18) : theme.TextPrimary, hAlign: StringAlignment.Center);
                if (ControlVisible(pill))
                {
                    int cap = item.Index;
                    _renderer.AddHitRegion($"fnt-{item.Index}", pill, () => onPick(cap));
                }
                cx += pw + 4.0f;
            }
        }

        // One preview renderer draws every card. A drawing failure is caught here,
        // remembered for the session, and reported so the card can fall back to the
        // live island tile instead of aborting the whole Settings frame.
        private bool DrawDesktopWidgetPreview(WidgetType type, RectangleF r, string archetype = "", string sizeClass = "medium")
        {
            if (_failedDesktopPreviews.Contains(type)) return false;

            bool prevSuppress = _renderer.SuppressHitRegions;
            GraphicsState prevState = null;
            bool drawn = false;
            try
            {
                if (_widgetPreviewForm == null || _widgetPreviewForm.IsDisposed)
                    _widgetPreviewForm = new DesktopWidgetForm(_state, type, 0, 0, previewOnly: true, previewTarget: _renderer);

                prevState = _renderer.G.Save();
                _renderer.SuppressHitRegions = true;
                using var clipPath = CreateRoundedPath(r, 14.0f);
                _renderer.G.SetClip(clipPath, CombineMode.Intersect);
                drawn = _widgetPreviewForm.DrawPreviewTo(type, r, archetype, sizeClass);
            }
            catch
            {
                drawn = false;
            }
            finally
            {
                // Restore the full graphics state, not just the clip: even a failure
                // halfway through a widget cannot leave a scaled/translated Settings frame.
                try { if (prevState != null) _renderer.G.Restore(prevState); } catch { }
                _renderer.SuppressHitRegions = prevSuppress;
            }

            if (!drawn) _failedDesktopPreviews.Add(type);
            return drawn;
        }

        private void DrawWidgetPreviewMockup(string id, RectangleF r, AppSettings s)
        {
            // Render the EXACT live Island widget directly using IslandTabsRenderer.RenderIslandWidgetSlot
            string slotId = id == "worldclock" ? "clock" : id;
            ThemeSpec theme = ThemeSpec.Get(s.Theme);
            // The selection cards are always dark, so a light app theme would put
            // dark ink on a dark card. Preview against the dark widget palette.
            if (theme.IsLight) theme = ThemeSpec.Get(SurfaceTheme.Black);
            bool prevSuppress = _renderer.SuppressHitRegions;
            var widgetClipState = _renderer.G.Save();
            try
            {
                _renderer.SuppressHitRegions = true;
                using var clipPath = CreateRoundedPath(r, 14.0f);
                _renderer.G.SetClip(clipPath, CombineMode.Intersect);
                IslandTabsRenderer.RenderIslandWidgetSlot(_renderer, _state, s, theme, slotId, r, onToggleDesktopWidget: null);
            }
            finally
            {
                _renderer.G.Restore(widgetClipState);
                _renderer.SuppressHitRegions = prevSuppress;
            }
        }

        private void EnsureWheelBitmap()
        {
            if (_wheelBitmap != null) return;
            const int size = 160;
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var buf = new int[size * size];
            float center = (size - 1) * 0.5f;
            float radius = center - 1.0f;
            for (int y = 0; y < size; ++y)
            {
                float dy = y - center;
                int rowOff = y * size;
                for (int x = 0; x < size; ++x)
                {
                    float dx = x - center;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist > radius + 1.0f) continue;
                    float alpha = dist > radius ? Math.Clamp(1.0f - (dist - radius), 0.0f, 1.0f) : 1.0f;
                    float sat = Math.Clamp(dist / radius, 0.0f, 1.0f);
                    float hue = MathF.Atan2(dy, dx) * 180.0f / MathF.PI;
                    if (hue < 0.0f) hue += 360.0f;
                    Color c = HsvToRgb(hue, sat, 1.0f);
                    int a = (int)(alpha * 255.0f);
                    int r = c.R * a / 255;
                    int g = c.G * a / 255;
                    int b = c.B * a / 255;
                    buf[rowOff + x] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }
            var bd = bmp.LockBits(new Rectangle(0, 0, size, size),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try { System.Runtime.InteropServices.Marshal.Copy(buf, 0, bd.Scan0, buf.Length); }
            finally { bmp.UnlockBits(bd); }
            _wheelBitmap = bmp;
        }

        private static Color HsvToRgb(float h, float s, float v)
        {
            h = ((h % 360.0f) + 360.0f) % 360.0f;
            s = Math.Clamp(s, 0.0f, 1.0f);
            v = Math.Clamp(v, 0.0f, 1.0f);
            float c = v * s;
            float x = c * (1.0f - MathF.Abs((h / 60.0f) % 2.0f - 1.0f));
            float m = v - c;
            float r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(255,
                Math.Clamp((int)MathF.Round((r + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((g + m) * 255.0f), 0, 255),
                Math.Clamp((int)MathF.Round((b + m) * 255.0f), 0, 255));
        }

        private static void RgbToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255.0f, g = c.G / 255.0f, b = c.B / 255.0f;
            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            float delta = max - min;
            v = max;
            s = max <= 0.0001f ? 0.0f : delta / max;
            if (delta <= 0.0001f) { h = 0.0f; return; }
            if (max == r) h = 60.0f * (((g - b) / delta) % 6.0f);
            else if (max == g) h = 60.0f * (((b - r) / delta) + 2.0f);
            else h = 60.0f * (((r - g) / delta) + 4.0f);
            if (h < 0.0f) h += 360.0f;
        }

        private void UpdateWheelFromPoint(float lx, float ly)
        {
            float cx = _wheelRect.X + _wheelRect.Width * 0.5f;
            float cy = _wheelRect.Y + _wheelRect.Height * 0.5f;
            float r = _wheelRect.Width * 0.5f;
            float dx = lx - cx;
            float dy = ly - cy;
            _wheelSat = Math.Clamp(MathF.Sqrt(dx * dx + dy * dy) / r, 0.0f, 1.0f);
            float deg = MathF.Atan2(dy, dx) * 180.0f / MathF.PI;
            if (deg < 0.0f) deg += 360.0f;
            _wheelHue = deg;
            ApplyWheelColor();
        }

        private void UpdateValBarFromPoint(float lx)
        {
            _wheelVal = Math.Clamp((lx - _valBarRect.X) / Math.Max(1.0f, _valBarRect.Width), 0.0f, 1.0f);
            ApplyWheelColor();
        }

        private void ApplyWheelColor()
        {
            Color col = HsvToRgb(_wheelHue, _wheelSat, _wheelVal);
            int argb = col.ToArgb();
            _wheelSyncArgb = argb;
            _state.Settings.DayClockAccentColorArgb = argb;
            AuxiliaryWindows.ClearPerWidgetColorOverrides();
            AuxiliaryWindows.ApplyDayClockSettings(_state);
            NotifyChanged();
        }

        private static string GetLanguageDisplayLabel(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || string.Equals(code, "system", StringComparison.OrdinalIgnoreCase))
                return "Same as Windows";
            foreach (var opt in LanguageOptions)
                if (string.Equals(opt.Code, code, StringComparison.OrdinalIgnoreCase)) return opt.Label;
            return "Same as Windows";
        }

        private void RenderLanguageDropdownPopup(RectangleF anchor)
        {
            const float itemH = 28.0f;
            float popupH = LanguageOptions.Length * itemH + 8.0f;
            float maxBottom = LogicalHeight - 16.0f;
            float popupY = anchor.Bottom + 4.0f;
            if (popupY + popupH > maxBottom) popupY = Math.Max(52.0f, maxBottom - popupH);

            var popup = new RectangleF(anchor.X, popupY, anchor.Width, popupH);
            _renderer.FillRoundedRect(new RectangleF(popup.X + 2, popup.Y + 4, popup.Width, popup.Height), 9, Color.FromArgb(140, 0, 0, 0));
            _renderer.FillRoundedRect(popup, 8, Color.FromArgb(255, 20, 20, 23));
            _renderer.DrawRoundedRect(popup, 8, Color.FromArgb(255, 52, 52, 58), 1.0f);

            string activeCode = string.IsNullOrWhiteSpace(_state.Settings.Language) ? "system" : _state.Settings.Language;
            for (int i = 0; i < LanguageOptions.Length; ++i)
            {
                var opt = LanguageOptions[i];
                var item = new RectangleF(popup.X + 4, popup.Y + 4 + i * itemH, popup.Width - 8, itemH);
                bool sel = string.Equals(activeCode, opt.Code, StringComparison.OrdinalIgnoreCase);
                bool hov = _renderer.IsHovered(item, _mouseX, _mouseY);
                if (hov || sel)
                    _renderer.FillRoundedRect(item, 6, hov ? Color.FromArgb(255, 38, 38, 43) : Color.FromArgb(255, 28, 28, 32));
                _renderer.DrawTextStr(opt.Label, new RectangleF(item.X + 10, item.Y, item.Width - 26, item.Height), 10.0f, sel, Color.FromArgb(255, 242, 242, 245));
                if (sel) _renderer.FillCircle(item.Right - 12, item.Y + item.Height * 0.5f, 2.5f, Color.FromArgb(255, 237, 237, 237));
                string capCode = opt.Code;
                _renderer.AddHitRegion($"set-lang-{i}", item, () =>
                {
                    _state.Settings.Language = capCode;
                    _langDropdownOpen = false;
                    NotifyChanged();
                });
            }
        }

        private void DrawTopBarBadge(RectangleF rect)
        {
            _renderer.FillRoundedRect(rect, 5, Color.FromArgb(255, 24, 24, 27));
            _renderer.DrawRoundedRect(rect, 5, Color.FromArgb(255, 44, 44, 49), 1.0f);
            BrandLogo.Draw(_renderer.G, RectangleF.Inflate(rect, -2.5f, -2.5f));
        }

        private void DrawCloseGlyph(RectangleF rect, Color color)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _renderer.G.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
            _renderer.G.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
        }

        private void DrawChevronDown(float cx, float cy, Color color)
        {
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            _renderer.G.DrawLines(pen, new[] { new PointF(cx - 3.8f, cy - 1.8f), new PointF(cx, cy + 2.0f), new PointF(cx + 3.8f, cy - 1.8f) });
        }

        private void DrawSidebarIcon(string icon, float cx, float cy, float size, Color color)
        {
            using var pen = new Pen(color, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float r = size * 0.45f;
            switch (icon)
            {
                case "home":
                    _renderer.G.DrawLines(pen, new[] { new PointF(cx - r, cy - r * 0.1f), new PointF(cx, cy - r * 0.85f), new PointF(cx + r, cy - r * 0.1f) });
                    _renderer.G.DrawLines(pen, new[] { new PointF(cx - r * 0.72f, cy - r * 0.1f), new PointF(cx - r * 0.72f, cy + r * 0.75f), new PointF(cx + r * 0.72f, cy + r * 0.75f), new PointF(cx + r * 0.72f, cy - r * 0.1f) });
                    return;
                case "island":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.72f, r * 2, r * 1.44f), 2.5f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r * 0.45f, cy - r * 0.3f, cx + r * 0.45f, cy - r * 0.3f);
                    return;
                case "taskbar":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.72f, r * 2, r * 1.44f), 2.5f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r + 1.5f, cy + r * 0.25f, cx + r - 1.5f, cy + r * 0.25f);
                    return;
                case "gauge":
                    _renderer.G.DrawArc(pen, cx - r, cy - r * 0.7f, r * 2, r * 2, 180, 180);
                    _renderer.G.DrawLine(pen, cx, cy + r * 0.3f, cx + r * 0.55f, cy - r * 0.25f);
                    return;
                case "radio":
                    _renderer.FillCircle(cx, cy, 1.6f, color);
                    _renderer.G.DrawArc(pen, cx - r * 0.65f, cy - r * 0.65f, r * 1.3f, r * 1.3f, -45, 90);
                    _renderer.G.DrawArc(pen, cx - r * 0.65f, cy - r * 0.65f, r * 1.3f, r * 1.3f, 135, 90);
                    _renderer.G.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, -45, 90);
                    _renderer.G.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, 135, 90);
                    return;
                case "terminal":
                    _renderer.G.DrawLines(pen, new[] { new PointF(cx - r * 0.75f, cy - r * 0.5f), new PointF(cx - r * 0.1f, cy), new PointF(cx - r * 0.75f, cy + r * 0.5f) });
                    _renderer.G.DrawLine(pen, cx + r * 0.1f, cy + r * 0.5f, cx + r * 0.8f, cy + r * 0.5f);
                    return;
                case "zap":
                    _renderer.G.DrawPolygon(pen, new[] { new PointF(cx + 1.0f, cy - r), new PointF(cx - r * 0.75f, cy + 0.5f), new PointF(cx, cy + 0.5f), new PointF(cx - 1.0f, cy + r), new PointF(cx + r * 0.75f, cy - 0.5f), new PointF(cx, cy - 0.5f) });
                    return;
                case "keyboard":
                    _renderer.DrawRoundedRect(new RectangleF(cx - r, cy - r * 0.65f, r * 2, r * 1.3f), 2.2f, color, 1.3f);
                    _renderer.G.DrawLine(pen, cx - r * 0.45f, cy + r * 0.25f, cx + r * 0.45f, cy + r * 0.25f);
                    return;
                default:
                    _renderer.DrawLucideIcon(icon, cx, cy, size, color, 1.45f);
                    return;
            }
        }

        private static GraphicsPath CreateRoundedPath(RectangleF rect, float radius)
        {
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            float d = Math.Max(0.5f, r * 2.0f);
            var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void Card(float y, float h, float x, float w, Color bg, Color border)
        {
            // Flat borderless section layout matching OpenPixel Settings (step_160_shot_1)
            if (h <= 2.0f || !IsRowVisible(y + h, 2.0f)) return;
            _renderer.DrawLine(x, y + h, x + w, y + h, Color.FromArgb(24, 255, 255, 255), 1.0f);
        }

        private void Hairline(float x, float y, float w, Color color, ThemeSpec theme)
        {
            if (!IsRowVisible(y, 2.0f)) return;
            _renderer.DrawLine(x, y, x + w, y, color, 1.0f);
        }

        private void ToggleCard(string title, string sub, float x, ref float y, float w, bool value, string key,
            Color bg, Color border, ThemeSpec theme, Action onToggle)
        {
            float cardH = 56.0f + (UiScale - 1.0f) * 44.0f;
            float stepH = cardH + 4.0f;
            if (!IsRowVisible(y, stepH)) { y += stepH; return; }
            var card = new RectangleF(x, y, w, cardH);
            float hover = GetHover($"tcard-{key}", _renderer.IsHovered(card, _mouseX, _mouseY));
            if (hover > 0.01f)
                _renderer.FillRoundedRect(card, 10, Color.FromArgb((int)(10 * hover), 255, 255, 255));
            _renderer.DrawLine(x, y + cardH, x + w, y + cardH, Color.FromArgb(20, 255, 255, 255), 1.0f);
            float titleH = Math.Max(22.0f, 20.0f * UiScale);
            float subTop = y + 8.0f + titleH + 1.0f;
            _renderer.DrawTextStr(title, new RectangleF(x + 4, y + 8, w - 82, titleH), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(sub, new RectangleF(x + 4, subTop, w - 82, Math.Max(18.0f, cardH - (subTop - y) - 6.0f)), 9.6f, false, theme.TextMuted, noWrap: false);
            DrawSwitch(x + w - 58, y + (cardH - 24.0f) * 0.5f, 52, 24, GetToggle(key, value), hover, theme);
            if (ControlVisible(card))
            {
                _renderer.AddHitRegion($"tcard-{key}", card, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                });
            }
            y += stepH;
        }

        private void ToggleRow(string title, string sub, float x, ref float y, float w, bool value, string key,
            ThemeSpec theme, Action onToggle)
        {
            bool hasSub = !string.IsNullOrWhiteSpace(sub);
            float rowH = hasSub ? ToggleRowH : Math.Max(36.0f, 34.0f * UiScale);
            if (!IsRowVisible(y, rowH)) { y += rowH; return; }
            var row = new RectangleF(x, y, w, rowH);
            float hover = GetHover($"trow-{key}", _renderer.IsHovered(row, _mouseX, _mouseY));
            if (hover > 0.01f)
                _renderer.FillRoundedRect(new RectangleF(row.X - 6, row.Y - 2, row.Width + 12, row.Height), 9, Color.FromArgb((int)(10 * hover), 255, 255, 255));
            float titleH = Math.Max(20.0f, 19.0f * UiScale);
            float titleY = hasSub ? y + 3 : y + (rowH - titleH) * 0.5f;
            float subTop = y + 3.0f + titleH;
            _renderer.DrawTextStr(title, new RectangleF(x, titleY, w - 70, titleH), 11.4f, true, theme.TextPrimary);
            if (hasSub)
                _renderer.DrawTextStr(sub, new RectangleF(x, subTop, w - 70, Math.Max(18.0f, rowH - (subTop - y) - 2.0f)), 9.4f, false, theme.TextMuted, vAlign: StringAlignment.Near, noWrap: false);
            DrawSwitch(x + w - 52, y + (rowH - 24.0f) * 0.5f, 52, 24, GetToggle(key, value), hover, theme);
            if (ControlVisible(row))
            {
                _renderer.AddHitRegion($"trow-{key}", row, () =>
                {
                    onToggle();
                    _toggleTarget[key] = !value ? 1.0f : 0.0f;
                });
            }
            y += rowH;
        }

        private void DrawSwitch(float x, float y, float w, float h, float t, float hover, ThemeSpec theme, bool enabled = true)
        {
            var track = new RectangleF(x, y, w, h);
            if (!enabled)
            {
                Color disTrack = Mix(Color.FromArgb(255, 34, 34, 38), Color.FromArgb(255, 118, 118, 124), t);
                _renderer.FillRoundedRect(track, h * 0.5f, disTrack);
                float dPad = 4.0f;
                float dKnob = h - dPad * 2.0f;
                float dKx = x + dPad + (w - dPad * 2.0f - dKnob) * t;
                _renderer.FillCircle(dKx + dKnob * 0.5f, y + h * 0.5f, dKnob * 0.5f, Color.FromArgb(255, 22, 22, 24));
                return;
            }

            Color offTrack = Mix(Color.FromArgb(255, 20, 20, 22), Color.FromArgb(255, 30, 30, 34), hover);
            Color onTrack = Mix(Color.FromArgb(255, 237, 237, 237), Color.White, hover);
            _renderer.FillRoundedRect(track, h * 0.5f, Mix(offTrack, onTrack, t));
            if (t < 0.98f)
            {
                _renderer.DrawRoundedRect(track, h * 0.5f, Color.FromArgb((int)(255 * (1.0f - t)), 54, 54, 60), 1.0f);
            }

            float pad = 4.0f;
            float knobD = h - pad * 2.0f;
            float knobX = x + pad + (w - pad * 2.0f - knobD) * t;
            Color knobCol = Mix(Color.FromArgb(255, 118, 118, 124), Color.FromArgb(255, 16, 16, 18), t);
            _renderer.FillCircle(knobX + knobD * 0.5f, y + h * 0.5f, knobD * 0.5f, knobCol);
        }

        // Liquid Glass Slider (OpenPixel white track + Kyant0/AndroidLiquidGlass capsule glass thumb & pressed halo)
        private void Slider(string label, string value, float x, ref float y, float w, float norm01, string key,
            ThemeSpec theme, Action<float> onSlide)
        {
            float sH = SliderH;
            if (!IsRowVisible(y, sH)) { y += sH; return; }
            var row = new RectangleF(x, y, w, sH);
            string fullKey = $"sld-{key}";
            bool isActivelyDragged = _isDraggingSettingSlider && string.Equals(_renderer.ActiveDragId, fullKey, StringComparison.Ordinal);
            float hover = GetHover(fullKey, isActivelyDragged || _renderer.IsHovered(row, _mouseX, _mouseY));
            float valW = (value?.Length ?? 0) > 6 ? Math.Max(114.0f, 102.0f * UiScale) : Math.Max(58.0f, 54.0f * UiScale);
            float lblW = Math.Min(182.0f, Math.Max(155.0f, 155.0f * UiScale));
            _renderer.DrawTextStr(label, new RectangleF(x, y + 2, lblW, sH - 4), 11.5f, true, theme.TextPrimary);
            _renderer.DrawTextStr(value, new RectangleF(x + w - valW, y + 2, valW, sH - 4), 10.5f, false, theme.TextMuted, mono: true, hAlign: StringAlignment.Far);

            float trackX = x + lblW + 10.0f;
            float trackW = Math.Max(40.0f, w - lblW - valW - 18.0f);
            var track = new RectangleF(trackX, y + sH * 0.42f, trackW, 4.5f);
            _renderer.FillRoundedRect(track, 2.25f, Color.FromArgb(52, 255, 255, 255));

            float fillTarget = Math.Clamp(norm01, 0.0f, 1.0f);
            _sliderTarget[fullKey] = fillTarget;
            if (isActivelyDragged || _state.Settings.ReduceMotion || !_sliderVis.ContainsKey(fullKey))
                _sliderVis[fullKey] = fillTarget;
            float fill = Math.Clamp(_sliderVis[fullKey], 0.0f, 1.0f);
            if (fill > 0.001f)
                _renderer.FillRoundedRect(new RectangleF(track.X, track.Y, Math.Max(4.0f, track.Width * fill), 4.5f), 2.25f, Color.White);

            float thumbCx = track.X + track.Width * fill;
            float thumbCy = track.Y + 2.25f;
            float pillW = 14.0f + 12.0f * hover;
            float pillH = 14.0f + 3.0f * hover;
            var thumbRect = new RectangleF(thumbCx - pillW * 0.5f, thumbCy - pillH * 0.5f, pillW, pillH);

            if (hover > 0.02f)
            {
                // Concentric Liquid Glass refraction halo on hover/drag (step_160_shot_1 + Kyant0 lens)
                var haloRect = new RectangleF(thumbRect.X - 3.5f, thumbRect.Y - 3.5f, thumbRect.Width + 7.0f, thumbRect.Height + 7.0f);
                _renderer.DrawRoundedRect(haloRect, haloRect.Height * 0.5f, Color.FromArgb((int)(135 * hover), 255, 255, 255), 1.4f);
            }
            int thumbAlpha = (int)(255 - 125 * hover);
            _renderer.FillRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb(thumbAlpha, 255, 255, 255));
            if (hover > 0.02f)
            {
                _renderer.DrawRoundedRect(thumbRect, thumbRect.Height * 0.5f, Color.FromArgb((int)(170 * hover), 180, 235, 255), 1.1f);
            }

            var slideArea = new RectangleF(track.X - 8, y, track.Width + 16, SliderH);
            if (ControlVisible(slideArea)) _renderer.AddHitRegion(fullKey, slideArea, null, onSlide, verticalDrag: false, dragBounds: track);
            y += SliderH;
        }

        private void Segmented(string label, string sub, float x, ref float y, float w, string[] items, int activeIdx, string key,
            ThemeSpec theme, Action<int> onSelect)
        {
            bool hasSub = !string.IsNullOrWhiteSpace(sub);
            float segRowH = hasSub ? SegH : Math.Max(38.0f, 36.0f * UiScale);
            if (!IsRowVisible(y, segRowH)) { y += segRowH; return; }
            float segW = items.Length >= 5
                ? Math.Clamp(w * 0.62f, 260.0f, Math.Max(260.0f, w - 148.0f))
                : Math.Clamp(w * 0.56f, 224.0f, Math.Max(224.0f, w - 168.0f));
            float segL = x + w - segW;
            float leftTextW = Math.Max(110.0f, segL - x - 12.0f);
            float segTitleH = Math.Max(20.0f, 19.0f * UiScale);
            float titleY = hasSub ? y + 2 : y + (segRowH - segTitleH) * 0.5f;
            float trackY = hasSub ? y + 2 : y + (segRowH - 28.0f) * 0.5f;
            _renderer.DrawTextStr(label, new RectangleF(x, titleY, leftTextW, segTitleH), 11.2f, true, theme.TextPrimary);
            if (hasSub)
                _renderer.DrawTextStr(sub, new RectangleF(x, y + 2 + segTitleH, leftTextW, Math.Max(18.0f, segRowH - segTitleH - 4.0f)), 8.8f, false, theme.TextFaint, vAlign: StringAlignment.Near, noWrap: false);
            float pad = 3.0f;
            float innerW = segW - pad * 2.0f;
            float gap = 3.0f;
            float btnW = (innerW - (items.Length - 1) * gap) / items.Length;

            // Encased capsule track matching the Settings segmented pills
            var trackRect = new RectangleF(segL, trackY, segW, 28);
            _renderer.FillRoundedRect(trackRect, 14, theme.IsLight ? Color.FromArgb(14, 12, 12, 14) : Color.FromArgb(255, 20, 20, 22));
            _renderer.DrawRoundedRect(trackRect, 14, theme.IsLight ? Color.FromArgb(24, 12, 12, 14) : Color.FromArgb(24, 255, 255, 255), 1.0f);

            float anim = activeIdx >= 0 ? GetSeg(key, activeIdx) : -1.0f;
            if (activeIdx >= 0)
            {
                float pillX = segL + pad + Math.Clamp(anim, 0.0f, items.Length - 1) * (btnW + gap);
                _renderer.FillRoundedRect(new RectangleF(pillX, trackY + 3, btnW, 22), 11, theme.TextPrimary);
            }

            for (int i = 0; i < items.Length; ++i)
            {
                float bx = segL + pad + i * (btnW + gap);
                var rect = new RectangleF(bx, trackY + 3, btnW, 22);
                bool act = i == activeIdx;
                float hov = GetHover($"seg-{key}-{i}", _renderer.IsHovered(rect, _mouseX, _mouseY) && !act);
                if (!act && hov > 0.01f)
                    _renderer.FillRoundedRect(rect, 11, Color.FromArgb((int)(18 * hov), 255, 255, 255));
                Color fg = act ? ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary) : Mix(theme.TextMuted, theme.TextPrimary, hov);
                _renderer.DrawTextStr(items[i], rect, 9.8f, act, fg, hAlign: StringAlignment.Center);
                int cap = i;
                if (ControlVisible(rect))
                {
                    _renderer.AddHitRegion($"seg-{key}-{i}", rect, () =>
                    {
                        _segTarget[key] = cap;
                        onSelect(cap);
                    });
                }
            }
            y += segRowH;
        }

        private void AccentButton(string label, float x, float y, float w, ThemeSpec theme, Action onClick)
        {
            if (!IsRowVisible(y, 32.0f)) return;
            var rect = new RectangleF(x, y, w, 32);
            float hover = GetHover($"btn-{label}", _renderer.IsHovered(rect, _mouseX, _mouseY));
            _renderer.FillRoundedRect(rect, 9, Mix(theme.Accent, Color.White, hover * 0.35f));
            _renderer.DrawTextStr(label, rect, 10.5f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);
            if (ControlVisible(rect)) _renderer.AddHitRegion($"btn-{label}", rect, onClick);
        }

        private void SmallButton(string label, float x, float y, float w, ThemeSpec theme, Action onClick)
        {
            if (!IsRowVisible(y, 30.0f)) return;
            var rect = new RectangleF(x, y, w, 30);
            float hover = GetHover($"btn-{label}", _renderer.IsHovered(rect, _mouseX, _mouseY));
            _renderer.FillRoundedRect(rect, 8, Color.FromArgb((int)(22 + 14 * hover), 255, 255, 255));
            _renderer.DrawTextStr(label, rect, 10.0f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
            if (ControlVisible(rect)) _renderer.AddHitRegion($"btn-{label}", rect, onClick);
        }

        private void StoragePathRow(string title, string currentPath, string key, float x, ref float y, float w, ThemeSpec theme, Action onPick)
        {
            float rowH = 56.0f;
            if (!IsRowVisible(y, rowH)) { y += rowH + 6.0f; return; }
            _renderer.DrawLine(x, y + rowH, x + w, y + rowH, Color.FromArgb(20, 255, 255, 255), 1.0f);
            float btnW = 78.0f;
            float openW = 60.0f;
            float textW = Math.Max(120.0f, w - btnW - openW - 22.0f);
            _renderer.DrawTextStr(title, new RectangleF(x + 2, y + 6, textW, 20), 11.2f, true, theme.TextPrimary);
            _renderer.DrawTextStr(currentPath, new RectangleF(x + 2, y + 28, textW, 18), 9.0f, false, theme.TextMuted, mono: true);

            var openR = new RectangleF(x + w - openW - btnW - 8.0f, y + 13, openW, 28);
            float openHov = GetHover($"stor-o-{key}", _renderer.IsHovered(openR, _mouseX, _mouseY));
            _renderer.FillRoundedRect(openR, 7, Color.FromArgb((int)(18 + 14 * openHov), 255, 255, 255));
            _renderer.DrawTextStr("Open", openR, 9.6f, false, theme.TextMuted, hAlign: StringAlignment.Center);
            if (ControlVisible(openR))
                _renderer.AddHitRegion($"stor-o-{key}", openR, () =>
                {
                    try { Directory.CreateDirectory(currentPath); System.Diagnostics.Process.Start("explorer.exe", $"\"{currentPath}\""); } catch { }
                });

            var pickR = new RectangleF(x + w - btnW, y + 13, btnW, 28);
            float pickHov = GetHover($"stor-p-{key}", _renderer.IsHovered(pickR, _mouseX, _mouseY));
            _renderer.FillRoundedRect(pickR, 7, Color.FromArgb((int)(26 + 16 * pickHov), 255, 255, 255));
            _renderer.DrawTextStr("Change...", pickR, 9.6f, true, theme.TextPrimary, hAlign: StringAlignment.Center);
            if (ControlVisible(pickR))
                _renderer.AddHitRegion($"stor-p-{key}", pickR, onPick);

            y += rowH + 6.0f;
        }

        private void PickStorageDirectory(string description, string currentPath, Action<string> onValid)
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = description,
                SelectedPath = Directory.Exists(currentPath) ? currentPath : ConfigManager.GetDefaultDownloadsRoot(),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };
            if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
                return;

            string chosen = dlg.SelectedPath;
            if (ConfigManager.TryValidateWritableDirectory(chosen, out bool blocked, out string err))
            {
                _storageBlockedPath = "";
                _storageBlockedMsg = "";
                _storageBlockedRetry = null;
                onValid?.Invoke(chosen);
                RenderNow();
            }
            else
            {
                _storageBlockedPath = chosen;
                _storageBlockedMsg = blocked
                    ? "Controlled Folder Access prevented writing here. Pick another drive/folder or allow meniq.exe in Defender."
                    : err;
                _storageBlockedRetry = () => PickStorageDirectory(description, currentPath, onValid);
                RenderNow();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float lx = e.X / _uiScale;
            float ly = e.Y / _uiScale;
            _mouseX = lx;
            _mouseY = ly;
            if (e.Button == MouseButtons.Left && _searchFocused &&
                !SearchFieldRect.Contains(lx, ly))
            {
                _searchFocused = false;
                _lastAnimMs = Environment.TickCount64;
                if (!_animTimer.Enabled) _animTimer.Start();
                RequestRender();
            }
            bool handled = false;
            if (e.Button == MouseButtons.Right && _state.ActiveSettingsCat == SettingsCategory.Widgets)
            {
                string hId = _renderer.HoverId(lx, ly);
                if (!string.IsNullOrEmpty(hId) && hId.StartsWith("wcard-", StringComparison.Ordinal))
                {
                    string wid = hId.Substring(6);
                    _state.TogglePinnedNotchWidget(wid);
                    NotifyChanged();
                    RenderNow();
                    return;
                }
            }
            if (e.Button == MouseButtons.Left && _maxScroll > 1.0f && !_scrollTrackRect.IsEmpty && _scrollTrackRect.Contains(lx, ly))
            {
                if (ly >= _scrollThumbRect.Top - 4.0f && ly <= _scrollThumbRect.Bottom + 4.0f)
                {
                    _draggingScrollbar = true;
                    _scrollBarDragOffsetY = ly - _scrollThumbRect.Top;
                }
                else
                {
                    float availTrack = Math.Max(1.0f, _scrollTrackRect.Height - _scrollThumbRect.Height);
                    float ratio = Math.Clamp((ly - _scrollTrackRect.Top - _scrollThumbRect.Height * 0.5f) / availTrack, 0.0f, 1.0f);
                    _scrollTarget = ratio * _maxScroll;
                    _scrollShown = _scrollTarget;
                    _scrollSpring.Snap(_scrollShown);
                    _draggingScrollbar = true;
                    _scrollBarDragOffsetY = _scrollThumbRect.Height * 0.5f;
                }
                Capture = true;
                RenderNow();
                return;
            }
            if (e.Button == MouseButtons.Left && _state.ActiveSettingsCat == SettingsCategory.Widgets)
            {
                if (!_wheelRect.IsEmpty)
                {
                    float cx = _wheelRect.X + _wheelRect.Width * 0.5f;
                    float cy = _wheelRect.Y + _wheelRect.Height * 0.5f;
                    float r = _wheelRect.Width * 0.5f + 4.0f;
                    if ((lx - cx) * (lx - cx) + (ly - cy) * (ly - cy) <= r * r)
                    {
                        _draggingWheel = true;
                        Capture = true;
                        UpdateWheelFromPoint(lx, ly);
                        RenderNow();
                        return;
                    }
                }
                if (!_valBarRect.IsEmpty && lx >= _valBarRect.X - 6 && lx <= _valBarRect.Right + 6 && ly >= _valBarRect.Y - 8 && ly <= _valBarRect.Bottom + 8)
                {
                    _draggingValBar = true;
                    Capture = true;
                    UpdateValBarFromPoint(lx);
                    RenderNow();
                    return;
                }
            }
            if (e.Button == MouseButtons.Left && _state.ActiveSettingsCat == SettingsCategory.Island)
            {
                // Pick up an enabled Notch Module by its 6-dot grip handle (or row body outside buttons)
                foreach (var slot in _moduleDragSlots)
                {
                    var dragZone = new RectangleF(slot.RowRect.X, slot.RowRect.Y, slot.RowRect.Width - 124.0f, slot.RowRect.Height);
                    if (dragZone.Contains(lx, ly))
                    {
                        _dragModulePid = slot.Pid;
                        _dragModuleOffsetY = ly - slot.RowRect.Y;
                        _dragModuleCurY = slot.RowRect.Y;
                        _dragModuleTargetY = slot.RowRect.Y;
                        _dragModuleName = slot.Name;
                        _dragModuleSub = slot.Sub;
                        Capture = true;
                        Cursor = Cursors.SizeNS;
                        _lastAnimMs = Environment.TickCount64;
                        if (!_animTimer.Enabled) _animTimer.Start();
                        RenderNow();
                        return;
                    }
                }
            }
            try { handled = _renderer.DispatchClick(lx, ly); }
            catch { /* never let a control action crash the window */ }
            if (handled)
            {
                if (!string.IsNullOrEmpty(_renderer.ActiveDragId))
                {
                    _isDraggingSettingSlider = true;
                    Capture = true;
                }
                WakeSettingsAnimation();
                if (Visible) RenderNow();
                return;
            }
            if (_langDropdownOpen)
            {
                _langDropdownOpen = false;
                RenderNow();
                return;
            }
            if (e.Button == MouseButtons.Left && ly < TopBarHeight && lx < LogicalWidth - 44)
            {
                Point pt = Cursor.Position;
                _dragOffX = pt.X - Left;
                _dragOffY = pt.Y - Top;
                _draggingTitlebar = true;
                Capture = true;
            }
        }

        private long _lastHoverPaintMs = 0;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float lx = e.X / _uiScale;
            float ly = e.Y / _uiScale;
            _mouseX = lx;
            _mouseY = ly;
            if (_draggingTitlebar)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingTitlebar = false;
                    if (Capture) Capture = false;
                    _bgCacheBounds = Rectangle.Empty;
                _bgCacheSceneEpoch = -1;
                    RequestRender();
                    return;
                }
                Point pt = Cursor.Position;
                Location = new Point(pt.X - _dragOffX, pt.Y - _dragOffY);
                return;
            }
            long now = Environment.TickCount64;
            if (_draggingScrollbar)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0 || _maxScroll <= 1.0f)
                {
                    _draggingScrollbar = false;
                    if (Capture) Capture = false;
                    return;
                }
                float availTrack = Math.Max(1.0f, _scrollTrackRect.Height - _scrollThumbRect.Height);
                float ratio = Math.Clamp((ly - _scrollTrackRect.Top - _scrollBarDragOffsetY) / availTrack, 0.0f, 1.0f);
                _scrollTarget = ratio * _maxScroll;
                _scrollShown = _scrollTarget;
                _scrollSpring.Snap(_scrollShown);
                _scrollBarFade = 1.0f;
                if (now - _lastHoverPaintMs >= 12) { _lastHoverPaintMs = now; RenderNow(); }
                return;
            }
            if (_draggingWheel)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingWheel = false;
                    if (Capture) Capture = false;
                    return;
                }
                UpdateWheelFromPoint(lx, ly);
                if (now - _lastHoverPaintMs >= 16) { _lastHoverPaintMs = now; RenderNow(); }
                return;
            }
            if (_draggingValBar)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _draggingValBar = false;
                    if (Capture) Capture = false;
                    return;
                }
                UpdateValBarFromPoint(lx);
                if (now - _lastHoverPaintMs >= 16) { _lastHoverPaintMs = now; RenderNow(); }
                return;
            }
            if (_dragModulePid.HasValue)
            {
                if ((e.Button & MouseButtons.Left) == 0 || (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _dragModulePid = null;
                    Cursor = Cursors.Default;
                    if (Capture) Capture = false;
                    NotifyChanged();
                    RenderNow();
                    return;
                }
                _dragModuleTargetY = ly - _dragModuleOffsetY;
                float dragMidY = _dragModuleTargetY + 26.0f;
                var order = _state.Settings.PanelOrder;
                int curPos = order.IndexOf(_dragModulePid.Value);
                if (curPos >= 0)
                {
                    int targetPos = curPos;
                    foreach (var slot in _moduleDragSlots)
                    {
                        float slotMid = slot.RowRect.Y + slot.RowRect.Height * 0.5f;
                        if (dragMidY < slotMid && slot.OrderPos < targetPos)
                            targetPos = slot.OrderPos;
                        else if (dragMidY > slotMid && slot.OrderPos > targetPos)
                            targetPos = slot.OrderPos;
                    }
                    if (targetPos != curPos && targetPos >= 0 && targetPos < order.Count)
                    {
                        PanelId movedPid = order[curPos];
                        order.RemoveAt(curPos);
                        order.Insert(targetPos, movedPid);
                        _onSettingsChanged?.Invoke();
                    }
                }
                if (now - _lastHoverPaintMs >= 16)
                {
                    _lastHoverPaintMs = now;
                    if (!_animTimer.Enabled) { _lastAnimMs = now; _animTimer.Start(); }
                    RenderNow();
                }
                return;
            }
            bool draggingControl = (e.Button & MouseButtons.Left) != 0 && !string.IsNullOrEmpty(_renderer.ActiveDragId);
            if (draggingControl)
            {
                _isDraggingSettingSlider = true;
                try { _renderer.DispatchDrag(lx, ly); }
                catch { }
                int minFrameMs = Math.Max(5, (int)MathF.Floor(1000.0f / Math.Max(60.0f, _settingsMonitorHz)) - 1);
                if (now - _lastHoverPaintMs >= minFrameMs)
                {
                    _lastHoverPaintMs = now;
                    WakeSettingsAnimation();
                    RenderNow();
                }
                return;
            }
            // Hover only: let the 60fps animation timer drive smooth hover easing
            // instead of double-rendering synchronously on every mouse move event.
            if (now - _lastHoverPaintMs >= 32)
            {
                _lastHoverPaintMs = now;
                if (!_animTimer.Enabled)
                {
                    _lastAnimMs = now;
                    _animTimer.Start();
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool wasDraggingSlider = _isDraggingSettingSlider || !string.IsNullOrEmpty(_renderer.ActiveDragId);
            _isDraggingSettingSlider = false;
            _renderer.ClearActiveDrag();
            bool wasDraggingTitle = _draggingTitlebar;
            bool wasDraggingMod = _dragModulePid.HasValue;
            _draggingTitlebar = false;
            _draggingScrollbar = false;
            _draggingWheel = false;
            _draggingValBar = false;
            _dragModulePid = null;
            Cursor = Cursors.Default;
            Capture = false;
            if (wasDraggingSlider)
            {
                _onSettingsChanged?.Invoke();
                RenderNow();
            }
            if (wasDraggingMod)
            {
                NotifyChanged();
                RenderNow();
            }
            if (wasDraggingTitle)
            {
                if (Width >= 600 && Height >= 400) _normalBounds = Bounds;
                _bgCacheBounds = Rectangle.Empty;
                _bgCacheSceneEpoch = -1;
                RequestRender();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_displayChangedHandler != null)
                {
                    try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= _displayChangedHandler; } catch { }
                    _displayChangedHandler = null;
                }
                FlushPendingSave();
                _saveTimer.Dispose();
                _settingsPacer?.Dispose();
                _settingsPacer = null;
                _animTimer.Dispose();
                _studioSyncTimer.Dispose();
                _dwmBacking.Dispose();
                _wheelBitmap?.Dispose();
                _bgCacheBitmap?.Dispose();
                try { _widgetPreviewForm?.Dispose(); } catch { }
                _widgetPreviewForm = null;
                _lyricsPreviewSurf?.Dispose();
                _lyricsPreviewSurf = null;
                _lyricsPreviewBmp?.Dispose();
                _lyricsPreviewBmp = null;
                _lyricsPreviewRenderer?.Dispose();
                _lyricsPreviewRenderer = null;
                DisposeStudioResources();
                _wheelBitmap = null;
                _bgCacheBitmap = null;
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }

        private string[] GetInstalledFontFamilies()
        {
            if (_installedFontFamilies != null) return _installedFontFamilies;
            var list = new List<string>();
            try
            {
                foreach (FontFamily ff in FontFamily.Families)
                {
                    if (!string.IsNullOrWhiteSpace(ff.Name))
                        list.Add(ff.Name);
                }
            }
            catch { }
            if (list.Count == 0) list.AddRange(new[] { "Segoe UI", "Inter", "Georgia", "Impact", "Consolas" });
            list.Sort(StringComparer.OrdinalIgnoreCase);
            _installedFontFamilies = list.ToArray();
            return _installedFontFamilies;
        }

        private void RenderLyricsStudioLiveBanner(float x, ref float y, float w, ThemeSpec theme)
        {
            int pw = Math.Clamp((int)MathF.Ceiling(w), 260, 680);
            int ph = 166;
            if (!IsRowVisible(y, ph + 10.0f)) { y += ph + 12.0f; return; }

            _lyricsPreviewRenderer ??= new LyricsStudioRenderer();
            if (_lyricsPreviewSurf == null || _lyricsPreviewBmp == null || _lyricsPreviewW != pw || _lyricsPreviewH != ph)
            {
                _lyricsPreviewSurf?.Dispose();
                _lyricsPreviewBmp?.Dispose();
                _lyricsPreviewBmp = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                _lyricsPreviewSurf = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
                _lyricsPreviewW = pw;
                _lyricsPreviewH = ph;
            }

            try
            {
                long pNow = Environment.TickCount64;
                bool isScrolling = MathF.Abs(_scrollTarget - _scrollShown) > 0.6f || MathF.Abs(_scrollSpring.Velocity) > 1.5f;
                bool allowTick = !isScrolling && ((pNow - _lastLyricsPreviewRenderMs >= 80) || !_studioSyncPending || _lastLyricsPreviewRenderMs == 0);
                if (allowTick)
                {
                    _lastLyricsPreviewRenderMs = pNow;
                    var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
                    float previewT = 3.9f + (Environment.TickCount64 % 8000) / 1000.0f * 0.1f;
                    _lyricsPreviewRenderer.RenderFrame(
                        _lyricsPreviewSurf.Canvas, pw, ph, 0.016f, previewT, _state,
                        cfg.FullscreenLayout, isFullscreen: false, transparentCanvas: false, showToolbarChrome: false,
                        new Point(-999, -999), 1, 0, batterySaverActive: false, hits: null, useSampleIfIdle: true);

                    var bd = _lyricsPreviewBmp.LockBits(new Rectangle(0, 0, pw, ph),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    try
                    {
                        using var pix = _lyricsPreviewSurf.PeekPixels();
                        if (pix != null)
                        {
                            var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
                            pix.ReadPixels(info, bd.Scan0, bd.Stride, 0, 0);
                        }
                    }
                    finally { _lyricsPreviewBmp.UnlockBits(bd); }
                }

                using var clip = _renderer.CreateIslandOrNotchPath(x, y, w, ph, 14.0f, 0, EdgePlacement.TopCenter);
                Region prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(clip, CombineMode.Intersect);
                _renderer.G.DrawImage(_lyricsPreviewBmp, new RectangleF(x, y, w, ph));
                _renderer.G.Clip = prevClip;
                _renderer.DrawRoundedRect(new RectangleF(x, y, w, ph), 14.0f, Color.FromArgb(62, 255, 255, 255), 1.0f);
            }
            catch { }
            y += ph + 14.0f;
        }

        private void RenderLyricsStudioSettingsPage(
            float paneX, ref float py, float paneW, AppSettings s, Color cardBg, Color hairline, ThemeSpec contentTheme)
        {
            var cfg = s.LyricsStudio ??= new LyricsStudioSettings();
            void ChangedStudioImmediate()
            {
                _studioSyncTimer.Stop();
                _studioSyncPending = false;
                LyricsWindowManager.SyncAll(_state);
                NotifyChanged();
            }
            void ChangedStudioDebounced()
            {
                _studioSyncPending = true;
                _studioSyncTimer.Stop();
                _studioSyncTimer.Start();
                NotifyChanged();
            }
            void ChangedStudio() => ChangedStudioImmediate();

            Section("LIVE STUDIO PREVIEW", paneX, ref py, contentTheme);
            RenderLyricsStudioLiveBanner(paneX, ref py, paneW, contentTheme);

            // Quick launch & timing offset strip (measured auto-wrapped pills, zero clipping/overflow)
            {
                float btnH = 30.0f;
                float gap = 8.0f;
                float bx = paneX;
                float rowY = py;
                void DrawActionBtn(string id, string lbl, bool active, float minWidth, Action click)
                {
                    float tw = _renderer.MeasureTextWidth(lbl, 9.8f, true);
                    float width = Math.Max(minWidth, tw + 20.0f);
                    if (bx > paneX + 0.5f && bx + width > paneX + paneW + 0.5f)
                    {
                        bx = paneX;
                        rowY += btnH + 7.0f;
                    }
                    var rect = new RectangleF(bx, rowY, width, btnH);
                    if (IsRowVisible(rowY, btnH))
                    {
                        float hov = GetHover(id, _renderer.IsHovered(rect, _mouseX, _mouseY));
                        Color fill = active ? contentTheme.Accent : Color.FromArgb((int)(24 + 22 * hov), 255, 255, 255);
                        _renderer.FillRoundedRect(rect, 9.0f, fill);
                        _renderer.DrawTextStr(lbl, rect, 9.8f, true,
                            active ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(rect)) _renderer.AddHitRegion(id, rect, click);
                    }
                    bx += width + gap;
                }

                DrawActionBtn("ls-fs", FullscreenLyricsForm.IsOpen ? "Close Fullscreen" : "Fullscreen Studio", FullscreenLyricsForm.IsOpen, 118.0f, () =>
                {
                    FullscreenLyricsForm.Toggle(_state);
                    RenderNow();
                });
                DrawActionBtn("ls-fl", cfg.FloatingEnabled ? "Floating: On" : "Floating Canvas", cfg.FloatingEnabled, 108.0f, () =>
                {
                    cfg.FloatingEnabled = !cfg.FloatingEnabled;
                    ChangedStudio();
                });
                DrawActionBtn("ls-ref", "Refetch Lyrics", false, 92.0f, () =>
                {
                    WindowsSystemHooks.ForceRefreshLyrics(_state);
                });
                int curOff = cfg.GetTrackOffsetMs(_state.Media.LyricsTrackKey);
                DrawActionBtn("ls-off-m", "-50ms", false, 48.0f, () => { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, -50); RenderNow(); });
                DrawActionBtn("ls-off-p", curOff == 0 ? "+50ms" : $"+50 ({curOff}ms)", false, 52.0f, () => { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, +50); RenderNow(); });
                py = rowY + btnH + 14.0f;
            }

            Section("1-CLICK AESTHETIC PRESETS", paneX, ref py, contentTheme);
            {
                (LyricsPresetId Id, string Name)[] presets =
                {
                    (LyricsPresetId.AppleLiquidGlass, "Apple Glass"),
                    (LyricsPresetId.KineticPop, "Kinetic Editorial"),
                    (LyricsPresetId.PosterBold, "Poster Bold"),
                    (LyricsPresetId.EditorialMinimal, "Editorial"),
                    (LyricsPresetId.RetroCrtSynth, "Retro CRT"),
                    (LyricsPresetId.AmbientDream, "Ambient Dream"),
                    (LyricsPresetId.FloatingMinimal, "Floating Minimal")
                };
                float gap = 6.0f;
                float chipH = 28.0f;
                float cx = paneX;
                float rowY = py;
                for (int i = 0; i < presets.Length; ++i)
                {
                    float tw = _renderer.MeasureTextWidth(presets[i].Name, 9.4f, true);
                    float wChip = Math.Max(78.0f, tw + 20.0f);
                    if (cx > paneX + 1.0f && cx + wChip > paneX + paneW + 0.5f)
                    {
                        cx = paneX;
                        rowY += chipH + 6.0f;
                    }
                    var pr = new RectangleF(cx, rowY, wChip, chipH);
                    if (IsRowVisible(rowY, chipH))
                    {
                        bool act = cfg.Preset == presets[i].Id;
                        float hov = GetHover($"ls-pr-{i}", _renderer.IsHovered(pr, _mouseX, _mouseY));
                        Color fill = act ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb((int)(20 + 18 * hov), 255, 255, 255);
                        _renderer.FillRoundedRect(pr, 9.0f, fill);
                        _renderer.DrawTextStr(presets[i].Name, pr, 9.4f, act,
                            act ? Color.FromArgb(255, 16, 16, 18) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        var cap = presets[i].Id;
                        if (ControlVisible(pr))
                            _renderer.AddHitRegion($"ls-pr-{i}", pr, () => { cfg.ApplyPreset(cap); ChangedStudio(); });
                    }
                    cx += wChip + gap;
                }
                py = rowY + chipH + 14.0f;
            }

            Section("DISPLAY MODES & LAYOUT", paneX, ref py, contentTheme);
            Segmented("Fullscreen layout", "Template for fullscreen studio", paneX, ref py, paneW,
                new[] { "Left Art", "Right Art", "Lyrics", "Art Only" },
                Math.Clamp((int)cfg.FullscreenLayout, 0, 3), "ls-fslay", contentTheme,
                idx => { cfg.FullscreenLayout = (LyricsLayoutTemplate)idx; ChangedStudio(); });

            Segmented("Floating layout", "Template for floating canvas", paneX, ref py, paneW,
                new[] { "Left", "Right", "Lyrics", "Art", "Strip" },
                Math.Clamp((int)cfg.FloatingLayout, 0, 4), "ls-fllay", contentTheme,
                idx => { cfg.FloatingLayout = (LyricsLayoutTemplate)idx; ChangedStudio(); });

            FlatToggleRow("Desktop wallpaper layer mode (WorkerW)",
                "Render ambient lyrics softly behind your desktop icons (survives Show Desktop).",
                paneX, ref py, paneW, cfg.DesktopLayerLyricsEnabled, "ls-desklayer", contentTheme, 64.0f, true,
                () => { cfg.DesktopLayerLyricsEnabled = !cfg.DesktopLayerLyricsEnabled; ChangedStudio(); });

            FlatToggleRow("Floating click-through mode (Ghost)",
                "Pass all mouse clicks directly through the floating lyrics window to apps underneath.",
                paneX, ref py, paneW, cfg.FloatingClickThrough, "ls-ct", contentTheme, 62.0f, cfg.FloatingEnabled,
                () => { cfg.FloatingClickThrough = !cfg.FloatingClickThrough; ChangedStudio(); });

            FlatToggleRow("Lock floating position & size",
                "Prevent accidental dragging or resizing of the floating canvas.",
                paneX, ref py, paneW, cfg.FloatingLocked, "ls-lock", contentTheme, 56.0f, cfg.FloatingEnabled,
                () => { cfg.FloatingLocked = !cfg.FloatingLocked; ChangedStudio(); });

            FlatSliderRow("Album art corner radius", "Roundedness of cover artwork", $"{(int)cfg.AlbumArtCornerRadius} px",
                paneX, ref py, paneW, (cfg.AlbumArtCornerRadius - 6.0f) / 38.0f, "ls-artrad", contentTheme,
                n => { cfg.AlbumArtCornerRadius = Math.Clamp(6.0f + MathF.Round(n * 38.0f), 6.0f, 44.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Album art ambient glow", "Soft aura behind cover artwork", $"{(int)(cfg.AlbumArtGlowIntensity * 100)}%",
                paneX, ref py, paneW, cfg.AlbumArtGlowIntensity, "ls-artglow", contentTheme,
                n => { cfg.AlbumArtGlowIntensity = Math.Clamp(n, 0.0f, 1.0f); ChangedStudioDebounced(); });

            FlatToggleRow("3D Album Art Tilt & Dynamic Transitions",
                "Subtle perspective parallax when hovering artwork and smooth palette crossfades.",
                paneX, ref py, paneW, cfg.AlbumArtTilt3D, "ls-tilt3d", contentTheme, 60.0f, true,
                () => { cfg.AlbumArtTilt3D = !cfg.AlbumArtTilt3D; ChangedStudio(); });

            Section("TYPOGRAPHY & LYRICS STYLE", paneX, ref py, contentTheme);
            {
                float rowH = 34.0f;
                if (IsRowVisible(py, rowH))
                {
                    _renderer.DrawTextStr("Font family", new RectangleF(paneX, py + 4, 150, 24), 11.4f, true, contentTheme.TextPrimary);
                    var fontBtn = new RectangleF(paneX + 160, py + 2, paneW - 234, 28);
                    var cycBtn = new RectangleF(fontBtn.Right + 6, py + 2, 68, 28);
                    float fHov = GetHover("ls-fnt-pick", _renderer.IsHovered(fontBtn, _mouseX, _mouseY));
                    _renderer.FillRoundedRect(fontBtn, 8, Color.FromArgb((int)(22 + 18 * fHov), 255, 255, 255));
                    _renderer.DrawTextStr(cfg.FontFamily, new RectangleF(fontBtn.X + 10, fontBtn.Y, fontBtn.Width - 20, fontBtn.Height),
                        10.2f, true, contentTheme.TextPrimary);
                    if (ControlVisible(fontBtn))
                        _renderer.AddHitRegion("ls-fnt-pick", fontBtn, () => { _fontPickerOpen = !_fontPickerOpen; RenderNow(); });

                    float cHov = GetHover("ls-fnt-next", _renderer.IsHovered(cycBtn, _mouseX, _mouseY));
                    _renderer.FillRoundedRect(cycBtn, 8, Color.FromArgb((int)(22 + 18 * cHov), 255, 255, 255));
                    _renderer.DrawTextStr("Next >", cycBtn, 9.6f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                    if (ControlVisible(cycBtn))
                    {
                        _renderer.AddHitRegion("ls-fnt-next", cycBtn, () =>
                        {
                            string[] fams = GetInstalledFontFamilies();
                            int cur = Array.FindIndex(fams, f => f.Equals(cfg.FontFamily, StringComparison.OrdinalIgnoreCase));
                            cfg.FontFamily = fams[(cur + 1 + fams.Length) % fams.Length];
                            ChangedStudio();
                        });
                    }
                }
                py += rowH + 6.0f;

                if (_fontPickerOpen)
                {
                    string[] allFams = GetInstalledFontFamilies();
                    string[] quickPicks = { "Segoe UI", "Inter", "Georgia", "Impact", "Consolas", "Nirmala UI", "Yu Gothic UI", "Malgun Gothic" };
                    string[] filteredFams = string.IsNullOrWhiteSpace(_fontSearchFilter)
                        ? allFams
                        : Array.FindAll(allFams, f => f.Contains(_fontSearchFilter, StringComparison.OrdinalIgnoreCase));
                    if (filteredFams.Length == 0) filteredFams = allFams;

                    int showCount = Math.Min(7, filteredFams.Length);
                    _fontPickerScroll = Math.Clamp(_fontPickerScroll, 0, Math.Max(0, filteredFams.Length - showCount));
                    float boxH = showCount * 24.0f + 92.0f;
                    if (IsRowVisible(py, boxH))
                    {
                        _renderer.FillRoundedRect(new RectangleF(paneX + 160, py, paneW - 160, boxH), 10, Color.FromArgb(242, 18, 19, 24));
                        float pX = paneX + 168.0f;
                        float pW = paneW - 176.0f;

                        // Filter button / Quick picks bar
                        var searchBtn = new RectangleF(pX, py + 7.0f, pW, 24.0f);
                        _renderer.FillRoundedRect(searchBtn, 6, Color.FromArgb(28, 255, 255, 255));
                        string sLabel = string.IsNullOrWhiteSpace(_fontSearchFilter) ? "Filter fonts... (click to type)" : $"Filter: {_fontSearchFilter} (click to edit)";
                        _renderer.DrawTextStr(sLabel, searchBtn, 9.0f, false, contentTheme.TextMuted);
                        if (ControlVisible(searchBtn))
                        {
                            _renderer.AddHitRegion("ls-fp-search", searchBtn, () =>
                            {
                                string next = TextPromptForm.Ask("Filter Installed Fonts", "Type part of font name (leave empty for all):", _fontSearchFilter);
                                if (next != null) { _fontSearchFilter = next.Trim(); _fontPickerScroll = 0; RenderNow(); }
                            });
                        }

                        // Script-safe Quick Picks strip
                        float qx = pX;
                        float qy = py + 35.0f;
                        for (int qi = 0; qi < quickPicks.Length && qi < 5; ++qi)
                        {
                            string qFam = quickPicks[qi];
                            var qr = new RectangleF(qx, qy, (pW - 16.0f) / 5.0f, 20.0f);
                            bool qSel = qFam.Equals(cfg.FontFamily, StringComparison.OrdinalIgnoreCase);
                            _renderer.FillRoundedRect(qr, 5, qSel ? Color.FromArgb(72, contentTheme.Accent.R, contentTheme.Accent.G, contentTheme.Accent.B) : Color.FromArgb(22, 255, 255, 255));
                            _renderer.DrawTextStr(qFam, qr, 8.2f, qSel, qSel ? contentTheme.Accent : contentTheme.TextMuted, hAlign: StringAlignment.Center);
                            if (ControlVisible(qr))
                                _renderer.AddHitRegion($"ls-fpq-{qi}", qr, () => { cfg.FontFamily = qFam; _fontPickerOpen = false; ChangedStudio(); });
                            qx += qr.Width + 4.0f;
                        }

                        for (int fi = 0; fi < showCount; ++fi)
                        {
                            string fam = filteredFams[_fontPickerScroll + fi];
                            var fr = new RectangleF(pX, py + 60 + fi * 24, pW, 22);
                            bool sel = fam.Equals(cfg.FontFamily, StringComparison.OrdinalIgnoreCase);
                            if (sel) _renderer.FillRoundedRect(fr, 6, Color.FromArgb(55, contentTheme.Accent.R, contentTheme.Accent.G, contentTheme.Accent.B));
                            _renderer.DrawTextStr(fam, fr, 9.5f, sel, sel ? contentTheme.Accent : contentTheme.TextPrimary);
                            if (ControlVisible(fr))
                                _renderer.AddHitRegion($"ls-fp-{fi}", fr, () => { cfg.FontFamily = fam; _fontPickerOpen = false; ChangedStudio(); });
                        }
                        var prevPage = new RectangleF(pX, py + 62 + showCount * 24, 70, 20);
                        var nextPage = new RectangleF(prevPage.Right + 8, prevPage.Y, 70, 20);
                        _renderer.FillRoundedRect(prevPage, 6, Color.FromArgb(26, 255, 255, 255));
                        _renderer.FillRoundedRect(nextPage, 6, Color.FromArgb(26, 255, 255, 255));
                        _renderer.DrawTextStr("< Prev", prevPage, 8.8f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        _renderer.DrawTextStr("More >", nextPage, 8.8f, true, contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(prevPage)) _renderer.AddHitRegion("ls-fpp", prevPage, () => { _fontPickerScroll = Math.Max(0, _fontPickerScroll - 7); RenderNow(); });
                        if (ControlVisible(nextPage)) _renderer.AddHitRegion("ls-fpn", nextPage, () => { _fontPickerScroll = Math.Min(Math.Max(0, filteredFams.Length - showCount), _fontPickerScroll + 7); RenderNow(); });
                    }
                    py += boxH + 10.0f;
                }
            }

            int[] weights = { 400, 600, 700, 900 };
            int wIdx = Array.IndexOf(weights, cfg.FontWeight); if (wIdx < 0) wIdx = 2;
            Segmented("Font weight", "Stroke thickness of lyrics", paneX, ref py, paneW,
                new[] { "Regular", "Semi", "Bold", "Black" }, wIdx, "ls-wt", contentTheme,
                idx => { cfg.FontWeight = weights[idx]; ChangedStudio(); });

            FlatToggleRow("Italic style", "Slant lyric typography smoothly", paneX, ref py, paneW,
                cfg.Italic, "ls-italic", contentTheme, 48.0f, true,
                () => { cfg.Italic = !cfg.Italic; ChangedStudio(); });

            Segmented("Text alignment", "Horizontal lyric anchoring", paneX, ref py, paneW,
                new[] { "Left", "Center", "Right" }, Math.Clamp((int)cfg.Alignment, 0, 2), "ls-align", contentTheme,
                idx => { cfg.Alignment = (LyricsAlignment)idx; ChangedStudio(); });

            FlatSliderRow("Font size", "Base lyric size in points", $"{(int)cfg.FontSize} pt",
                paneX, ref py, paneW, (cfg.FontSize - 18.0f) / 42.0f, "ls-fsz", contentTheme,
                n => { cfg.FontSize = Math.Clamp(18.0f + MathF.Round(n * 42.0f), 18.0f, 60.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Active line zoom scale", "Magnification of active singing line", $"{cfg.ActiveScale:F2}x",
                paneX, ref py, paneW, (cfg.ActiveScale - 1.0f) / 0.40f, "ls-scale", contentTheme,
                n => { cfg.ActiveScale = Math.Clamp(1.0f + n * 0.40f, 1.0f, 1.40f); ChangedStudioDebounced(); });

            FlatSliderRow("Letter spacing", "Extra horizontal tracking between characters", $"{cfg.LetterSpacing:F1} px",
                paneX, ref py, paneW, cfg.LetterSpacing / 8.0f, "ls-lsp", contentTheme,
                n => { cfg.LetterSpacing = Math.Clamp(MathF.Round(n * 80.0f) / 10.0f, 0.0f, 8.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Line spacing", "Vertical breathing room between lyric lines", $"{cfg.LineSpacing:F2}x",
                paneX, ref py, paneW, (cfg.LineSpacing - 1.05f) / 1.15f, "ls-lnsp", contentTheme,
                n => { cfg.LineSpacing = Math.Clamp(1.05f + n * 1.15f, 1.05f, 2.20f); ChangedStudioDebounced(); });

            FlatSliderRow("Active glow radius", "Soft halo luminance behind active words", $"{(int)cfg.GlowRadius} px",
                paneX, ref py, paneW, cfg.GlowRadius / 26.0f, "ls-glow", contentTheme,
                n => { cfg.GlowRadius = Math.Clamp(MathF.Round(n * 26.0f), 0.0f, 26.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Text outline stroke", "Crisp outline around lyrics over bright backgrounds", $"{cfg.TextStrokeWidth:F1} px",
                paneX, ref py, paneW, cfg.TextStrokeWidth / 3.5f, "ls-strk", contentTheme,
                n => { cfg.TextStrokeWidth = Math.Clamp(MathF.Round(n * 35.0f) / 10.0f, 0.0f, 3.5f); ChangedStudioDebounced(); });

            {
                (int Argb, string Name)[] swatches =
                {
                    (0, "Adaptive"), (unchecked((int)0xFFFFFFFF), "White"), (unchecked((int)0xFFFFF04A), "Pop Gold"),
                    (unchecked((int)0xFF66FFE8), "Cyber Mint"), (unchecked((int)0xFFFF88B8), "Rose"), (unchecked((int)0xFF8FB8FF), "Sky")
                };
                if (IsRowVisible(py, 36.0f))
                {
                    _renderer.DrawTextStr("Active text tint", new RectangleF(paneX, py + 4, 148, 24), 11.2f, true, contentTheme.TextPrimary);
                    float sx = paneX + 160.0f;
                    for (int si = 0; si < swatches.Length; ++si)
                    {
                        bool sel = cfg.ActiveColorArgb == swatches[si].Argb;
                        Color c = swatches[si].Argb == 0 ? contentTheme.Accent : Color.FromArgb(swatches[si].Argb);
                        var sr = new RectangleF(sx + si * 30.0f, py + 5.0f, 22.0f, 22.0f);
                        _renderer.FillCircle(sr.X + 11, sr.Y + 11, sel ? 8.5f : 10.0f, c);
                        if (sel) _renderer.DrawCircle(sr.X + 11, sr.Y + 11, 10.5f, Color.White, 1.6f);
                        int capArgb = swatches[si].Argb;
                        if (ControlVisible(sr))
                            _renderer.AddHitRegion($"ls-col-{si}", sr, () => { cfg.ActiveColorArgb = capArgb; ChangedStudio(); });
                    }
                }
                py += 40.0f;
            }

            int[] secWeights = { 400, 500, 700 };
            int swIdx = Array.IndexOf(secWeights, cfg.SecondaryFontWeight); if (swIdx < 0) swIdx = 1;
            Segmented("Secondary / translation weight", "Weight for romanized & translated sublines", paneX, ref py, paneW,
                new[] { "Regular", "Medium", "Bold" }, swIdx, "ls-secwt", contentTheme,
                idx => { cfg.SecondaryFontWeight = secWeights[idx]; ChangedStudio(); });

            Segmented("Text transform", "Casing transform applied to Latin lines", paneX, ref py, paneW,
                new[] { "Normal", "UPPER", "Title Case" }, Math.Clamp((int)cfg.TextTransform, 0, 2), "ls-case", contentTheme,
                idx => { cfg.TextTransform = (LyricsTextTransform)idx; ChangedStudio(); });

            FlatToggleRow("Gradient active text fill", "Blend active singing words smoothly into a secondary accent tint.",
                paneX, ref py, paneW, cfg.GradientTextFill, "ls-gradfill", contentTheme, 54.0f, true,
                () => { cfg.GradientTextFill = !cfg.GradientTextFill; ChangedStudio(); });

            Segmented("Display script", "Native script + phonetic romanization + translated subtitles", paneX, ref py, paneW,
                new[] { "Original", "+ Roman", "+ Trans", "All" },
                Math.Clamp((int)cfg.DisplayScriptMode, 0, 3), "ls-script", contentTheme,
                idx => { cfg.ApplyDisplayScriptMode((LyricsDisplayScriptMode)idx); ChangedStudio(); });

            FlatToggleRow("Show translated lyrics line", "Display secondary translated lyrics under main singing line when provided.",
                paneX, ref py, paneW, cfg.ShowTranslation, "ls-trans", contentTheme, 56.0f, true,
                () => { cfg.ShowTranslation = !cfg.ShowTranslation; ChangedStudio(); });

            FlatToggleRow("Show romanization / phonetic guide", "Auto-romanize Gurmukhi, Hindi, Japanese, Korean & Arabic phonetics when enabled.",
                paneX, ref py, paneW, cfg.ShowRomanization, "ls-roma", contentTheme, 56.0f, true,
                () => { cfg.ShowRomanization = !cfg.ShowRomanization; ChangedStudio(); });

            Section("EFFECTS & VISUAL SHADERS (SKSL)", paneX, ref py, contentTheme);
            FlatToggleRow("Word/syllable karaoke sweep + long-note glow", "Progressively light up each word/syllable from TTML/YRC/ELRC with sustained glow lift.",
                paneX, ref py, paneW, cfg.SyllableKaraokeEnabled, "ls-kar", contentTheme, 62.0f, true,
                () => { cfg.SyllableKaraokeEnabled = !cfg.SyllableKaraokeEnabled; cfg.LongNoteGlowEnabled = cfg.SyllableKaraokeEnabled; ChangedStudio(); });

            FlatSliderRow("Distance blur falloff", "Progressive depth-of-field blur on non-active lines", $"{cfg.DistanceBlurIntensity:F1}",
                paneX, ref py, paneW, cfg.DistanceBlurIntensity / 12.0f, "ls-dblur", contentTheme,
                n => { cfg.DistanceBlurIntensity = Math.Clamp(MathF.Round(n * 120.0f) / 10.0f, 0.0f, 12.0f); ChangedStudioDebounced(); });

            FlatSliderRow("3D perspective fan curve", "Curved arc swing across distant lyric rows", $"{(int)(cfg.PerspectiveTiltFan * 100)}%",
                paneX, ref py, paneW, cfg.PerspectiveTiltFan, "ls-fan", contentTheme,
                n => { cfg.PerspectiveTiltFan = Math.Clamp(n, 0.0f, 1.0f); ChangedStudioDebounced(); });

            FlatToggleRow("Adaptive chameleon album/wallpaper palette", "Automatically extract 4 gradient mesh colors from album cover or desktop wallpaper.",
                paneX, ref py, paneW, cfg.ChameleonPaletteMode, "ls-cham", contentTheme, 60.0f, true,
                () => { cfg.ChameleonPaletteMode = !cfg.ChameleonPaletteMode; ChangedStudio(); });

            FlatSliderRow("Fluid shader speed", "Domain-warped gradient velocity (0.5x offscreen GPU pass)", $"{cfg.FluidSpeed:F2}x",
                paneX, ref py, paneW, (cfg.FluidSpeed - 0.1f) / 2.9f, "ls-fspd", contentTheme,
                n => { cfg.FluidSpeed = Math.Clamp(0.1f + n * 2.9f, 0.1f, 3.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Atmospheric fog & particles", "Drifting bokeh mist and particles shader intensity", $"{(int)(cfg.FogParticlesIntensity * 100)}%",
                paneX, ref py, paneW, cfg.FogParticlesIntensity, "ls-fog", contentTheme,
                n => { cfg.FogParticlesIntensity = Math.Clamp(n, 0.0f, 1.0f); ChangedStudioDebounced(); });

            FlatToggleRow("Real-time WASAPI audio spectrum & beat pulse", "Demand-driven FFT spectrum bars & bass-reactive art pulse while playing.",
                paneX, ref py, paneW, cfg.ShowAudioSpectrum, "ls-spec", contentTheme, 60.0f, true,
                () => { cfg.ShowAudioSpectrum = !cfg.ShowAudioSpectrum; ChangedStudio(); });

            FlatToggleRow("Retro CRT monitor shader", "Enable SkSL barrel curvature, scanlines, and RGB phosphor aperture mask.",
                paneX, ref py, paneW, cfg.CrtEnabled, "ls-crt", contentTheme, 58.0f, true,
                () => { cfg.CrtEnabled = !cfg.CrtEnabled; ChangedStudio(); });

            FlatSliderRow("CRT curvature & scanline intensity", "Tube curve + horizontal scanline depth", $"{(int)(cfg.CrtScanlines * 100)}%",
                paneX, ref py, paneW, cfg.CrtScanlines, "ls-crtscan", contentTheme,
                n => { cfg.CrtScanlines = Math.Clamp(n, 0.0f, 1.0f); cfg.CrtCurvature = Math.Clamp(n * 0.28f, 0.0f, 0.28f); ChangedStudioDebounced(); });

            FlatSliderRow("Pixelation grid", "Retro mosaic pixel block size (0 = smooth)", cfg.PixelateSize < 1.5f ? "Off" : $"{(int)cfg.PixelateSize} px",
                paneX, ref py, paneW, cfg.PixelateSize / 16.0f, "ls-pix", contentTheme,
                n => { cfg.PixelateSize = Math.Clamp(MathF.Round(n * 16.0f), 0.0f, 16.0f); ChangedStudioDebounced(); });

            FlatSliderRow("Color palette quantization", "Bit-depth posterization (0 = full 24-bit color)", cfg.PaletteQuantizeLevels < 2 ? "Full" : $"{cfg.PaletteQuantizeLevels} lv",
                paneX, ref py, paneW, cfg.PaletteQuantizeLevels / 32.0f, "ls-quant", contentTheme,
                n => { int v = (int)MathF.Round(n * 32.0f); cfg.PaletteQuantizeLevels = v < 3 ? 0 : Math.Clamp(v, 3, 32); ChangedStudioDebounced(); });

            Section("SMART AUTO-BEHAVIOR & BATTERY", paneX, ref py, contentTheme);
            FlatToggleRow("Auto-hide floating canvas when paused", "Fades out and stops rendering completely when music is paused.",
                paneX, ref py, paneW, cfg.HideWhenPaused, "ls-hpause", contentTheme, 56.0f, true,
                () => { cfg.HideWhenPaused = !cfg.HideWhenPaused; ChangedStudio(); });

            FlatToggleRow("Auto-pause during fullscreen games & locked screen", "0% GPU/CPU usage whenever DirectX/Vulkan fullscreen apps run or PC locks.",
                paneX, ref py, paneW, cfg.PauseInFullscreenGames, "ls-hgame", contentTheme, 60.0f, true,
                () => { cfg.PauseInFullscreenGames = !cfg.PauseInFullscreenGames; ChangedStudio(); });

            FlatToggleRow("Battery saver mode (unplugged optimization)", "Automatically disables fog, particles, CRT shaders & WASAPI spectrum on battery.",
                paneX, ref py, paneW, cfg.BatterySaverMode, "ls-bsave", contentTheme, 62.0f, true,
                () => { cfg.BatterySaverMode = !cfg.BatterySaverMode; ChangedStudio(); });

            FlatSliderRow("AC power max framerate", "Frame cap while plugged in", $"{cfg.MaxFpsAC} FPS",
                paneX, ref py, paneW, (cfg.MaxFpsAC - 30.0f) / 114.0f, "ls-fpsac", contentTheme,
                n => { cfg.MaxFpsAC = Math.Clamp((int)MathF.Round(30.0f + n * 114.0f), 30, 144); ChangedStudioDebounced(); });

            FlatSliderRow("Battery max framerate", "Frame cap on battery power", $"{cfg.MaxFpsBattery} FPS",
                paneX, ref py, paneW, (cfg.MaxFpsBattery - 15.0f) / 45.0f, "ls-fpsbat", contentTheme,
                n => { cfg.MaxFpsBattery = Math.Clamp((int)MathF.Round(15.0f + n * 45.0f), 15, 60); ChangedStudioDebounced(); });
            py += 16.0f;
        }

        private void ApplyDesktopTemplateAndRefresh(DesktopTemplateSpec tpl)
        {
            if (tpl == null) return;
            DesktopTemplateService.ApplyTemplate(_state, tpl, recordUndo: true);
            AuxiliaryWindows.ApplySavedWidgetRecords(_state, _state.Settings.PinnedWidgets);
            AuxiliaryWindows.UpdateBottomTaskbar(_state);
            AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
            AuxiliaryWindows.UpdateProceduralWallpaper(_state);
            LyricsWindowManager.SyncAll(_state);
            NotifyChanged();
            RenderNow();
        }

        private void RenderDesktopTemplatesAndWallsSection(float paneX, ref float py, float paneW, AppSettings s, ThemeSpec contentTheme)
        {
            Section("DESKTOP TEMPLATES (1-CLICK SETUP)", paneX, ref py, contentTheme);

            // Top template toolbar (Save current / Import / Undo)
            {
                float bx = paneX;
                float rowY = py;
                const float btnH = 30.0f;
                const float gap = 8.0f;
                void ToolPill(string id, string lbl, bool accent, Action click)
                {
                    float tw = _renderer.MeasureTextWidth(lbl, 9.6f, true);
                    float w = Math.Max(92.0f, tw + 22.0f);
                    if (bx > paneX + 0.5f && bx + w > paneX + paneW + 0.5f) { bx = paneX; rowY += btnH + 7.0f; }
                    var rect = new RectangleF(bx, rowY, w, btnH);
                    if (IsRowVisible(rowY, btnH))
                    {
                        float hov = GetHover(id, _renderer.IsHovered(rect, _mouseX, _mouseY));
                        Color fill = accent ? Mix(contentTheme.Accent, Color.White, hov * 0.25f) : Color.FromArgb((int)(22 + 18 * hov), 255, 255, 255);
                        _renderer.FillRoundedRect(rect, 9.0f, fill);
                        _renderer.DrawTextStr(lbl, rect, 9.6f, true,
                            accent ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(rect)) _renderer.AddHitRegion(id, rect, click);
                    }
                    bx += w + gap;
                }

                ToolPill("tpl-save", "Save current setup", true, () =>
                {
                    string name = TextPromptForm.Ask("Save Desktop Template", "Template name:", "My meniq Setup");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var spec = DesktopTemplateService.CaptureCurrentAsTemplate(_state, name.Trim(), "Custom saved desktop template");
                        DesktopTemplateService.SaveCustomTemplate(spec);
                        s.ActiveDesktopTemplateId = spec.Id;
                        NotifyChanged();
                        RenderNow();
                    }
                });
                ToolPill("tpl-publish", "Publish to meniq Hub", true, () =>
                {
                    string name = TextPromptForm.Ask("Publish Setup to meniq Hub", "Template name:", "My meniq Setup");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        string tag = TextPromptForm.Ask("Publish Setup to meniq Hub", "Short tagline (optional):", "Clean liquid glass setup");
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            await DesktopTemplateService.PublishCurrentSetupToHubAsync(_state, name.Trim(), tag?.Trim() ?? "").ConfigureAwait(false);
                            IslandMainForm.InvokeOnUiThread(() => { if (!IsDisposed) RenderNow(); });
                        });
                        RenderNow();
                    }
                });
                ToolPill("tpl-import", "Import .meniqtemplate", false, () =>
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = "Import meniq Desktop Template",
                        Filter = "meniq Template (*.meniqtemplate;*.auratemplate;*.json)|*.meniqtemplate;*.auratemplate;*.json|All files (*.*)|*.*",
                        CheckFileExists = true
                    };
                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        var imp = DesktopTemplateService.ImportTemplateFile(dlg.FileName);
                        if (imp != null) ApplyDesktopTemplateAndRefresh(imp);
                    }
                });
                if (DesktopTemplateService.CanUndo)
                {
                    ToolPill("tpl-undo", "Undo previous layout", false, () =>
                    {
                        if (DesktopTemplateService.UndoLastTemplate(_state))
                        {
                            AuxiliaryWindows.ApplySavedWidgetRecords(_state, _state.Settings.PinnedWidgets);
                            AuxiliaryWindows.UpdateBottomTaskbar(_state);
                            AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                            AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                            LyricsWindowManager.SyncAll(_state);
                            NotifyChanged();
                            RenderNow();
                        }
                    });
                }
                ToolPill("tpl-browse", "Browse Online Templates", false, () =>
                {
                    try
                    {
                        string hubUrl = Services.DesktopTemplateService.ResolveHubUrl(_state);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(hubUrl) { UseShellExecute = true });
                    }
                    catch { }
                });
                ToolPill("tpl-sync-online", DesktopTemplateService.OnlineFetchInFlight ? "Syncing..." : "Sync Cloud Catalog", false, () =>
                {
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await DesktopTemplateService.FetchOnlineTemplatesAsync(_state).ConfigureAwait(false);
                        IslandMainForm.InvokeOnUiThread(() => { if (!IsDisposed) RenderNow(); });
                    });
                    RenderNow();
                });
                py = rowY + btnH + 12.0f;
            }

            // Curated + saved templates list (flat hairline rows, zero box clutter)
            var templates = DesktopTemplateService.GetAllTemplates();
            foreach (var tpl in templates)
            {
                bool active = string.Equals(s.ActiveDesktopTemplateId, tpl.Id, StringComparison.OrdinalIgnoreCase);
                const float rowH = 58.0f;
                if (IsRowVisible(py, rowH))
                {
                    string tag = tpl.IsBuiltIn ? "Built-in" : "Custom";
                    float textW = Math.Max(140.0f, paneW - 186.0f);
                    _renderer.DrawTextStr($"{tpl.Name}  \u00B7  {tag}", new RectangleF(paneX, py + 4, textW, 20), 11.2f, true,
                        active ? contentTheme.Accent : contentTheme.TextPrimary);
                    _renderer.DrawTextStr(tpl.Description ?? "", new RectangleF(paneX, py + 24, textW, 30), 9.2f, false,
                        contentTheme.TextMuted, noWrap: false);

                    var expRect = new RectangleF(paneX + paneW - 172, py + 12, 74, 28);
                    float expHov = GetHover($"tpl-exp-{tpl.Id}", _renderer.IsHovered(expRect, _mouseX, _mouseY));
                    _renderer.FillRoundedRect(expRect, 8.0f, Color.FromArgb((int)(18 + 16 * expHov), 255, 255, 255));
                    _renderer.DrawTextStr("Export", expRect, 9.4f, false, contentTheme.TextMuted, hAlign: StringAlignment.Center);
                    if (ControlVisible(expRect))
                    {
                        var capExp = tpl;
                        _renderer.AddHitRegion($"tpl-exp-{tpl.Id}", expRect, () =>
                        {
                            using var dlg = new SaveFileDialog
                            {
                                Title = "Export Desktop Template",
                                Filter = "meniq Template (*.meniqtemplate;*.auratemplate)|*.meniqtemplate;*.auratemplate|JSON (*.json)|*.json",
                                FileName = $"{capExp.Id}.meniqtemplate"
                            };
                            if (dlg.ShowDialog() == DialogResult.OK)
                                DesktopTemplateService.ExportTemplateFile(capExp, dlg.FileName);
                        });
                    }

                    var appRect = new RectangleF(paneX + paneW - 90, py + 12, 90, 28);
                    float appHov = GetHover($"tpl-app-{tpl.Id}", _renderer.IsHovered(appRect, _mouseX, _mouseY));
                    Color appBg = active ? contentTheme.Accent : Color.FromArgb((int)(28 + 20 * appHov), 255, 255, 255);
                    _renderer.FillRoundedRect(appRect, 8.0f, appBg);
                    _renderer.DrawTextStr(active ? "Active" : "Apply", appRect, 9.6f, true,
                        active ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                    if (ControlVisible(appRect))
                    {
                        var capTpl = tpl;
                        _renderer.AddHitRegion($"tpl-app-{tpl.Id}", appRect, () => ApplyDesktopTemplateAndRefresh(capTpl));
                    }
                }
                py += rowH;
                _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                py += 6.0f;
            }

            py += 8.0f;
            var onlineList = DesktopTemplateService.GetOnlineTemplatesSnapshot();
            if (onlineList.Count > 0 || !string.IsNullOrWhiteSpace(DesktopTemplateService.OnlineStatusNote))
            {
                Section($"ONLINE 4K CATALOG ({onlineList.Count})", paneX, ref py, contentTheme);
                if (!string.IsNullOrWhiteSpace(DesktopTemplateService.OnlineStatusNote))
                {
                    _renderer.DrawTextStr(DesktopTemplateService.OnlineStatusNote, new RectangleF(paneX, py, paneW, 18), 9.2f, false, contentTheme.TextMuted);
                    py += 22.0f;
                }
                foreach (var ot in onlineList)
                {
                    bool act = string.Equals(s.ActiveDesktopTemplateId, ot.Id, StringComparison.OrdinalIgnoreCase);
                    const float rowH = 52.0f;
                    if (IsRowVisible(py, rowH))
                    {
                        float textW = Math.Max(140.0f, paneW - 102.0f);
                        _renderer.DrawTextStr($"{ot.Name}  \u00B7  {ot.Category}", new RectangleF(paneX, py + 4, textW, 20), 10.6f, true,
                            act ? contentTheme.Accent : contentTheme.TextPrimary);
                        _renderer.DrawTextStr(ot.Tagline ?? "", new RectangleF(paneX, py + 24, textW, 24), 8.8f, false, contentTheme.TextMuted);
                        var appRect = new RectangleF(paneX + paneW - 90, py + 11, 90, 28);
                        float appHov = GetHover($"tpl-onl-{ot.Id}", _renderer.IsHovered(appRect, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(appRect, 8.0f, act ? contentTheme.Accent : Color.FromArgb((int)(28 + 20 * appHov), 255, 255, 255));
                        _renderer.DrawTextStr(act ? "Active" : "Apply", appRect, 9.6f, true,
                            act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(appRect) && ot.Spec != null)
                        {
                            var capSpec = ot.Spec;
                            _renderer.AddHitRegion($"tpl-onl-{ot.Id}", appRect, () =>
                            {
                                _ = DesktopTemplateService.ApplyTemplateFromHubPayloadAwaitableAsync(
                                    _state,
                                    capSpec.Id,
                                    System.Text.Json.JsonSerializer.Serialize(capSpec));
                            });
                        }
                    }
                    py += rowH;
                    _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                    py += 6.0f;
                }
                py += 8.0f;
            }
            Section("LIVE INTERACTIVE SHADERS (10)", paneX, ref py, contentTheme);
            {
                float bx = paneX;
                float rowY = py;
                const float chipH = 29.0f;
                const float gap = 8.0f;
                bool offAct = string.IsNullOrWhiteSpace(s.LiveShaderId) && s.ProceduralWallpaperTheme == 0 && !s.LiveVideoWallpaperEnabled;
                {
                    var offRc = new RectangleF(bx, rowY, 58.0f, chipH);
                    if (IsRowVisible(rowY, chipH))
                    {
                        float hov = GetHover("lw-off", _renderer.IsHovered(offRc, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(offRc, 9.0f, offAct ? contentTheme.Accent : Color.FromArgb((int)(22 + 16 * hov), 255, 255, 255));
                        _renderer.DrawTextStr("Off", offRc, 9.5f, offAct, offAct ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(offRc))
                        {
                            _renderer.AddHitRegion("lw-off", offRc, () =>
                            {
                                s.LiveShaderId = "";
                                s.ProceduralWallpaperTheme = 0;
                                s.LiveVideoWallpaperEnabled = false;
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                                NotifyChanged();
                            });
                        }
                    }
                    bx += 58.0f + gap;
                }
                foreach (var lp in LiveWallpaperShaders.Presets)
                {
                    bool act = string.Equals(s.LiveShaderId, lp.Id, StringComparison.OrdinalIgnoreCase) && !s.LiveVideoWallpaperEnabled;
                    float tw = _renderer.MeasureTextWidth(lp.Name, 9.5f, act);
                    float w = Math.Max(74.0f, tw + 22.0f);
                    if (bx > paneX + 0.5f && bx + w > paneX + paneW + 0.5f) { bx = paneX; rowY += chipH + 7.0f; }
                    var rect = new RectangleF(bx, rowY, w, chipH);
                    if (IsRowVisible(rowY, chipH))
                    {
                        float hov = GetHover($"lw-sh-{lp.Id}", _renderer.IsHovered(rect, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(rect, 9.0f, act ? contentTheme.Accent : Color.FromArgb((int)(22 + 16 * hov), 255, 255, 255));
                        _renderer.DrawTextStr(lp.Name, rect, 9.5f, act, act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(rect))
                        {
                            var capLp = lp;
                            _renderer.AddHitRegion($"lw-sh-{lp.Id}", rect, () =>
                            {
                                s.LiveVideoWallpaperEnabled = false;
                                s.ProceduralWallpaperTheme = 0;
                                s.LiveShaderId = capLp.Id;
                                s.LiveShaderAccentA = capLp.AccentA;
                                s.LiveShaderAccentB = capLp.AccentB;
                                s.LiveShaderSpeed = capLp.DefaultSpeed;
                                s.ActiveBuiltInWallpaper = "";
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                                NotifyChanged();
                            });
                        }
                    }
                    bx += w + gap;
                }
                py = rowY + chipH + 12.0f;
            }

            Section("LIVE WALLPAPER PERFORMANCE", paneX, ref py, contentTheme);
            ToggleRow("Pause when maximized or fullscreen", "Drops strictly to 0% GPU & ~0% CPU whenever any app covers desktop.", paneX, ref py, paneW,
                s.LiveWallpaperPauseWhenCovered, "lw-pausecov", contentTheme, () =>
                {
                    s.LiveWallpaperPauseWhenCovered = !s.LiveWallpaperPauseWhenCovered;
                    s.PauseVideoWallpaperWhenCovered = s.LiveWallpaperPauseWhenCovered;
                    AuxiliaryWindows.WakeProceduralWallpaperIfNeeded();
                    NotifyChanged();
                });
            ToggleRow("Audio-reactive wallpaper pulse", "Subtle energy reaction synced to music playback", paneX, ref py, paneW,
                s.LiveWallpaperAudioReactive, "lw-audioreact", contentTheme, () => { s.LiveWallpaperAudioReactive = !s.LiveWallpaperAudioReactive; NotifyChanged(); });
            ToggleRow("Mouse-reactive parallax & ripples", "Zero-hook cursor parallax across desktop", paneX, ref py, paneW,
                s.LiveWallpaperMouseReactive, "lw-mousereact", contentTheme, () => { s.LiveWallpaperMouseReactive = !s.LiveWallpaperMouseReactive; NotifyChanged(); });
            FlatSliderRow("Shader animation speed", null, $"{s.LiveShaderSpeed:0.2}x", paneX, ref py, paneW,
                (Math.Clamp(s.LiveShaderSpeed, 0.25f, 2.0f) - 0.25f) / 1.75f, "lw-speed", contentTheme, n =>
                {
                    s.LiveShaderSpeed = Math.Clamp(0.25f + n * 1.75f, 0.25f, 2.0f);
                    NotifyChanged();
                });
            {
                (int Mode, string Title)[] batOpts = { (0, "30 FPS Smooth"), (1, "Static on Battery"), (2, "Saver Only") };
                _renderer.DrawTextStr("Battery behavior", new RectangleF(paneX, py + 4, 150, 20), 10.6f, true, contentTheme.TextPrimary);
                float ox = paneX + paneW - 318.0f;
                for (int bi = 0; bi < batOpts.Length; ++bi)
                {
                    var bo = batOpts[bi];
                    var bRc = new RectangleF(ox + bi * 106.0f, py, 102.0f, 26.0f);
                    bool sel = s.LiveWallpaperBatteryMode == bo.Mode;
                    _renderer.FillRoundedRect(bRc, 12.0f, sel ? contentTheme.Accent : Color.FromArgb(255, 22, 23, 27));
                    _renderer.DrawTextStr(bo.Title, bRc, 8.6f, sel, sel ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                    if (ControlVisible(bRc))
                    {
                        int capM = bo.Mode;
                        _renderer.AddHitRegion($"lw-bat-{bi}", bRc, () =>
                        {
                            s.LiveWallpaperBatteryMode = capM;
                            AuxiliaryWindows.WakeProceduralWallpaperIfNeeded();
                            NotifyChanged();
                        });
                    }
                }
                py += 34.0f;
            }

            Section("BUILT-IN AMBIENT THEMES (LEGACY)", paneX, ref py, contentTheme);
            {
                (int Id, string Label)[] shaderModes =
                {
                    (0, "Off"),
                    ((int)ProceduralWallpaperTheme.AuroraSilk, "Aurora Silk"),
                    ((int)ProceduralWallpaperTheme.ObsidianMesh, "Obsidian Mesh"),
                    ((int)ProceduralWallpaperTheme.CarbonMinimal, "Carbon Minimal"),
                    ((int)ProceduralWallpaperTheme.SunsetGrain, "Sunset Grain"),
                    ((int)ProceduralWallpaperTheme.DeepOcean, "Deep Ocean"),
                    ((int)ProceduralWallpaperTheme.AlbumChameleon, "Album Chameleon")
                };
                float bx = paneX;
                float rowY = py;
                const float chipH = 29.0f;
                const float gap = 8.0f;
                foreach (var sm in shaderModes)
                {
                    bool act = s.ProceduralWallpaperTheme == sm.Id && !s.LiveVideoWallpaperEnabled;
                    float tw = _renderer.MeasureTextWidth(sm.Label, 9.5f, act);
                    float w = Math.Max(56.0f, tw + 22.0f);
                    if (bx > paneX + 0.5f && bx + w > paneX + paneW + 0.5f) { bx = paneX; rowY += chipH + 7.0f; }
                    var rect = new RectangleF(bx, rowY, w, chipH);
                    if (IsRowVisible(rowY, chipH))
                    {
                        float hov = GetHover($"pw-sh-{sm.Id}", _renderer.IsHovered(rect, _mouseX, _mouseY));
                        Color fill = act ? contentTheme.Accent : Color.FromArgb((int)(22 + 16 * hov), 255, 255, 255);
                        _renderer.FillRoundedRect(rect, 9.0f, fill);
                        _renderer.DrawTextStr(sm.Label, rect, 9.5f, act,
                            act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(rect))
                        {
                            int capId = sm.Id;
                            _renderer.AddHitRegion($"pw-sh-{sm.Id}", rect, () =>
                            {
                                s.LiveVideoWallpaperEnabled = false;
                                s.ProceduralWallpaperTheme = capId;
                                s.ActiveBuiltInWallpaper = "";
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                                NotifyChanged();
                                RenderNow();
                            });
                        }
                    }
                    bx += w + gap;
                }
                py = rowY + chipH + 14.0f;
            }

            Section("BUILT-IN CRISP WALLPAPERS", paneX, ref py, contentTheme);
            {
                float bx = paneX;
                float rowY = py;
                const float chipH = 30.0f;
                const float gap = 8.0f;
                foreach (var bw in DesktopTemplateService.BuiltInWallpapers)
                {
                    bool act = s.ProceduralWallpaperTheme == 0 && !s.LiveVideoWallpaperEnabled &&
                               string.Equals(s.ActiveBuiltInWallpaper, bw.FileName, StringComparison.OrdinalIgnoreCase);
                    float tw = _renderer.MeasureTextWidth(bw.DisplayName, 9.5f, act);
                    float w = Math.Max(92.0f, tw + 22.0f);
                    if (bx > paneX + 0.5f && bx + w > paneX + paneW + 0.5f) { bx = paneX; rowY += chipH + 7.0f; }
                    var rect = new RectangleF(bx, rowY, w, chipH);
                    if (IsRowVisible(rowY, chipH))
                    {
                        float hov = GetHover($"bw-ch-{bw.FileName}", _renderer.IsHovered(rect, _mouseX, _mouseY));
                        Color fill = act ? contentTheme.Accent : Color.FromArgb((int)(22 + 16 * hov), 255, 255, 255);
                        _renderer.FillRoundedRect(rect, 9.0f, fill);
                        _renderer.DrawTextStr(bw.DisplayName, rect, 9.5f, act,
                            act ? ThemeSpec.AdaptiveInkForBackground(contentTheme.Accent) : contentTheme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(rect))
                        {
                            var capBw = bw;
                            _renderer.AddHitRegion($"bw-ch-{bw.FileName}", rect, () =>
                            {
                                s.ProceduralWallpaperTheme = 0;
                                s.LiveVideoWallpaperEnabled = false;
                                s.ActiveBuiltInWallpaper = capBw.FileName;
                                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                                AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                                string imgPath = DesktopTemplateService.GetBuiltInWallpaperPath(capBw.FileName);
                                if (!string.IsNullOrEmpty(imgPath))
                                    WallpaperService.ApplyImageFile(_state, imgPath);
                                NotifyChanged();
                                RenderNow();
                            });
                        }
                    }
                    bx += w + gap;
                }
                py = rowY + chipH + 16.0f;
            }
        }
    }
}
