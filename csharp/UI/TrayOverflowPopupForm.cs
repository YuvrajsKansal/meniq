using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;

namespace OpenPixel.UI
{
    /// <summary>
    /// Sleek Windows 11-style System Tray overflow popup ("Show hidden icons" ^)
    /// anchored directly above the custom taskbar chevron. Combines live Shell_NotifyIcon
    /// entries from TrayIcons with running background tray mini-apps (Steam, Discord, Spotify,
    /// OBS, Wallpaper Engine, Lively, ShareX, etc.) so every background app is 1 click away.
    /// </summary>
    public sealed class TrayOverflowPopupForm : Form
    {
        private sealed class OverflowItem
        {
            public string Name = "";
            public Bitmap Icon;
            public bool OwnsIcon;
            public TrayEntry NativeTray;
            public int ProcessId;
            public string ExePath = "";
            public IntPtr MainHwnd = IntPtr.Zero;
            public bool IsMeniqSelf;
        }

        private static readonly HashSet<string> KnownTrayProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "steam", "discord", "spotify", "epicgameslauncher", "riotclientservices",
            "onedrive", "obs64", "sharex", "wallpaper32", "wallpaper64", "lively",
            "nvcontainer", "nvidia share", "nvidia overlay", "steelseriesgg", "lghub",
            "razer synapse 3", "icue", "qbittorrent", "telegram", "whatsapp", "slack",
            "ms-teams", "teams", "battle.net", "eadesktop", "ubisoftconnect", "tailscale-ipn",
            "parsec", "voicemeeter", "voicemeeterpro", "voicemeeter8", "hwinfo64",
            "msiafterburner", "fancontrol", "powertoys", "everything", "medal", "overwolf",
            "signal", "dropbox", "googledrivesync", "icloud", "nordvpn", "protonvpn",
            "mullvad-gui", "cloudflare warP", "flux", "earTrumpet", "translucenttb",
            "streamdeck", "elgato", "ghub", "amdsoftware", "radeonsoftware"
        };

        private const int CellSize = 32;
        private const int CellGap = 4;
        private const int Pad = 8;
        private const int HeaderH = 0;
        private const int MaxCols = 4;

