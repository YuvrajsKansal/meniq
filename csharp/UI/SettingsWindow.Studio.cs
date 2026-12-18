using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    public sealed partial class SettingsWindow
    {
        // Inline studio state (partial to SettingsWindow)
        private int _islandSubTab = 0;   // 0=Behavior & Tabs, 1=Notifications, 2=Calls & Mic, 3=Streaming & Gaming, 4=AI Agents
        private int _systemSubTab = 0;   // 0=Phone Link & Tools, 1=Shortcuts & Alt+Q, 2=Accessibility, 3=About
        private int _widgetFilterTab = 0; // 0=All, 1=Clocks, 2=iOS Glass, 3=Media & Focus, 4=System & Info
        private string _selectedWidgetInstanceId = "";
        private bool _fileDragOver = false;
        private RectangleF _dropZoneRect = RectangleF.Empty;

        internal static string PendingSelectedWidgetInstanceId = "";
        internal static double LastMeasuredScrollFrameMs = 0.0;

        // Cached thumbnails for Recent Wallpapers, Live Shader Cards & Native Widget Gallery previews (zero OnPaint File I/O, SkSL eval, or per-frame card rasterization during scroll)
        private readonly Dictionary<string, Bitmap> _wallThumbCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _wallThumbLoading = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Bitmap> _shaderThumbCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _shaderThumbLoading = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Bitmap> _widgetThumbCache = new(StringComparer.Ordinal);
        private LiquidGlassRenderer _widgetThumbRenderer;
        private DesktopWidgetForm _widgetThumbForm;
        private static readonly object _wallThumbLock = new();

        private void DisposeStudioResources()
        {
            lock (_wallThumbLock)
            {
                foreach (var kv in _wallThumbCache)
                {
                    try { kv.Value?.Dispose(); } catch { }
                }
                _wallThumbCache.Clear();
                _wallThumbLoading.Clear();
                foreach (var kv in _shaderThumbCache)
                {
                    try { kv.Value?.Dispose(); } catch { }
                }
                _shaderThumbCache.Clear();
                _shaderThumbLoading.Clear();
            }
            foreach (var kv in _widgetThumbCache)
            {
                try { kv.Value?.Dispose(); } catch { }
            }
            _widgetThumbCache.Clear();
            try { _widgetThumbForm?.Dispose(); } catch { }
            _widgetThumbForm = null;
            try { _widgetThumbRenderer?.Dispose(); } catch { }
            _widgetThumbRenderer = null;
        }

        private Bitmap TryGetOrBakeShaderThumb(LiveShaderPresetInfo lp)
        {
            if (lp == null || string.IsNullOrWhiteSpace(lp.Id)) return null;
            lock (_wallThumbLock)
            {
                if (_shaderThumbCache.TryGetValue(lp.Id, out var cached)) return cached;
                if (_shaderThumbLoading.Contains(lp.Id)) return null;
                _shaderThumbLoading.Add(lp.Id);
            }

            _ = Task.Run(() =>
            {
                Bitmap result = null;
                try
                {
                    const int tw = 96;
                    const int th = 64;
                    using var shaders = new LiveWallpaperShaders();
                    using var surf = SKSurface.Create(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul));
                    if (surf != null)
                    {
                        shaders.Render(
                            surf.Canvas, tw, th, lp.Id, 2.4f, 0.5f, 0.45f, 0.25f,
                            lp.AccentA, lp.AccentB, 1.0f);
                        surf.Flush();
                        using var pix = surf.PeekPixels();
                        if (pix != null)
                        {
                            var bmp = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                            var bd = bmp.LockBits(new Rectangle(0, 0, tw, th),
                                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                            try
                            {
                                var info = new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul);
                                pix.ReadPixels(info, bd.Scan0, bd.Stride, 0, 0);
                            }
                            finally { bmp.UnlockBits(bd); }
                            result = bmp;
                        }
                    }
                }
                catch { result?.Dispose(); result = null; }

                lock (_wallThumbLock)
                {
                    _shaderThumbLoading.Remove(lp.Id);
                    if (result != null)
                    {
                        if (IsDisposed) { result.Dispose(); return; }
                        _shaderThumbCache[lp.Id] = result;
                    }
                }
                if (result != null && !IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RequestRender(); })); } catch { }
                }
            });
            return null;
        }

        private void SetupDragDropHandlers()
        {
            AllowDrop = true;
            DragEnter += (_, de) =>
            {
                try
                {
                    if (de.Data != null && de.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        var files = de.Data.GetData(DataFormats.FileDrop) as string[];
                        if (files != null && files.Any(f =>
                            WallpaperService.IsSupportedMediaFile(f) ||
                            f.EndsWith(".meniqtemplate", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".auratemplate", StringComparison.OrdinalIgnoreCase)))
                        {
                            de.Effect = DragDropEffects.Copy;
                            _fileDragOver = true;
                            if (_state.ActiveSettingsCat != SettingsCategory.Wallpaper &&
                                files.Any(WallpaperService.IsSupportedMediaFile))
                            {
                                _state.ActiveSettingsCat = SettingsCategory.Wallpaper;
                                _scrollTarget = 0;
                                _scrollShown = 0;
                                _scrollSpring.Snap(0);
                            }
                            RequestRender();
                            return;
                        }
                    }
                }
                catch { }
                de.Effect = DragDropEffects.None;
            };
            DragLeave += (_, _) =>
            {
                if (_fileDragOver)
                {
                    _fileDragOver = false;
                    RequestRender();
                }
            };
            DragDrop += (_, de) =>
            {
                _fileDragOver = false;
                try
                {
                    if (de.Data != null && de.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        var files = de.Data.GetData(DataFormats.FileDrop) as string[];
                        if (files != null && files.Length > 0)
                        {
                            string first = files[0];
                            if (first.EndsWith(".meniqtemplate", StringComparison.OrdinalIgnoreCase) ||
                                first.EndsWith(".auratemplate", StringComparison.OrdinalIgnoreCase))
                            {
                                var imp = DesktopTemplateService.ImportTemplateFile(first);
                                if (imp != null) ApplyDesktopTemplateAndRefresh(imp);
                            }
                            else if (WallpaperService.IsSupportedMediaFile(first))
                            {
                                ApplyLocalWallpaperAndRefresh(first);
                            }
                        }
                    }
                }
                catch (Exception ex) { ConfigManager.LogCrash("SettingsWindow.DragDrop", ex); }
                RequestRender();
            };
        }

        private void ApplyLocalWallpaperAndRefresh(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
            if (WallpaperService.ApplyLocalMediaFile(_state, filePath))
            {
                AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                AuxiliaryWindows.UpdateProceduralWallpaper(_state);
                _bgCacheBounds = Rectangle.Empty;
                _bgCacheWallpaperGen = -1;
                NotifyChanged();
                RenderNow();
            }
        }

        private Bitmap GetOrQueueWallpaperThumb(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            lock (_wallThumbLock)
            {
                if (_wallThumbCache.TryGetValue(path, out Bitmap cached))
                    return cached;
                if (_wallThumbLoading.Contains(path))
                    return null;
                _wallThumbLoading.Add(path);
            }

            string cap = path;
            _ = Task.Run(async () =>
            {
                Bitmap bmp = null;
                try
                {
                    if (WallpaperService.IsVideoFile(cap))
                    {
                        // Video cards draw crisp vector filmstrip artwork with zero decoder spin
                        bmp = null;
                    }
                    else
                    {
                        using SKBitmap skBmp = SKBitmap.Decode(cap) ?? await ShelfThumbCacheService.TryDecodeWithWicAsync(cap, 240).ConfigureAwait(false);
                        if (skBmp != null && skBmp.Width > 0 && skBmp.Height > 0)
                        {
                            float scale = Math.Min(240.0f / skBmp.Width, 140.0f / skBmp.Height);
                            int tw = Math.Max(32, (int)MathF.Round(skBmp.Width * scale));
                            int th = Math.Max(20, (int)MathF.Round(skBmp.Height * scale));
                            using var resized = skBmp.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul), SKSamplingOptions.Default);
                            if (resized != null)
                            {
                                bmp = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                                var bd = bmp.LockBits(new Rectangle(0, 0, tw, th), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                                try
                                {
                                    byte[] span = resized.Bytes;
                                    int copyBytes = Math.Min(span.Length, bd.Stride * th);
                                    System.Runtime.InteropServices.Marshal.Copy(span, 0, bd.Scan0, copyBytes);
                                }
                                finally { bmp.UnlockBits(bd); }
                            }
                        }
                    }
                }
                catch { try { bmp?.Dispose(); } catch { } bmp = null; }

                lock (_wallThumbLock)
                {
                    _wallThumbLoading.Remove(cap);
                    if (_wallThumbCache.Count >= 16)
                    {
                        string firstKey = _wallThumbCache.Keys.FirstOrDefault();
                        if (firstKey != null && _wallThumbCache.Remove(firstKey, out var old))
                            try { old?.Dispose(); } catch { }
                    }
                    if (bmp != null)
                        _wallThumbCache[cap] = bmp;
                }
                try
                {
                    if (!IsDisposed && IsHandleCreated && Visible)
                        BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RequestRender(); }));
                }
                catch { }
            });
            return null;
        }

        private int DrawStudioSubTabs(string[] labels, int activeIdx, string keyPrefix, float x, ref float y, float w, ThemeSpec theme)
        {
            const float barH = 34.0f;
            float gap = 5.0f;
            float cx = x;
            float rowY = y;
            float maxR = x + w;
            for (int i = 0; i < labels.Length; i++)
            {
                float tw = _renderer.MeasureTextWidth(labels[i], 9.8f, i == activeIdx);
                float pw = Math.Max(78.0f, tw + 24.0f);
                if (cx > x + 0.5f && cx + pw > maxR + 0.5f)
                {
                    cx = x;
                    rowY += barH + 5.0f;
                }
                var pr = new RectangleF(cx, rowY, pw, barH - 4.0f);
                bool act = i == activeIdx;
                float hov = GetHover($"{keyPrefix}-{i}", _renderer.IsHovered(pr, _mouseX, _mouseY) && !act);
                Color fill = act ? theme.TextPrimary : Color.FromArgb((int)(18 + 18 * hov), 255, 255, 255);
                _renderer.FillRoundedRect(pr, 9.0f, fill);
                if (!act) _renderer.DrawRoundedRect(pr, 9.0f, Color.FromArgb(26, 255, 255, 255), 0.9f);
                Color fg = act ? ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary) : Mix(theme.TextMuted, theme.TextPrimary, hov);
                _renderer.DrawTextStr(labels[i], pr, 9.6f, act, fg, hAlign: StringAlignment.Center);
                if (ControlVisible(pr))
                {
                    int cap = i;
                    _renderer.AddHitRegion($"{keyPrefix}-{i}", pr, () =>
                    {
                        activeIdx = cap;
                        if (keyPrefix == "isub") _islandSubTab = cap;
                        else if (keyPrefix == "ssub") _systemSubTab = cap;
                        else if (keyPrefix == "wflt") _widgetFilterTab = cap;
                        _scrollTarget = 0.0f;
                        _scrollShown = 0.0f;
                        _scrollSpring.Snap(0.0f);
                    });
                }
                cx += pw + gap;
            }
            y = rowY + barH + 10.0f;
            return activeIdx;
        }

        // ====================================================================
        // STUDIO HOME HERO SECTION
        // ====================================================================
        private void RenderHomeHeroSection(float paneX, ref float py, float paneW, AppSettings s, ThemeSpec theme)
        {
            const float heroH = 122.0f;
            if (IsRowVisible(py, heroH))
            {
                var card = new RectangleF(paneX, py, paneW, heroH);
                _renderer.FillRoundedRect(card, 14.0f, Color.FromArgb(20, 255, 255, 255));
                _renderer.DrawRoundedRect(card, 14.0f, Color.FromArgb(30, 255, 255, 255), 1.0f);

                // Left active status summary
                string wallLabel = s.LiveVideoWallpaperEnabled && !string.IsNullOrWhiteSpace(s.LiveVideoWallpaperPath)
                    ? $"Video: {Path.GetFileName(s.LiveVideoWallpaperPath)}"
                    : (!string.IsNullOrWhiteSpace(s.ActiveDesktopTemplateId) ? $"Template: {s.ActiveDesktopTemplateId}" : "System Wallpaper");

                _renderer.DrawTextStr("ACTIVE STUDIO PROFILE", new RectangleF(paneX + 16, py + 12, paneW - 200, 14), 8.0f, true, theme.Accent, mono: true);
                _renderer.DrawTextStr(wallLabel, new RectangleF(paneX + 16, py + 28, paneW - 190, 22), 12.2f, true, theme.TextPrimary);

                var t = _state.Telemetry;
                float hz = _settingsMonitorHz > 1 ? _settingsMonitorHz : 60.0f;
                bool onBat = PowerAndDisplayProfile.IsBatteryLowPowerActive(_state);
                string metrics = $"CPU {t.CpuPercent:0}%  ·  RAM {t.RamPercent:0}%  ·  {(int)MathF.Round(hz)}Hz  ·  {(onBat ? "Battery" : "AC Power")}  ·  {AuxiliaryWindows.GetActiveDesktopWidgets().Count} Widgets";
                _renderer.DrawTextStr(metrics, new RectangleF(paneX + 16, py + 52, paneW - 32, 18), 9.4f, false, theme.TextMuted, mono: true);

                // Quick action pills along bottom of hero card
                (string Id, string Label, bool Active, Action Act)[] quickPills =
                {
                    ("hm-q-shape", s.Shape == IslandShape.Notch ? "Notch Mode" : "Island Mode", true, () =>
                    {
                        s.Shape = s.Shape == IslandShape.Notch ? IslandShape.Island : IslandShape.Notch;
                        _state.NotchSpring.SetTarget(s.Shape == IslandShape.Notch ? 100.0f : 0.0f, s.ReduceMotion);
                        _state.SnapNextGeometryFrame = true;
                        NotifyChanged();
                    }),
                    ("hm-q-tb", s.BottomTaskbarEnabled ? "Taskbar: On" : "Taskbar: Off", s.BottomTaskbarEnabled, () =>
                    {
                        s.BottomTaskbarEnabled = !s.BottomTaskbarEnabled;
                        AuxiliaryWindows.UpdateBottomTaskbar(_state);
                        NotifyChanged();
                    }),
                    ("hm-q-wed", _state.WidgetsEditMode ? "Done Editing" : "Edit Widgets", _state.WidgetsEditMode, () =>
                    {
                        AuxiliaryWindows.SetWidgetsEditMode(_state, !_state.WidgetsEditMode);
                        NotifyChanged();
                    }),
                    ("hm-q-link", s.PcDeckEnabled ? "Phone Link: On" : "Phone Link: Off", s.PcDeckEnabled, () =>
                    {
                        s.PcDeckEnabled = !s.PcDeckEnabled;
                        NotifyChanged();
                    })
                };
                float qx = paneX + 16;
                float qy = py + 80;
                float qw = Math.Max(82.0f, (paneW - 32 - 3 * 8.0f) / 4.0f);
                for (int qi = 0; qi < quickPills.Length; qi++)
                {
                    var qp = quickPills[qi];
                    var qr = new RectangleF(qx + qi * (qw + 8.0f), qy, qw, 28.0f);
                    float hov = GetHover(qp.Id, _renderer.IsHovered(qr, _mouseX, _mouseY));
                    Color bg = qp.Active
                        ? Color.FromArgb((int)(34 + 18 * hov), theme.Accent.R, theme.Accent.G, theme.Accent.B)
                        : Color.FromArgb((int)(18 + 18 * hov), 255, 255, 255);
                    _renderer.FillRoundedRect(qr, 8.0f, bg);
                    _renderer.DrawRoundedRect(qr, 8.0f, qp.Active ? Color.FromArgb(145, theme.Accent.R, theme.Accent.G, theme.Accent.B) : Color.FromArgb(26, 255, 255, 255), 0.9f);
                    _renderer.DrawTextStr(qp.Label, qr, 9.2f, qp.Active, qp.Active ? theme.TextPrimary : theme.TextMuted, hAlign: StringAlignment.Center);
                    if (ControlVisible(qr)) _renderer.AddHitRegion(qp.Id, qr, qp.Act);
                }

                // Top-right shortcut to Wallpapers Studio
                SmallButton("Change Wallpaper", paneX + paneW - 148, py + 14, 134, theme, () =>
                {
                    _state.ActiveSettingsCat = SettingsCategory.Wallpaper;
                    _scrollTarget = 0; _scrollShown = 0; _scrollSpring.Snap(0);
                });
            }
            py += heroH + 14.0f;
        }

        // ====================================================================
        // STEP 3: DIRECT LOCAL IMAGE & VIDEO WALLPAPER STUDIO
        // ====================================================================
        private void RenderWallpaperStudioPage(float paneX, ref float py, float paneW, AppSettings s, ThemeSpec theme)
        {
            Section("LOCAL IMAGE & VIDEO WALLPAPER STUDIO", paneX, ref py, theme);

            // Hero architectural Drag-and-Drop / Browse zone
            const float dropH = 112.0f;
            _dropZoneRect = new RectangleF(paneX, py, paneW, dropH);
            if (IsRowVisible(py, dropH))
            {
                float hov = GetHover("wp-hero-drop", _renderer.IsHovered(_dropZoneRect, _mouseX, _mouseY));
                Color border = _fileDragOver ? theme.Accent : Mix(Color.FromArgb(56, 255, 255, 255), theme.Accent, hov * 0.55f);
                _renderer.FillRoundedRect(_dropZoneRect, 14.0f, Color.FromArgb(_fileDragOver ? 34 : (int)(16 + 10 * hov), 255, 255, 255));
                using (var pen = new Pen(border, _fileDragOver ? 1.8f : 1.15f) { DashStyle = _fileDragOver ? DashStyle.Solid : DashStyle.Dash })
                using (var gp = CreateRoundedPath(_dropZoneRect, 14.0f))
                    _renderer.G.DrawPath(pen, gp);

                _renderer.DrawLucideIcon("image", paneX + 34, py + dropH * 0.5f, 24.0f, _fileDragOver ? theme.Accent : theme.TextPrimary, 1.7f);
                _renderer.DrawTextStr("Drop or Choose Any Image or Video Wallpaper",
                    new RectangleF(paneX + 62, py + 20, paneW - 210, 24), 12.2f, true, theme.TextPrimary);
                _renderer.DrawTextStr("Supports JPG, PNG, WebP, HEIC, BMP & hardware-decoded MP4, WebM, MKV, MOV loops.",
                    new RectangleF(paneX + 62, py + 46, paneW - 210, 42), 9.4f, false, theme.TextMuted, vAlign: StringAlignment.Near, noWrap: false);

                var pickBtn = new RectangleF(paneX + paneW - 140, py + (dropH - 34) * 0.5f, 124, 34);
                float btnHov = GetHover("wp-pick-any", _renderer.IsHovered(pickBtn, _mouseX, _mouseY));
                _renderer.FillRoundedRect(pickBtn, 9.0f, Mix(theme.Accent, Color.White, btnHov * 0.28f));
                _renderer.DrawTextStr("Browse Media...", pickBtn, 9.8f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);

                Action openPicker = () =>
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = "Choose Any Image or Video Wallpaper",
                        Filter = "Media Files (*.jpg;*.jpeg;*.png;*.webp;*.heic;*.bmp;*.mp4;*.webm;*.mkv;*.mov;*.avi;*.wmv)|*.jpg;*.jpeg;*.png;*.webp;*.heic;*.bmp;*.mp4;*.webm;*.mkv;*.mov;*.avi;*.wmv|Images|*.jpg;*.jpeg;*.png;*.webp;*.heic;*.bmp|Videos|*.mp4;*.webm;*.mkv;*.mov;*.avi;*.wmv|All files (*.*)|*.*",
                        CheckFileExists = true
                    };
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        ApplyLocalWallpaperAndRefresh(dlg.FileName);
                };
                if (ControlVisible(pickBtn)) _renderer.AddHitRegion("wp-pick-any", pickBtn, openPicker);
                if (ControlVisible(_dropZoneRect)) _renderer.AddHitRegion("wp-hero-drop", _dropZoneRect, openPicker);
            }
            py += dropH + 12.0f;

            // Fit mode + Video playback controls right under uploader
            int fitIdx = Array.FindIndex(WallpaperService.Fits, f => f.Equals(s.WallpaperFit, StringComparison.OrdinalIgnoreCase));
            if (fitIdx < 0) fitIdx = 0;
            Segmented("Wallpaper fit", "Edge framing for images", paneX, ref py, paneW,
                new[] { "Fill", "Fit", "Span", "Center" }, Math.Clamp(fitIdx, 0, 3), "wpfit", theme, idx =>
                {
                    WallpaperService.SetFit(_state, WallpaperService.Fits[idx]);
                    NotifyChanged();
                });

            if (s.LiveVideoWallpaperEnabled)
            {
                FlatToggleRow(
                    "Live video wallpaper active" + (string.IsNullOrWhiteSpace(s.LiveVideoWallpaperPath) ? "" : $" · {Path.GetFileName(s.LiveVideoWallpaperPath)}"),
                    "Hardware-decoded loop behind icons. Auto-pauses when maximized or in games (0% GPU).",
                    paneX, ref py, paneW, s.LiveVideoWallpaperEnabled, "wp-vid-on", theme, 58.0f, true, () =>
                    {
                        s.LiveVideoWallpaperEnabled = !s.LiveVideoWallpaperEnabled;
                        AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                        NotifyChanged();
                    });
                float spd = Math.Clamp(s.LiveVideoPlaybackSpeed, 0.5f, 1.5f);
                FlatSliderRow("Video playback speed", "Adjust live wallpaper loop pace", $"{spd:0.2}x",
                    paneX, ref py, paneW, (spd - 0.5f) / 1.0f, "wp-vid-spd", theme, n =>
                    {
                        s.LiveVideoPlaybackSpeed = Math.Clamp(0.5f + n * 1.0f, 0.5f, 1.5f);
                        NotifyChanged();
                    });
            }

            // Recent Wallpapers Thumbnail Strip
            s.RecentWallpapers ??= new List<string>();
            var validRecent = s.RecentWallpapers.Where(File.Exists).Take(8).ToList();
            if (validRecent.Count > 0)
            {
                py += 6.0f;
                Section($"MY RECENT WALLPAPERS ({validRecent.Count})", paneX, ref py, theme);
                const float gap = 8.0f;
                int cols = 4;
                float cardW = (paneW - gap * (cols - 1)) / cols;
                float cardH = 82.0f;
                int rows = (validRecent.Count + cols - 1) / cols;
                for (int i = 0; i < validRecent.Count; i++)
                {
                    string path = validRecent[i];
                    int col = i % cols, row = i / cols;
                    float cx = paneX + col * (cardW + gap);
                    float cy = py + row * (cardH + gap);
                    var rc = new RectangleF(cx, cy, cardW, cardH);
                    if (IsRowVisible(cy, cardH))
                    {
                        bool isVideo = WallpaperService.IsVideoFile(path);
                        bool active = isVideo
                            ? (s.LiveVideoWallpaperEnabled && string.Equals(s.LiveVideoWallpaperPath, path, StringComparison.OrdinalIgnoreCase))
                            : (!s.LiveVideoWallpaperEnabled && s.ProceduralWallpaperTheme == 0 && string.IsNullOrWhiteSpace(s.LiveShaderId) &&
                               string.Equals(WallpaperSyncService.ResolveActiveWallpaperPath(_state), path, StringComparison.OrdinalIgnoreCase));
                        float hov = GetHover($"rwall-{i}", _renderer.IsHovered(rc, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(rc, 10.0f, Color.FromArgb(255, 16, 17, 21));

                        var thumbRect = new RectangleF(rc.X + 2, rc.Y + 2, rc.Width - 4, rc.Height - 24);
                        Bitmap thumb = isVideo ? null : GetOrQueueWallpaperThumb(path);
                        if (thumb != null)
                        {
                            var savedClip = _renderer.G.Save();
                            using var gp = CreateRoundedPath(thumbRect, 8.0f);
                            _renderer.G.SetClip(gp, CombineMode.Intersect);
                            _renderer.G.DrawImage(thumb, thumbRect);
                            _renderer.G.Restore(savedClip);
                        }
                        else
                        {
                            using var vGrad = new LinearGradientBrush(thumbRect, Color.FromArgb(255, 24, 28, 38), Color.FromArgb(255, 14, 15, 20), 45.0f);
                            _renderer.G.FillRectangle(vGrad, thumbRect);
                            _renderer.DrawLucideIcon(isVideo ? "video" : "image", thumbRect.X + thumbRect.Width * 0.5f, thumbRect.Y + thumbRect.Height * 0.5f, 16.0f, theme.Accent);
                        }

                        string fName = Path.GetFileName(path);
                        _renderer.DrawTextStr(fName, new RectangleF(rc.X + 6, rc.Bottom - 20, rc.Width - 26, 16), 8.2f, active, active ? theme.Accent : theme.TextPrimary);
                        _renderer.DrawRoundedRect(rc, 10.0f, active ? theme.Accent : Color.FromArgb((int)(28 + 38 * hov), 255, 255, 255), active ? 1.5f : 1.0f);

                        if (ControlVisible(rc))
                        {
                            string capP = path;
                            _renderer.AddHitRegion($"rwall-{i}", rc, () => ApplyLocalWallpaperAndRefresh(capP));
                        }
                        var delR = new RectangleF(rc.Right - 18, rc.Y + 4, 14, 14);
                        if (hov > 0.1f)
                        {
                            _renderer.FillCircle(delR.X + 7, delR.Y + 7, 7, Color.FromArgb(190, 14, 14, 18));
                            _renderer.DrawTextStr("\u00D7", delR, 8.5f, true, Color.White, hAlign: StringAlignment.Center);
                            if (ControlVisible(delR))
                            {
                                string capDel = path;
                                _renderer.AddHitRegion($"rwall-del-{i}", delR, () =>
                                {
                                    s.RecentWallpapers.Remove(capDel);
                                    NotifyChanged();
                                });
                            }
                        }
                    }
                }
                py += rows * (cardH + gap) + 10.0f;
            }

            // Clean secondary action bar & Built-in / Online Templates below
            Section("SETUP TEMPLATES & CLOUD CATALOG", paneX, ref py, theme);
            {
                float bx = paneX;
                float rowY = py;
                const float btnH = 29.0f;
                const float gap = 8.0f;
                void SecPill(string id, string lbl, bool primary, Action click)
                {
                    float tw = _renderer.MeasureTextWidth(lbl, 9.4f, primary);
                    float w = Math.Max(92.0f, tw + 22.0f);
                    if (bx > paneX + 0.5f && bx + w > paneX + paneW + 0.5f) { bx = paneX; rowY += btnH + 7.0f; }
                    var rect = new RectangleF(bx, rowY, w, btnH);
                    if (IsRowVisible(rowY, btnH))
                    {
                        float hov = GetHover(id, _renderer.IsHovered(rect, _mouseX, _mouseY));
                        if (primary)
                        {
                            _renderer.FillRoundedRect(rect, 8.0f, Mix(theme.Accent, Color.White, hov * 0.25f));
                            _renderer.DrawTextStr(lbl, rect, 9.4f, true, ThemeSpec.AdaptiveInkForBackground(theme.Accent), hAlign: StringAlignment.Center);
                        }
                        else
                        {
                            _renderer.FillRoundedRect(rect, 8.0f, Color.FromArgb((int)(18 + 18 * hov), 255, 255, 255));
                            _renderer.DrawRoundedRect(rect, 8.0f, Color.FromArgb(36, 255, 255, 255), 0.9f);
                            _renderer.DrawTextStr(lbl, rect, 9.4f, false, theme.TextPrimary, hAlign: StringAlignment.Center);
                        }
                        if (ControlVisible(rect)) _renderer.AddHitRegion(id, rect, click);
                    }
                    bx += w + gap;
                }

                SecPill("tpl-save", "Save Current Setup", true, () =>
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
                SecPill("tpl-import", "Import File", false, () =>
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
                SecPill("tpl-browse", "Browse Online Hub", false, () =>
                {
                    try { Process.Start(new ProcessStartInfo(DesktopTemplateService.ResolveHubUrl(_state)) { UseShellExecute = true }); } catch { }
                });
                SecPill("tpl-sync-online", DesktopTemplateService.OnlineFetchInFlight ? "Syncing..." : "Sync Cloud Catalog", false, () =>
                {
                    _ = Task.Run(async () =>
                    {
                        await DesktopTemplateService.FetchOnlineTemplatesAsync(_state).ConfigureAwait(false);
                        IslandMainForm.InvokeOnUiThread(() => { if (!IsDisposed) RenderNow(); });
                    });
                    RenderNow();
                });
                SecPill("tpl-picker", "Floating Carousel", false, IslandMainForm.ToggleWallpaperPicker);
                if (DesktopTemplateService.CanUndo)
                {
                    SecPill("tpl-undo", "Undo Previous Layout", false, () =>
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
                py = rowY + btnH + 12.0f;
            }

            // Render Built-in & Custom + Online templates cleanly (skipping offscreen rows)
            var templates = DesktopTemplateService.GetAllTemplates();
            foreach (var tpl in templates)
            {
                bool active = string.Equals(s.ActiveDesktopTemplateId, tpl.Id, StringComparison.OrdinalIgnoreCase);
                const float rowH = 54.0f;
                if (IsRowVisible(py, rowH))
                {
                    float textW = Math.Max(140.0f, paneW - 186.0f);
                    _renderer.DrawTextStr($"{tpl.Name}  ·  {(tpl.IsBuiltIn ? "Built-in" : "Custom")}", new RectangleF(paneX, py + 4, textW, 20), 10.8f, true,
                        active ? theme.Accent : theme.TextPrimary);
                    _renderer.DrawTextStr(tpl.Description ?? "", new RectangleF(paneX, py + 24, textW, 26), 9.0f, false, theme.TextMuted, noWrap: false);
                    var expRect = new RectangleF(paneX + paneW - 172, py + 11, 74, 28);
                    _renderer.FillRoundedRect(expRect, 8.0f, Color.FromArgb(18, 255, 255, 255));
                    _renderer.DrawTextStr("Export", expRect, 9.2f, false, theme.TextMuted, hAlign: StringAlignment.Center);
                    if (ControlVisible(expRect))
                    {
                        var capExp = tpl;
                        _renderer.AddHitRegion($"tpl-exp-{tpl.Id}", expRect, () =>
                        {
                            using var dlg = new SaveFileDialog { Title = "Export Desktop Template", Filter = "meniq Template (*.meniqtemplate)|*.meniqtemplate", FileName = $"{capExp.Id}.meniqtemplate" };
                            if (dlg.ShowDialog() == DialogResult.OK) DesktopTemplateService.ExportTemplateFile(capExp, dlg.FileName);
                        });
                    }
                    var appRect = new RectangleF(paneX + paneW - 90, py + 11, 90, 28);
                    _renderer.FillRoundedRect(appRect, 8.0f, active ? theme.Accent : Color.FromArgb(28, 255, 255, 255));
                    _renderer.DrawTextStr(active ? "Active" : "Apply", appRect, 9.4f, true,
                        active ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
                    if (ControlVisible(appRect))
                    {
                        var capTpl = tpl;
                        _renderer.AddHitRegion($"tpl-app-{tpl.Id}", appRect, () => ApplyDesktopTemplateAndRefresh(capTpl));
                    }
                }
                py += rowH;
                if (IsRowVisible(py, 2.0f)) _renderer.DrawLine(paneX, py, paneX + paneW, py, Color.FromArgb(255, 30, 30, 32), 1.0f);
                py += 4.0f;
            }

            var onlineList = DesktopTemplateService.GetOnlineTemplatesSnapshot();
            if (onlineList.Count > 0)
            {
                py += 8.0f;
                Section($"ONLINE 4K CATALOG ({onlineList.Count})", paneX, ref py, theme);
                foreach (var ot in onlineList)
                {
                    bool act = string.Equals(s.ActiveDesktopTemplateId, ot.Id, StringComparison.OrdinalIgnoreCase);
                    const float rowH = 48.0f;
                    if (IsRowVisible(py, rowH))
                    {
                        float textW = Math.Max(140.0f, paneW - 102.0f);
                        _renderer.DrawTextStr($"{ot.Name}  ·  {ot.Category}", new RectangleF(paneX, py + 4, textW, 18), 10.4f, true, act ? theme.Accent : theme.TextPrimary);
                        _renderer.DrawTextStr(ot.Tagline ?? "", new RectangleF(paneX, py + 23, textW, 20), 8.6f, false, theme.TextMuted);
                        var appRect = new RectangleF(paneX + paneW - 90, py + 10, 90, 26);
                        _renderer.FillRoundedRect(appRect, 8.0f, act ? theme.Accent : Color.FromArgb(26, 255, 255, 255));
                        _renderer.DrawTextStr(act ? "Active" : "Apply", appRect, 9.2f, true,
                            act ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(appRect) && ot.Spec != null)
                        {
                            var capSpec = ot.Spec;
                            _renderer.AddHitRegion($"tpl-onl-{ot.Id}", appRect, () =>
                                _ = DesktopTemplateService.ApplyTemplateFromHubPayloadAwaitableAsync(_state, capSpec.Id, System.Text.Json.JsonSerializer.Serialize(capSpec)));
                        }
                    }
                    py += rowH;
                }
            }

            py += 8.0f;
            Section("LIVE WALLPAPER PERFORMANCE & COLORS", paneX, ref py, theme);
            ToggleRow("Pause when maximized or fullscreen", "Drops to 0% GPU & ~0% CPU whenever any window covers desktop.", paneX, ref py, paneW,
                s.LiveWallpaperPauseWhenCovered, "lw-pausecov", theme, () =>
                {
                    s.LiveWallpaperPauseWhenCovered = !s.LiveWallpaperPauseWhenCovered;
                    s.PauseVideoWallpaperWhenCovered = s.LiveWallpaperPauseWhenCovered;
                    AuxiliaryWindows.WakeProceduralWallpaperIfNeeded();
                    NotifyChanged();
                });
            ToggleRow("Audio-reactive shader pulse", "Subtle low-frequency reaction synced to playing audio", paneX, ref py, paneW,
                s.LiveWallpaperAudioReactive, "lw-audioreact", theme, () => { s.LiveWallpaperAudioReactive = !s.LiveWallpaperAudioReactive; NotifyChanged(); });
            ToggleRow("Mouse-reactive parallax", "Subtle cursor parallax on supported shaders", paneX, ref py, paneW,
                s.LiveWallpaperMouseReactive, "lw-mousereact", theme, () => { s.LiveWallpaperMouseReactive = !s.LiveWallpaperMouseReactive; NotifyChanged(); });
            FlatSliderRow("Shader speed", null, $"{s.LiveShaderSpeed:0.2}x", paneX, ref py, paneW,
                (Math.Clamp(s.LiveShaderSpeed, 0.25f, 2.0f) - 0.25f) / 1.75f, "lw-speed", theme, n =>
                {
                    s.LiveShaderSpeed = Math.Clamp(0.25f + n * 1.75f, 0.25f, 2.0f);
                    NotifyChanged();
                });
            FlatSliderRow("Video Hue", null, $"{(int)MathF.Round(Math.Clamp(s.WallpaperHue, -180.0f, 180.0f))}\u00B0", paneX, ref py, paneW,
                (Math.Clamp(s.WallpaperHue, -180.0f, 180.0f) + 180.0f) / 360.0f, "wp-hue", theme, n =>
                {
                    s.WallpaperHue = MathF.Round(-180.0f + n * 360.0f);
                    AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                    NotifyChanged();
                });
            FlatSliderRow("Video Saturation", null, $"{(int)MathF.Round(Math.Clamp(s.WallpaperSaturation, 0.0f, 200.0f))}%", paneX, ref py, paneW,
                Math.Clamp(s.WallpaperSaturation, 0.0f, 200.0f) / 200.0f, "wp-sat", theme, n =>
                {
                    s.WallpaperSaturation = MathF.Round(n * 200.0f);
                    AuxiliaryWindows.UpdateLiveVideoWallpaper(_state);
                    NotifyChanged();
                });
        }

        // ====================================================================
        // STEP 4: NATIVE DESKTOP WIDGET GALLERY + LIVE CUSTOMIZER
        // ====================================================================
        private sealed record NativeWidgetPreset(
            string Key, string Title, string Subtitle, string Category,
            WidgetType Type, string Archetype, string SizeClass, string DefaultLabel, int DefaultStyleMode, string IslandId);

        private static readonly NativeWidgetPreset[] NativeWidgetPresets =
        {
            // Editorial & Hero Clocks
            new("clk-hero-serif", "Giant Hero Serif", "Large editorial display clock & serif date rule", "Clocks", WidgetType.DayClock, "giant-hero-serif", "medium", "", 3, ""),
            new("clk-vert-neon", "Vertical Stacked Neon", "Tall stacked HH / MM digits with neon edge bar", "Clocks", WidgetType.DayClock, "vertical-stacked-neon", "small", "", 3, ""),
            new("clk-split-cond", "Split Poster Condensed", "Editorial condensed poster numerals with accent bar", "Clocks", WidgetType.DayClock, "split-poster-condensed", "medium", "", 3, ""),
            new("clk-orbital", "Orbital Ring Minimal", "Minimal orbit seconds ring, moon illumination & time", "Clocks", WidgetType.DayClock, "orbital-ring-minimal", "medium", "", 0, ""),
            new("clk-editorial", "Bottom-Left Editorial", "Clean bold desktop time tucked beside hairline accent", "Clocks", WidgetType.DayClock, "bottom-left-editorial", "medium", "", 3, ""),
            new("clk-scoreboard", "Broadcast Scoreboard", "Crisp live time, date, weather & battery panel", "Clocks", WidgetType.DayClock, "broadcast-scoreboard", "medium", "", 0, ""),
            new("clk-capsule", "Minimal Glass Capsule", "Single horizontal pill with time, date & temperature", "Clocks", WidgetType.DayClock, "minimal-bar-clock", "medium", "", 0, ""),
            new("clk-pitwall", "Pit-Wall Telemetry HUD", "Monospace seconds clock with live CPU, RAM & Battery", "Clocks", WidgetType.DayClock, "pitwall-telemetry-hud", "medium", "PIT-WALL", 1, ""),
            new("clk-dayclock", "Custom Day & Date", "Classic spaced weekday, calendar date & live weather", "Clocks", WidgetType.DayClock, "", "medium", "", 3, "dayclock"),
            new("clk-analog", "Analog Clock", "Sweeping minute/hour hands on optical glass", "Clocks", WidgetType.AnalogClock, "", "small", "", 0, "analogclock"),
            new("clk-flip", "Flip Clock", "Retro split-flap cards with live seconds readout", "Clocks", WidgetType.FlipClock, "", "medium", "", 1, "flipclock"),
            new("clk-world", "World Clock Dual", "Local clock compared beside your picked city", "Clocks", WidgetType.WorldClock, "", "medium", "", 0, "clock"),

            // iOS Liquid Glass Suite
            new("ios-battery", "iOS Battery Rings", "PC, paired iPhone & Bluetooth accessory rings", "iOS Glass", WidgetType.IosBatteryRings, "ios-battery-rings", "medium", "", 0, ""),
            new("ios-stack", "iOS Smart Stack", "Scrollable multi-widget carousel with dot pager", "iOS Glass", WidgetType.IosSmartStack, "ios-smart-stack", "medium", "", 0, ""),
            new("ios-weather", "iOS Live Sky Weather", "Live sky gradient, current temp, UV & 5h strip", "iOS Glass", WidgetType.IosWeatherSky, "ios-weather-sky", "medium", "", 0, ""),
            new("ios-activity", "iOS Activity Rings", "Concentric live CPU, RAM & GPU activity rings", "iOS Glass", WidgetType.IosActivityRings, "ios-activity-rings", "small", "", 0, ""),
            new("ios-cal", "iOS Calendar & Countdown", "Month grid with upcoming countdown events", "iOS Glass", WidgetType.IosCalendarCountdown, "ios-calendar-countdown", "medium", "", 0, ""),
            new("ios-world", "iOS Precision World Clock", "Clean analog day/night dials across timezones", "iOS Glass", WidgetType.IosWorldClock, "ios-world-clock", "medium", "", 0, ""),
            new("ios-photos", "iOS Borderless Photos", "Edge-to-edge cycling memories squircle frame", "iOS Glass", WidgetType.IosPhotosMemory, "ios-photos-memory", "small", "", 0, ""),
            new("ios-music", "iOS StandBy Now Playing", "Adaptive album wash, controls & progress scrub", "iOS Glass", WidgetType.IosNowPlaying, "ios-now-playing", "medium", "", 0, ""),

            // Media & Focus
            new("med-vinyl", "Spinning Vinyl Sleeve", "Rotating vinyl disc with album label & controls", "Media & Focus", WidgetType.VinylPlayer, "", "medium", "", 0, "vinylplayer"),
            new("med-album", "Album Cover Card", "Full-bleed square artwork with bottom playback scrim", "Media & Focus", WidgetType.AlbumCard, "", "small", "", 0, "albumcard"),
            new("med-lyrics", "Synced Lyrics Card", "Translucent desktop lyrics tile following current track", "Media & Focus", WidgetType.LyricsCard, "", "medium", "", 0, "lyricscard"),
            new("med-pomodoro", "Focus Pomodoro Timer", "25m focus & 5m break sessions with ambient sound", "Media & Focus", WidgetType.FocusTimer, "", "medium", "", 0, "focus"),
            new("med-now", "Compact Now Playing", "Streamlined track info & play/pause pill card", "Media & Focus", WidgetType.NowPlaying, "", "medium", "", 0, "nowplaying"),

            // Lifestyle, Telemetry & Utility
            new("sys-moon", "Astronomy & Moon Phase", "Real lunar phase illumination & live sky badge", "System & Info", WidgetType.CustomTile, "astronomy-moon", "medium", "LUNAR TELEMETRY", 0, ""),
            new("sys-badge", "Matchday / Custom Badge", "Editable accent-stripe headline, temp & PC telemetry", "System & Info", WidgetType.CustomTile, "matchday-badge", "medium", "MATCHDAY · LIVE", 0, ""),
            new("sys-stats", "System Telemetry Stats", "Real-time CPU, GPU, memory & thermal monitor", "System & Info", WidgetType.PcStats, "", "medium", "", 0, "stats"),
            new("sys-net", "Network Bandwidth Graph", "Live download & upload sparkline speed meter", "System & Info", WidgetType.NetSpeed, "", "medium", "", 0, "netspeed"),
            new("sys-cal", "Today Calendar", "Clean date summary and week strip", "System & Info", WidgetType.Calendar, "", "small", "", 0, "calendar"),
            new("sys-todo", "Desktop To-Do Checklist", "Interactive tasks checklist synced with desktop", "System & Info", WidgetType.TodoList, "", "medium", "", 0, "todo"),
            new("sys-countdown", "Event Countdown", "Live days & hours until your next milestone", "System & Info", WidgetType.Countdown, "", "small", "", 0, "countdown"),
            new("sys-quote", "Minimal Daily Quote", "Curated typography quote card — click to cycle", "System & Info", WidgetType.DailyQuote, "", "medium", "", 0, "quote"),
            new("sys-friends", "Online Friends", "Live status across Discord, Xbox & Steam", "System & Info", WidgetType.OnlineFriends, "", "medium", "", 0, "friends")
        };

        private static string GetWidgetDisplayTitle(DesktopWidgetForm w)
        {
            if (w == null) return "Widget";
            var match = Array.Find(NativeWidgetPresets, p =>
                p.Type == w.WidgetType &&
                (string.IsNullOrWhiteSpace(p.Archetype)
                    ? string.IsNullOrWhiteSpace(w.Archetype)
                    : string.Equals(p.Archetype, w.Archetype, StringComparison.OrdinalIgnoreCase)));
            if (match != null) return match.Title;
            return string.IsNullOrWhiteSpace(w.CustomLabel) ? w.WidgetType.ToString() : w.CustomLabel;
        }

        private void RenderWidgetStudioPage(float paneX, ref float py, float paneW, AppSettings s, ThemeSpec theme)
        {
            if (!string.IsNullOrWhiteSpace(PendingSelectedWidgetInstanceId))
            {
                _selectedWidgetInstanceId = PendingSelectedWidgetInstanceId;
                PendingSelectedWidgetInstanceId = "";
            }

            Section("DESKTOP WIDGET STUDIO", paneX, ref py, theme);

            // Top quick action row
            ToggleRow("Edit desktop layout (drag, snap & resize)",
                "",
                paneX, ref py, paneW, _state.WidgetsEditMode, "ws-editmode", theme, () =>
                {
                    AuxiliaryWindows.SetWidgetsEditMode(_state, !_state.WidgetsEditMode);
                    NotifyChanged();
                });

            ToggleRow("Per-wallpaper widget layouts",
                "",
                paneX, ref py, paneW, s.PerWallpaperWidgetLayouts, "ws-perwall", theme, () =>
                {
                    s.PerWallpaperWidgetLayouts = !s.PerWallpaperWidgetLayouts;
                    NotifyChanged();
                });

            var activeWidgets = AuxiliaryWindows.GetActiveDesktopWidgets();
            DesktopWidgetForm selectedWidget = null;
            if (!string.IsNullOrWhiteSpace(_selectedWidgetInstanceId))
                selectedWidget = activeWidgets.FirstOrDefault(w => string.Equals(w.InstanceId, _selectedWidgetInstanceId, StringComparison.OrdinalIgnoreCase));
            if (selectedWidget == null && activeWidgets.Count > 0)
            {
                selectedWidget = activeWidgets[0];
                _selectedWidgetInstanceId = selectedWidget.InstanceId ?? "";
            }

            // Active Desktop Widgets Pill Strip
            py += 6.0f;
            Section($"ACTIVE ON DESKTOP ({activeWidgets.Count})", paneX, ref py, theme);
            if (activeWidgets.Count == 0)
            {
                if (IsRowVisible(py, 26.0f))
                    _renderer.DrawTextStr("No widgets pinned on your desktop yet. Click + Add on any preset card below.", new RectangleF(paneX, py, paneW, 22), 9.6f, false, theme.TextMuted);
                py += 28.0f;
            }
            else
            {
                float bx = paneX;
                float rowY = py;
                const float chipH = 28.0f;
                for (int ai = 0; ai < activeWidgets.Count; ai++)
                {
                    var w = activeWidgets[ai];
                    if (string.IsNullOrWhiteSpace(w.InstanceId)) w.InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
                    string lbl = GetWidgetDisplayTitle(w);
                    float tw = _renderer.MeasureTextWidth(lbl, 9.2f, true);
                    float pw = Math.Clamp(tw + 26.0f, 84.0f, 220.0f);
                    if (bx > paneX + 0.5f && bx + pw > paneX + paneW + 0.5f) { bx = paneX; rowY += chipH + 6.0f; }
                    var pr = new RectangleF(bx, rowY, pw, chipH);
                    bool sel = ReferenceEquals(w, selectedWidget);
                    if (IsRowVisible(rowY, chipH))
                    {
                        float hov = GetHover($"ws-act-{w.InstanceId}", _renderer.IsHovered(pr, _mouseX, _mouseY));
                        _renderer.FillRoundedRect(pr, 9.0f, sel ? Color.FromArgb(46, theme.Accent.R, theme.Accent.G, theme.Accent.B) : Color.FromArgb((int)(20 + 18 * hov), 255, 255, 255));
                        _renderer.DrawRoundedRect(pr, 9.0f, sel ? theme.Accent : Color.FromArgb(30, 255, 255, 255), sel ? 1.3f : 0.9f);
                        _renderer.DrawTextStr(lbl, pr, 9.2f, sel, theme.TextPrimary, hAlign: StringAlignment.Center);
                        if (ControlVisible(pr))
                        {
                            string capId = w.InstanceId;
                            _renderer.AddHitRegion($"ws-act-{w.InstanceId}", pr, () => { _selectedWidgetInstanceId = capId; });
                        }
                    }
                    bx += pw + 7.0f;
                }
                py = rowY + chipH + 12.0f;
            }

            // Inline Per-Widget Live Customizer
            if (selectedWidget != null && !selectedWidget.IsDisposed)
            {
                string wName = GetWidgetDisplayTitle(selectedWidget);
                Section($"CUSTOMIZE SELECTED: {wName.ToUpperInvariant()}", paneX, ref py, theme);

                // Quick Duplicate / Edit Label / Remove bar
                if (IsRowVisible(py, 32.0f))
                {
                    SmallButton("Edit Label", paneX, py, 94, theme, () =>
                    {
                        string next = TextPromptForm.Ask("Widget Custom Label", "Custom header or badge label (blank for automatic):", selectedWidget.CustomLabel);
                        if (next != null)
                        {
                            selectedWidget.CustomLabel = next.Trim();
                            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                            selectedWidget.ForceRenderNow();
                            NotifyChanged();
                        }
                    });
                    SmallButton("Duplicate", paneX + 102, py, 92, theme, () =>
                    {
                        var dup = AuxiliaryWindows.DuplicateDesktopWidget(_state, selectedWidget);
                        if (dup != null) _selectedWidgetInstanceId = dup.InstanceId;
                        NotifyChanged();
                    });
                    var remR = new RectangleF(paneX + paneW - 96, py, 96, 30);
                    float remHov = GetHover("ws-cust-rem", _renderer.IsHovered(remR, _mouseX, _mouseY));
                    _renderer.FillRoundedRect(remR, 8.0f, Color.FromArgb((int)(34 + 30 * remHov), 220, 38, 38));
                    _renderer.DrawTextStr("Remove", remR, 9.4f, true, Color.FromArgb(255, 255, 130, 125), hAlign: StringAlignment.Center);
                    if (ControlVisible(remR))
                    {
                        var capSel = selectedWidget;
                        _renderer.AddHitRegion("ws-cust-rem", remR, () =>
                        {
                            AuxiliaryWindows.RemoveDesktopWidgetInstance(_state, capSel);
                            _selectedWidgetInstanceId = "";
                            NotifyChanged();
                        });
                    }
                }
                py += 38.0f;

                // Surface Style Mode: 0=Glass, 1=Obsidian, 2=Minimal Frost, 3=Borderless
                Segmented("Surface style", "", paneX, ref py, paneW,
                    new[] { "Glass", "Obsidian", "Light", "Borderless" }, Math.Clamp(selectedWidget.StyleMode, 0, 3), "ws-style", theme, idx =>
                    {
                        selectedWidget.StyleMode = idx;
                        AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                        selectedWidget.ForceRenderNow();
                        NotifyChanged();
                    });

                // Scale Slider (60% - 180%)
                Slider("Widget scale", $"{selectedWidget.ScalePercent}%", paneX, ref py, paneW,
                    (Math.Clamp(selectedWidget.ScalePercent, 60, 180) - 60.0f) / 120.0f, "ws-scale", theme, n =>
                    {
                        int sc = Math.Clamp((int)MathF.Round(60.0f + n * 120.0f), 60, 180);
                        selectedWidget.ApplyScale(sc, keepTopLeft: true);
                        AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                        selectedWidget.ForceRenderNow();
                        NotifyChanged();
                    });

                // Opacity Slider (35% - 100%)
                Slider("Opacity", $"{selectedWidget.OpacityPercent}%", paneX, ref py, paneW,
                    (Math.Clamp(selectedWidget.OpacityPercent, 35, 100) - 35.0f) / 65.0f, "ws-opac", theme, n =>
                    {
                        selectedWidget.OpacityPercent = Math.Clamp((int)MathF.Round(35.0f + n * 65.0f), 35, 100);
                        AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                        selectedWidget.ForceRenderNow();
                        NotifyChanged();
                    });

                // iOS / Card Size Class (for iOS Glass & flexible cards)
                if ((int)selectedWidget.WidgetType >= 24)
                {
                    int szIdx = selectedWidget.SizeClass == "small" ? 0 : (selectedWidget.SizeClass == "large" ? 2 : 1);
                    Segmented("Card size grid", "Standard iOS squircle proportions", paneX, ref py, paneW,
                        new[] { "Small 2\u00D72", "Medium 4\u00D72", "Large 4\u00D74" }, szIdx, "ws-ios-sz", theme, idx =>
                        {
                            string nextSz = idx == 0 ? "small" : (idx == 2 ? "large" : "medium");
                            selectedWidget.SizeClass = nextSz;
                            selectedWidget.ApplyArchetypeMetadata(new WidgetPinRecord
                            {
                                InstanceId = selectedWidget.InstanceId,
                                Type = (int)selectedWidget.WidgetType,
                                X = selectedWidget.ScreenX,
                                Y = selectedWidget.ScreenY,
                                ScalePercent = selectedWidget.ScalePercent,
                                Archetype = selectedWidget.Archetype,
                                SizeClass = nextSz,
                                StackTypes = new List<int>(selectedWidget.StackTypes),
                                CornerRadiusDip = selectedWidget.CornerRadiusDip
                            });
                            selectedWidget.ApplyScale(selectedWidget.ScalePercent, keepTopLeft: true);
                            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                            selectedWidget.ForceRenderNow();
                            NotifyChanged();
                        });
                }

                // Typography + Alignment for Clock / Badge widgets
                if (selectedWidget.WidgetType == WidgetType.DayClock || selectedWidget.WidgetType == WidgetType.CustomTile || selectedWidget.WidgetType == WidgetType.MinimalClock)
                {
                    int alignIdx = selectedWidget.CustomAlign == "center" ? 1 : (selectedWidget.CustomAlign == "right" ? 2 : 0);
                    Segmented("Text alignment", "", paneX, ref py, paneW,
                        new[] { "Left", "Center", "Right" }, alignIdx, "ws-align", theme, idx =>
                        {
                            selectedWidget.CustomAlign = idx == 1 ? "center" : (idx == 2 ? "right" : "left");
                            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                            selectedWidget.ForceRenderNow();
                            NotifyChanged();
                        });

                    if (IsRowVisible(py, 32.0f))
                    {
                        string[] fontFams = { "Segoe UI", "Inter", "Georgia", "Bahnschrift Condensed", "Consolas" };
                        _renderer.DrawTextStr("Typography", new RectangleF(paneX, py + 4, 96, 22), 10.6f, true, theme.TextPrimary);
                        float fx = paneX + 104.0f;
                        foreach (string ff in fontFams)
                        {
                            float fw = Math.Max(58.0f, _renderer.MeasureTextWidth(ff, 8.6f, true) + 16.0f);
                            if (fx + fw > paneX + paneW) break;
                            var fr = new RectangleF(fx, py + 2, fw, 26);
                            bool sel = string.Equals(selectedWidget.CustomFontFamily, ff, StringComparison.OrdinalIgnoreCase) ||
                                       (string.IsNullOrWhiteSpace(selectedWidget.CustomFontFamily) && ff == "Segoe UI");
                            _renderer.FillRoundedRect(fr, 7.0f, sel ? theme.Accent : Color.FromArgb(20, 255, 255, 255));
                            _renderer.DrawTextStr(ff, fr, 8.4f, sel, sel ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
                            if (ControlVisible(fr))
                            {
                                string capF = ff;
                                _renderer.AddHitRegion($"ws-ff-{ff}", fr, () =>
                                {
                                    selectedWidget.CustomFontFamily = capF;
                                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                                    selectedWidget.ForceRenderNow();
                                    NotifyChanged();
                                });
                            }
                            fx += fw + 5.0f;
                        }
                    }
                    py += 34.0f;
                }

                // Color & Auto-Accent Row
                if (IsRowVisible(py, 34.0f))
                {
                    _renderer.DrawTextStr("Widget tint", new RectangleF(paneX, py + 5, 110, 22), 10.6f, true, theme.TextPrimary);
                    bool autoMatch = selectedWidget.CustomColorArgb == 0;
                    var autoBtn = new RectangleF(paneX + 114, py + 3, 128, 26);
                    _renderer.FillRoundedRect(autoBtn, 8.0f, autoMatch ? theme.Accent : Color.FromArgb(22, 255, 255, 255));
                    _renderer.DrawTextStr("Match Wallpaper", autoBtn, 8.6f, autoMatch, autoMatch ? ThemeSpec.AdaptiveInkForBackground(theme.Accent) : theme.TextPrimary, hAlign: StringAlignment.Center);
                    if (ControlVisible(autoBtn))
                    {
                        _renderer.AddHitRegion("ws-tint-auto", autoBtn, () =>
                        {
                            selectedWidget.CustomColorArgb = 0;
                            selectedWidget.CustomAccent = Color.FromArgb(_state.Settings.DayClockAccentColorArgb);
                            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                            selectedWidget.ForceRenderNow();
                            NotifyChanged();
                        });
                    }

                    Color[] swatches =
                    {
                        Color.FromArgb(255, 245, 245, 247),
                        Color.FromArgb(255, 255, 85, 0),
                        Color.FromArgb(255, 56, 189, 248),
                        Color.FromArgb(255, 168, 85, 247),
                        Color.FromArgb(255, 48, 209, 88),
                        Color.FromArgb(255, 255, 214, 10)
                    };
                    float sx = paneX + 252;
                    for (int si = 0; si < swatches.Length; si++)
                    {
                        var sw = swatches[si];
                        var sr = new RectangleF(sx + si * 28.0f, py + 5, 22, 22);
                        bool cur = selectedWidget.CustomColorArgb == sw.ToArgb();
                        _renderer.FillCircle(sr.X + 11, sr.Y + 11, 9.5f, sw);
                        if (cur) _renderer.DrawCircle(sr.X + 11, sr.Y + 11, 11.5f, Color.White, 1.5f);
                        if (ControlVisible(sr))
                        {
                            Color capSw = sw;
                            _renderer.AddHitRegion($"ws-sw-{si}", sr, () =>
                            {
                                selectedWidget.CustomAccent = capSw;
                                selectedWidget.CustomColorArgb = capSw.ToArgb();
                                AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                                selectedWidget.ForceRenderNow();
                                NotifyChanged();
                            });
                        }
                    }
                    SmallButton("Picker...", paneX + paneW - 76, py + 1, 76, theme, () =>
                    {
                        Color init = selectedWidget.CustomColorArgb != 0 ? Color.FromArgb(selectedWidget.CustomColorArgb) : Color.White;
                        using var cd = new ColorDialog { Color = init, FullOpen = true };
                        if (cd.ShowDialog(this) == DialogResult.OK)
                        {
                            selectedWidget.CustomAccent = cd.Color;
                            selectedWidget.CustomColorArgb = cd.Color.ToArgb();
                            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, selectedWidget);
                            selectedWidget.ForceRenderNow();
                            NotifyChanged();
                        }
                    });
                }
                py += 40.0f;
            }

            // Categorized Native Widget Gallery
            py += 6.0f;
            Section("NATIVE WIDGET GALLERY", paneX, ref py, theme);
            string[] filterLabels = { "All", "Clocks", "iOS Glass", "Media & Focus", "System & Info" };
            _widgetFilterTab = DrawStudioSubTabs(filterLabels, _widgetFilterTab, "wflt", paneX, ref py, paneW, theme);

            string activeCat = _widgetFilterTab switch
            {
                1 => "Clocks",
                2 => "iOS Glass",
                3 => "Media & Focus",
                4 => "System & Info",
                _ => "All"
            };
            var shownPresets = NativeWidgetPresets.Where(p => activeCat == "All" || p.Category == activeCat).ToList();

            const float gGap = 12.0f;
            float gCardW = (paneW - gGap) * 0.5f;
            float gCardH = 166.0f + (UiScale - 1.0f) * 52.0f;
            for (int i = 0; i < shownPresets.Count; i++)
            {
                var p = shownPresets[i];
                int col = i % 2, row = i / 2;
                float cx = paneX + col * (gCardW + gGap);
                float cy = py + row * (gCardH + gGap);
                var rc = new RectangleF(cx, cy, gCardW, gCardH);
                if (IsRowVisible(cy, gCardH))
                {
                    bool pinned = AuxiliaryWindows.IsDesktopWidgetPinned(_state, p.Type, p.Archetype);
                    float hov = GetHover($"wg-{p.Key}", _renderer.IsHovered(rc, _mouseX, _mouseY));

                    _renderer.FillRoundedRect(rc, 13.0f, Color.FromArgb(255, 14, 15, 19));
                    _renderer.DrawRoundedRect(rc, 13.0f, pinned ? theme.Accent : Mix(Color.FromArgb(255, 34, 36, 42), theme.Accent, hov * 0.55f), pinned ? 1.4f : 1.0f);

                    var previewBox = new RectangleF(rc.X + 10, rc.Y + 10, rc.Width - 20, 96);
                    _renderer.FillRoundedRect(previewBox, 10.0f, Color.FromArgb(255, 21, 22, 28));
                    bool drew = DrawDesktopWidgetPreviewPreset(p, previewBox);
                    if (!drew)
                    {
                        _renderer.DrawLucideIcon("gauge", previewBox.X + previewBox.Width * 0.5f, previewBox.Y + previewBox.Height * 0.5f, 22.0f, theme.TextMuted);
                    }

                    float footY = previewBox.Bottom + 8.0f;
                    _renderer.DrawTextStr(p.Title, new RectangleF(rc.X + 12, footY, rc.Width - 102, 18), 10.0f, true, theme.TextPrimary);
                    _renderer.DrawTextStr(p.Subtitle, new RectangleF(rc.X + 12, footY + 19, rc.Width - 24, Math.Max(22.0f, rc.Bottom - (footY + 23.0f))), 8.4f, false, theme.TextMuted, vAlign: StringAlignment.Near, noWrap: false);

                    var addBtn = new RectangleF(rc.Right - 86, footY - 2, 76, 22);
                    _renderer.FillRoundedRect(addBtn, 8.0f, pinned ? Color.FromArgb(46, theme.Accent.R, theme.Accent.G, theme.Accent.B) : theme.TextPrimary);
                    _renderer.DrawTextStr(pinned ? "+ Add More" : "+ Add", addBtn, 8.4f, true, pinned ? theme.Accent : ThemeSpec.AdaptiveInkForBackground(theme.TextPrimary), hAlign: StringAlignment.Center);

                    if (ControlVisible(addBtn))
                    {
                        var capP = p;
                        _renderer.AddHitRegion($"wg-add-{p.Key}", addBtn, () =>
                        {
                            var added = AuxiliaryWindows.AddDesktopWidgetPreset(_state, capP.Type, capP.Archetype, capP.SizeClass, capP.DefaultLabel, capP.DefaultStyleMode);
                            if (added != null) _selectedWidgetInstanceId = added.InstanceId;
                            NotifyChanged();
                        });
                    }
                    else if (ControlVisible(rc))
                    {
                        var capP = p;
                        _renderer.AddHitRegion($"wg-card-{p.Key}", rc, () =>
                        {
                            var added = AuxiliaryWindows.AddDesktopWidgetPreset(_state, capP.Type, capP.Archetype, capP.SizeClass, capP.DefaultLabel, capP.DefaultStyleMode);
                            if (added != null) _selectedWidgetInstanceId = added.InstanceId;
                            NotifyChanged();
                        });
                    }
                }
            }
            int gRows = (shownPresets.Count + 1) / 2;
            py += gRows * (gCardH + gGap) + 12.0f;

            // Quick Weather City & Countdown management strip
            Section("WEATHER & COUNTDOWN DATA", paneX, ref py, theme);
            if (IsRowVisible(py, 36.0f))
            {
                _renderer.DrawTextStr($"City: {(string.IsNullOrWhiteSpace(s.WeatherCity) ? "Local" : s.WeatherCity)} · Countdowns: {(s.CustomCountdowns?.Count ?? 0)}",
                    new RectangleF(paneX, py + 6, paneW - 220, 20), 9.4f, false, theme.TextMuted);
                SmallButton("Weather City", paneX + paneW - 214, py + 2, 102, theme, () =>
                {
                    string next = TextPromptForm.Ask("Weather City", "City name for Weather Sky (or Local for auto-IP):", s.WeatherCity);
                    if (!string.IsNullOrWhiteSpace(next))
                    {
                        s.WeatherCity = next.Trim();
                        WeatherService.EnsureFresh(_state, force: true);
                        NotifyChanged();
                    }
                });
                SmallButton("+ Countdown", paneX + paneW - 106, py + 2, 106, theme, () =>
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
                                ColorHex = "#38BDF8"
                            });
                            AuxiliaryWindows.ForceRepaintAllWidgets(_state);
                            NotifyChanged();
                        }
                    }
                });
            }
            py += 40.0f;

            // Global Widget Color Wheel + Notch 4-Slot Selector
            Section("GLOBAL WIDGET ACCENT & NOTCH SLOTS", paneX, ref py, theme);
            int dcScale = Math.Clamp(s.DayClockScalePercent, 50, 200);
            FlatSliderRow("Default clock scale", null, $"{dcScale}%", paneX, ref py, paneW, (dcScale - 50.0f) / 150.0f, "dc-size", theme, n =>
            {
                s.DayClockScalePercent = Math.Clamp((int)MathF.Round(50.0f + n * 150.0f), 50, 200);
                AuxiliaryWindows.ApplyDayClockSettings(_state);
                NotifyChanged();
            });
            RenderDayClockColorWheelRow(paneX, ref py, paneW, s, theme);
            FlatToggleRow(
                "Individual widget tabs in notch",
                "Give each island widget its own tab inside the notch Widgets view.",
                paneX, ref py, paneW, s.WidgetsTabbedMode, "wtabs-mode", theme, 52.0f, true, () =>
                {
                    s.WidgetsTabbedMode = !s.WidgetsTabbedMode;
                    NotifyChanged();
                });
        }

        private bool DrawDesktopWidgetPreviewPreset(NativeWidgetPreset p, RectangleF dest)
        {
            if (p == null || _state == null || _failedDesktopPreviews.Contains(p.Type)) return false;
            int pxW = Math.Clamp((int)MathF.Ceiling(dest.Width * _uiScale), 32, 640);
            int pxH = Math.Clamp((int)MathF.Ceiling(dest.Height * _uiScale), 24, 360);
            string cacheKey = $"{p.Key}|{(int)_state.Settings.Theme}|{_state.Settings.AccentColorArgb}|{_state.Settings.DayClockAccentColorArgb}|{pxW}x{pxH}";

            if (_widgetThumbCache.TryGetValue(cacheKey, out Bitmap cachedThumb) && cachedThumb != null)
            {
                _renderer.G.DrawImage(cachedThumb, dest);
                return true;
            }

            try
            {
                _widgetThumbRenderer ??= new LiquidGlassRenderer();
                if (!_widgetThumbRenderer.BeginLayeredFrame(pxW, pxH, _uiScale))
                    return DrawDesktopWidgetPreview(p.Type, dest, p.Archetype, p.SizeClass);

                if (_widgetThumbForm == null || _widgetThumbForm.IsDisposed)
                    _widgetThumbForm = new DesktopWidgetForm(_state, p.Type, 0, 0, previewOnly: true, previewTarget: _widgetThumbRenderer);

                _widgetThumbRenderer.SuppressHitRegions = true;
                var localDest = new RectangleF(0.0f, 0.0f, dest.Width, dest.Height);
                using var clipPath = CreateRoundedPath(localDest, 10.0f);
                _widgetThumbRenderer.G.SetClip(clipPath, CombineMode.Intersect);
                bool ok = _widgetThumbForm.DrawPreviewTo(p.Type, localDest, p.Archetype, p.SizeClass);
                if (!ok)
                    return DrawDesktopWidgetPreview(p.Type, dest, p.Archetype, p.SizeClass);

                if (_widgetThumbCache.Count >= 40)
                {
                    string oldest = _widgetThumbCache.Keys.FirstOrDefault();
                    if (oldest != null && _widgetThumbCache.Remove(oldest, out Bitmap oldBmp))
                        try { oldBmp?.Dispose(); } catch { }
                }
                var bmp = new Bitmap(pxW, pxH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                if (_widgetThumbRenderer.CopySurfaceTo(bmp))
                {
                    _widgetThumbCache[cacheKey] = bmp;
                    _renderer.G.DrawImage(bmp, dest);
                    return true;
                }
                bmp.Dispose();
                return false;
            }
            catch
            {
                return DrawDesktopWidgetPreview(p.Type, dest, p.Archetype, p.SizeClass);
            }
        }
    }
}
