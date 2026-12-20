using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    /// <summary>
    /// Anchored Apple/Linear-grade Quick Control Center popup positioned directly above the
    /// taskbar's Wi-Fi / Speaker / Battery cluster. Exposes live Wi-Fi, Bluetooth, Night Light,
    /// Focus Assist, Keep Awake, Mic Mute, Display Brightness, Master Volume, inline Audio
    /// Output Device switching, Battery status, and Power Mode cycling with cached optical glass.
    /// </summary>
    public sealed class QuickControlCenterForm : Form
    {
        private enum DrawerMode { None, Wifi, Bluetooth, Audio }

        private sealed class WifiNetItem
        {
            public string Ssid = "";
            public int Signal;
            public bool IsConnected;
            public bool IsSaved;
        }

        private sealed class BtDevItem
        {
            public string Name = "";
            public bool IsConnected;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS searchParams, ref BLUETOOTH_DEVICE_INFO deviceInfo);
        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO deviceInfo);
        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        private const int BaseW = 352;
        private const int CompactH = 420;
        private const int ExpandedH = 552;
        private const int NetDrawerH = 148;
        private const int Pad = 14;

        private readonly GlobalAppState _state;
        private readonly Action _onClosed;
        private readonly Action _onOpenSettings;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly Dictionary<string, float> _hover = new();
        private readonly Dictionary<string, float> _hoverTarget = new();
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 8 };

        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;
        private long _shownAtMs;
        private long _lastAnimTicks;
        private float _open01 = 1.0f;
        private DrawerMode _activeDrawer = DrawerMode.None;
        private float _drawerDrop01 = 0.0f;
        private float _drawerScrollY = 0.0f;
        private string _currentWifiSsid = "";
        private string _wifiStatusHint = "";
        private bool _wifiLoading = false;
        private bool _btLoading = false;
        private List<WifiNetItem> _wifiNetworks = new();
        private List<BtDevItem> _btDevices = new();
        private string _draggingSlider = "";
        private RectangleF _brightSliderRect = RectangleF.Empty;
        private RectangleF _volSliderRect = RectangleF.Empty;
        private float _visBright01 = -1.0f;
        private float _visVol01 = -1.0f;
        private int _lastSentBrightPct = -1;
        private int _lastSentVolPct = -1;

        private int _anchorCenterX;
        private int _barTopScreenY;
        private Rectangle _monitorBounds;
        private int _targetLeft;
        private int _targetTop;
        private byte _curAlpha = 255;

        public long LastHiddenMs { get; private set; }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

        public QuickControlCenterForm(GlobalAppState state, Action onClosed, Action onOpenSettings = null)
        {
            _state = state;
            _onClosed = onClosed;
            _onOpenSettings = onOpenSettings;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;

            _animTimer.Tick += (_, _) => StepAnimations();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => false;

        public void ShowAt(int centerScreenX, int barTopScreenY, Rectangle monitor)
        {
            _anchorCenterX = centerScreenX;
            _barTopScreenY = barTopScreenY;
            _monitorBounds = monitor;
            _activeDrawer = DrawerMode.None;
            _drawerDrop01 = 0.0f;
            _drawerScrollY = 0.0f;
            _wifiStatusHint = "";
            _draggingSlider = "";
            _visBright01 = Math.Clamp(_state.MonitorBrightness / 100.0f, 0.0f, 1.0f);
            _visVol01 = _state.MasterOutputMuted ? 0.0f : Math.Clamp(_state.MasterVolume / 100.0f, 0.0f, 1.0f);
            _lastSentBrightPct = (int)MathF.Round(_state.MonitorBrightness);
            _lastSentVolPct = (int)MathF.Round(_state.MasterVolume);

            // Refresh audio endpoints and current Wi-Fi SSID asynchronously without blocking popup reveal
            _ = Task.Run(() =>
            {
                try
                {
                    WindowsSystemHooks.RefreshAudioEndpoints(_state, force: true);
                    _currentWifiSsid = QueryCurrentSsid();
                    if (!IsDisposed && IsHandleCreated && Visible)
                        BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); }));
                }
                catch { }
            });

            ComputeBounds(out int lx, out int ly, out int w, out int h);
            _targetLeft = lx;
            _targetTop = ly;

            bool reduce = _state?.Settings?.ReduceMotion ?? false;
            _shownAtMs = Environment.TickCount64;
            _lastAnimTicks = Stopwatch.GetTimestamp();
            _open01 = reduce ? 1.0f : 0.0f;
            _curAlpha = (byte)(reduce ? 255 : 24);
            int startTop = reduce ? _targetTop : _targetTop + 10;

            Bounds = new Rectangle(_targetLeft, startTop, w, h);
            SkiaLiquidGlass.NotifySceneChanged();
            Show();
            Win32Layered.SetWindowPos(Handle, new IntPtr(-1), _targetLeft, startTop, w, h, 0x0040);
            try { SetForegroundWindow(Handle); Activate(); } catch { }
            try
            {
                int pref = 2;
                DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, sizeof(int));
            }
            catch { }

            RenderNow();
            if (!reduce) _animTimer.Start();
            else _animTimer.Stop();
        }

        private float CurrentDrawerTargetHeight()
            => _activeDrawer switch
            {
                DrawerMode.Wifi or DrawerMode.Bluetooth => NetDrawerH,
                DrawerMode.Audio => ExpandedH - CompactH,
                _ => 0.0f
            };

        private void ComputeBounds(out int left, out int top, out int width, out int height)
        {
            width = BaseW;
            float extra = CurrentDrawerTargetHeight() * _drawerDrop01;
            height = (int)MathF.Round(CompactH + extra);
            Rectangle mon = _monitorBounds.Width > 0 ? _monitorBounds : (Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
            left = Math.Clamp(_anchorCenterX - width / 2, mon.Left + 10, Math.Max(mon.Left + 10, mon.Right - width - 10));
            top = Math.Clamp(_barTopScreenY - height - 8, mon.Top + 10, Math.Max(mon.Top + 10, mon.Bottom - height - 10));
        }

        public void HidePopup()
        {
            _animTimer.Stop();
            _draggingSlider = "";
            if (Capture) Capture = false;
            if (!Visible) return;
            LastHiddenMs = Environment.TickCount64;
            Hide();
            try { _onClosed?.Invoke(); } catch { }
        }

        private void StepAnimations()
        {
            if (IsDisposed || !Visible) { _animTimer.Stop(); return; }
            long nowTs = Stopwatch.GetTimestamp();
            float dt = _lastAnimTicks > 0
                ? Math.Clamp((float)Stopwatch.GetElapsedTime(_lastAnimTicks, nowTs).TotalSeconds, 0.001f, 0.05f)
                : 0.012f;
            _lastAnimTicks = nowTs;

            bool moving = false;
            bool reduce = _state?.Settings?.ReduceMotion ?? false;
            float brightTarget = Math.Clamp(_state.MonitorBrightness / 100.0f, 0.0f, 1.0f);
            float volTarget = _state.MasterOutputMuted ? 0.0f : Math.Clamp(_state.MasterVolume / 100.0f, 0.0f, 1.0f);

            if (reduce)
            {
                _open01 = 1.0f;
                _drawerDrop01 = _activeDrawer != DrawerMode.None ? 1.0f : 0.0f;
                _visBright01 = brightTarget;
                _visVol01 = volTarget;
            }
            else
            {
                if (_open01 < 0.999f)
                {
                    float raw = Math.Clamp((Environment.TickCount64 - _shownAtMs) / 145.0f, 0.0f, 1.0f);
                    _open01 = 1.0f - MathF.Pow(1.0f - raw, 3.0f);
                    if (_open01 < 0.999f) moving = true;
                    else _open01 = 1.0f;
                }

                float dropTarget = _activeDrawer != DrawerMode.None ? 1.0f : 0.0f;
                if (MathF.Abs(_drawerDrop01 - dropTarget) > 0.003f)
                {
                    _drawerDrop01 += (dropTarget - _drawerDrop01) * (1.0f - MathF.Exp(-dt * 20.0f));
                    moving = true;
                }
                else
                {
                    _drawerDrop01 = dropTarget;
                }

                if (_draggingSlider == "bright")
                {
                    _visBright01 = brightTarget;
                }
                else if (MathF.Abs(_visBright01 - brightTarget) > 0.003f)
                {
                    _visBright01 += (brightTarget - _visBright01) * Math.Min(1.0f, dt * 28.0f);
                    moving = true;
                }
                else _visBright01 = brightTarget;

                if (_draggingSlider == "vol")
                {
                    _visVol01 = volTarget;
                }
                else if (MathF.Abs(_visVol01 - volTarget) > 0.003f)
                {
                    _visVol01 += (volTarget - _visVol01) * Math.Min(1.0f, dt * 28.0f);
                    moving = true;
                }
                else _visVol01 = volTarget;
            }

            foreach (var kv in _hoverTarget)
            {
                _hover.TryGetValue(kv.Key, out float cur);
                float next = reduce ? kv.Value : cur + (kv.Value - cur) * Math.Min(1.0f, dt * 18.0f);
                if (MathF.Abs(next - kv.Value) < 0.005f) next = kv.Value;
                else moving = true;
                _hover[kv.Key] = next;
            }

            ComputeBounds(out int lx, out int ly, out int w, out int h);
            _targetLeft = lx;
            _targetTop = ly;
            _curAlpha = (byte)Math.Clamp((int)MathF.Round(_open01 * 255.0f), 1, 255);
            int curTop = _targetTop + (int)MathF.Round((1.0f - _open01) * 10.0f);
            if (Left != _targetLeft || Top != curTop || Width != w || Height != h)
                Bounds = new Rectangle(_targetLeft, curTop, w, h);

            RenderNow();
            if (!moving) _animTimer.Stop();
        }

        private float GetHover(string key, bool hovered)
        {
            _hoverTarget[key] = hovered ? 1.0f : 0.0f;
            if (!_hover.TryGetValue(key, out float v)) { _hover[key] = 0.0f; return 0.0f; }
            return v;
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            _renderer.ClearHitRegions();

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            var panel = new RectangleF(1.0f, 1.0f, Width - 2.0f, Height - 2.0f);

            // Fast optical translucent backdrop (uses shared pre-baked 0.5MB wallpaper / occlusion check -> < 0.7ms per frame!)
            bool glass = false;
            if (!_state.Settings.DrawWithProcessor && theme.IsGlass)
            {
                using var gp = _renderer.CreateIslandOrNotchPath(panel.X, panel.Y, panel.Width, panel.Height, 16.0f, 0, EdgePlacement.TopCenter);
                var prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(gp, System.Drawing.Drawing2D.CombineMode.Replace);
                glass = _renderer.RenderLiquidGlassBackdrop(
                    new Rectangle(Left + 1, Top + 1, Math.Max(16, Width - 2), Math.Max(16, Height - 2)),
                    panel.X, panel.Y, panel.Width, panel.Height,
                    Math.Clamp(_state.Settings.GlassBlurRadius, 10.0f, 36.0f), _state.Settings.Theme,
                    cornerRadiusPx: 16.0f, cornerSheen: 0.0f, reuseWithoutCaptureMs: 240.0f);
                if (glass && !theme.IsLight)
                    _renderer.ApplyAdaptiveGlassLegibilityScrim(panel, 16.0f, _state.Settings.Theme, minAlpha: 54, maxAlpha: 180);
                else if (glass && theme.IsLight)
                    _renderer.FillRoundedRect(panel, 16.0f, Color.FromArgb(154, 244, 246, 250));
                _renderer.G.Clip = prevClip;
            }
            if (!glass)
                _renderer.FillRoundedRect(panel, 16.0f, theme.IsGlass ? Color.FromArgb(242, 12, 14, 19) : theme.Fill);
            _renderer.DrawRoundedRect(panel, 16.0f, theme.Edge, 1.0f);

            Color inkPrimary = theme.TextPrimary;
            Color inkMuted = theme.TextMuted;
            Color inkFaint = theme.TextFaint;
            Color tileIdle = theme.IsLight ? Color.FromArgb(22, 18, 20, 26) : Color.FromArgb(22, 255, 255, 255);
            Color tileBorder = theme.IsLight ? Color.FromArgb(30, 18, 20, 26) : Color.FromArgb(30, 255, 255, 255);
            Color tileActive = theme.Accent;
            Color tileActiveInk = ThemeSpec.AdaptiveInkForBackground(tileActive);

            float y = Pad;
            float innerW = Width - Pad * 2.0f;

            // Header
            _renderer.DrawTextStr("Control Center", new RectangleF(Pad + 2, y, 160, 18), 10.4f, true, inkPrimary);
            string netHint = _state.WifiEnabled ? "Connected" : "Offline";
            _renderer.DrawTextStr(netHint, new RectangleF(Width - Pad - 120, y, 118, 18), 8.6f, false, inkFaint, hAlign: StringAlignment.Far);
            y += 26.0f;

            // 2x3 Hardware Control Grid
            float colGap = 8.0f;
            float rowGap = 8.0f;
            float tileW = (innerW - colGap) * 0.5f;
            const float tileH = 44.0f;

            string wifiSub = !_state.WifiEnabled ? "Off" : (!string.IsNullOrWhiteSpace(_currentWifiSsid) ? _currentWifiSsid : "On");
            var tiles = new (string Id, string Icon, string Title, string Sub, bool Active, Action Toggle, DrawerMode ExpandMode)[]
            {
                ("qc-wifi", "wifi", "Wi-Fi", wifiSub, _state.WifiEnabled, () =>
                {
                    WindowsSystemHooks.SetWifiEnabled(_state, !_state.WifiEnabled);
                    if (!_state.WifiEnabled) _currentWifiSsid = "";
                    RenderNow();
                }, DrawerMode.Wifi),
                ("qc-bt", "bluetooth", "Bluetooth", _state.BluetoothEnabled ? "On" : "Off", _state.BluetoothEnabled, () =>
                {
                    WindowsSystemHooks.SetBluetoothEnabled(_state, !_state.BluetoothEnabled);
                    RenderNow();
                }, DrawerMode.Bluetooth),
                ("qc-night", "moon", "Night Light", _state.NightLightEnabled ? "Warm" : "Off", _state.NightLightEnabled, () =>
                {
                    bool next = !_state.NightLightEnabled;
                    _state.NightLightEnabled = next;
                    WindowsSystemHooks.SetNightLightEnabled(next);
                    RenderNow();
                }, DrawerMode.None),
                ("qc-dnd", "bell-off", "Focus Assist", _state.FocusModeEnabled ? "DND" : "Off", _state.FocusModeEnabled, () =>
                {
                    WindowsSystemHooks.SetFocusModeEnabled(_state, !_state.FocusModeEnabled);
                    RenderNow();
                }, DrawerMode.None),
                ("qc-awake", "coffee", "Keep Awake", FileMagicService.IsKeepAwakeActive ? FileMagicService.KeepAwakeShortLabel : "Off", FileMagicService.IsKeepAwakeActive, () =>
                {
                    FileMagicService.CycleKeepAwake(_state);
                    RenderNow();
                }, DrawerMode.None),
                ("qc-mic", "mic-off", "Mic Mute", _state.GlobalMicMuted ? "Muted" : "Live", _state.GlobalMicMuted, () =>
                {
                    WindowsSystemHooks.ToggleGlobalMicMute(_state);
                    RenderNow();
                }, DrawerMode.None),
            };

            float netDrawerH = (_activeDrawer is DrawerMode.Wifi or DrawerMode.Bluetooth) ? (NetDrawerH * _drawerDrop01) : 0.0f;
            for (int i = 0; i < tiles.Length; ++i)
            {
                int col = i % 2;
                int row = i / 2;
                float tx = Pad + col * (tileW + colGap);
                float ty = y + row * (tileH + rowGap) + (row >= 1 && netDrawerH > 1.0f ? netDrawerH : 0.0f);
                var tr = new RectangleF(tx, ty, tileW, tileH);
                var t = tiles[i];
                bool hasExpand = t.ExpandMode != DrawerMode.None;
                bool isExpanded = hasExpand && _activeDrawer == t.ExpandMode;
                float arrowW = hasExpand ? 32.0f : 0.0f;
                var mainRect = new RectangleF(tr.X, tr.Y, tr.Width - arrowW, tr.Height);
                var arrowRect = new RectangleF(tr.Right - arrowW, tr.Y, arrowW, tr.Height);
                float hov = GetHover(t.Id, (hasExpand ? mainRect : tr).Contains(_mouseX, _mouseY));
                float aHov = hasExpand ? GetHover($"{t.Id}-arr", arrowRect.Contains(_mouseX, _mouseY)) : 0.0f;

                Color bg = t.Active
                    ? Color.FromArgb(245, tileActive.R, tileActive.G, tileActive.B)
                    : Color.FromArgb(Math.Clamp(tileIdle.A + (int)(24 * Math.Max(hov, aHov)), 14, 72), tileIdle.R, tileIdle.G, tileIdle.B);
                _renderer.FillRoundedRect(tr, 12.0f, bg);
                _renderer.DrawRoundedRect(tr, 12.0f, t.Active ? tileActive : tileBorder, 1.0f);

                Color iconCol = t.Active ? tileActiveInk : inkPrimary;
                Color subCol = t.Active ? Color.FromArgb(200, tileActiveInk.R, tileActiveInk.G, tileActiveInk.B) : inkMuted;
                _renderer.DrawLucideIcon(t.Icon, tr.X + 18, tr.Y + tr.Height * 0.5f, 15.0f, iconCol);
                float textW = Math.Max(40.0f, tr.Width - 40.0f - arrowW);
                _renderer.DrawTextStr(t.Title, new RectangleF(tr.X + 34, tr.Y + 6, textW, 16), 9.6f, true, iconCol);
                _renderer.DrawTextStr(t.Sub, new RectangleF(tr.X + 34, tr.Y + 22, textW, 14), 8.2f, false, subCol);

                if (hasExpand)
                {
                    Color divCol = t.Active
                        ? Color.FromArgb(54, tileActiveInk.R, tileActiveInk.G, tileActiveInk.B)
                        : Color.FromArgb(36, 255, 255, 255);
                    _renderer.DrawLine(arrowRect.X, tr.Y + 10, arrowRect.X, tr.Bottom - 10, divCol, 1.0f);
                    if (aHov > 0.02f || isExpanded)
                    {
                        Color ahBg = t.Active
                            ? Color.FromArgb((int)(28 * Math.Max(aHov, isExpanded ? 0.8f : 0f)), tileActiveInk.R, tileActiveInk.G, tileActiveInk.B)
                            : Color.FromArgb((int)(26 * Math.Max(aHov, isExpanded ? 0.8f : 0f)), 255, 255, 255);
                        _renderer.FillRoundedRect(new RectangleF(arrowRect.X + 2, tr.Y + 3, arrowRect.Width - 5, tr.Height - 6), 9.0f, ahBg);
                    }
                    _renderer.DrawLucideIcon(isExpanded ? "chevron-down" : "chevron-right",
                        arrowRect.X + arrowRect.Width * 0.5f, arrowRect.Y + arrowRect.Height * 0.5f, 13.5f, iconCol);
                    DrawerMode capMode = t.ExpandMode;
                    _renderer.AddHitRegion($"{t.Id}-expand", arrowRect, () => ToggleDrawer(capMode));
                    _renderer.AddHitRegion(t.Id, mainRect, t.Toggle);
                }
                else
                {
                    _renderer.AddHitRegion(t.Id, tr, t.Toggle);
                }

                // Render Wi-Fi / Bluetooth inline drawer right below the top tile row
                if (i == 1 && netDrawerH > 12.0f)
                {
                    float dy = y + tileH + rowGap * 0.5f + 2.0f;
                    var listRect = new RectangleF(Pad, dy, innerW, netDrawerH - 8.0f);
                    DrawConnectivityDrawer(listRect, theme, inkPrimary, inkMuted, tileActive, tileBorder);
                }
            }

            y += 3 * tileH + 2 * rowGap + netDrawerH + 12.0f;

            // Brightness slider card
            if (_visBright01 < 0.0f) _visBright01 = Math.Clamp(_state.MonitorBrightness / 100.0f, 0.0f, 1.0f);
            DrawSliderCard(
                id: "bright",
                icon: "sun",
                title: "Display Brightness",
                value01: _visBright01,
                pctText: $"{(int)MathF.Round(_state.MonitorBrightness)}%",
                x: Pad, y: y, w: innerW,
                theme: theme, cardFill: tileIdle, cardBorder: tileBorder,
                out _brightSliderRect,
                onIconClick: null);
            y += 62.0f;

            // Master Volume slider card
            if (_visVol01 < 0.0f) _visVol01 = _state.MasterOutputMuted ? 0.0f : Math.Clamp(_state.MasterVolume / 100.0f, 0.0f, 1.0f);
            DrawSliderCard(
                id: "vol",
                icon: _state.MasterOutputMuted || _state.MasterVolume <= 0.5f ? "volume-x" : "volume-2",
                title: "Sound Output",
                value01: _visVol01,
                pctText: _state.MasterOutputMuted ? "Muted" : $"{(int)MathF.Round(_state.MasterVolume)}%",
                x: Pad, y: y, w: innerW,
                theme: theme, cardFill: tileIdle, cardBorder: tileBorder,
                out _volSliderRect,
                onIconClick: () =>
                {
                    WindowsSystemHooks.ToggleMasterOutputMute(_state, showPopup: false);
                    _visVol01 = _state.MasterOutputMuted ? 0.0f : Math.Clamp(_state.MasterVolume / 100.0f, 0.0f, 1.0f);
                    RenderNow();
                });
            y += 62.0f;

            // Audio output device selector row (cleanly above Footer)
            AudioEndpointInfo activeDev = null;
            List<AudioEndpointInfo> outDevs;
            lock (_state.SyncRoot)
            {
                outDevs = _state.AudioOutputDevices.ToList();
                activeDev = outDevs.FirstOrDefault(d => d.IsActive) ?? outDevs.FirstOrDefault();
            }
            string activeDevLabel = activeDev != null && !string.IsNullOrWhiteSpace(activeDev.ShortName)
                ? activeDev.ShortName
                : (activeDev?.FriendlyName ?? "System Default Speakers");

            var devBtn = new RectangleF(Pad, y, innerW, 34.0f);
            float devHov = GetHover("qc-dev-btn", devBtn.Contains(_mouseX, _mouseY));
            _renderer.FillRoundedRect(devBtn, 10.0f, Color.FromArgb(Math.Clamp(tileIdle.A + (int)(22 * devHov), 14, 72), tileIdle.R, tileIdle.G, tileIdle.B));
            _renderer.DrawRoundedRect(devBtn, 10.0f, tileBorder, 1.0f);
            _renderer.DrawLucideIcon("headphones", devBtn.X + 16, devBtn.Y + 17, 13.5f, inkMuted);
            _renderer.DrawTextStr(activeDevLabel, new RectangleF(devBtn.X + 30, devBtn.Y + 7, devBtn.Width - 62, 20), 9.2f, false, inkPrimary);
            _renderer.DrawLucideIcon(_activeDrawer == DrawerMode.Audio ? "chevron-up" : "chevron-down", devBtn.Right - 16, devBtn.Y + 17, 13.0f, inkMuted);
            _renderer.AddHitRegion("qc-dev-expand", devBtn, () => ToggleDrawer(DrawerMode.Audio));
            y += 40.0f;

            // Expandable Audio Output list
            float dropH = _activeDrawer == DrawerMode.Audio ? ((ExpandedH - CompactH) * _drawerDrop01) : 0.0f;
            if (dropH > 12.0f)
            {
                var listRect = new RectangleF(Pad, y, innerW, dropH - 6.0f);
                _renderer.FillRoundedRect(listRect, 10.0f, Color.FromArgb(theme.IsLight ? 24 : 20, 128, 128, 140));
                _renderer.DrawRoundedRect(listRect, 10.0f, tileBorder, 1.0f);

                var prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(new RectangleF(listRect.X + 2, listRect.Y + 2, listRect.Width - 4, listRect.Height - 4), System.Drawing.Drawing2D.CombineMode.Replace);
                const float itemH = 28.0f;
                float maxAudioScroll = Math.Max(0.0f, outDevs.Count * itemH - (listRect.Height - 8));
                _drawerScrollY = Math.Clamp(_drawerScrollY, 0.0f, maxAudioScroll);

                for (int i = 0; i < outDevs.Count; ++i)
                {
                    var d = outDevs[i];
                    var rowR = new RectangleF(listRect.X + 4, listRect.Y + 4 + i * itemH - _drawerScrollY, listRect.Width - 8, itemH - 2);
                    if (rowR.Bottom < listRect.Top || rowR.Top > listRect.Bottom) continue;
                    float rh = GetHover($"qc-adev-{i}", rowR.Contains(_mouseX, _mouseY));
                    if (d.IsActive || rh > 0.01f)
                    {
                        _renderer.FillRoundedRect(rowR, 7.0f,
                            d.IsActive
                                ? Color.FromArgb(42, tileActive.R, tileActive.G, tileActive.B)
                                : Color.FromArgb((int)(28 * rh), 255, 255, 255));
                    }
                    string dName = string.IsNullOrWhiteSpace(d.FriendlyName) ? d.ShortName : d.FriendlyName;
                    _renderer.DrawTextStr(dName, new RectangleF(rowR.X + 8, rowR.Y + 4, rowR.Width - 28, 18), 8.8f, d.IsActive, d.IsActive ? inkPrimary : inkMuted);
                    if (d.IsActive)
                        _renderer.FillCircle(rowR.Right - 10, rowR.Y + rowR.Height * 0.5f, 3.0f, tileActive);
                    string capId = d.Id;
                    _renderer.AddHitRegion($"qc-adev-{i}", rowR, () =>
                    {
                        WindowsSystemHooks.SwitchDefaultAudioDevice(_state, capId, isCapture: false);
                        _activeDrawer = DrawerMode.None;
                        RenderNow();
                        _lastAnimTicks = Stopwatch.GetTimestamp();
                        _animTimer.Start();
                    });
                }
                _renderer.G.Clip = prevClip;
            }

            // Footer: Battery status + Power mode pill + Lock + Settings (zero overlap!)
            float footY = Height - 44.0f;
            _renderer.DrawLine(Pad, footY - 6, Width - Pad, footY - 6, tileBorder, 1.0f);

            string battStr = _state.Telemetry.HasBattery
                ? $"{_state.Telemetry.BatteryPercent}% · {(_state.Telemetry.IsCharging ? "Charging" : "Battery")}"
                : "AC Power";
            _renderer.DrawTextStr(battStr, new RectangleF(Pad + 2, footY + 6, 134, 20), 8.8f, false, inkMuted);

            string[] powerModes = { "Eco", "Balanced", "Perf" };
            int pmIdx = Math.Clamp(_state.PowerModeIndex, 0, 2);
            var pmRect = new RectangleF(Pad + 138, footY + 3, 72, 26);
            float pmHov = GetHover("qc-pm", pmRect.Contains(_mouseX, _mouseY));
            _renderer.FillRoundedRect(pmRect, 8.0f, Color.FromArgb(Math.Clamp(tileIdle.A + (int)(22 * pmHov), 16, 72), tileIdle.R, tileIdle.G, tileIdle.B));
            _renderer.DrawRoundedRect(pmRect, 8.0f, tileBorder, 1.0f);
            _renderer.DrawTextStr(powerModes[pmIdx], pmRect, 8.6f, true, inkPrimary, hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("qc-pm", pmRect, () =>
            {
                WindowsSystemHooks.SetPowerMode(_state, (pmIdx + 1) % 3);
                RenderNow();
            });

            var lockRect = new RectangleF(Width - Pad - 64, footY + 2, 28, 28);
            float lockHov = GetHover("qc-lock", lockRect.Contains(_mouseX, _mouseY));
            _renderer.FillRoundedRect(lockRect, 8.0f, Color.FromArgb(Math.Clamp(tileIdle.A + (int)(24 * lockHov), 16, 72), tileIdle.R, tileIdle.G, tileIdle.B));
            _renderer.DrawLucideIcon("lock", lockRect.X + 14, lockRect.Y + 14, 13.0f, inkPrimary);
            _renderer.AddHitRegion("qc-lock", lockRect, () =>
            {
                HidePopup();
                try { LockWorkStation(); } catch { }
            });

            var gearRect = new RectangleF(Width - Pad - 30, footY + 2, 28, 28);
            float gearHov = GetHover("qc-gear", gearRect.Contains(_mouseX, _mouseY));
            _renderer.FillRoundedRect(gearRect, 8.0f, Color.FromArgb(Math.Clamp(tileIdle.A + (int)(24 * gearHov), 16, 72), tileIdle.R, tileIdle.G, tileIdle.B));
            _renderer.DrawLucideIcon("settings", gearRect.X + 14, gearRect.Y + 14, 13.5f, inkPrimary);
            _renderer.AddHitRegion("qc-gear", gearRect, () =>
            {
                HidePopup();
                try { _onOpenSettings?.Invoke(); } catch { }
            });

            _renderer.EndLayeredFrame(Handle, Location, _curAlpha);
        }

        private void ToggleDrawer(DrawerMode mode)
        {
            _activeDrawer = _activeDrawer == mode ? DrawerMode.None : mode;
            _drawerScrollY = 0.0f;
            _wifiStatusHint = "";
            if (_activeDrawer == DrawerMode.Audio)
                _ = Task.Run(() => WindowsSystemHooks.RefreshAudioEndpoints(_state, force: true));
            else if (_activeDrawer == DrawerMode.Wifi)
                RefreshWifiNetworksAsync();
            else if (_activeDrawer == DrawerMode.Bluetooth)
                RefreshBluetoothDevicesAsync();

            if (_state.Settings.ReduceMotion)
            {
                _drawerDrop01 = _activeDrawer != DrawerMode.None ? 1.0f : 0.0f;
                ComputeBounds(out int lx, out int ly, out int bw, out int bh);
                Bounds = new Rectangle(lx, ly, bw, bh);
                RenderNow();
            }
            else
            {
                _lastAnimTicks = Stopwatch.GetTimestamp();
                _animTimer.Start();
            }
        }

        private void DrawConnectivityDrawer(RectangleF listRect, ThemeSpec theme, Color inkPrimary, Color inkMuted, Color tileActive, Color tileBorder)
        {
            _renderer.FillRoundedRect(listRect, 11.0f, Color.FromArgb(theme.IsLight ? 24 : 20, 128, 128, 140));
            _renderer.DrawRoundedRect(listRect, 11.0f, tileBorder, 1.0f);

            bool isWifi = _activeDrawer == DrawerMode.Wifi;
            string hdr = isWifi ? "Wi-Fi Networks" : "Bluetooth Devices";
            if (isWifi && !string.IsNullOrEmpty(_wifiStatusHint)) hdr = _wifiStatusHint;

            _renderer.DrawTextStr(hdr, new RectangleF(listRect.X + 10, listRect.Y + 6, listRect.Width - 116, 18), 8.6f, true, inkPrimary);

            var refBtn = new RectangleF(listRect.Right - 96, listRect.Y + 4, 22, 20);
            float rHov = GetHover("qc-net-ref", refBtn.Contains(_mouseX, _mouseY));
            if (rHov > 0.02f) _renderer.FillRoundedRect(refBtn, 6.0f, Color.FromArgb((int)(28 * rHov), 255, 255, 255));
            _renderer.DrawLucideIcon("refresh-cw", refBtn.X + 11, refBtn.Y + 10, 11.0f, inkMuted);
            _renderer.AddHitRegion("qc-net-refresh", refBtn, () =>
            {
                if (isWifi) RefreshWifiNetworksAsync();
                else RefreshBluetoothDevicesAsync();
            });

            var setBtn = new RectangleF(listRect.Right - 70, listRect.Y + 4, 62, 20);
            float sHov = GetHover("qc-net-set", setBtn.Contains(_mouseX, _mouseY));
            _renderer.FillRoundedRect(setBtn, 6.0f, Color.FromArgb(18 + (int)(22 * sHov), 255, 255, 255));
            _renderer.DrawTextStr("Settings", setBtn, 7.8f, false, inkMuted, hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("qc-net-settings", setBtn, () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(isWifi ? "ms-settings:network-wifi" : "ms-settings:bluetooth") { UseShellExecute = true });
                }
                catch { }
            });

            var bodyRect = new RectangleF(listRect.X + 4, listRect.Y + 26, listRect.Width - 8, Math.Max(8, listRect.Height - 30));
            var prevClip = _renderer.G.Clip;
            _renderer.G.SetClip(bodyRect, System.Drawing.Drawing2D.CombineMode.Replace);
            const float itemH = 26.0f;

            if (isWifi)
            {
                if (!_state.WifiEnabled)
                {
                    _renderer.DrawTextStr("Wi-Fi is turned off", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else if (_wifiLoading && _wifiNetworks.Count == 0)
                {
                    _renderer.DrawTextStr("Scanning networks…", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else if (_wifiNetworks.Count == 0)
                {
                    _renderer.DrawTextStr("No networks found", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else
                {
                    float maxScroll = Math.Max(0.0f, _wifiNetworks.Count * itemH - bodyRect.Height);
                    _drawerScrollY = Math.Clamp(_drawerScrollY, 0.0f, maxScroll);
                    for (int i = 0; i < _wifiNetworks.Count; ++i)
                    {
                        var net = _wifiNetworks[i];
                        var rowR = new RectangleF(bodyRect.X, bodyRect.Y + i * itemH - _drawerScrollY, bodyRect.Width, itemH - 2);
                        if (rowR.Bottom < bodyRect.Top || rowR.Top > bodyRect.Bottom) continue;
                        float rh = GetHover($"qc-w-{i}", rowR.Contains(_mouseX, _mouseY));
                        if (net.IsConnected || rh > 0.01f)
                        {
                            _renderer.FillRoundedRect(rowR, 7.0f,
                                net.IsConnected
                                    ? Color.FromArgb(42, tileActive.R, tileActive.G, tileActive.B)
                                    : Color.FromArgb((int)(28 * rh), 255, 255, 255));
                        }
                        _renderer.DrawLucideIcon("wifi", rowR.X + 12, rowR.Y + rowR.Height * 0.5f, 11.5f, net.IsConnected ? tileActive : inkMuted);
                        _renderer.DrawTextStr(net.Ssid, new RectangleF(rowR.X + 26, rowR.Y + 3, rowR.Width - 86, 18), 8.8f, net.IsConnected, net.IsConnected ? inkPrimary : inkMuted);
                        string badge = net.IsConnected ? "Connected" : (net.IsSaved ? $"{net.Signal}%" : "New");
                        _renderer.DrawTextStr(badge, new RectangleF(rowR.Right - 64, rowR.Y + 3, 56, 18), 7.8f, false, net.IsConnected ? tileActive : inkMuted, hAlign: StringAlignment.Far);

                        var capNet = net;
                        _renderer.AddHitRegion($"qc-wifi-item-{i}", rowR, () => ConnectWifiNetwork(capNet));
                    }
                }
            }
            else
            {
                if (!_state.BluetoothEnabled)
                {
                    _renderer.DrawTextStr("Bluetooth is turned off", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else if (_btLoading && _btDevices.Count == 0)
                {
                    _renderer.DrawTextStr("Loading devices…", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else if (_btDevices.Count == 0)
                {
                    _renderer.DrawTextStr("No paired devices found", new RectangleF(bodyRect.X + 6, bodyRect.Y + 12, bodyRect.Width - 12, 20), 8.6f, false, inkMuted, hAlign: StringAlignment.Center);
                }
                else
                {
                    float maxScroll = Math.Max(0.0f, _btDevices.Count * itemH - bodyRect.Height);
                    _drawerScrollY = Math.Clamp(_drawerScrollY, 0.0f, maxScroll);
                    for (int i = 0; i < _btDevices.Count; ++i)
                    {
                        var dev = _btDevices[i];
                        var rowR = new RectangleF(bodyRect.X, bodyRect.Y + i * itemH - _drawerScrollY, bodyRect.Width, itemH - 2);
                        if (rowR.Bottom < bodyRect.Top || rowR.Top > bodyRect.Bottom) continue;
                        float rh = GetHover($"qc-bt-{i}", rowR.Contains(_mouseX, _mouseY));
                        if (dev.IsConnected || rh > 0.01f)
                        {
                            _renderer.FillRoundedRect(rowR, 7.0f,
                                dev.IsConnected
                                    ? Color.FromArgb(42, tileActive.R, tileActive.G, tileActive.B)
                                    : Color.FromArgb((int)(28 * rh), 255, 255, 255));
                        }
                        _renderer.DrawLucideIcon("bluetooth", rowR.X + 12, rowR.Y + rowR.Height * 0.5f, 11.5f, dev.IsConnected ? tileActive : inkMuted);
                        _renderer.DrawTextStr(dev.Name, new RectangleF(rowR.X + 26, rowR.Y + 3, rowR.Width - 94, 18), 8.8f, dev.IsConnected, dev.IsConnected ? inkPrimary : inkMuted);
                        string badge = dev.IsConnected ? "Connected" : "Paired";
                        _renderer.DrawTextStr(badge, new RectangleF(rowR.Right - 72, rowR.Y + 3, 64, 18), 7.8f, false, dev.IsConnected ? tileActive : inkMuted, hAlign: StringAlignment.Far);
                        _renderer.AddHitRegion($"qc-bt-item-{i}", rowR, () =>
                        {
                            try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
                        });
                    }
                }
            }
            _renderer.G.Clip = prevClip;
        }

        private void ConnectWifiNetwork(WifiNetItem net)
        {
            if (net == null || string.IsNullOrWhiteSpace(net.Ssid)) return;
            if (net.IsConnected) return;
            if (!net.IsSaved)
            {
                try { Process.Start(new ProcessStartInfo("ms-availablenetworks:") { UseShellExecute = true }); }
                catch
                {
                    try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
                }
                return;
            }
            _wifiStatusHint = $"Connecting to {net.Ssid}…";
            RenderNow();
            _ = Task.Run(() =>
            {
                try
                {
                    string safeName = net.Ssid.Replace("\"", "\\\"");
                    RunNetsh($"wlan connect name=\"{safeName}\"");
                }
                catch { }
                System.Threading.Thread.Sleep(1100);
                RefreshWifiNetworksAsync();
            });
        }

        private void RefreshWifiNetworksAsync()
        {
            _wifiLoading = true;
            _ = Task.Run(() =>
            {
                var found = new Dictionary<string, WifiNetItem>(StringComparer.OrdinalIgnoreCase);
                string curSsid = QueryCurrentSsid();
                try
                {
                    var saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string profOut = RunNetsh("wlan show profiles");
                    foreach (string raw in profOut.Split('\n'))
                    {
                        string line = raw.Trim();
                        int idx = line.IndexOf("All User Profile", StringComparison.OrdinalIgnoreCase);
                        if (idx < 0) continue;
                        int colon = line.IndexOf(':', idx);
                        if (colon >= 0)
                        {
                            string name = line.Substring(colon + 1).Trim();
                            if (!string.IsNullOrWhiteSpace(name)) saved.Add(name);
                        }
                    }

                    string netOut = RunNetsh("wlan show networks mode=bssid");
                    string activeSsid = "";
                    foreach (string raw in netOut.Split('\n'))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
                        {
                            int colon = line.IndexOf(':');
                            activeSsid = colon >= 0 ? line.Substring(colon + 1).Trim() : "";
                            if (!string.IsNullOrWhiteSpace(activeSsid) && !found.ContainsKey(activeSsid))
                            {
                                found[activeSsid] = new WifiNetItem
                                {
                                    Ssid = activeSsid,
                                    IsSaved = saved.Contains(activeSsid),
                                    IsConnected = string.Equals(activeSsid, curSsid, StringComparison.OrdinalIgnoreCase)
                                };
                            }
                        }
                        else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(activeSsid))
                        {
                            int colon = line.IndexOf(':');
                            if (colon >= 0)
                            {
                                string pct = line.Substring(colon + 1).Replace("%", "").Trim();
                                if (int.TryParse(pct, out int sig) && found.TryGetValue(activeSsid, out var item))
                                    item.Signal = Math.Max(item.Signal, sig);
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(curSsid) && !found.ContainsKey(curSsid))
                    {
                        found[curSsid] = new WifiNetItem { Ssid = curSsid, Signal = 100, IsConnected = true, IsSaved = true };
                    }
                }
                catch { }

                var ordered = found.Values
                    .OrderByDescending(n => n.IsConnected)
                    .ThenByDescending(n => n.IsSaved)
                    .ThenByDescending(n => n.Signal)
                    .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                _currentWifiSsid = curSsid;
                _wifiNetworks = ordered;
                _wifiLoading = false;
                _wifiStatusHint = "";
                try
                {
                    if (!IsDisposed && IsHandleCreated && Visible)
                        BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); }));
                }
                catch { }
            });
        }

        private void RefreshBluetoothDevicesAsync()
        {
            _btLoading = true;
            _ = Task.Run(() =>
            {
                var list = new List<BtDevItem>();
                try
                {
                    var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
                    {
                        dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                        fReturnAuthenticated = true,
                        fReturnRemembered = true,
                        fReturnUnknown = false,
                        fReturnConnected = true,
                        fIssueInquiry = false,
                        cTimeoutMultiplier = 0,
                        hRadio = IntPtr.Zero
                    };
                    var info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
                    IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref info);
                    if (hFind != IntPtr.Zero)
                    {
                        try
                        {
                            do
                            {
                                string nm = info.szName?.Trim() ?? "";
                                if (!string.IsNullOrWhiteSpace(nm))
                                    list.Add(new BtDevItem { Name = nm, IsConnected = info.fConnected });
                            }
                            while (BluetoothFindNextDevice(hFind, ref info));
                        }
                        finally { BluetoothFindDeviceClose(hFind); }
                    }
                }
                catch { }

                _btDevices = list
                    .OrderByDescending(d => d.IsConnected)
                    .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _btLoading = false;
                try
                {
                    if (!IsDisposed && IsHandleCreated && Visible)
                        BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); }));
                }
                catch { }
            });
        }

        private static string QueryCurrentSsid()
        {
            string txt = RunNetsh("wlan show interfaces");
            foreach (string raw in txt.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string ssid = line.Substring(colon + 1).Trim();
                        if (!string.IsNullOrWhiteSpace(ssid)) return ssid;
                    }
                }
            }
            return "";
        }

        private static string RunNetsh(string args)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });
                if (p == null) return "";
                string txt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                return txt;
            }
            catch { return ""; }
        }

        private void DrawSliderCard(
            string id, string icon, string title, float value01, string pctText,
            float x, float y, float w,
            ThemeSpec theme, Color cardFill, Color cardBorder,
            out RectangleF trackOut, Action onIconClick)
        {
            var card = new RectangleF(x, y, w, 54.0f);
            _renderer.FillRoundedRect(card, 12.0f, cardFill);
            _renderer.DrawRoundedRect(card, 12.0f, cardBorder, 1.0f);

            _renderer.DrawTextStr(title, new RectangleF(card.X + 12, card.Y + 5, card.Width - 68, 16), 8.6f, true, theme.TextMuted);
            _renderer.DrawTextStr(pctText, new RectangleF(card.Right - 64, card.Y + 5, 52, 16), 8.6f, true, theme.TextPrimary, hAlign: StringAlignment.Far, mono: true);

            var track = new RectangleF(card.X + 10, card.Y + 23, card.Width - 20, 22.0f);
            trackOut = track;
            _renderer.FillRoundedRect(track, 11.0f, theme.IsLight ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(36, 0, 0, 0));

            float fillW = Math.Max(22.0f, track.Width * Math.Clamp(value01, 0.0f, 1.0f));
            var fillR = new RectangleF(track.X, track.Y, Math.Min(track.Width, fillW), track.Height);
            _renderer.FillRoundedRect(fillR, 11.0f, Color.FromArgb(240, theme.Accent.R, theme.Accent.G, theme.Accent.B));

            var iconHit = new RectangleF(track.X, track.Y, 26.0f, track.Height);
            Color glyphCol = ThemeSpec.AdaptiveInkForBackground(theme.Accent);
            _renderer.DrawLucideIcon(icon, track.X + 12.5f, track.Y + track.Height * 0.5f, 12.5f, glyphCol);
            if (onIconClick != null)
                _renderer.AddHitRegion($"qc-ico-{id}", iconHit, onIconClick);
        }

        private void ApplySliderPoint(float lx)
        {
            if (_draggingSlider == "bright" && !_brightSliderRect.IsEmpty)
            {
                float norm = Math.Clamp((lx - _brightSliderRect.X) / Math.Max(1.0f, _brightSliderRect.Width), 0.0f, 1.0f);
                _visBright01 = norm;
                int nextPct = (int)MathF.Round(norm * 100.0f);
                if (nextPct != _lastSentBrightPct)
                {
                    _lastSentBrightPct = nextPct;
                    WindowsSystemHooks.SetMonitorBrightnessLevel(_state, nextPct, showPopup: false);
                }
                RenderNow();
            }
            else if (_draggingSlider == "vol" && !_volSliderRect.IsEmpty)
            {
                float norm = Math.Clamp((lx - _volSliderRect.X) / Math.Max(1.0f, _volSliderRect.Width), 0.0f, 1.0f);
                _visVol01 = norm;
                int nextPct = (int)MathF.Round(norm * 100.0f);
                if (nextPct != _lastSentVolPct)
                {
                    _lastSentVolPct = nextPct;
                    WindowsSystemHooks.SetMasterVolume(_state, nextPct, showPopup: false);
                }
                RenderNow();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouseX = e.X;
            _mouseY = e.Y;
            if (!string.IsNullOrEmpty(_draggingSlider))
            {
                ApplySliderPoint(e.X);
                return;
            }
            RenderNow();
            if (!_animTimer.Enabled) { _lastAnimTicks = Stopwatch.GetTimestamp(); _animTimer.Start(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _mouseX = e.X;
            _mouseY = e.Y;
            if (e.Button != MouseButtons.Left) { HidePopup(); return; }

            if (!_brightSliderRect.IsEmpty && _brightSliderRect.Contains(e.X, e.Y))
            {
                _draggingSlider = "bright";
                Capture = true;
                ApplySliderPoint(e.X);
                return;
            }
            if (!_volSliderRect.IsEmpty && _volSliderRect.Contains(e.X, e.Y))
            {
                if (e.X <= _volSliderRect.X + 24.0f)
                {
                    WindowsSystemHooks.ToggleMasterOutputMute(_state, showPopup: false);
                    _visVol01 = _state.MasterOutputMuted ? 0.0f : Math.Clamp(_state.MasterVolume / 100.0f, 0.0f, 1.0f);
                    RenderNow();
                    return;
                }
                _draggingSlider = "vol";
                Capture = true;
                ApplySliderPoint(e.X);
                return;
            }

            if (_renderer.DispatchClick(e.X, e.Y))
                RenderNow();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!string.IsNullOrEmpty(_draggingSlider))
            {
                _draggingSlider = "";
                if (Capture) Capture = false;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_activeDrawer != DrawerMode.None)
            {
                _drawerScrollY = Math.Max(0.0f, _drawerScrollY - e.Delta * 0.35f);
                RenderNow();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) HidePopup();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (Environment.TickCount64 - _shownAtMs < 180) return;
            HidePopup();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animTimer.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