        private readonly GlobalAppState _state;
        private readonly Action _onClosed;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly List<OverflowItem> _items = new();
        private readonly Dictionary<string, Bitmap> _exeIconCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Rectangle> _cellRects = new();
        private int _hoverIdx = -1;
        private readonly ToolTip _tooltip = new() { AutoPopDelay = 4000, InitialDelay = 250, ReshowDelay = 100 };
        private int _lastTipIdx = -1;
        private long _shownAtMs;
        private int _targetTop;
        private int _targetLeft;
        private byte _curAlpha = 255;
        private float _dpiScale = 1.0f;
        private bool _contextMenuOpen;
        private bool _waitingNativeMenu;
        private bool _sawNativeMenu;
        private bool _outsideClickWatch;
        private bool _prevLeftDown;
        private bool _prevRightDown;
        private long _nativeMenuOpenedAtMs;
        private long _ignoreDeactivateUntilMs;
        private uint _nativeMenuOwnerPid;
        private Rectangle _lastNativeMenuRect = Rectangle.Empty;
        private Bitmap _meniqTileBmp;
        private readonly System.Windows.Forms.Timer _openAnimTimer = new() { Interval = 16 };
        private readonly System.Windows.Forms.Timer _nativeMenuWatchTimer = new() { Interval = 80 };
        public long LastHiddenMs { get; private set; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT_NATIVE { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO_NATIVE
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT_NATIVE rcCaret;
        }
        private delegate bool EnumWindowsProcNative(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT_NATIVE lpRect);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO_NATIVE lpgui);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProcNative lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pvAttr, int cbAttr);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

        public TrayOverflowPopupForm(GlobalAppState state, Action onClosed)
        {
            _state = state;
            _onClosed = onClosed;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            _openAnimTimer.Tick += (_, _) =>
            {
                if (IsDisposed || !Visible) { _openAnimTimer.Stop(); return; }
                float t = Math.Clamp((Environment.TickCount64 - _shownAtMs) / 160.0f, 0.0f, 1.0f);
                float ease = 1.0f - MathF.Pow(1.0f - t, 3.0f);
                _curAlpha = (byte)Math.Clamp((int)MathF.Round(ease * 255.0f), 1, 255);
                int wantTop = _targetTop + (int)MathF.Round((1.0f - ease) * 10.0f);
                if (Top != wantTop) Location = new Point(_targetLeft, wantTop);
                RenderLayered();
                if (t >= 1.0f) { _curAlpha = 255; Location = new Point(_targetLeft, _targetTop); RenderLayered(); _openAnimTimer.Stop(); }
            };
            _nativeMenuWatchTimer.Tick += (_, _) => OnNativeMenuWatchTick();
        }

        private bool IsNativeMenuCurrentlyOpen()
        {
            bool foundMenu = false;
            EnumWindows((w, _) =>
            {
                if (w == Handle || !IsWindowVisible(w)) return true;
                var sb = new System.Text.StringBuilder(64);
                GetClassNameW(w, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "#32768")
                {
                    if (GetWindowRect(w, out RECT_NATIVE mr) && (mr.right - mr.left) > 10 && (mr.bottom - mr.top) > 10)
                        _lastNativeMenuRect = Rectangle.FromLTRB(mr.left, mr.top, mr.right, mr.bottom);
                    foundMenu = true;
                    return false;
                }
                if (_nativeMenuOwnerPid != 0)
                {
                    GetWindowThreadProcessId(w, out uint wpid);
                    if (wpid == _nativeMenuOwnerPid)
                    {
                        if (DwmGetWindowAttribute(w, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                            return true;
                        if (GetWindowRect(w, out RECT_NATIVE fr))
                        {
                            int rw = fr.right - fr.left, rh = fr.bottom - fr.top;
                            if (rw >= 36 && rw <= 600 && rh >= 24 && rh <= 820)
                            {
                                _lastNativeMenuRect = Rectangle.FromLTRB(fr.left, fr.top, fr.right, fr.bottom);
                                foundMenu = true;
                                return false;
                            }
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);
            if (foundMenu)
            {
                _ignoreDeactivateUntilMs = Math.Max(_ignoreDeactivateUntilMs, Environment.TickCount64 + 800);
                return true;
            }
            var gti = new GUITHREADINFO_NATIVE { cbSize = Marshal.SizeOf<GUITHREADINFO_NATIVE>() };
            if (GetGUIThreadInfo(0, ref gti) && (gti.flags & 0x04 /* GUI_INMENUMODE */) != 0)
            {
                _ignoreDeactivateUntilMs = Math.Max(_ignoreDeactivateUntilMs, Environment.TickCount64 + 800);
                return true;
            }
            return false;
        }

        internal bool ShouldSuppressForegroundDismiss(IntPtr newFgHwnd)
        {
            if (IsDisposed || !Visible) return false;
            long now = Environment.TickCount64;
            if (!_contextMenuOpen && !_waitingNativeMenu && !_outsideClickWatch && now >= _ignoreDeactivateUntilMs)
                return false;

            if (newFgHwnd == IntPtr.Zero || newFgHwnd == Handle)
                return true;

            GetWindowThreadProcessId(newFgHwnd, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId)
                return true;

            var sb = new System.Text.StringBuilder(64);
            GetClassNameW(newFgHwnd, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls == "#32768" ||
                cls.Contains("Menu", StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("Popup", StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("ToolTip", StringComparison.OrdinalIgnoreCase))
                return true;

            // Clicking an app command inside the native menu may open a full app window:
            // let normal full-size app windows dismiss the tray popup, while keeping hidden
            // message-only/tiny tray windows and small owner popups protected.
            GetWindowRect(newFgHwnd, out RECT_NATIVE rc);
            int rw = rc.right - rc.left, rh = rc.bottom - rc.top;
            if (_nativeMenuOwnerPid != 0 && fgPid == _nativeMenuOwnerPid)
                return rw < 480 || rh < 360;

            if ((_waitingNativeMenu || _outsideClickWatch) && (rw < 480 || rh < 360))
                return true;

            return false;
        }

        private bool IsPointInsideMenuOrOwnerPopup(Point pt)
        {
            if (!_lastNativeMenuRect.IsEmpty && Rectangle.Inflate(_lastNativeMenuRect, 14, 14).Contains(pt))
                return true;
            IntPtr hit = WindowFromPoint(pt);
            if (hit == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(hit, 2 /* GA_ROOT */);
            if (root == IntPtr.Zero) root = hit;
            if (root == Handle) return true;

            var sb = new System.Text.StringBuilder(64);
            GetClassNameW(root, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls == "#32768" || cls.Contains("Popup", StringComparison.OrdinalIgnoreCase) || cls.Contains("Menu", StringComparison.OrdinalIgnoreCase))
                return true;

            if (_nativeMenuOwnerPid != 0)
            {
                GetWindowThreadProcessId(root, out uint hitPid);
                if (hitPid == _nativeMenuOwnerPid) return true;
            }
            return false;
        }

        private void OnNativeMenuWatchTick()
        {
            if (IsDisposed || !Visible)
            {
                _nativeMenuWatchTimer.Stop();
                _waitingNativeMenu = false;
                _outsideClickWatch = false;
                return;
            }

            if (_waitingNativeMenu)
            {
                long elapsed = Environment.TickCount64 - _nativeMenuOpenedAtMs;
                if (IsNativeMenuCurrentlyOpen())
                {
                    _sawNativeMenu = true;
                    return;
                }
                if (!_sawNativeMenu && elapsed < 1400) return;

                _waitingNativeMenu = false;
                _outsideClickWatch = true;
                _prevLeftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                _prevRightDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;

                RebuildItems();
                RenderLayered();
                return;
            }

            if (_outsideClickWatch)
            {
                if (_contextMenuOpen || IsNativeMenuCurrentlyOpen())
                {
                    _prevLeftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                    _prevRightDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;
                    return;
                }
                bool lDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool rDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;
                bool lJustPressed = lDown && !_prevLeftDown;
                bool rJustPressed = rDown && !_prevRightDown;
                _prevLeftDown = lDown;
                _prevRightDown = rDown;

                if (lJustPressed || rJustPressed)
                {
                    Point pt = Cursor.Position;
                    if (Bounds.Contains(pt)) return;
                    if (IsPointInsideMenuOrOwnerPopup(pt))
                    {
                        _waitingNativeMenu = true;
                        _sawNativeMenu = false;
                        _nativeMenuOpenedAtMs = Environment.TickCount64 - 800;
                        return;
                    }
                    // Hide cleanly if clicking outside both tray & active app menus after native menu was seen or grace period elapsed
                    if (_sawNativeMenu || Environment.TickCount64 - _nativeMenuOpenedAtMs >= 1600)
                        HidePopup();
                }
            }
            else
            {
                _nativeMenuWatchTimer.Stop();
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            }
            catch { }
        }

        public void ShowAt(int anchorScreenX, int taskbarTopScreenY, Rectangle monitorBounds)
        {
            if (!IsHandleCreated) CreateHandle();
            _dpiScale = Math.Clamp(DeviceDpi / 96.0f, 1.0f, 2.5f);
            RebuildItems();

            int count = Math.Max(1, _items.Count);
            int cols = _items.Count == 0 ? 4 : Math.Clamp(count, 3, MaxCols);
            int rows = _items.Count == 0 ? 1 : (int)Math.Ceiling(count / (double)cols);

            int logW = Pad * 2 + cols * CellSize + (cols - 1) * CellGap;
            int logH = Pad * 2 + HeaderH + rows * CellSize + Math.Max(0, rows - 1) * CellGap;
            if (_items.Count == 0) logH = Pad * 2 + HeaderH + 34;

            int w = (int)MathF.Round(logW * _dpiScale);
            int h = (int)MathF.Round(logH * _dpiScale);

            int left = Math.Clamp(anchorScreenX - w / 2, monitorBounds.Left + 8, monitorBounds.Right - w - 8);
            int top = Math.Max(monitorBounds.Top + 8, taskbarTopScreenY - h - (int)MathF.Round(10 * _dpiScale));
            _targetLeft = left;
            _targetTop = top;

            Bounds = new Rectangle(left, top + (int)MathF.Round(10 * _dpiScale), w, h);
            _hoverIdx = -1;
            _lastTipIdx = -1;
            _shownAtMs = Environment.TickCount64;
            _curAlpha = 1;
            if (!Visible) Show();
            SkiaLiquidGlass.NotifySceneChanged();
            RenderLayered();
            BringToFront();
            _openAnimTimer.Start();
            // Defer SetForegroundWindow onto next message turn so the taskbar's mouse-up
            // doesn't immediately steal focus and trigger OnDeactivate!
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && Visible)
                    {
                        SetForegroundWindow(Handle);
                        Activate();
                    }
                }));
            }
            catch { }
        }

        private static string TryGetProcessPathSafe(int pid)
        {
            IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                var sb = new System.Text.StringBuilder(512);
                int len = sb.Capacity;
                return QueryFullProcessImageNameW(hProc, 0, sb, ref len) ? sb.ToString(0, len) : "";
            }
            catch { return ""; }
            finally { CloseHandle(hProc); }
        }

        private void RebuildItems()
        {
            ClearItems();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 0. Dedicated meniq self-entry (always first so user can right-click -> Settings / Restart / Exit meniq)
            try
            {
                if (_meniqTileBmp == null)
                {
                    Icon trayIco = BrandLogo.TrayIcon();
                    if (trayIco != null)
                    {
                        var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawIcon(trayIco, new Rectangle(0, 0, 32, 32));
                        }
                        _meniqTileBmp = bmp;
                    }
                    else
                    {
                        _meniqTileBmp = GetOrExtractExeIcon(Environment.ProcessPath ?? "");
                    }
                }
                _items.Add(new OverflowItem
                {
                    Name = "meniq",
                    Icon = _meniqTileBmp,
                    OwnsIcon = false,
                    IsMeniqSelf = true,
                    ExePath = Environment.ProcessPath ?? ""
                });
                seenNames.Add("meniq");
            }
            catch { }

            // 1. Live Shell_NotifyIcon tray entries (real tooltips & native tray click callbacks)
            var nativePids = new HashSet<int>();
            try
            {
                var nativeEntries = TrayIcons.GetLiveSnapshotImmediate();
                foreach (var entry in nativeEntries)
                {
                    if (entry == null) continue;
                    if (entry.Hwnd != IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(entry.Hwnd, out uint npid);
                        if (npid != 0)
                        {
                            nativePids.Add((int)npid);
                            string npath = TryGetProcessPathSafe((int)npid);
                            if (!string.IsNullOrEmpty(npath)) seenPaths.Add(npath);
                        }
                    }
                    string label = string.IsNullOrWhiteSpace(entry.Tooltip) ? "Background App" : entry.Tooltip.Trim();
                    int nl = label.IndexOfAny(new[] { '\r', '\n' });
                    if (nl > 0) label = label.Substring(0, nl).Trim();
                    if (label.Length > 36) label = label.Substring(0, 36) + "...";

                    _items.Add(new OverflowItem
                    {
                        Name = label,
                        Icon = entry.Icon,
                        OwnsIcon = false,
                        NativeTray = entry
                    });
                    seenNames.Add(label);
                }
            }
            catch { }

            // Build lookup of ALL currently running user processes (using PROCESS_QUERY_LIMITED_INFORMATION
            // so elevated apps like Afterburner, Vanguard, NVIDIA, Wallpaper Engine are NEVER skipped!)
            int ownPid = Environment.ProcessId;
            var runningByPath = new Dictionary<string, (int Pid, IntPtr MainHwnd, string ProcName)>(StringComparer.OrdinalIgnoreCase);
            var runningByName = new Dictionary<string, (int Pid, IntPtr MainHwnd, string Path)>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == ownPid || p.SessionId == 0) continue;
                    string pname = p.ProcessName ?? "";
                    if (string.IsNullOrWhiteSpace(pname)) continue;
                    string exePath = TryGetProcessPathSafe(p.Id);
                    IntPtr mh = IntPtr.Zero;
                    try { mh = p.MainWindowHandle; } catch { }
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        if (!runningByPath.ContainsKey(exePath) || mh != IntPtr.Zero)
                            runningByPath[exePath] = (p.Id, mh, pname);
                    }
                    if (!runningByName.ContainsKey(pname) || mh != IntPtr.Zero)
                        runningByName[pname] = (p.Id, mh, exePath);
                }
                catch { }
                finally { p.Dispose(); }
            }

            // 2. Exact Windows 11 System Tray registry (HKCU\Control Panel\NotifyIconSettings):
            // Shows the EXACT apps registered in your Windows taskbar overflow (^) that are currently running!
            try
            {
                using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root != null)
                {
                    foreach (string subName in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = root.OpenSubKey(subName);
                            if (sub == null) continue;
                            string rawPath = sub.GetValue("ExecutablePath") as string ?? "";
                            if (string.IsNullOrWhiteSpace(rawPath)) continue;
                            string exePath = Environment.ExpandEnvironmentVariables(rawPath).Trim('"');
                            string fileNameNoExt = Path.GetFileNameWithoutExtension(exePath);
                            if (string.IsNullOrWhiteSpace(fileNameNoExt)) continue;
                            if (fileNameNoExt.Equals("meniq", StringComparison.OrdinalIgnoreCase) ||
                                fileNameNoExt.Equals("OpenPixel", StringComparison.OrdinalIgnoreCase) ||
                                fileNameNoExt.Equals("OpenPlayer", StringComparison.OrdinalIgnoreCase) ||
                                fileNameNoExt.Equals("explorer", StringComparison.OrdinalIgnoreCase)) continue;

                            bool matched = runningByPath.TryGetValue(exePath, out var procInfo);
                            if (!matched && runningByName.TryGetValue(fileNameNoExt, out var byName))
                            {
                                matched = true;
                                procInfo = (byName.Pid, byName.MainHwnd, fileNameNoExt);
                                if (!string.IsNullOrEmpty(byName.Path)) exePath = byName.Path;
                            }
                            if (!matched) continue;
                            if (nativePids.Contains(procInfo.Pid)) continue;
                            if (!seenPaths.Add(exePath)) continue;

                            string tip = (sub.GetValue("InitialTooltip") as string ?? "").Trim();
                            int nl = tip.IndexOfAny(new[] { '\r', '\n' });
                            if (nl > 0) tip = tip.Substring(0, nl).Trim();
                            if (string.IsNullOrWhiteSpace(tip)) tip = PrettyProcessName(fileNameNoExt);
                            if (tip.Length > 36) tip = tip.Substring(0, 36) + "...";
                            if (seenNames.Any(s => s.Equals(tip, StringComparison.OrdinalIgnoreCase))) continue;

                            Bitmap bmp = GetOrExtractExeIcon(exePath);

                            _items.Add(new OverflowItem
                            {
                                Name = tip,
                                Icon = bmp,
                                OwnsIcon = false,
                                ProcessId = procInfo.Pid,
                                ExePath = exePath,
                                MainHwnd = procInfo.MainHwnd
                            });
                            seenNames.Add(tip);
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // 3. Fallback scan for well-known tray mini-apps in case Windows hasn't flushed NotifyIconSettings yet
            try
            {
                foreach (var kv in runningByName)
                {
                    string pname = kv.Key;
                    if (!KnownTrayProcesses.Contains(pname)) continue;
                    if (nativePids.Contains(kv.Value.Pid)) continue;
                    string exePath = kv.Value.Path;
                    if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) continue;
                    if (!seenPaths.Add(exePath)) continue;
                    if (seenNames.Any(s => s.Contains(pname, StringComparison.OrdinalIgnoreCase))) continue;

                    Bitmap bmp = GetOrExtractExeIcon(exePath);

                    string displayName = PrettyProcessName(pname);
                    _items.Add(new OverflowItem
                    {
                        Name = displayName,
                        Icon = bmp,
                        OwnsIcon = false,
                        ProcessId = kv.Value.Pid,
                        ExePath = exePath,
                        MainHwnd = kv.Value.MainHwnd
                    });
                    seenNames.Add(displayName);
                }
            }
            catch { }
        }

        private Bitmap GetOrExtractExeIcon(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            if (_exeIconCache.TryGetValue(exePath, out Bitmap cached)) return cached;
            try
            {
                if (File.Exists(exePath))
                {
                    using Icon ico = Icon.ExtractAssociatedIcon(exePath);
                    if (ico != null)
                    {
                        var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawIcon(ico, new Rectangle(0, 0, 32, 32));
                        }
                        if (_exeIconCache.Count >= 48)
                        {
                            foreach (var v in _exeIconCache.Values) v?.Dispose();
                            _exeIconCache.Clear();
                        }
                        _exeIconCache[exePath] = bmp;
                        return bmp;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string PrettyProcessName(string pname)
        {
            if (pname.Equals("obs64", StringComparison.OrdinalIgnoreCase)) return "OBS Studio";
            if (pname.Equals("wallpaper32", StringComparison.OrdinalIgnoreCase) ||
                pname.Equals("wallpaper64", StringComparison.OrdinalIgnoreCase)) return "Wallpaper Engine";
            if (pname.Equals("epicgameslauncher", StringComparison.OrdinalIgnoreCase)) return "Epic Games";
            if (pname.Equals("riotclientservices", StringComparison.OrdinalIgnoreCase)) return "Riot Client";
            if (pname.Equals("ms-teams", StringComparison.OrdinalIgnoreCase)) return "Microsoft Teams";
            if (pname.Equals("qbittorrent", StringComparison.OrdinalIgnoreCase)) return "qBittorrent";
            if (pname.Equals("hwinfo64", StringComparison.OrdinalIgnoreCase)) return "HWiNFO64";
            if (pname.Equals("msiafterburner", StringComparison.OrdinalIgnoreCase)) return "MSI Afterburner";
            if (pname.Equals("lghub", StringComparison.OrdinalIgnoreCase)) return "Logitech G HUB";
            if (pname.Equals("nvcontainer", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
            if (pname.Length > 1) return char.ToUpperInvariant(pname[0]) + pname.Substring(1);
            return pname;
        }

        private void ClearItems()
        {
            foreach (var it in _items)
            {
                if (it.OwnsIcon) it.Icon?.Dispose();
            }
            _items.Clear();
            _cellRects.Clear();
        }

        private void RenderLayered()
        {
            if (IsDisposed || !IsHandleCreated) return;
            float dpi = Math.Clamp(_dpiScale, 1.0f, 2.5f);
            if (!_renderer.BeginLayeredFrame(Width, Height, dpi)) return;
            float logW = Width / dpi;
            float logH = Height / dpi;

            var theme = ThemeSpec.Get(_state.Settings.Theme);
            bool light = theme.IsLight;
            Color bg = light ? Color.FromArgb(242, 244, 246, 250) : Color.FromArgb(236, 18, 19, 25);
            Color border = light ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(62, 255, 255, 255);
            Color textCol = light ? Color.FromArgb(255, 22, 24, 30) : Color.FromArgb(255, 238, 240, 246);
            Color mutedCol = light ? Color.FromArgb(215, 92, 98, 110) : Color.FromArgb(215, 162, 168, 184);

            var box = new RectangleF(1, 1, logW - 2, logH - 2);
            const float radius = 14.0f;
            bool drewGlass = false;
            if (!_state.Settings.DrawWithProcessor && theme.IsGlass)
            {
                using var gp = RoundedRect(new Rectangle(1, 1, (int)MathF.Ceiling(logW - 2), (int)MathF.Ceiling(logH - 2)), (int)radius);
                Region prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(gp, CombineMode.Replace);
                drewGlass = _renderer.RenderLiquidGlassBackdrop(
                    new Rectangle(Left + 1, Top + 1, Math.Max(8, Width - 2), Math.Max(8, Height - 2)),
                    box.X, box.Y, box.Width, box.Height,
                    Math.Clamp(_state.Settings.GlassBlurRadius, 10.0f, 36.0f),
                    _state.Settings.Theme,
                    cornerRadiusPx: radius,
                    cornerSheen: 0.7f,
                    reuseWithoutCaptureMs: 60000.0f);
                if (drewGlass && !light)
                    _renderer.ApplyAdaptiveGlassLegibilityScrim(box, radius, _state.Settings.Theme, minAlpha: 44, maxAlpha: 176);
                else if (drewGlass && light)
                    _renderer.FillRoundedRect(box, radius, Color.FromArgb(148, 244, 246, 250));
                _renderer.G.Clip = prevClip;
            }
            if (!drewGlass) _renderer.FillRoundedRect(box, radius, bg);
            _renderer.DrawRoundedRect(box, radius, border, 1.0f);

            _cellRects.Clear();
            if (_items.Count == 0)
            {
                _renderer.DrawTextStr("No hidden tray apps", new RectangleF(Pad, Pad + HeaderH, logW - Pad * 2, 30),
                    9.0f, false, mutedCol, hAlign: StringAlignment.Center);
                _renderer.EndLayeredFrame(Handle, Location, _curAlpha);
                return;
            }

            int cols = Math.Clamp(_items.Count, 3, MaxCols);
            for (int i = 0; i < _items.Count; ++i)
            {
                int col = i % cols;
                int row = i / cols;
                int cx = Pad + col * (CellSize + CellGap);
                int cy = Pad + HeaderH + row * (CellSize + CellGap);
                var rect = new Rectangle(cx, cy, CellSize, CellSize);
                _cellRects.Add(rect);

                bool hov = i == _hoverIdx;
                OverflowItem item = _items[i];
                bool isPinned = !item.IsMeniqSelf && IsTrayAppPinned(item.Name);
                Color fill = hov
                    ? (light ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(36, 255, 255, 255))
                    : Color.Transparent;
                if (fill.A > 0) _renderer.FillRoundedRect(rect, 7.0f, fill);
                if (isPinned)
                    _renderer.FillCircle(rect.Right - 5, rect.Y + 5, 2.0f, theme.Accent);

                if (item.Icon != null)
                {
                    try
                    {
                        _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        _renderer.G.DrawImage(item.Icon, cx + 8, cy + 8, 16, 16);
                    }
                    catch { }
                }
                else
                {
                    string initial = string.IsNullOrEmpty(item.Name) ? "?" : item.Name.Substring(0, 1).ToUpperInvariant();
                    _renderer.DrawTextStr(initial, rect, 9.5f, true, textCol, hAlign: StringAlignment.Center);
                }
            }

            _renderer.EndLayeredFrame(Handle, Location, _curAlpha);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var gp = new GraphicsPath();
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitIndex(e.Location);
            if (idx != _hoverIdx)
            {
                _hoverIdx = idx;
                RenderLayered();
                if (idx >= 0 && idx < _items.Count && idx != _lastTipIdx)
                {
                    _lastTipIdx = idx;
                    _tooltip.SetToolTip(this, _items[idx].Name);
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIdx != -1)
            {
                _hoverIdx = -1;
                RenderLayered();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int idx = HitIndex(e.Location);
            if (idx < 0 || idx >= _items.Count) return;

            OverflowItem item = _items[idx];
            Point screenPt = PointToScreen(e.Location);

            if (item.IsMeniqSelf)
            {
                if (e.Button == MouseButtons.Right)
                {
                    ShowMeniqContextMenu(e.Location);
                }
                else
                {
                    HidePopup();
                    IslandMainForm.OpenSettingsWindow();
                }
                return;
            }

            if (item.NativeTray != null)
            {
                if (e.Button == MouseButtons.Right)
                {
                    uint npid = 0;
                    if (item.NativeTray.Hwnd != IntPtr.Zero)
                        GetWindowThreadProcessId(item.NativeTray.Hwnd, out npid);
                    _waitingNativeMenu = true;
                    _sawNativeMenu = false;
                    _outsideClickWatch = false;
                    _nativeMenuOpenedAtMs = Environment.TickCount64;
                    _ignoreDeactivateUntilMs = Environment.TickCount64 + 1500;
                    _nativeMenuOwnerPid = npid;
                    _lastNativeMenuRect = Rectangle.Empty;
                    _nativeMenuWatchTimer.Start();
                    TrayIcons.InvokeClick(item.NativeTray, true, screenPt.X, screenPt.Y);
                    return;
                }
                HidePopup();
                TrayIcons.InvokeClick(item.NativeTray, false, screenPt.X, screenPt.Y);
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                ShowProcessContextMenu(item, e.Location);
                return;
            }

            HidePopup();
            ActivateProcessApp(item);
        }

        private bool IsTrayAppPinned(string name)
        {
            var list = _state?.Settings?.PinnedTrayAppNames;
            if (list == null || list.Count == 0 || string.IsNullOrWhiteSpace(name)) return false;
            string key = BottomTaskbarForm.NormalizeTrayPinKey(name);
            return list.Any(p => string.Equals(BottomTaskbarForm.NormalizeTrayPinKey(p), key, StringComparison.OrdinalIgnoreCase));
        }

        private void TogglePinTrayApp(string name)
        {
            if (_state?.Settings == null || string.IsNullOrWhiteSpace(name)) return;
            _state.Settings.PinnedTrayAppNames ??= new List<string>();
            string key = BottomTaskbarForm.NormalizeTrayPinKey(name);
            int idx = _state.Settings.PinnedTrayAppNames.FindIndex(p => string.Equals(BottomTaskbarForm.NormalizeTrayPinKey(p), key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _state.Settings.PinnedTrayAppNames.RemoveAt(idx);
            }
            else
            {
                _state.Settings.PinnedTrayAppNames.Add(key);
                if (_state.Settings.TaskbarInlineTrayLimit == 0)
                    _state.Settings.TaskbarInlineTrayLimit = -1;
            }
            ConfigManager.SaveAtomic(_state);
            AuxiliaryWindows.UpdateBottomTaskbar(_state);
            HidePopup();
        }

        private void ShowMeniqContextMenu(Point clientPt)
        {
            var cms = new ContextMenuStrip();
            cms.Items.Add("Open meniq Settings", null, (_, _) => { HidePopup(); IslandMainForm.OpenSettingsWindow(); });
            cms.Items.Add("Restart meniq", null, (_, _) => { HidePopup(); IslandMainForm.RequestRestart(); });
            cms.Items.Add(new ToolStripSeparator());
            cms.Items.Add("Exit meniq", null, (_, _) => { HidePopup(); IslandMainForm.RequestCleanExit(); });
            _contextMenuOpen = true;
            cms.Closed += (_, _) =>
            {
                _ignoreDeactivateUntilMs = Environment.TickCount64 + 260;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _contextMenuOpen = false;
                        if (!IsDisposed && Visible && Bounds.Contains(Cursor.Position))
                        {
                            try { SetForegroundWindow(Handle); Activate(); } catch { }
                        }
                    }));
                }
                catch { _contextMenuOpen = false; }
            };
            cms.Show(this, clientPt);
        }

        private void ShowNativeTrayContextMenu(OverflowItem item, Point clientPt, Point screenPt)
        {
            var cms = new ContextMenuStrip();
            cms.Items.Add($"Open {item.Name}", null, (_, _) => { HidePopup(); TrayIcons.InvokeClick(item.NativeTray, false, screenPt.X, screenPt.Y); });
            cms.Items.Add("Tray context menu", null, (_, _) => { HidePopup(); TrayIcons.InvokeClick(item.NativeTray, true, screenPt.X, screenPt.Y); });
            bool pinned = IsTrayAppPinned(item.Name);
            cms.Items.Add(pinned ? "Unpin from taskbar tray" : "Pin to taskbar tray", null, (_, _) => TogglePinTrayApp(item.Name));
            _contextMenuOpen = true;
            cms.Closed += (_, _) =>
            {
                _ignoreDeactivateUntilMs = Environment.TickCount64 + 260;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _contextMenuOpen = false;
                        if (!IsDisposed && Visible && Bounds.Contains(Cursor.Position))
                        {
                            try { SetForegroundWindow(Handle); Activate(); } catch { }
                        }
                    }));
                }
                catch { _contextMenuOpen = false; }
            };
            cms.Show(this, clientPt);
        }

        private void ShowProcessContextMenu(OverflowItem item, Point clientPt)
        {
            var cms = new ContextMenuStrip();
            cms.Items.Add($"Open {item.Name}", null, (_, _) => { HidePopup(); ActivateProcessApp(item); });
            bool pinned = IsTrayAppPinned(item.Name);
            cms.Items.Add(pinned ? "Unpin from taskbar tray" : "Pin to taskbar tray", null, (_, _) => TogglePinTrayApp(item.Name));
            cms.Items.Add($"Quit {item.Name}", null, (_, _) =>
            {
                try
                {
                    string procName = "";
                    using (var proc = Process.GetProcessById(item.ProcessId))
                    {
                        procName = proc.ProcessName;
                        if (!proc.CloseMainWindow()) proc.Kill(entireProcessTree: true);
                    }
                    if (!string.IsNullOrEmpty(procName))
                    {
                        foreach (var p in Process.GetProcessesByName(procName))
                        {
                            try
                            {
                                if (p.SessionId != 0 && !p.HasExited) p.Kill();
                            }
                            catch { }
                            finally { p.Dispose(); }
                        }
                    }
                }
                catch { }
                RebuildItems();
                RenderLayered();
            });
            _contextMenuOpen = true;
            cms.Closed += (_, _) =>
            {
                _ignoreDeactivateUntilMs = Environment.TickCount64 + 260;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _contextMenuOpen = false;
                        if (!IsDisposed && Visible && Bounds.Contains(Cursor.Position))
                        {
                            try { SetForegroundWindow(Handle); Activate(); } catch { }
                        }
                    }));
                }
                catch { _contextMenuOpen = false; }
            };
            cms.Show(this, clientPt);
        }

        private static void ActivateProcessApp(OverflowItem item)
        {
            try
            {
                if (item.MainHwnd != IntPtr.Zero)
                {
                    if (IsIconic(item.MainHwnd)) ShowWindow(item.MainHwnd, 9); // SW_RESTORE
                    else ShowWindow(item.MainHwnd, 5); // SW_SHOW
                    SetForegroundWindow(item.MainHwnd);
                    return;
                }
                // Re-launching single-instance tray apps (Steam, Discord, Spotify, etc.) brings their window up cleanly
                if (!string.IsNullOrEmpty(item.ExePath) && File.Exists(item.ExePath))
                {
                    Process.Start(new ProcessStartInfo(item.ExePath) { UseShellExecute = true });
                }
            }
            catch { }
        }

        private int HitIndex(Point pt)
        {
            float dpi = Math.Clamp(_dpiScale, 1.0f, 2.5f);
            var logPt = new Point((int)MathF.Round(pt.X / dpi), (int)MathF.Round(pt.Y / dpi));
            for (int i = 0; i < _cellRects.Count; ++i)
                if (_cellRects[i].Contains(logPt)) return i;
            return -1;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) HidePopup();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Ignore spurious deactivation while a tray context menu or native popup menu is active
            long now = Environment.TickCount64;
            if (_contextMenuOpen || _waitingNativeMenu || _outsideClickWatch ||
                now < _ignoreDeactivateUntilMs || (now - _shownAtMs < 320))
                return;
            HidePopup();
        }

        public void HidePopup()
        {
            _openAnimTimer.Stop();
            _nativeMenuWatchTimer.Stop();
            _waitingNativeMenu = false;
            _sawNativeMenu = false;
            _outsideClickWatch = false;
            _contextMenuOpen = false;
            if (Visible) Hide();
            ClearItems();
            LastHiddenMs = Environment.TickCount64;
            _onClosed?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _openAnimTimer.Dispose();
                _nativeMenuWatchTimer.Dispose();
                ClearItems();
                _meniqTileBmp?.Dispose();
                _meniqTileBmp = null;
                foreach (var v in _exeIconCache.Values) v?.Dispose();
                _exeIconCache.Clear();
                _tooltip.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
