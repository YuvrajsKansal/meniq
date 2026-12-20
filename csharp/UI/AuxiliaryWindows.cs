using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    // ========================================================================
    // Auxiliary window manager.
    //   1. Desktop widgets (desktop-layer hosted, per-type renderers)
    //   2. Live .mp4/.mkv video wallpaper (Media Foundation decode)
    //   3. Bottom notch taskbar (real icons, tray, status cluster)
    //   4. Detachable drawers (lyrics, stream chat, no-focus web)
    // ========================================================================
    public static class AuxiliaryWindows
    {
        private static readonly List<DesktopWidgetForm> _widgets = new();
        private static LiveVideoWallpaperForm _wallpaperForm;
        private static ProceduralWallpaperForm _procWallpaper;
        private static BottomTaskbarForm _taskbarForm;
        private static DrawerForm _lyricsDrawer;
        private static DrawerForm _chatDrawer;
        private static WebViewWindow _webWindow;
        private static string _lastWallpaperKey = "";
        private static string _lastWallpaperStamp = "";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

        public static IReadOnlyList<DesktopWidgetForm> ActiveWidgets => _widgets;
        public static LiveVideoWallpaperForm WallpaperForm => _wallpaperForm;

        public static bool TryGetWallpaperColor(out Color color)
        {
            color = Color.Black;
            LiveVideoWallpaperForm form = _wallpaperForm;
            if (form == null || form.IsDisposed) return false;
            return form.TryGetAverageColor(out color);
        }

        public static IReadOnlyList<DesktopWidgetForm> GetActiveDesktopWidgets()
        {
            _widgets.RemoveAll(w => w == null || w.IsDisposed);
            return _widgets.AsReadOnly();
        }

        public static bool IsDesktopWidgetPinned(GlobalAppState state, WidgetType type, string archetype = "")
        {
            if (string.IsNullOrWhiteSpace(archetype))
            {
                if (_widgets.Exists(w => !w.IsDisposed && w.WidgetType == type)) return true;
                return state?.Settings?.PinnedWidgets != null && state.Settings.PinnedWidgets.Exists(p => p != null && p.Type == (int)type);
            }
            if (_widgets.Exists(w => !w.IsDisposed && w.WidgetType == type && string.Equals(w.Archetype ?? "", archetype, StringComparison.OrdinalIgnoreCase)))
                return true;
            return state?.Settings?.PinnedWidgets != null && state.Settings.PinnedWidgets.Exists(p =>
                p != null && p.Type == (int)type && string.Equals(p.Archetype ?? "", archetype, StringComparison.OrdinalIgnoreCase));
        }

        public static DesktopWidgetForm AddDesktopWidgetPreset(
            GlobalAppState state, WidgetType type, string archetype = "", string sizeClass = "medium",
            string defaultLabel = "", int styleMode = 0, string defaultFont = "", List<int> stackTypes = null)
        {
            if (state == null) return null;
            int x = 56 + (_widgets.Count % 8) * 34;
            int y = 92 + (_widgets.Count % 6) * 28;
            string iid = Guid.NewGuid().ToString("N").Substring(0, 8);
            var rec = new WidgetPinRecord
            {
                InstanceId = iid,
                Type = (int)type,
                X = x,
                Y = y,
                ScalePercent = 100,
                StyleMode = styleMode,
                OpacityPercent = 100,
                CornerRadiusDip = (int)type >= 24 ? 26.0f : 22.0f,
                Archetype = archetype ?? "",
                FontFamily = defaultFont ?? "",
                Align = archetype == "bottom-left-editorial" ? "left" : "left",
                Label = defaultLabel ?? "",
                SizeClass = string.IsNullOrWhiteSpace(sizeClass) ? "medium" : sizeClass.Trim().ToLowerInvariant(),
                StackTypes = stackTypes != null ? new List<int>(stackTypes) : new List<int>()
            };
            var form = new DesktopWidgetForm(state, type, x, y);
            form.InstanceId = iid;
            form.StyleMode = rec.StyleMode;
            form.CornerRadiusDip = rec.CornerRadiusDip;
            form.ApplyArchetypeMetadata(rec);
            form.ApplyScale(100, keepTopLeft: true);
            _widgets.Add(form);
            form.Show();
            form.AttachAndRender();
            state.Settings.PinnedWidgets ??= new List<WidgetPinRecord>();
            state.Settings.PinnedWidgets.Add(rec);
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
            return form;
        }

        public static DesktopWidgetForm DuplicateDesktopWidget(GlobalAppState state, DesktopWidgetForm source)
        {
            if (state == null || source == null || source.IsDisposed) return null;
            string iid = Guid.NewGuid().ToString("N").Substring(0, 8);
            var rec = new WidgetPinRecord
            {
                InstanceId = iid,
                Type = (int)source.WidgetType,
                X = source.ScreenX + 26,
                Y = source.ScreenY + 26,
                ScalePercent = source.ScalePercent,
                StyleMode = source.StyleMode,
                CustomAccentArgb = source.CustomColorArgb,
                OpacityPercent = source.OpacityPercent,
                GlassBlurOverride = source.GlassBlurOverride,
                CornerRadiusDip = source.CornerRadiusDip,
                Archetype = source.Archetype ?? "",
                FontFamily = source.CustomFontFamily ?? "",
                Align = source.CustomAlign ?? "left",
                AccentHex = source.CustomAccentHex ?? "",
                Label = source.CustomLabel ?? "",
                SizeClass = string.IsNullOrWhiteSpace(source.SizeClass) ? "medium" : source.SizeClass,
                StackTypes = source.StackTypes != null ? new List<int>(source.StackTypes) : new List<int>(),
                ActiveStackIndex = source.ActiveStackIndex
            };
            var form = new DesktopWidgetForm(state, source.WidgetType, rec.X, rec.Y);
            form.InstanceId = iid;
            form.StyleMode = rec.StyleMode;
            if (rec.CustomAccentArgb != 0) { form.CustomAccent = Color.FromArgb(rec.CustomAccentArgb); form.CustomColorArgb = rec.CustomAccentArgb; }
            form.OpacityPercent = Math.Clamp(rec.OpacityPercent, 35, 100);
            form.GlassBlurOverride = rec.GlassBlurOverride;
            form.CornerRadiusDip = rec.CornerRadiusDip;
            form.ApplyArchetypeMetadata(rec);
            form.ApplyScale(rec.ScalePercent, keepTopLeft: true);
            _widgets.Add(form);
            form.Show();
            form.AttachAndRender();
            state.Settings.PinnedWidgets ??= new List<WidgetPinRecord>();
            state.Settings.PinnedWidgets.Add(rec);
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
            return form;
        }

        public static void RemoveDesktopWidgetInstance(GlobalAppState state, DesktopWidgetForm target)
        {
            if (state == null || target == null) return;
            _widgets.Remove(target);
            if (!string.IsNullOrWhiteSpace(target.InstanceId))
            {
                state.Settings.PinnedWidgets?.RemoveAll(p => p != null && string.Equals(p.InstanceId, target.InstanceId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                state.Settings.PinnedWidgets?.RemoveAll(p => p != null && p.Type == (int)target.WidgetType &&
                    string.Equals(p.Archetype ?? "", target.Archetype ?? "", StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(p.X - target.ScreenX) <= 4 && Math.Abs(p.Y - target.ScreenY) <= 4);
            }
            try { target.Close(); target.Dispose(); } catch { }
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
        }

        public static void ApplyDayClockSettings(GlobalAppState state)
        {
            if (state == null) return;
            int scale = Math.Clamp(state.Settings.DayClockScalePercent, 50, 200);
            var rec = state.Settings.PinnedWidgets?.Find(p => p != null && p.Type == (int)WidgetType.DayClock);
            if (rec != null) rec.ScalePercent = scale;
            Color widgetCol = Color.FromArgb(state.Settings.DayClockAccentColorArgb);
            foreach (var form in _widgets)
            {
                if (form == null || form.IsDisposed) continue;
                form.CustomAccent = widgetCol;
                if (form.WidgetType == WidgetType.DayClock && form.ScalePercent != scale)
                    form.ApplyScale(scale);
                form.RenderNow();
            }
        }

        private static readonly Dictionary<WidgetType, WidgetPinRecord> _lastWidgetLayout = new();

        public static bool HasDesktopWidget(WidgetType type) => _widgets.Exists(w => !w.IsDisposed && w.WidgetType == type);

        public static bool HasActiveMediaWidget() =>
            _widgets.Exists(w => !w.IsDisposed &&
                (w.WidgetType == WidgetType.NowPlaying ||
                 w.WidgetType == WidgetType.VinylPlayer ||
                 w.WidgetType == WidgetType.AlbumCard));

        public static void SetWidgetsEditMode(GlobalAppState state, bool enabled)
        {
            if (state == null) return;
            state.WidgetsEditMode = enabled && !state.Settings.LockDesktopWidgets;
            if (state.WidgetsEditMode)
                WidgetsEditBarForm.ShowBar(state);
            else
                WidgetsEditBarForm.HideBar();
            ForceRepaintAllWidgets(state);
        }

        public static void PinOrToggleIosWidget(GlobalAppState state, WidgetType type, string sizeClass = "medium", List<int> stackTypes = null)
        {
            string normSize = string.IsNullOrWhiteSpace(sizeClass) ? "medium" : sizeClass.Trim().ToLowerInvariant();
            DesktopWidgetForm existing = _widgets.Find(w => !w.IsDisposed && w.WidgetType == type);
            if (existing != null)
            {
                bool sameSize = string.Equals(existing.SizeClass ?? "medium", normSize, StringComparison.OrdinalIgnoreCase);
                if (sameSize && stackTypes == null)
                {
                    ToggleDesktopWidget(state, type);
                    return;
                }
                existing.SizeClass = normSize;
                if (stackTypes != null && stackTypes.Count > 0)
                {
                    existing.StackTypes.Clear();
                    existing.StackTypes.AddRange(stackTypes);
                    existing.ActiveStackIndex = 0;
                }
                existing.ApplyArchetypeMetadata(new WidgetPinRecord
                {
                    Type = (int)type,
                    X = existing.ScreenX,
                    Y = existing.ScreenY,
                    ScalePercent = existing.ScalePercent,
                    SizeClass = normSize,
                    StackTypes = new List<int>(existing.StackTypes),
                    CornerRadiusDip = existing.CornerRadiusDip
                });
                existing.ApplyScale(existing.ScalePercent, keepTopLeft: true);
                existing.ForceRenderNow();
                NotifyWidgetLayoutChanged(state, existing);
                ConfigManager.SaveAtomic(state);
                return;
            }

            int x = 56 + _widgets.Count * 36;
            int y = 92 + _widgets.Count * 28;
            var rec = new WidgetPinRecord
            {
                Type = (int)type,
                X = x,
                Y = y,
                ScalePercent = 100,
                StyleMode = 0,
                OpacityPercent = 100,
                CornerRadiusDip = 26.0f,
                SizeClass = normSize,
                StackTypes = stackTypes != null ? new List<int>(stackTypes) : new List<int>()
            };
            var form = new DesktopWidgetForm(state, type, x, y);
            form.CornerRadiusDip = 26.0f;
            form.ApplyArchetypeMetadata(rec);
            form.ApplyScale(100, keepTopLeft: true);
            _widgets.Add(form);
            form.Show();
            form.AttachAndRender();
            state.Settings.PinnedWidgets.RemoveAll(p => p.Type == (int)type);
            state.Settings.PinnedWidgets.Add(rec);
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
        }

        public static void ToggleDesktopWidget(GlobalAppState state, WidgetType type)
        {
            DesktopWidgetForm existing = _widgets.Find(w => w.WidgetType == type);
            if (existing != null)
            {
                // Remember exact position, scale, style & per-widget color so re-enabling restores its spot!
                _lastWidgetLayout[type] = new WidgetPinRecord
                {
                    Type = (int)type,
                    X = existing.ScreenX,
                    Y = existing.ScreenY,
                    ScalePercent = existing.ScalePercent,
                    StyleMode = existing.StyleMode,
                    CustomAccentArgb = existing.CustomColorArgb != 0 ? existing.CustomColorArgb : existing.CustomAccent.ToArgb()
                };
                _widgets.Remove(existing);
                existing.Close();
                existing.Dispose();
                state.Settings.PinnedWidgets.RemoveAll(p => p.Type == (int)type);
                SaveCurrentWallpaperLayout(state);
                ConfigManager.SaveAtomic(state);
                return;
            }

            int x = 48 + _widgets.Count * 40;
            int y = 96 + _widgets.Count * 30;
            WidgetPinRecord saved = _lastWidgetLayout.TryGetValue(type, out var rec) ? rec : null;
            if (saved != null)
            {
                x = saved.X;
                y = saved.Y;
            }

            var form = new DesktopWidgetForm(state, type, x, y);
            if (saved != null)
            {
                if (saved.StyleMode != 0) form.StyleMode = saved.StyleMode;
                if (saved.CustomAccentArgb != 0) { form.CustomAccent = Color.FromArgb(saved.CustomAccentArgb); form.CustomColorArgb = saved.CustomAccentArgb; }
                form.OpacityPercent = Math.Clamp(saved.OpacityPercent, 35, 100);
                form.GlassBlurOverride = saved.GlassBlurOverride;
                form.CornerRadiusDip = Math.Clamp(saved.CornerRadiusDip, 4.0f, 36.0f);
                if (saved.ScalePercent != 100 && saved.ScalePercent >= 50) form.ApplyScale(saved.ScalePercent, keepTopLeft: true);
            }
            _widgets.Add(form);
            form.Show();
            form.AttachAndRender();
            state.Settings.PinnedWidgets.RemoveAll(p => p.Type == (int)type);
            state.Settings.PinnedWidgets.Add(new WidgetPinRecord
            {
                Type = (int)type,
                X = form.ScreenX,
                Y = form.ScreenY,
                ScalePercent = form.ScalePercent,
                StyleMode = form.StyleMode,
                OpacityPercent = form.OpacityPercent,
                GlassBlurOverride = form.GlassBlurOverride,
                CornerRadiusDip = form.CornerRadiusDip,
                CustomAccentArgb = form.CustomColorArgb != 0 ? form.CustomColorArgb : form.CustomAccent.ToArgb()
            });
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
        }

        // Re-creates the desktop widgets recorded in settings on launch.
        public static void RestorePinnedWidgets(GlobalAppState state)
        {
            foreach (WidgetPinRecord pin in new List<WidgetPinRecord>(state.Settings.PinnedWidgets))
            {
                if (pin == null || !Enum.IsDefined(typeof(WidgetType), pin.Type)) continue;
                if (string.IsNullOrWhiteSpace(pin.InstanceId))
                    pin.InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
                WidgetType type = (WidgetType)pin.Type;
                if (_widgets.Exists(w => !w.IsDisposed && (string.Equals(w.InstanceId, pin.InstanceId, StringComparison.OrdinalIgnoreCase) ||
                    (w.WidgetType == type && string.Equals(w.Archetype ?? "", pin.Archetype ?? "", StringComparison.OrdinalIgnoreCase) && Math.Abs(w.ScreenX - pin.X) <= 2 && Math.Abs(w.ScreenY - pin.Y) <= 2))))
                    continue;

                var form = new DesktopWidgetForm(state, type, pin.X, pin.Y);
                form.InstanceId = pin.InstanceId;
                if (pin.StyleMode != 0) form.StyleMode = pin.StyleMode;
                if (pin.CustomAccentArgb != 0) { form.CustomAccent = Color.FromArgb(pin.CustomAccentArgb); form.CustomColorArgb = pin.CustomAccentArgb; }
                form.OpacityPercent = pin.OpacityPercent > 0 ? Math.Clamp(pin.OpacityPercent, 35, 100) : 100;
                form.GlassBlurOverride = pin.GlassBlurOverride;
                form.CornerRadiusDip = pin.CornerRadiusDip > 1.0f ? Math.Clamp(pin.CornerRadiusDip, 4.0f, 36.0f) : 22.0f;
                form.ApplyArchetypeMetadata(pin);
                if (pin.ScalePercent != 100 || pin.NormW > 0.01 || pin.NormH > 0.01 || (int)type >= 24) form.ApplyScale(pin.ScalePercent > 0 ? pin.ScalePercent : 100, keepTopLeft: true);
                _widgets.Add(form);
                form.Show();
                form.AttachAndRender();
            }
        }

        public static void NotifyWidgetLayoutChanged(GlobalAppState state, DesktopWidgetForm form)
        {
            if (string.IsNullOrWhiteSpace(form.InstanceId))
                form.InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
            WidgetPinRecord record = state.Settings.PinnedWidgets.Find(p =>
                p != null && string.Equals(p.InstanceId, form.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (record == null)
                record = state.Settings.PinnedWidgets.Find(p =>
                    p != null && string.IsNullOrWhiteSpace(p.InstanceId) &&
                    p.Type == (int)form.WidgetType &&
                    string.Equals(p.Archetype ?? "", form.Archetype ?? "", StringComparison.OrdinalIgnoreCase));
            if (record == null)
                record = state.Settings.PinnedWidgets.Find(p => p != null && p.Type == (int)form.WidgetType &&
                    string.Equals(p.Archetype ?? "", form.Archetype ?? "", StringComparison.OrdinalIgnoreCase));
            if (record == null)
            {
                record = new WidgetPinRecord { InstanceId = form.InstanceId, Type = (int)form.WidgetType };
                state.Settings.PinnedWidgets.Add(record);
            }
            record.InstanceId = form.InstanceId;
            record.X = form.ScreenX;
            record.Y = form.ScreenY;
            record.ScalePercent = form.ScalePercent;
            record.StyleMode = form.StyleMode;
            record.OpacityPercent = form.OpacityPercent;
            record.GlassBlurOverride = form.GlassBlurOverride;
            record.CornerRadiusDip = form.CornerRadiusDip;
            record.CustomAccentArgb = form.CustomColorArgb != 0 ? form.CustomColorArgb : form.CustomAccent.ToArgb();
            record.Archetype = form.Archetype ?? "";
            record.FontFamily = form.CustomFontFamily ?? "";
            record.Align = form.CustomAlign ?? "left";
            record.Label = form.CustomLabel ?? "";
            record.AccentHex = form.CustomAccentHex ?? "";
            record.SizeClass = string.IsNullOrWhiteSpace(form.SizeClass) ? "medium" : form.SizeClass;
            record.StackTypes = form.StackTypes != null ? new List<int>(form.StackTypes) : new List<int>();
            record.ActiveStackIndex = form.ActiveStackIndex;
            SaveCurrentWallpaperLayout(state);
        }

        public static void ForceRepaintAllWidgets(GlobalAppState state = null)
        {
            if (state != null) SaveCurrentWallpaperLayout(state);
            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                DesktopWidgetForm w = _widgets[i];
                if (w.IsDisposed) { _widgets.RemoveAt(i); continue; }
                if (w.Visible) w.ForceRenderNow();
            }
            if (_taskbarForm != null && !_taskbarForm.IsDisposed && _taskbarForm.Visible)
                _taskbarForm.RenderNow();
        }

        private static (string Key, string Stamp) GetCurrentWallpaperIdentity(GlobalAppState state)
        {
            if (state?.Settings?.LiveVideoWallpaperEnabled == true && !string.IsNullOrWhiteSpace(state.Settings.LiveVideoWallpaperPath))
            {
                string vp = state.Settings.LiveVideoWallpaperPath.Trim();
                return ("video:" + vp, "video:" + vp);
            }
            string path = WallpaperSyncService.ResolveActiveWallpaperPath(state, state?.Settings?.MonitorIndex ?? 0);
            if (string.IsNullOrWhiteSpace(path)) return ("", "");
            long ticks = 0;
            long len = 0;
            try
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    ticks = fi.LastWriteTimeUtc.Ticks;
                    len = fi.Length;
                }
            }
            catch { }
            string key = path.EndsWith("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase)
                ? $"{path}#{ticks}#{len}"
                : path;
            return (key, $"{path}#{ticks}#{len}");
        }

        private static WidgetPinRecord ClonePinRecord(WidgetPinRecord p) => new()
        {
            InstanceId = string.IsNullOrWhiteSpace(p.InstanceId) ? Guid.NewGuid().ToString("N").Substring(0, 8) : p.InstanceId,
            Type = p.Type,
            X = p.X,
            Y = p.Y,
            ScalePercent = p.ScalePercent,
            StyleMode = p.StyleMode,
            CustomAccentArgb = p.CustomAccentArgb,
            OpacityPercent = p.OpacityPercent > 0 ? p.OpacityPercent : 100,
            GlassBlurOverride = p.GlassBlurOverride,
            CornerRadiusDip = p.CornerRadiusDip > 1.0f ? p.CornerRadiusDip : 22.0f,
            Archetype = p.Archetype ?? "",
            FontFamily = p.FontFamily ?? "",
            Align = string.IsNullOrWhiteSpace(p.Align) ? "left" : p.Align,
            AccentHex = p.AccentHex ?? "",
            Label = p.Label ?? "",
            NormW = p.NormW,
            NormH = p.NormH
        };

        private static void SaveCurrentWallpaperLayout(GlobalAppState state)
        {
            if (state == null || !state.Settings.PerWallpaperWidgetLayouts) return;
            var (key, _) = GetCurrentWallpaperIdentity(state);
            if (string.IsNullOrWhiteSpace(key)) return;
            state.Settings.WallpaperLayouts ??= new Dictionary<string, WallpaperLayoutProfile>(StringComparer.OrdinalIgnoreCase);
            var copy = new List<WidgetPinRecord>();
            foreach (var p in state.Settings.PinnedWidgets)
            {
                if (p == null) continue;
                copy.Add(ClonePinRecord(p));
            }
            state.Settings.WallpaperLayouts[key] = new WallpaperLayoutProfile
            {
                Theme = state.Settings.Theme,
                PinnedWidgets = copy
            };
        }

        public static void MarkTemplateAppliedWallpaperStamp(GlobalAppState state)
        {
            var (key, stamp) = GetCurrentWallpaperIdentity(state);
            if (!string.IsNullOrEmpty(stamp))
            {
                _lastWallpaperKey = key;
                _lastWallpaperStamp = stamp;
            }
            SaveCurrentWallpaperLayout(state);
        }

        public static void SyncWallpaperChangeIfNeeded(GlobalAppState state, bool force = false)
        {
            if (state == null) return;
            var (key, stamp) = GetCurrentWallpaperIdentity(state);
            if (string.IsNullOrEmpty(stamp)) return;

            if (string.IsNullOrEmpty(_lastWallpaperStamp))
            {
                _lastWallpaperKey = key;
                _lastWallpaperStamp = stamp;
                return;
            }

            bool stampChanged = !string.Equals(stamp, _lastWallpaperStamp, StringComparison.OrdinalIgnoreCase);
            if (!stampChanged && !force) return;

            string prevKey = _lastWallpaperKey;
            _lastWallpaperKey = key;
            _lastWallpaperStamp = stamp;

            // Always invalidate Skia wallpaper glass cache so every widget re-syncs immediately
            SkiaLiquidGlass.InvalidateWallpaperCache();

            // Per-wallpaper widget positions & theme
            if (state.Settings.PerWallpaperWidgetLayouts &&
                !string.IsNullOrEmpty(prevKey) &&
                !string.Equals(prevKey, key, StringComparison.OrdinalIgnoreCase))
            {
                state.Settings.WallpaperLayouts ??= new Dictionary<string, WallpaperLayoutProfile>(StringComparer.OrdinalIgnoreCase);
                // Save outgoing wallpaper layout
                var outCopy = new List<WidgetPinRecord>();
                foreach (var p in state.Settings.PinnedWidgets)
                {
                    if (p == null) continue;
                    outCopy.Add(ClonePinRecord(p));
                }
                state.Settings.WallpaperLayouts[prevKey] = new WallpaperLayoutProfile
                {
                    Theme = state.Settings.Theme,
                    PinnedWidgets = outCopy
                };

                // Restore incoming wallpaper layout if previously saved
                if (state.Settings.WallpaperLayouts.TryGetValue(key, out WallpaperLayoutProfile saved) && saved != null)
                {
                    state.Settings.Theme = saved.Theme;
                    state.SnapThemeBlend(saved.Theme);
                    if (saved.PinnedWidgets != null)
                    {
                        ApplySavedWidgetRecords(state, saved.PinnedWidgets);
                    }
                }
                ConfigManager.SaveAtomic(state);
            }

            ForceRepaintAllWidgets();
            WindowsSystemHooks.RequestUiWake();
        }

        internal static void ApplySavedWidgetRecords(GlobalAppState state, List<WidgetPinRecord> records, bool recreateAll = false)
        {
            if (recreateAll)
            {
                for (int i = _widgets.Count - 1; i >= 0; --i)
                {
                    var w = _widgets[i];
                    _widgets.RemoveAt(i);
                    try { w.Close(); w.Dispose(); } catch { }
                }
            }
            else
            {
                var wantedTypes = new HashSet<int>();
                foreach (var r in records) if (r != null) wantedTypes.Add(r.Type);

                for (int i = _widgets.Count - 1; i >= 0; --i)
                {
                    var w = _widgets[i];
                    if (w.IsDisposed || !wantedTypes.Contains((int)w.WidgetType))
                    {
                        _widgets.RemoveAt(i);
                        try { w.Close(); w.Dispose(); } catch { }
                    }
                }
            }

            state.Settings.PinnedWidgets.Clear();
            foreach (var rec in records)
            {
                if (rec == null || !Enum.IsDefined(typeof(WidgetType), rec.Type)) continue;
                WidgetType wt = (WidgetType)rec.Type;
                state.Settings.PinnedWidgets.Add(new WidgetPinRecord
                {
                    Type = rec.Type,
                    X = rec.X,
                    Y = rec.Y,
                    ScalePercent = rec.ScalePercent,
                    StyleMode = rec.StyleMode,
                    OpacityPercent = rec.OpacityPercent > 0 ? rec.OpacityPercent : 100,
                    GlassBlurOverride = rec.GlassBlurOverride,
                    CornerRadiusDip = rec.CornerRadiusDip > 1.0f ? rec.CornerRadiusDip : 22.0f,
                    CustomAccentArgb = rec.CustomAccentArgb,
                    Archetype = rec.Archetype ?? "",
                    FontFamily = rec.FontFamily ?? "",
                    Align = string.IsNullOrWhiteSpace(rec.Align) ? "left" : rec.Align,
                    AccentHex = rec.AccentHex ?? "",
                    Label = rec.Label ?? "",
                    NormW = rec.NormW,
                    NormH = rec.NormH,
                    SizeClass = string.IsNullOrWhiteSpace(rec.SizeClass) ? "medium" : rec.SizeClass,
                    StackTypes = rec.StackTypes != null ? new List<int>(rec.StackTypes) : new List<int>(),
                    ActiveStackIndex = rec.ActiveStackIndex
                });

                var existing = recreateAll ? null : _widgets.Find(w => !w.IsDisposed && w.WidgetType == wt);
                if (existing != null)
                {
                    existing.StyleMode = rec.StyleMode;
                    if (rec.CustomAccentArgb != 0) { existing.CustomAccent = Color.FromArgb(rec.CustomAccentArgb); existing.CustomColorArgb = rec.CustomAccentArgb; }
                    existing.OpacityPercent = rec.OpacityPercent > 0 ? rec.OpacityPercent : 100;
                    existing.GlassBlurOverride = rec.GlassBlurOverride;
                    existing.CornerRadiusDip = rec.CornerRadiusDip > 1.0f ? rec.CornerRadiusDip : 22.0f;
                    existing.ApplyArchetypeMetadata(rec);
                    existing.MoveAndScale(rec.X, rec.Y, rec.ScalePercent);
                }
                else
                {
                    var form = new DesktopWidgetForm(state, wt, rec.X, rec.Y);
                    form.StyleMode = rec.StyleMode;
                    if (rec.CustomAccentArgb != 0) { form.CustomAccent = Color.FromArgb(rec.CustomAccentArgb); form.CustomColorArgb = rec.CustomAccentArgb; }
                    form.OpacityPercent = rec.OpacityPercent > 0 ? rec.OpacityPercent : 100;
                    form.GlassBlurOverride = rec.GlassBlurOverride;
                    form.CornerRadiusDip = rec.CornerRadiusDip > 1.0f ? rec.CornerRadiusDip : 22.0f;
                    form.ApplyArchetypeMetadata(rec);
                    if (rec.ScalePercent != 100 || rec.NormW > 0.01 || rec.NormH > 0.01 || (int)wt >= 24) form.ApplyScale(rec.ScalePercent > 0 ? rec.ScalePercent : 100, keepTopLeft: true);
                    _widgets.Add(form);
                    form.Show();
                    form.AttachAndRender();
                }
            }
        }

        // Display mode / DPI changes re-clamp every desktop surface instead of
        // leaving widgets at stale coordinates.
        public static void HookDisplayReclamp(GlobalAppState state)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
            {
                try
                {
                    foreach (DesktopWidgetForm w in _widgets)
                    {
                        if (!w.IsDisposed) w.RenderNow();
                    }
                    UpdateBottomTaskbar(state);
                }
                catch { }
            };
        }

        public static void RefreshAllDesktopWidgets(GlobalAppState state)
        {
            if (WindowsSystemHooks.IsDesktopOccludedCached(state)) return;

            TelemetryHistory.Sample(state.Telemetry);
            StockQuotes.Refresh(state.Settings.StockSymbols);
            WeatherService.EnsureFresh(state);
            IosWidgetTelemetryService.EnsureBluetoothBatteriesFresh(state);
            SyncWallpaperChangeIfNeeded(state);

            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                DesktopWidgetForm w = _widgets[i];
                if (w.IsDisposed) { _widgets.RemoveAt(i); continue; }
                if (w.Visible) w.RefreshIfStale();
            }
        }

        public static void NotifyDesktopRevealed(GlobalAppState state)
        {
            if (state == null) return;
            WindowsSystemHooks.InvalidateDesktopOcclusionCache();
            if (WindowsSystemHooks.IsDesktopOccludedCached(state)) return;
            WakeProceduralWallpaperIfNeeded();
            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                DesktopWidgetForm w = _widgets[i];
                if (!w.IsDisposed && w.Visible)
                {
                    w.RefreshIfStale();
                    w.RenderNow();
                }
            }
        }

        public static void ClearPerWidgetColorOverrides()
        {
            foreach (DesktopWidgetForm w in _widgets)
            {
                if (!w.IsDisposed)
                {
                    w.CustomColorArgb = 0;
                    w.ForceRenderNow();
                }
            }
        }

        private static Process _wallpaperProc;
        private static string _wallpaperProcPath = "";
        private static readonly object _wallpaperLock = new();
        private static readonly SemaphoreSlim _wallpaperOpGate = new(1, 1);

        public static void WakeProceduralWallpaperIfNeeded()
        {
            if (_procWallpaper != null && !_procWallpaper.IsDisposed)
                _procWallpaper.WakeFromPause();
        }

        public static void UpdateLiveVideoWallpaper(GlobalAppState state)
        {
            if (state.Settings.LiveVideoWallpaperEnabled)
            {
                string path = state.Settings.LiveVideoWallpaperPath ?? "";
                bool hasPerMonitor = state.Settings.MonitorVideoWallpapers != null &&
                                     state.Settings.MonitorVideoWallpapers.Values.Any(v => !string.IsNullOrWhiteSpace(v) && File.Exists(v));
                bool hasDefault = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
                if (!hasDefault && !hasPerMonitor) return;

                string sig = path + "|" + (state.Settings.MonitorVideoWallpapers == null
                    ? ""
                    : string.Join(";", state.Settings.MonitorVideoWallpapers.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")));
                lock (_wallpaperLock)
                {
                    if (_wallpaperProc != null && !_wallpaperProc.HasExited &&
                        string.Equals(_wallpaperProcPath, sig, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
                StopLiveVideoWallpaper();

                // Launch Live Video Wallpaper hosting active monitors directly using the existing binary
                // (avoids copying a 90 MB duplicate OpenPlayer.exe on disk).
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                    {
                        string exeDir = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory;
                        var psi = new ProcessStartInfo(exe)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = false,
                            WorkingDirectory = exeDir
                        };
                        psi.ArgumentList.Add("--wallpaper");
                        psi.ArgumentList.Add(Environment.ProcessId.ToString());
                        psi.ArgumentList.Add(hasDefault ? path : state.Settings.MonitorVideoWallpapers.Values.First(v => !string.IsNullOrWhiteSpace(v) && File.Exists(v)));
                        Process proc = Process.Start(psi);
                        lock (_wallpaperLock)
                        {
                            _wallpaperProc = proc;
                            _wallpaperProcPath = sig;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ConfigManager.LogDiagnostic("live-wallpaper spawn failed: " + ex.Message);
                }
            }
            else
            {
                StopLiveVideoWallpaper();
            }
        }

        public static void StopLiveVideoWallpaper()
        {
            Process proc;
            lock (_wallpaperLock)
            {
                proc = _wallpaperProc;
                _wallpaperProc = null;
                _wallpaperProcPath = "";
            }
            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        try { proc.CloseMainWindow(); } catch { }
                        if (!proc.WaitForExit(350))
                        {
                            proc.Kill();
                            proc.WaitForExit(800);
                        }
                    }
                    proc.Dispose();
                }
                catch { }
            }
            WallpaperService.CleanupOldTempLiveVideos();
            DesktopLayer.RestoreStaticWallpaper();
            try
            {
                string frameFile = Path.Combine(ConfigManager.GetAppDataDirectory(), "live_wallpaper_frame.jpg");
                if (File.Exists(frameFile)) File.Delete(frameFile);
            }
            catch { }
            SkiaLiquidGlass.InvalidateWallpaperCache();
        }

        public static void UpdateProceduralWallpaper(GlobalAppState state)
        {
            if (state == null) return;
            _wallpaperOpGate.Wait();
            try
            {
                state.Settings.LiveShaderId = "";
                state.Settings.ProceduralWallpaperTheme = 0;
                if (_procWallpaper != null && !_procWallpaper.IsDisposed)
                {
                    try { _procWallpaper.Close(); _procWallpaper.Dispose(); } catch { }
                }
                _procWallpaper = null;
                if (!state.Settings.LiveVideoWallpaperEnabled)
                    DesktopLayer.RestoreStaticWallpaper();
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("UpdateProceduralWallpaper", ex);
            }
            finally
            {
                _wallpaperOpGate.Release();
            }
        }

        private static void SetExplorerTaskbarsVisible(bool show)
        {
            uint selfPid = (uint)Environment.ProcessId;
            int cmd = show ? 5 : 0; // SW_SHOW : SW_HIDE
            foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr cur = IntPtr.Zero;
                while ((cur = Win32Layered.FindWindowExW(IntPtr.Zero, cur, cls, null)) != IntPtr.Zero)
                {
                    Win32Layered.GetWindowThreadProcessId(cur, out uint pid);
                    // Skip meniq's own dummy Shell_TrayWnd tray-notification listener window
                    if (pid == selfPid) continue;
                    bool vis = Win32Layered.IsWindowVisible(cur);
                    if (show ? !vis : vis)
                    {
                        Win32Layered.ShowWindow(cur, cmd);
                    }
                }
            }
        }

        public static void HideWindowsNativeTaskbar() => SetExplorerTaskbarsVisible(false);

        public static void NotifyTaskbarAutoHideChanged()
        {
            try
            {
                if (_taskbarForm != null && !_taskbarForm.IsDisposed)
                    _taskbarForm.NotifyAutoHideModeChanged();
            }
            catch { }
        }

        public static bool IsTrayOverflowOpen =>
            _taskbarForm != null && !_taskbarForm.IsDisposed && _taskbarForm.IsTrayOverflowVisible;

        public static void ToggleTaskbarStartMenu(GlobalAppState state)
        {
            BottomTaskbarForm tb = _taskbarForm;
            if (tb != null && !tb.IsDisposed && tb.IsHandleCreated)
            {
                try
                {
                    if (tb.InvokeRequired)
                        tb.BeginInvoke(new Action(() => { if (!tb.IsDisposed) tb.ToggleStartMenuFromHotkey(); }));
                    else
                        tb.ToggleStartMenuFromHotkey();
                }
                catch { }
            }
        }

        internal static readonly UIntPtr MeniqExtraInfo = new(0x4D454E51);
        private static long _lastSearchHotkeyMs;
        private static long _lastSyntheticEscMs;

        internal static void MarkSearchHotkeyTriggered()
            => System.Threading.Interlocked.Exchange(ref _lastSearchHotkeyMs, Environment.TickCount64);

        internal static bool WasSearchHotkeyRecent(long withinMs)
        {
            long prev = System.Threading.Interlocked.Read(ref _lastSearchHotkeyMs);
            return prev != 0 && (Environment.TickCount64 - prev) <= withinMs;
        }

        internal static void MarkSyntheticEscSent()
            => System.Threading.Interlocked.Exchange(ref _lastSyntheticEscMs, Environment.TickCount64);

        internal static bool WasSyntheticEscRecent(long withinMs)
        {
            long prev = System.Threading.Interlocked.Read(ref _lastSyntheticEscMs);
            return prev != 0 && (Environment.TickCount64 - prev) <= withinMs;
        }

        public static void ToggleTaskbarSearch(GlobalAppState state)
        {
            BottomTaskbarForm tb = _taskbarForm;
            if (tb != null && !tb.IsDisposed && tb.IsHandleCreated)
            {
                try
                {
                    if (tb.InvokeRequired)
                        tb.BeginInvoke(new Action(() => { if (!tb.IsDisposed) tb.ToggleSearchFromHotkey(); }));
                    else
                        tb.ToggleSearchFromHotkey();
                }
                catch { }
            }
        }

        public static void RequestTaskbarGlassWake()
        {
            BottomTaskbarForm tb = _taskbarForm;
            if (tb == null || tb.IsDisposed || !tb.IsHandleCreated) return;
            try
            {
                tb.BeginInvoke(new Action(() =>
                {
                    if (!tb.IsDisposed && tb.IsHandleCreated)
                    {
                        tb.InvalidateBackdropAndPaint();
                    }
                }));
            }
            catch { }
        }

        public static void UpdateBottomTaskbar(GlobalAppState state)
        {
            if (state.Settings.BottomTaskbarEnabled)
            {
                if (_taskbarForm == null || _taskbarForm.IsDisposed)
                {
                    _taskbarForm = new BottomTaskbarForm(state);
                    SpawnTaskbarWatchdogProcess();
                }
                HideWindowsNativeTaskbar();
                if (!_taskbarForm.IsHandleCreated) _taskbarForm.Show();
                _taskbarForm.ReconcileVisibilityState(fromEvent: true);
                _taskbarForm.RenderNow();
            }
            else
            {
                if (_taskbarForm != null && !_taskbarForm.IsDisposed)
                {
                    _taskbarForm.Close();
                    _taskbarForm.Dispose();
                    _taskbarForm = null;
                }
                RestoreWindowsNativeTaskbar();
            }
        }

        public static void RestoreWindowsNativeTaskbar() => SetExplorerTaskbarsVisible(true);

        private static bool _watchdogSpawned;

        public static void SpawnTaskbarWatchdogProcess()
        {
            // Spawn a detached watchdog outside OpenPixel's process tree so even if
            // OpenPixel is killed via Task Manager ("End task" / "End process tree"),
            // the original Windows taskbar is immediately restored.
            if (_watchdogSpawned) return;
            _watchdogSpawned = true;
            try
            {
                string exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    int pid = Environment.ProcessId;
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"\" /b \"{exe}\" --watchdog {pid}")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
            }
            catch { }
        }

        public static bool HasResidentWebView2 =>
            (_webWindow != null && !_webWindow.IsDisposed) || (_wallpaperForm != null && !_wallpaperForm.IsDisposed);

        public static void UpdateDrawers(GlobalAppState state)
        {
            if (state.LyricsDrawerVisible)
            {
                _lyricsDrawer ??= new DrawerForm(state, 0);
                _lyricsDrawer.Show();
                _lyricsDrawer.RenderNow();
            }
            else if (_lyricsDrawer != null) _lyricsDrawer.Hide();

            if (state.ChatDrawerVisible)
            {
                _chatDrawer ??= new DrawerForm(state, 1);
                _chatDrawer.Show();
                _chatDrawer.RenderNow();
            }
            else if (_chatDrawer != null) _chatDrawer.Hide();

            if (state.WebDrawerVisible)
            {
                if (_webWindow == null || _webWindow.IsDisposed) _webWindow = new WebViewWindow(state);
                _webWindow.Navigate(state.CurrentWebDrawerUrl, state.CurrentWebDrawerTitle);
                _webWindow.Present();
            }
            else if (_webWindow != null)
            {
                // Stay completely dormant (and free) when closed.
                _webWindow.Close();
                _webWindow.Dispose();
                _webWindow = null;
            }
        }

        public static void CloseAll(GlobalAppState state)
        {
            foreach (DesktopWidgetForm w in _widgets) { try { w.Close(); w.Dispose(); } catch { } }
            _widgets.Clear();
            StopLiveVideoWallpaper();
            try { _procWallpaper?.Close(); _procWallpaper?.Dispose(); } catch { }
            _procWallpaper = null;
            LyricsWindowManager.CloseAll();
            try { _taskbarForm?.Close(); _taskbarForm?.Dispose(); } catch { }
            _taskbarForm = null;
            try { _lyricsDrawer?.Close(); _lyricsDrawer?.Dispose(); } catch { }
            try { _chatDrawer?.Close(); _chatDrawer?.Dispose(); } catch { }
            try { _webWindow?.Close(); _webWindow?.Dispose(); } catch { }
            _wallpaperForm = null;
            _taskbarForm = null;
            _lyricsDrawer = null;
            _chatDrawer = null;
            _webWindow = null;
            RestoreWindowsNativeTaskbar();
        }
    }

    // ========================================================================
    // Live video wallpaper — WebView2 Hardware Direct3D11 / DirectComposition
    // (Same GPU swapchain architecture Lively Wallpaper uses on Windows 11 24H2+
    //  so DWM composites live video reliably inside Progman behind desktop icons!)
    // ========================================================================
    public sealed class LiveVideoWallpaperForm : Form
    {
        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);

        private readonly GlobalAppState _state;
        private readonly WebView2 _webView;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
        private readonly int _monitorIndex;
        private string _path = "";
        private string _loadedPath = "";
        private Rectangle _lastAttachedScreen;
        private bool _webReady;
        private bool _webInitStarted;
        private bool _paused;
        private bool _lastSentPaused;

        private Screen ResolveTargetScreen()
        {
            Screen[] all = Screen.AllScreens;
            if (_monitorIndex >= 0 && _monitorIndex < all.Length) return all[_monitorIndex];
            return Screen.PrimaryScreen ?? (all.Length > 0 ? all[0] : null);
        }

        public LiveVideoWallpaperForm(GlobalAppState state, int monitorIndex = -1)
        {
            _state = state;
            _monitorIndex = monitorIndex;
            Text = "OpenPlayer";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Rectangle scr = ResolveTargetScreen()?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            Bounds = new Rectangle(scr.Left, scr.Top, scr.Width, scr.Height);

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.Black,
                Enabled = false // strictly click-through to desktop icons
            };
            Controls.Add(_webView);

            _timer.Tick += (_, _) => StepAndRenderFrame();
            _timer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // Non-layered WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE:
                // Chromium WebView2 creates its own native Direct3D11/DirectComposition visual!
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) // WM_NCHITTEST -> HTTRANSPARENT so desktop icons stay 100% clickable
            {
                m.Result = new IntPtr(-1);
                return;
            }
            if (m.Msg == 0x007E || m.Msg == 0x001A)
            {
                DesktopLayer.Reset();
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed) DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: ResolveTargetScreen()?.Bounds);
                }));
            }
            base.WndProc(ref m);
        }

        private async void EnsureWebViewInitializedAsync()
        {
            if (_webInitStarted || IsDisposed) return;
            _webInitStarted = true;
            try
            {
                string dataFolder = Path.Combine(ConfigManager.GetAppDataDirectory(), "WebView2Wallpaper");
                Directory.CreateDirectory(dataFolder);
                // Lean Chromium flags: hardware GPU video decode only, no background networking/extensions/sync/audio
                var opts = new CoreWebView2EnvironmentOptions(
                    "--autoplay-policy=no-user-gesture-required " +
                    "--disable-features=PreloadMediaEngagementData,MediaEngagementBypassAutoplayPolicies,Translate,OptimizationHints,MediaRouter " +
                    "--disable-extensions --disable-background-networking --disable-sync --disable-default-apps " +
                    "--disable-component-update --renderer-process-limit=1 --mute-audio");
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataFolder, opts);
                if (IsDisposed) return;
                await _webView.EnsureCoreWebView2Async(env);
                if (IsDisposed || _webView.CoreWebView2 == null) return;

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
                _webView.CoreWebView2.IsMuted = true;
                try { _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
                _webView.CoreWebView2.WebMessageReceived += OnLiveFrameMessage;
                _webReady = true;
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 DirectComposition ready");

                if (!string.IsNullOrEmpty(_path))
                    LoadVideoIntoWebView(_path);
            }
            catch (Exception ex)
            {
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 init failed: " + ex.Message);
            }
        }

        public void UpdateSource(string path)
        {
            path ??= "";
            _path = path;
            if (!_webInitStarted && IsHandleCreated)
                EnsureWebViewInitializedAsync();
            if (_webReady && !string.Equals(_loadedPath, _path, StringComparison.OrdinalIgnoreCase))
                LoadVideoIntoWebView(_path);
        }

        private void LoadVideoIntoWebView(string path)
        {
            if (!_webReady || _webView.CoreWebView2 == null || IsDisposed) return;
            _loadedPath = path;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                _webView.CoreWebView2.NavigateToString("<html><body style='margin:0;background:#000'></body></html>");
                return;
            }
            try
            {
                string dir = Path.GetDirectoryName(path) ?? "";
                string file = Path.GetFileName(path);
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "openpixel.wallpaper", dir, CoreWebView2HostResourceAccessKind.Allow);

                string url = "https://openpixel.wallpaper/" + Uri.EscapeDataString(file);
                var s = _state.Settings;
                float hue = ((s.WallpaperHue % 360.0f) + 360.0f) % 360.0f;
                float sat = Math.Clamp(s.WallpaperSaturation, 0.0f, 200.0f);
                float bright = Math.Clamp(s.WallpaperBrightness, 20.0f, 200.0f);
                float contrast = Math.Clamp(s.WallpaperContrast, 20.0f, 200.0f);
                string filter = $"hue-rotate({hue:F0}deg) saturate({sat:F0}%) brightness({bright:F0}%) contrast({contrast:F0}%)";

                // Dual-video ping-pong buffer: standby video sits pre-decoded at t=0 in GPU VRAM and
                // crossfades seamlessly 0.14s before the active video ends -> 100% gapless infinite loop!
                string html =
                    "<!DOCTYPE html><html><head><style>" +
                    "html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#000;}" +
                    $"video{{position:fixed;inset:0;width:100vw;height:100vh;object-fit:cover;display:block;filter:{filter};transition:opacity 90ms linear;}}" +
                    "#v1{z-index:2;opacity:1;}#v2{z-index:1;opacity:0;}" +
                    "</style></head><body>" +
                    $"<video id='v1' src='{url}' autoplay muted playsinline preload='auto'></video>" +
                    $"<video id='v2' src='{url}' muted playsinline preload='auto'></video>" +
                    "<script>" +
                    "let a=document.getElementById('v1'),b=document.getElementById('v2'),paused=false,swapping=false;" +
                    "a.muted=true;b.muted=true;a.play().catch(()=>{});" +
                    "function tick(){" +
                    "  if(!paused&&!swapping&&a.duration&&isFinite(a.duration)&&a.duration>0.5&&a.currentTime>=a.duration-0.14){" +
                    "    swapping=true;b.currentTime=0;b.play().catch(()=>{});" +
                    "    b.style.zIndex='3';b.style.opacity='1';" +
                    "    const prev=a;a=b;b=prev;" +
                    "    setTimeout(()=>{b.style.zIndex='1';b.style.opacity='0';b.pause();b.currentTime=0;a.style.zIndex='2';swapping=false;},110);" +
                    "  }" +
                    "  requestAnimationFrame(tick);" +
                    "}" +
                    "requestAnimationFrame(tick);" +
                    "window.__opSetPaused=function(p){paused=!!p;if(paused){a.pause();b.pause();}else{a.play().catch(()=>{});}};" +
                    "const cv=document.createElement('canvas');cv.width=480;cv.height=270;const cx=cv.getContext('2d');" +
                    "function snap(){try{if(!paused&&a.readyState>=2){cx.filter=getComputedStyle(a).filter||'none';cx.drawImage(a,0,0,480,270);const d=cv.toDataURL('image/jpeg',0.68);if(window.chrome&&window.chrome.webview)window.chrome.webview.postMessage(d);}}catch(e){}}" +
                    "setTimeout(snap,450);setInterval(snap,1200);" +
                    "</script></body></html>";

                _webView.CoreWebView2.NavigateToString(html);
                ConfigManager.LogDiagnostic($"live-wallpaper WebView2 playing: {file}");
            }
            catch (Exception ex)
            {
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 load error: " + ex.Message);
            }
        }

        private void OnLiveFrameMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(msg) || !msg.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)) return;
                byte[] jpg = Convert.FromBase64String(msg.Substring("data:image/jpeg;base64,".Length));
                string dir = ConfigManager.GetAppDataDirectory();
                string tmp = Path.Combine(dir, "live_wallpaper_frame.tmp");
                string dst = Path.Combine(dir, "live_wallpaper_frame.jpg");
                File.WriteAllBytes(tmp, jpg);
                File.Move(tmp, dst, overwrite: true);
            }
            catch { }
        }

        public bool TryGetAverageColor(out Color color)
        {
            color = Color.Black;
            return false;
        }

        private bool ShouldPause()
        {
            if (_state.IsFullscreenGameActive) return true;
            if (_state.Settings.PauseVideoWallpaperWhenCovered && IsCoveredByMaximizedWindow()) return true;
            if (ExternalWallpaperToolRunning()) return true;
            return false;
        }

        private bool IsCoveredByMaximizedWindow()
        {
            try
            {
                Rectangle wallMon = ResolveTargetScreen()?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
                long monArea = (long)Math.Max(1, wallMon.Width) * Math.Max(1, wallMon.Height);
                uint ownPid = (uint)Environment.ProcessId;
                IntPtr cur = GetTopWindow(IntPtr.Zero);
                int guard = 0;
                while (cur != IntPtr.Zero && ++guard < 60)
                {
                    if (Win32Layered.IsWindowVisible(cur) && !IsIconic(cur))
                    {
                        long ex = Win32Layered.GetWindowLongPtr(cur, -20).ToInt64();
                        if ((ex & 0x80L) == 0 && (ex & 0x08000000L) == 0 && (ex & 0x20L) == 0)
                        {
                            bool cloaked = DwmGetWindowAttribute(cur, 14, out int cVal, sizeof(int)) == 0 && cVal != 0;
                        if (!cloaked)
                        {
                            Win32Layered.GetWindowThreadProcessId(cur, out uint pid);
                            if (pid != ownPid && pid != 0)
                            {
                                var cls = new System.Text.StringBuilder(64);
                                Win32Layered.GetClassNameW(cur, cls, cls.Capacity);
                                string cn = cls.ToString();
                                if (!cn.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (Win32Layered.GetWindowRect(cur, out var wr))
                                    {
                                        var r = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                                        var inter = Rectangle.Intersect(wallMon, r);
                                        if (inter.Width > 0 && inter.Height > 0 &&
                                            (long)inter.Width * inter.Height >= (long)(monArea * 0.90))
                                            return true;
                                    }
                                }
                            }
                        }
                        }
                    }
                    cur = Win32Layered.GetWindow(cur, 2);
                }
            }
            catch { }
            return false;
        }

        private static long _externalCheckMs;
        private static bool _externalRunning;

        private static bool ExternalWallpaperToolRunning()
        {
            if (Environment.TickCount64 - _externalCheckMs < 10000) return _externalRunning;
            _externalCheckMs = Environment.TickCount64;
            _externalRunning = false;
            foreach (string name in new[] { "Lively", "livelywpf", "wallpaper32", "wallpaper64" })
            {
                try
                {
                    if (Process.GetProcessesByName(name).Length > 0) { _externalRunning = true; break; }
                }
                catch { }
            }
            return _externalRunning;
        }

        public void StepAndRenderFrame()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_webInitStarted) EnsureWebViewInitializedAsync();

            Rectangle scr = ResolveTargetScreen()?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            if (!Visible)
            {
                Show();
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: scr);
                _lastAttachedScreen = scr;
            }
            else if (scr != _lastAttachedScreen || Width != scr.Width || Height != scr.Height)
            {
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: scr);
                _lastAttachedScreen = scr;
            }

            _paused = ShouldPause();
            if (_webReady && _webView.CoreWebView2 != null && _paused != _lastSentPaused)
            {
                _lastSentPaused = _paused;
                try
                {
                    _ = _webView.CoreWebView2.ExecuteScriptAsync(_paused
                        ? "window.__opSetPaused && window.__opSetPaused(true);"
                        : "window.__opSetPaused && window.__opSetPaused(false);");
                }
                catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                try { if (IsHandleCreated) DesktopLayer.Detach(Handle); } catch { }
                DesktopLayer.RestoreStaticWallpaper();
                try { _webView?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Bottom notch taskbar (SkiaSharp Zero-Stall Surface, Bulletproof State Machine,
    // Pre-Baked Fullscreen Glass, Native Pin/Unpin, Reorder & Liquid Glass Context Menus)
    // ========================================================================
    public sealed class BottomTaskbarForm : Form
    {
        private const int BarHeight = 54;
        private const int FlarePad = 16;
        private const float TopWavePad = 8.0f;

        private bool IsDockedStyle => _state?.Settings?.TaskbarDockStyle != TaskbarDockStyle.FloatingPill;
        private int BottomMargin => IsDockedStyle ? 0 : (int)MathF.Round(10.0f * _dockDpiScale);
        private float _dockDpiScale = 1.0f;

        private const uint ABM_NEW = 0x00000000;
        private const uint ABM_REMOVE = 0x00000001;
        private const uint ABM_QUERYPOS = 0x00000002;
        private const uint ABM_SETPOS = 0x00000003;
        private const uint ABE_BOTTOM = 3;

        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOREDRAW = 0x0008;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public Win32Layered.RECT rc;
            public int lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public Win32Layered.RECT rcMonitor;
            public Win32Layered.RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int pquns);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
        private long _lastSearchInterceptMs;

        private static string TryGetHwndProcessExeNameNoExt(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "";
            Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (int)pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                var sb = new System.Text.StringBuilder(260);
                int cap = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap) && cap > 0)
                    return Path.GetFileNameWithoutExtension(sb.ToString(0, cap));
            }
            catch { }
            finally { CloseHandle(hProc); }
            return "";
        }

        private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private readonly GlobalAppState _state;
        private readonly TaskbarBackdropCache _backdropCache = new();
        private readonly DwmGlassBackingForm _dwmBacking = new();
        private int _backingOffX;
        private int _backingOffY;
        private bool _appBarRegistered;
        private Rectangle _appBarMonitor = Rectangle.Empty;

        // Reusable SkiaSharp surface + DIB backing (zero per-frame reallocation)
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _skSurf;
        private int _surfW, _surfH;
        private bool _hasRenderedFrame;
        private int _lastWinX, _lastWinY;

        // Pre-allocated Skia paints, fonts & rim shader cache (zero GC / GPU churn in RenderNow)
        private readonly SKPaint _skFillPaint = new() { IsAntialias = true };
        private readonly SKPaint _skStrokePaint = new() { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        private readonly SKPaint _skImgPaint = new() { IsAntialias = true };
        private readonly SKPaint _skRimPaint = new() { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        private readonly SKPaint _skOuterRimPaint = new() { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        private SKShader _cachedRimShader;
        private SKColor _cachedRimTopCol, _cachedRimBotCol;
        private float _cachedRimTopY = float.NaN, _cachedRimBotY = float.NaN;
        private SKShader _cachedOuterRimShader;
        private SKColor _cachedOuterTopCol, _cachedOuterBotCol;
        private float _cachedOuterTopY = float.NaN, _cachedOuterBotY = float.NaN;
        private bool _disposed;

        private static readonly SKTypeface TfUiReg = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        private static readonly SKTypeface TfUiBold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        private static readonly SKTypeface TfMono = SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold) ?? TfUiBold;
        private static readonly SKSamplingOptions HighSampling = new(SKCubicResampler.Mitchell);
        private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear);

        private readonly SKFont _fontClockTime = new(TfUiBold, 11.8f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        private readonly SKFont _fontClockDate = new(TfUiReg, 9.6f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        private readonly SKFont _fontBadge = new(TfMono, 8.2f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        private readonly SKFont _fontInitial = new(TfUiBold, 10.5f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        private readonly SKFont _fontBattPct = new(TfUiBold, 10.0f) { Edging = SKFontEdging.Antialias, Subpixel = true };

        private readonly SKPathBuilder _dockPathBuilder = new();
        private readonly SKRoundRect _artRoundRect = new();
        private SKPath _cachedDockSkPath;
        private float _dockPathX = float.NaN, _dockPathY, _dockPathW, _dockPathH, _dockPathR, _dockPathWaveX, _dockPathWaveAmp;
        private bool _dockPathDocked = true;

        private readonly Dictionary<Bitmap, SKImage> _traySkCache = new();
        private IReadOnlyList<TrayEntry> _lastTrayCacheSrc;
        private Bitmap _lastAlbumBmpRef;
        private SKImage _cachedAlbumSkImg;

        private float _tbScale = 1.0f;
        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;
        private float _waveX = -1000.0f;
        private float _waveAmp = 0.0f;
        private float _waveTargetAmp = 0.0f;
        private float _hideSlide01 = 0.0f;
        private float _hideSlideTarget = 0.0f;
        private readonly Spring _hideSlideSpring = new(0.0f);

        private readonly Dictionary<string, float> _animValues = new();
        private readonly Dictionary<string, float> _animTargets = new();
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 45 };
        private DwmVSyncPacer _tbPacer;
        private float _tbMonitorHz = 60.0f;
        private const int WM_APP_TICK_ANIM_TB = 0x8000 + 19;
        private readonly System.Windows.Forms.Timer _safetyTimer = new() { Interval = 500 };
        private readonly System.Windows.Forms.Timer _edgeCheckTimer = new() { Interval = 80 };
        private readonly System.Windows.Forms.Timer _dragHoverTimer = new() { Interval = 450 };
        private readonly System.Windows.Forms.Timer _reconcileDebounceTimer = new() { Interval = 25 };
        private int _lastMovePxX = int.MinValue;
        private int _lastMovePxY = int.MinValue;

        internal bool IsTrayOverflowVisible =>
            _trayExpanded || (_trayOverflowPopup != null && !_trayOverflowPopup.IsDisposed && _trayOverflowPopup.Visible);

        private (int ShownY, int HiddenY, int CurrentY) ComputeDockY(Rectangle monitor, int physH, float slide01)
        {
            int shownY = monitor.Bottom - physH - BottomMargin;
            int hiddenY = monitor.Bottom + 48;
            float reveal01 = 1.0f - Math.Clamp(slide01, 0.0f, 1.0f);
            int currentY = (int)MathF.Round(hiddenY + (shownY - hiddenY) * reveal01);
            return (shownY, hiddenY, currentY);
        }

        private List<TaskbarApp> _cachedDockApps = new();
        private IReadOnlyList<TrayEntry> _cachedTray = Array.Empty<TrayEntry>();
        private long _lastAppsRefreshMs;
        private readonly List<(string Id, RectangleF Rect, Action OnClick)> _hitRegions = new();
        private readonly List<(RectangleF Rect, TaskbarApp App, bool IsShowDesktop)> _dragZones = new();
        private readonly List<(RectangleF Rect, string Label, TaskbarApp App, bool IsBattery)> _hoverZones = new();
        private readonly List<(RectangleF Rect, TrayEntry Entry)> _trayHitZones = new();
        private readonly List<(int PinnedIdx, TaskbarApp App, float SlotX, RectangleF Slot)> _pinSlots = new();

        private TaskbarApp _dragHoverApp;
        private bool _dragHoverShowDesktop;
        private TaskbarHoverPopupForm _hoverPopup;
        private TaskbarContextMenuForm _glassContextMenu;
        private TrayOverflowPopupForm _trayOverflowPopup;
        private StartMenuForm _startMenuForm;
        private QuickControlCenterForm _quickControlCenter;
        private SettingsWindow _taskbarSettingsWnd;
        private int _chevronScreenX;
        private int _startBtnScreenX;
        private int _quickClusterCenterX;
        private int _lastDockShownY;
        private string _lastHoverKey = "";
        private bool _trayExpanded;
        private uint _inlineTrayMenuPid;
        private long _inlineTrayMenuUntilMs;
        private long _lastPaintTicks;
        private bool _paintPending;
        private int _clockMinute = -1;
        private int _dockScrollOffset = 0;
        private RectangleF _dockAreaRect = RectangleF.Empty;
        private int _dockMaxVisibleApps = 64;
        private int _dockTotalApps = 0;
        private int _activeHoverScreenX = 0;
        private System.Windows.Forms.Timer _hoverDwellTimer;
        private System.Windows.Forms.Timer _hoverHideGraceTimer;
        private string _pendingHoverKey = "";
        private string _pendingHoverLabel = "";
        private bool _pendingHoverIsBattery;
        private TaskbarApp _pendingHoverApp;
        private int _pendingHoverX;
        private int _pendingHoverTop;
        private int _uiRefreshPending;
        private int _reconcilePending;
        private long _lastAnimTicks;

        // Drag-to-reorder state for pinned dock icons
        private TaskbarApp _dragPinApp;
        private int _dragCandidatePinnedIdx = -1;
        private int _dragTargetPinnedIdx = -1;
        private float _dragDownLocalX;
        private float _dragCurrentLocalX;
        private float _dragGrabOffsetX;
        private bool _draggingPinActive;

        // Event-driven fullscreen, minimize & bottom-edge reveal state machine (zero LL mouse/key hooks)
        private IntPtr _tbFgHook = IntPtr.Zero;
        private IntPtr _tbMinHook = IntPtr.Zero;
        private IntPtr _tbObjHook = IntPtr.Zero;
        private IntPtr _tbLocHook = IntPtr.Zero;
        private WinEventProc _tbWinEventProc;
        private TaskbarEdgeTriggerForm _edgeTriggerForm;

        private IntPtr _formHwnd = IntPtr.Zero;
        private int _monLeftCache, _monRightCache = 1920, _monBottomCache = 1080;
        private const int WM_APP_TASKBAR_OVERLAP_READY = 0x8000 + 20;
        private volatile bool _tbIsFullscreen;
        private volatile bool _bgSmartOverlap;
        private volatile bool _altTabOverlayActive;
        private int _bgOverlapInFlight;
        private int _bgOverlapDirty;
        private bool _parkedHidden;
        private bool _lastHideMode;
        private IntPtr _lastFullscreenHwnd = IntPtr.Zero;
        private long _lastLocEventMs;
        private long _lastWinEventSceneMs;
        private bool _edgeRevealed;
        private bool _postClickHideLatch;
        private long _postClickLatchTimeMs;
        private long _edgeDwellStartMs;
        private long _edgeLeaveStartMs;
        private long _keyWakeUntilMs;
        private long _startupGlideHideUntilMs;
        private int _safetyTickCounter;

        private static long _netCheckMs;
        private static int _netRefreshInFlight;
        private static volatile bool _netWired;
        private static volatile bool _netWireless;
        private long _lastQunsCheckMs;
        private bool _cachedQunsD3d;

        public BottomTaskbarForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AllowDrop = true;
            StartPosition = FormStartPosition.Manual;
            Rectangle mon = TargetMonitor().Bounds;
            UpdateCachedMonitorBounds(mon);
            int initW = 610;
            Bounds = new Rectangle(mon.Left + (mon.Width - initW) / 2, mon.Bottom - BarHeight - BottomMargin, initW, BarHeight);

            _animTimer.Tick += (_, _) => StepTaskbarAnimations();
            _safetyTimer.Tick += (_, _) => OnSafetyHeartbeat();
            _safetyTimer.Start();
            _edgeCheckTimer.Tick += (_, _) => OnEdgeCheckTick();
            _reconcileDebounceTimer.Tick += (_, _) =>
            {
                _reconcileDebounceTimer.Stop();
                if (!IsDisposed) ReconcileVisibilityState(fromEvent: true);
            };
            if (GetEffectiveAutoHideMode() == TaskbarAutoHideMode.AlwaysAutoHide)
            {
                _startupGlideHideUntilMs = Environment.TickCount64 + 750;
                _edgeRevealed = true;
                _edgeCheckTimer.Start();
            }
            _dragHoverTimer.Tick += (_, _) =>
            {
                _dragHoverTimer.Stop();
                if (_dragHoverShowDesktop)
                {
                    TriggerShowDesktop();
                    _dragHoverShowDesktop = false;
                }
                else if (_dragHoverApp != null)
                {
                    TaskbarApps.Activate(_dragHoverApp);
                    _dragHoverApp = null;
                }
            };

            AttachSystemHooksOnce();
        }

        private void UpdateCachedMonitorBounds(Rectangle mon)
        {
            _monLeftCache = mon.Left;
            _monRightCache = mon.Right;
            _monBottomCache = mon.Bottom;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _formHwnd = Handle;
            AttachSystemHooksOnce();
            ReconcileVisibilityState(fromEvent: true);
        }

        private void AttachSystemHooksOnce()
        {
            if (_tbWinEventProc == null)
            {
                _tbWinEventProc = (_, eventType, hwnd, idObject, idChild, _, _) =>
                {
                    if (hwnd == IntPtr.Zero || idObject != 0 || idChild != 0 || IsDisposed || !IsHandleCreated) return;
                    Win32Layered.GetWindowThreadProcessId(hwnd, out uint evPid);
                    if (evPid == 0 || evPid == (uint)Environment.ProcessId) return;

                    if (eventType == 0x800B) // EVENT_OBJECT_LOCATIONCHANGE (filtered strictly to top-level app windows)
                    {
                        long now = Environment.TickCount64;
                        if (now - _lastLocEventMs < 75) return;
                        IntPtr root = GetAncestor(hwnd, 2 /* GA_ROOT */);
                        if (root != hwnd) return;
                        if (hwnd != _lastFullscreenHwnd && !IsWindowVisible(hwnd)) return;
                        _lastLocEventMs = now;
                        if (hwnd == Win32Layered.GetForegroundWindow() && (now - _lastWinEventSceneMs) >= 140)
                        {
                            _lastWinEventSceneMs = now;
                            SkiaLiquidGlass.NotifySceneChanged();
                            _backdropCache.Invalidate();
                            IslandMainForm.ActiveInstance?.RequestGlassRefresh();
                        }
                        RequestReconcileState();
                        return;
                    }

                    if (eventType == 0x8001 || eventType == 0x8003) // DESTROY / HIDE
                    {
                        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return;
                        long now = Environment.TickCount64;
                        if (now - _lastWinEventSceneMs >= 120)
                        {
                            _lastWinEventSceneMs = now;
                            SkiaLiquidGlass.NotifySceneChanged();
                            _backdropCache.Invalidate();
                        }
                        TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: eventType == 0x8001);
                        RequestReconcileState();
                        return;
                    }

                    if (eventType == 0x8000 || eventType == 0x8002) // CREATE / SHOW
                    {
                        if (!IsWindowVisible(hwnd)) return;
                        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd) return;
                        long ex = Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64();
                        if ((ex & 0x08000080L) != 0) return; // skip tool windows & no-activate overlays
                        long now = Environment.TickCount64;
                        if (now - _lastWinEventSceneMs >= 120)
                        {
                            _lastWinEventSceneMs = now;
                            SkiaLiquidGlass.NotifySceneChanged();
                            _backdropCache.Invalidate();
                        }
                        TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: false);
                        RequestReconcileState();
                        return;
                    }

                    if (eventType == 0x0003) // EVENT_SYSTEM_FOREGROUND
                    {
                        var wakeCls = new System.Text.StringBuilder(64);
                        GetClassName(hwnd, wakeCls, wakeCls.Capacity);
                        string wc = wakeCls.ToString();
                        if (wc == "TaskSwitcherWnd" || wc == "MultitaskingViewFrame")
                        {
                            if (GetEffectiveAutoHideMode() == TaskbarAutoHideMode.SmartIntellihide)
                            {
                                _altTabOverlayActive = true;
                                _edgeRevealed = false;
                                _edgeLeaveStartMs = 0;
                                _keyWakeUntilMs = 0;
                            }
                            else
                            {
                                _altTabOverlayActive = false;
                                _keyWakeUntilMs = Environment.TickCount64 + 1400;
                                _edgeRevealed = true;
                                _edgeLeaveStartMs = 0;
                            }
                        }
                        else if (wc == "Windows.UI.Core.CoreWindow" || wc == "XamlExplorerHostIslandWindow")
                        {
                            bool interceptedSearchHost = false;
                            if (_state?.Settings?.BottomTaskbarEnabled == true && _state.Settings.UseMeniqStartMenu)
                            {
                                string exeName = TryGetHwndProcessExeNameNoExt(hwnd);
                                if (exeName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                                    exeName.Equals("SearchApp", StringComparison.OrdinalIgnoreCase))
                                {
                                    interceptedSearchHost = true;
                                    long nowSc = Environment.TickCount64;
                                    if (nowSc - _lastSearchInterceptMs >= 400)
                                    {
                                        _lastSearchInterceptMs = nowSc;
                                        try
                                        {
                                            IntPtr curFg = Win32Layered.GetForegroundWindow();
                                            IntPtr smHandle = (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.IsHandleCreated)
                                                ? _startMenuForm.Handle
                                                : IntPtr.Zero;
                                            if (curFg == hwnd && curFg != smHandle)
                                            {
                                                // Send hardware ESC to dismiss SearchHost across UIPI/AppContainer boundaries
                                                AuxiliaryWindows.MarkSyntheticEscSent();
                                                Win32Layered.keybd_event(0x1B, 0, 0, AuxiliaryWindows.MeniqExtraInfo);
                                                Win32Layered.keybd_event(0x1B, 0, 2, AuxiliaryWindows.MeniqExtraInfo);
                                                PostMessageW(hwnd, 0x0006 /* WM_ACTIVATE */, IntPtr.Zero, IntPtr.Zero);
                                            }
                                        }
                                        catch { }

                                        _ = System.Threading.Tasks.Task.Run(async () =>
                                        {
                                            try { await System.Threading.Tasks.Task.Delay(50).ConfigureAwait(false); } catch { }
                                            if (IsDisposed || !IsHandleCreated) return;
                                            try
                                            {
                                                BeginInvoke(new Action(() =>
                                                {
                                                    if (IsDisposed) return;
                                                    if (AuxiliaryWindows.WasSearchHotkeyRecent(600))
                                                    {
                                                        _startMenuForm?.ForceFocusIfVisible();
                                                        return;
                                                    }
                                                    long nowUi = Environment.TickCount64;
                                                    bool justHidden = _startMenuForm != null && !_startMenuForm.IsDisposed &&
                                                                      (nowUi - _startMenuForm.LastHiddenMs) < 350;
                                                    if (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible && _startMenuForm.IsSearchMode)
                                                    {
                                                        if (nowUi - _startMenuForm.OpenedMs < 1200)
                                                        {
                                                            _startMenuForm.ForceFocusIfVisible();
                                                            return;
                                                        }
                                                        _startMenuForm.HideMenu();
                                                        RenderNow();
                                                        return;
                                                    }
                                                    if (!justHidden)
                                                        OpenSearchWindow();
                                                }));
                                            }
                                            catch { }

                                            // 160ms safety guard if SearchHost re-grabbed focus
                                            try { await System.Threading.Tasks.Task.Delay(110).ConfigureAwait(false); } catch { }
                                            if (IsDisposed || !IsHandleCreated) return;
                                            try
                                            {
                                                IntPtr fgNow = Win32Layered.GetForegroundWindow();
                                                IntPtr smNow = (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.IsHandleCreated)
                                                    ? _startMenuForm.Handle
                                                    : IntPtr.Zero;
                                                string fgExe = TryGetHwndProcessExeNameNoExt(fgNow);
                                                if (fgNow != IntPtr.Zero && fgNow != smNow &&
                                                    (fgExe.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                                                     fgExe.Equals("SearchApp", StringComparison.OrdinalIgnoreCase)))
                                                {
                                                    AuxiliaryWindows.MarkSyntheticEscSent();
                                                    Win32Layered.keybd_event(0x1B, 0, 0, AuxiliaryWindows.MeniqExtraInfo);
                                                    Win32Layered.keybd_event(0x1B, 0, 2, AuxiliaryWindows.MeniqExtraInfo);
                                                    BeginInvoke(new Action(() =>
                                                    {
                                                        if (!IsDisposed) _startMenuForm?.ForceFocusIfVisible();
                                                    }));
                                                }
                                            }
                                            catch { }
                                        });
                                    }
                                }
                            }
                            if (!interceptedSearchHost)
                            {
                                _altTabOverlayActive = false;
                                _keyWakeUntilMs = Environment.TickCount64 + 1400;
                                _edgeRevealed = true;
                                _edgeLeaveStartMs = 0;
                            }
                        }
                        else
                        {
                            _altTabOverlayActive = false;
                            try
                            {
                                BeginInvoke(new Action(() =>
                                {
                                    if (IsDisposed || IsOwnTaskbarWindow(hwnd)) return;
                                    if (_trayOverflowPopup != null && !_trayOverflowPopup.IsDisposed && _trayOverflowPopup.ShouldSuppressForegroundDismiss(hwnd))
                                        return;
                                    if (Environment.TickCount64 < _inlineTrayMenuUntilMs)
                                    {
                                        Win32Layered.GetWindowThreadProcessId(hwnd, out uint fgPid);
                                        var sbCls = new System.Text.StringBuilder(64);
                                        GetClassName(hwnd, sbCls, sbCls.Capacity);
                                        string fgCls = sbCls.ToString();
                                        if (fgCls == "#32768" ||
                                            fgCls.Contains("Menu", StringComparison.OrdinalIgnoreCase) ||
                                            fgCls.Contains("Popup", StringComparison.OrdinalIgnoreCase) ||
                                            (_inlineTrayMenuPid != 0 && fgPid == _inlineTrayMenuPid))
                                            return;
                                    }
                                    DismissAllTaskbarPopups();
                                }));
                            }
                            catch { }
                        }
                    }
                    else if (eventType == 0x0016) // EVENT_SYSTEM_MINIMIZESTART
                    {
                        try
                        {
                            BeginInvoke(new Action(() =>
                            {
                                if (!IsDisposed) DismissAllTaskbarPopups();
                            }));
                        }
                        catch { }
                    }

                    long evNow = Environment.TickCount64;
                    if (evNow - _lastWinEventSceneMs >= 120)
                    {
                        _lastWinEventSceneMs = evNow;
                        SkiaLiquidGlass.NotifySceneChanged();
                        _backdropCache.Invalidate();
                    }
                    TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: false);
                    RequestReconcileState();
                };
            }

            if (_tbFgHook == IntPtr.Zero)
                try { _tbFgHook = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000); } catch { }
            if (_tbMinHook == IntPtr.Zero)
                try { _tbMinHook = SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000); } catch { }
            if (_tbObjHook == IntPtr.Zero)
                try { _tbObjHook = SetWinEventHook(0x8000, 0x8003, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000); } catch { }
            if (_tbLocHook == IntPtr.Zero)
                try { _tbLocHook = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000); } catch { }
        }

        internal void TriggerPostClickHideLatch()
        {
            _postClickHideLatch = true;
            _postClickLatchTimeMs = Environment.TickCount64;
            _edgeRevealed = false;
            _edgeDwellStartMs = 0;
            _edgeLeaveStartMs = 0;
            if (GetEffectiveAutoHideMode() != TaskbarAutoHideMode.AlwaysVisible)
            {
                _hideSlideTarget = 1.0f;
                WakeTaskbarAnimation();
            }
        }

        private void OnEdgeStripTriggered()
        {
            if (IsDisposed || !IsHandleCreated) return;
            long nowMs = Environment.TickCount64;
            if (_postClickHideLatch && (nowMs - _postClickLatchTimeMs) < 600)
                return;
            if (_edgeDwellStartMs == 0) _edgeDwellStartMs = nowMs;
            if (!_edgeCheckTimer.Enabled) _edgeCheckTimer.Start();
            ReconcileVisibilityState(fromEvent: false);
        }

        private void RequestReconcileState()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _reconcilePending, 1) == 1) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _reconcilePending, 0);
                    if (IsDisposed) return;
                    _reconcileDebounceTimer.Stop();
                    _reconcileDebounceTimer.Start();
                }));
            }
            catch
            {
                Interlocked.Exchange(ref _reconcilePending, 0);
            }
        }

        private void NotifyAppsUpdated()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _uiRefreshPending, 1) == 1) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _uiRefreshPending, 0);
                    if (IsDisposed || !IsHandleCreated) return;
                    _cachedTray = TrayIcons.SnapshotEntries();
                    _cachedDockApps = TaskbarApps.DockItems(64);
                    _paintPending = true;
                    if (!_animTimer.Enabled) RenderNow();
                    else WakeTaskbarAnimation();
                }));
            }
            catch
            {
                Interlocked.Exchange(ref _uiRefreshPending, 0);
            }
        }

        private MonitorInfo TargetMonitor()
        {
            Screen[] screens = Screen.AllScreens;
            int idx = Math.Clamp(_state.Settings.MonitorIndex, 0, Math.Max(0, screens.Length - 1));
            Rectangle b = screens.Length > 0 ? screens[idx].Bounds : new Rectangle(0, 0, 1920, 1080);
            UpdateCachedMonitorBounds(b);
            return new MonitorInfo { Bounds = b };
        }

        private struct MonitorInfo { public Rectangle Bounds; }

        private float Animate(string key, float target)
        {
            _animTargets[key] = target;
            if (!_animValues.TryGetValue(key, out float value))
            {
                _animValues[key] = target;
                return target;
            }
            if (MathF.Abs(value - target) > 0.002f) WakeTaskbarAnimation();
            return value;
        }

        private DwmVSyncPacer EnsureTbVsyncPacer()
        {
            if (_formHwnd == IntPtr.Zero && IsHandleCreated)
                _formHwnd = Handle;
            return _tbPacer ??= new DwmVSyncPacer(
                "MeniqTaskbarVsyncPump",
                WM_APP_TICK_ANIM_TB,
                () => PowerAndDisplayProfile.IsBatterySaverActiveForEffects(_state)
                    ? Math.Min(_tbMonitorHz, 60.0f)
                    : _tbMonitorHz);
        }

        private void WakeTaskbarAnimation()
        {
            if (IsDisposed) return;
            if (_formHwnd == IntPtr.Zero && IsHandleCreated)
                _formHwnd = Handle;
            if (_tbMonitorHz <= 0.0f || MathF.Abs(_tbMonitorHz - 60.0f) < 0.1f)
                _tbMonitorHz = PowerAndDisplayProfile.RefreshDisplayRefreshRate(_state, hwnd: _formHwnd);
            DwmVSyncPacer pacer = EnsureTbVsyncPacer();
            if (!_state.Settings.ReduceMotion)
                pacer.Wake(_formHwnd);
            if (_animTimer.Enabled) return;
            _lastAnimTicks = Stopwatch.GetTimestamp();
            _animTimer.Interval = pacer.IsAwake ? 45 : PowerAndDisplayProfile.GetAdaptiveTimerIntervalMs(_state);
            _animTimer.Start();
        }

        private void StopTaskbarAnimation()
        {
            _tbPacer?.Sleep();
            if (_animTimer.Enabled) _animTimer.Stop();
        }

        private bool AreTaskbarAnimationsSettled()
        {
            if (_paintPending) return false;
            if (MathF.Abs(_hideSlide01 - _hideSlideTarget) >= 0.001f || !_hideSlideSpring.IsSettled()) return false;
            if (MathF.Abs(_waveAmp - _waveTargetAmp) >= 0.02f) return false;
            if (_mouseX > 0.0f && MathF.Abs(_mouseX - _waveX) > 0.25f) return false;
            foreach (KeyValuePair<string, float> pair in _animTargets)
            {
                _animValues.TryGetValue(pair.Key, out float cur);
                if (MathF.Abs(cur - pair.Value) >= 0.004f) return false;
            }
            return true;
        }

        private void StepTaskbarAnimations()
        {
            if (IsDisposed) { StopTaskbarAnimation(); return; }
            try
            {
            long nowTicks = Stopwatch.GetTimestamp();
            float dt = _lastAnimTicks > 0
                ? Math.Clamp((float)Stopwatch.GetElapsedTime(_lastAnimTicks, nowTicks).TotalSeconds, 0.002f, 0.020f)
                : 0.016f;
            _lastAnimTicks = nowTicks;

            bool contentMoved = false;
            float hoverAlpha = 1.0f - MathF.Exp(-dt * 14.0f);
            foreach (KeyValuePair<string, float> pair in _animTargets)
            {
                _animValues.TryGetValue(pair.Key, out float current);
                float next = current + (pair.Value - current) * hoverAlpha;
                if (MathF.Abs(next - pair.Value) < 0.004f)
                {
                    next = pair.Value;
                    if (MathF.Abs(current - pair.Value) > 0.001f) contentMoved = true;
                }
                else contentMoved = true;
                _animValues[pair.Key] = next;
            }

            bool slideMoved = false;
            bool justSettledRevealed = false;
            _hideSlideSpring.SetTarget(_hideSlideTarget * 100.0f, _state.Settings.ReduceMotion);
            bool slideStepMoved = _hideSlideSpring.Step(dt, in SpringPresets.DockSlide, 1.0f, _state.Settings.ReduceMotion);
            float slideNext = Math.Clamp(_hideSlideSpring.Value / 100.0f, 0.0f, 1.0f);
            if (_hideSlideTarget >= 0.99f && (slideNext >= 0.999f || _hideSlideSpring.IsSettled()))
            {
                if (_hideSlide01 < 0.999f) slideMoved = true;
                slideNext = 1.0f;
                _hideSlideSpring.Snap(100.0f);
                slideStepMoved = false;
            }
            else if (_hideSlideTarget <= 0.01f && (slideNext <= 0.001f || _hideSlideSpring.IsSettled()))
            {
                if (_hideSlide01 > 0.001f)
                {
                    slideMoved = true;
                    justSettledRevealed = true;
                }
                slideNext = 0.0f;
                _hideSlideSpring.Snap(0.0f);
                slideStepMoved = false;
            }
            if (slideStepMoved || MathF.Abs(slideNext - _hideSlide01) > 0.0005f)
            {
                slideMoved = true;
                DiagLogger.OnTaskbarSlideStart();
                DiagLogger.OnTaskbarSlideFrame();
            }
            else if (_hideSlideSpring.IsSettled())
            {
                DiagLogger.OnTaskbarSlideSettled(_state);
            }
            _hideSlide01 = slideNext;

            float waveAlpha = 1.0f - MathF.Exp(-dt * 14.0f);
            float nextAmp = _waveAmp + (_waveTargetAmp - _waveAmp) * waveAlpha;
            if (MathF.Abs(nextAmp - _waveTargetAmp) < 0.02f)
            {
                if (MathF.Abs(_waveAmp - _waveTargetAmp) > 0.01f) contentMoved = true;
                nextAmp = _waveTargetAmp;
            }
            else contentMoved = true;
            _waveAmp = nextAmp;
            if (_mouseX > 0.0f)
            {
                if (_waveX < 0.0f) _waveX = _mouseX;
                else
                {
                    float nextWx = _waveX + (_mouseX - _waveX) * (1.0f - MathF.Exp(-dt * 18.0f));
                    if (MathF.Abs(nextWx - _waveX) > 0.15f) contentMoved = true;
                    _waveX = nextWx;
                }
            }

            int minute = DateTime.Now.Minute;
            if (minute != _clockMinute) { _clockMinute = minute; contentMoved = true; }

            bool activelySliding = MathF.Abs(_hideSlide01 - _hideSlideTarget) >= 0.001f || !_hideSlideSpring.IsSettled();
            bool hoverMagnifying = _waveTargetAmp > 0.1f || MathF.Abs(_waveAmp - _waveTargetAmp) > 0.05f;
            if (justSettledRevealed)
            {
                _parkedHidden = false;
                _paintPending = true;
                RenderNow();
            }
            else if ((!activelySliding || hoverMagnifying || !_hasRenderedFrame || _parkedHidden) &&
                (contentMoved || _paintPending) &&
                Stopwatch.GetElapsedTime(_lastPaintTicks, nowTicks).TotalMilliseconds >= 3.0)
            {
                if (slideMoved) DiagLogger.OnTaskbarSlideRedraw();
                _parkedHidden = false;
                RenderNow();
            }
            else if (slideMoved)
            {
                if (!_hasRenderedFrame || _parkedHidden)
                {
                    DiagLogger.OnTaskbarSlideRedraw();
                    _parkedHidden = false;
                    RenderNow();
                }
                else if (_hideSlide01 >= 0.999f && _hideSlideTarget >= 0.99f)
                {
                    ParkTaskbarOffscreenZero(TargetMonitor().Bounds);
                }
                else
                {
                    // Pure compositor Y-slide (<0.15ms per frame, 0 pixel redraws!)
                    Rectangle mon = TargetMonitor().Bounds;
                    int hRef = _surfH > 8 ? _surfH : Height;
                    var (_, _, ny) = ComputeDockY(mon, hRef, _hideSlide01);
                    _lastWinY = ny;
                    bool wasVis = Visible;
                    if (!wasVis) Show();
                    Win32Layered.SetWindowPos(Handle, wasVis ? IntPtr.Zero : HWND_TOPMOST, _lastWinX, ny, 0, 0,
                        SWP_NOSIZE | SWP_NOACTIVATE | (wasVis ? SWP_NOZORDER : 0) | SWP_NOREDRAW);
                    PresentDockSurfaceAlphaOnly();
                    _dwmBacking.SyncPositionOnly(Handle, _lastWinX + _backingOffX, ny + _backingOffY);
                }
            }

            if (!contentMoved && !slideMoved && AreTaskbarAnimationsSettled())
                StopTaskbarAnimation();
            DiagLogger.RecordUiTickMs(Stopwatch.GetElapsedTime(nowTicks).TotalMilliseconds);
            }
            catch (Exception ex) { ConfigManager.LogCrash("BottomTaskbarForm.StepTaskbarAnimations", ex); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_APP_TICK_ANIM_TB)
            {
                _tbPacer?.AckTick();
                if (!IsDisposed && _tbPacer?.IsAwake == true)
                    StepTaskbarAnimations();
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_APP_TASKBAR_OVERLAP_READY)
            {
                if (!IsDisposed) ReconcileVisibilityState(fromEvent: false, skipBgKick: true);
                m.Result = IntPtr.Zero;
                return;
            }
            const int WM_DISPLAYCHANGE = 0x007E;
            const int WM_DPICHANGED = 0x02E0;
            if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_APMPOWERSTATUSCHANGE)
            {
                PowerAndDisplayProfile.EnsureZeroEcoQoSThrottling();
                WindowsSystemHooks.RefreshBatteryState(_state, allowToast: true);
                _tbMonitorHz = PowerAndDisplayProfile.RefreshDisplayRefreshRate(_state, hwnd: Handle);
                _animTimer.Interval = _tbPacer?.IsAwake == true ? 45 : PowerAndDisplayProfile.GetAdaptiveTimerIntervalMs(_state);
                _paintPending = true;
                WakeTaskbarAnimation();
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() =>
                    {
                        RenderNow();
                        if (_hoverPopup != null && _hoverPopup.Visible && _hoverPopup.IsBatteryMode)
                            _hoverPopup.RefreshBattery(_state);
                    }));
                }
            }
            else if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DPICHANGED)
            {
                _tbMonitorHz = PowerAndDisplayProfile.RefreshDisplayRefreshRate(_state, hwnd: Handle);
                _animTimer.Interval = _tbPacer?.IsAwake == true ? 45 : PowerAndDisplayProfile.GetAdaptiveTimerIntervalMs(_state);
                _paintPending = true;
                WakeTaskbarAnimation();
            }
            base.WndProc(ref m);
        }

        private void OnSafetyHeartbeat()
        {
            if (IsDisposed) { _safetyTimer.Stop(); return; }
            ++_safetyTickCounter;
            if (_state.Settings.BottomTaskbarEnabled)
            {
                AuxiliaryWindows.HideWindowsNativeTaskbar();
            }

            int curMin = DateTime.Now.Minute;
            if (_clockMinute >= 0 && curMin != _clockMinute)
            {
                _clockMinute = curMin;
                _paintPending = true;
                WakeTaskbarAnimation();
            }
            else if (_clockMinute < 0)
            {
                _clockMinute = curMin;
            }

            if ((_safetyTickCounter % 6) == 0 && !AnyTaskbarPopupOpen())
            {
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: false);
            }
            bool skipBgScan = (_safetyTickCounter % 3) != 0 || AnyTaskbarPopupOpen() || _edgeRevealed;
            ReconcileVisibilityState(fromEvent: false, skipBgKick: skipBgScan);
        }

        private void OnEdgeCheckTick()
        {
            if (IsDisposed) { _edgeCheckTimer.Stop(); return; }
            ReconcileVisibilityState(fromEvent: false, skipBgKick: true);
        }

        private bool IsOwnTaskbarWindow(IntPtr fg)
        {
            if (fg == IntPtr.Zero) return false;
            if (fg == Handle) return true;
            if (_hoverPopup != null && !_hoverPopup.IsDisposed && fg == _hoverPopup.Handle) return true;
            if (_glassContextMenu != null && !_glassContextMenu.IsDisposed && fg == _glassContextMenu.Handle) return true;
            if (_trayOverflowPopup != null && !_trayOverflowPopup.IsDisposed && fg == _trayOverflowPopup.Handle) return true;
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && fg == _startMenuForm.Handle) return true;
            if (_quickControlCenter != null && !_quickControlCenter.IsDisposed && fg == _quickControlCenter.Handle) return true;
            return false;
        }

        private bool AnyNonHoverPopupOpen()
        {
            return (_glassContextMenu != null && !_glassContextMenu.IsDisposed && _glassContextMenu.Visible) ||
                   (_trayOverflowPopup != null && !_trayOverflowPopup.IsDisposed && _trayOverflowPopup.Visible) ||
                   (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible) ||
                   (_quickControlCenter != null && !_quickControlCenter.IsDisposed && _quickControlCenter.Visible) ||
                   Environment.TickCount64 < _inlineTrayMenuUntilMs ||
                   _trayExpanded;
        }

        private bool AnyTaskbarPopupOpen()
        {
            return (_hoverPopup != null && !_hoverPopup.IsDisposed && _hoverPopup.Visible) ||
                   AnyNonHoverPopupOpen();
        }

        private static bool DoesWindowCoverMonitor(IntPtr hwnd, Rectangle mon)
        {
            if (hwnd == IntPtr.Zero || !Win32Layered.IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                return false;
            if (!Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT rc)) return false;
            return rc.left <= mon.Left + 2 && rc.top <= mon.Top + 2 && rc.right >= mon.Right - 2 && rc.bottom >= mon.Bottom - 2;
        }

        private bool EvaluateLiveFullscreenState(Rectangle monBounds)
        {
            IntPtr fg = Win32Layered.GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            var clsSb = new System.Text.StringBuilder(64);
            GetClassName(fg, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();

            // Shell flyouts (Start / Search / Alt+Tab) & our own taskbar popups preserve live fullscreen
            // ONLY if the underlying fullscreen HWND is still valid, visible, unminimized, and covering the monitor.
            bool isFlyoutOrOwn = IsOwnTaskbarWindow(fg) ||
                                 cls == "MultitaskingViewFrame" ||
                                 cls == "Windows.UI.Core.CoreWindow" ||
                                 cls == "Xaml_WindowedPopupClass";
            if (!isFlyoutOrOwn)
            {
                Win32Layered.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == (uint)Environment.ProcessId) isFlyoutOrOwn = true;
            }

            if (isFlyoutOrOwn)
            {
                if (_lastFullscreenHwnd != IntPtr.Zero && DoesWindowCoverMonitor(_lastFullscreenHwnd, monBounds))
                {
                    IntPtr hLMon = MonitorFromWindow(_lastFullscreenHwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                    var lmi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (hLMon != IntPtr.Zero && GetMonitorInfoW(hLMon, ref lmi))
                    {
                        var lrc = Rectangle.FromLTRB(lmi.rcMonitor.left, lmi.rcMonitor.top, lmi.rcMonitor.right, lmi.rcMonitor.bottom);
                        if (lrc == monBounds) return true;
                    }
                }
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            if (!Win32Layered.IsWindow(fg) || !IsWindowVisible(fg) || IsIconic(fg))
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            if (DwmGetWindowAttribute(fg, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                cls == "Shell_SecondaryTrayWnd" || cls == "NotifyIconOverflowWindow" ||
                cls == "ApplicationManager_DesktopShellWindow")
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            IntPtr hMon = MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hMon == IntPtr.Zero) { _lastFullscreenHwnd = IntPtr.Zero; return false; }
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(hMon, ref mi)) { _lastFullscreenHwnd = IntPtr.Zero; return false; }

            var fgMon = Rectangle.FromLTRB(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right, mi.rcMonitor.bottom);
            if (fgMon != monBounds)
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            if (!Win32Layered.GetWindowRect(fg, out Win32Layered.RECT wrc))
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            bool coversMonitor = wrc.left <= fgMon.Left + 2 && wrc.top <= fgMon.Top + 2 &&
                                 wrc.right >= fgMon.Right - 2 && wrc.bottom >= fgMon.Bottom - 2;
            if (!coversMonitor)
            {
                _lastFullscreenHwnd = IntPtr.Zero;
                return false;
            }

            long nowQuns = Environment.TickCount64;
            if (nowQuns - _lastQunsCheckMs >= 250)
            {
                _lastQunsCheckMs = nowQuns;
                try { _cachedQunsD3d = SHQueryUserNotificationState(out int q) == 0 && q == 3; } catch { }
            }
            bool zoomed = IsZoomed(fg);
            long style = Win32Layered.GetWindowLongPtr(fg, -16 /* GWL_STYLE */).ToInt64();
            bool hasCaption = (style & 0x00C00000L) == 0x00C00000L;

            bool isFs = _cachedQunsD3d || !zoomed || !hasCaption;
            _lastFullscreenHwnd = isFs ? fg : IntPtr.Zero;
            return isFs;
        }

        private TaskbarAutoHideMode GetEffectiveAutoHideMode()
        {
            if (_state?.Settings == null) return TaskbarAutoHideMode.AlwaysVisible;
            if (_state.Settings.TaskbarAutoHideMode != TaskbarAutoHideMode.AlwaysVisible)
                return _state.Settings.TaskbarAutoHideMode;
            return _state.Settings.TaskbarAutoHideMaximized
                ? TaskbarAutoHideMode.SmartIntellihide
                : TaskbarAutoHideMode.AlwaysVisible;
        }

        private bool DoesAnyWindowOverlapDockZone(Rectangle mon)
        {
            int dockZoneH = (int)MathF.Ceiling(BarHeight * Math.Max(0.72f, _tbScale)) + BottomMargin + 4;
            var dockZone = new Rectangle(
                mon.Left + 8,
                mon.Bottom - dockZoneH,
                Math.Max(60, mon.Width - 16),
                dockZoneH);
            bool overlaps = false;
            int ownPid = Environment.ProcessId;
            try
            {
                Win32Layered.EnumWindows((hwnd, _) =>
                {
                    if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || WindowsSystemHooks.IsCloaked(hwnd))
                        return true;
                    Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == 0 || (int)pid == ownPid) return true;
                    long ex = Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64();
                    if ((ex & 0x80L) != 0 || (ex & 0x08000000L) != 0 || (ex & 0x20L) != 0) return true; // TOOLWINDOW | NOACTIVATE | TRANSPARENT
                    var clsSb = new System.Text.StringBuilder(64);
                    GetClassName(hwnd, clsSb, clsSb.Capacity);
                    string cls = clsSb.ToString();
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                        cls == "Shell_SecondaryTrayWnd" || cls == "NotifyIconOverflowWindow" ||
                        cls == "ApplicationManager_DesktopShellWindow" || cls == "tooltips_class32" ||
                        cls == "Windows.UI.Core.CoreWindow")
                        return true;
                    if (!Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT rc)) return true;
                    var wr = Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);
                    if (wr.Width < 80 || wr.Height < 80) return true;
                    var inter = Rectangle.Intersect(wr, dockZone);
                    if (inter.Width >= 24 && inter.Height >= 6)
                    {
                        overlaps = true;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return overlaps;
        }

        internal void NotifyAutoHideModeChanged()
        {
            _startupGlideHideUntilMs = 0;
            _edgeRevealed = false;
            _edgeDwellStartMs = 0;
            _edgeLeaveStartMs = 0;
            _paintPending = true;
            ReconcileVisibilityState(fromEvent: true);
        }

        private void QueueBackgroundOverlapScan(Rectangle monBounds, Rectangle workArea)
        {
            Volatile.Write(ref _bgOverlapDirty, 1);
            if (Interlocked.CompareExchange(ref _bgOverlapInFlight, 1, 0) != 0)
                return;

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    while (Interlocked.Exchange(ref _bgOverlapDirty, 0) == 1 && !IsDisposed)
                    {
                        bool overlap = WindowsSystemHooks.IsScreenCoveredByAppWindows(workArea) ||
                                       DoesAnyWindowOverlapDockZone(monBounds);
                        _bgSmartOverlap = overlap;
                    }
                }
                catch { }
                finally
                {
                    Volatile.Write(ref _bgOverlapInFlight, 0);
                    if (Volatile.Read(ref _bgOverlapDirty) == 1 && !IsDisposed)
                    {
                        QueueBackgroundOverlapScan(monBounds, workArea);
                    }
                    else
                    {
                        IntPtr hwnd = Volatile.Read(ref _formHwnd);
                        if (hwnd != IntPtr.Zero && !IsDisposed)
                            PostMessageW(hwnd, WM_APP_TASKBAR_OVERLAP_READY, IntPtr.Zero, IntPtr.Zero);
                    }
                }
            });
        }

        internal void ReconcileVisibilityState(bool fromEvent, bool skipBgKick = false)
        {
            if (IsDisposed) return;

            Screen monScreen = Screen.FromRectangle(TargetMonitor().Bounds);
            Rectangle mon = monScreen.Bounds;
            bool wasFs = _tbIsFullscreen;
            bool isFs = EvaluateLiveFullscreenState(mon);
            _tbIsFullscreen = isFs;

            if (wasFs != isFs)
            {
                SkiaLiquidGlass.NotifySceneChanged();
                _backdropCache.Invalidate();
                _paintPending = true;
            }
            if (wasFs && !isFs)
            {
                _edgeRevealed = false;
                _edgeDwellStartMs = 0;
                _edgeLeaveStartMs = 0;
                _keyWakeUntilMs = 0;
                _paintPending = true;
            }

            TaskbarAutoHideMode autoMode = GetEffectiveAutoHideMode();
            if (!isFs && autoMode == TaskbarAutoHideMode.SmartIntellihide && !skipBgKick)
                QueueBackgroundOverlapScan(mon, monScreen.WorkingArea);
            bool smartOverlap = !isFs && autoMode == TaskbarAutoHideMode.SmartIntellihide &&
                                (_altTabOverlayActive || IsForegroundMaximized() || _bgSmartOverlap);
            bool alwaysHide = !isFs && autoMode == TaskbarAutoHideMode.AlwaysAutoHide;
            bool hideMode = isFs || alwaysHide || smartOverlap;
            bool modeChanged = hideMode != _lastHideMode;
            _lastHideMode = hideMode;

            // Only reserve work area ONCE when AlwaysVisible is chosen; NEVER mutate work area
            // in Smart/AutoHide or on fullscreen/focus changes so Electron/Chrome apps never reflow or ghost.
            SyncAppBarReservation(autoMode == TaskbarAutoHideMode.AlwaysVisible);

            if (!hideMode)
            {
                _edgeRevealed = false;
                _edgeDwellStartMs = 0;
                _edgeLeaveStartMs = 0;
                _hideSlideTarget = 0.0f;
                _edgeTriggerForm?.HideStrip();
                if (_edgeCheckTimer.Enabled && _edgeDwellStartMs == 0) _edgeCheckTimer.Stop();

                bool neededShow = !Visible;
                if (!Visible)
                {
                    if (!_hasRenderedFrame) RenderNow();
                    else Show();
                }
                if (wasFs || modeChanged || MathF.Abs(_hideSlide01) > 0.001f)
                {
                    Win32Layered.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    WakeTaskbarAnimation();
                }
                if ((modeChanged || neededShow || wasFs || _backdropCache.IsDirty) && Visible)
                {
                    _paintPending = true;
                    RenderNow();
                }
                return;
            }

            // Fullscreen or Auto-Hide active: manage responsive strict 2px bottom-edge reveal
            Point pt = Cursor.Position;
            long nowMs = Environment.TickCount64;
            bool startupConfirming = autoMode == TaskbarAutoHideMode.AlwaysAutoHide && nowMs < _startupGlideHideUntilMs;
            bool onTriggerEdge = pt.Y >= mon.Bottom - 2 && pt.X >= mon.Left && pt.X <= mon.Right;
            bool popupBlockingHide = AnyTaskbarPopupOpen() || _draggingPinActive;

            if (popupBlockingHide)
            {
                // Keep-open priority: hover preview, ^ tray overflow, context menu, or reorder drag MUST lock dock open at 1.0
                _postClickHideLatch = false;
                _edgeRevealed = true;
                _edgeDwellStartMs = 0;
                _edgeLeaveStartMs = 0;
            }
            else if (_postClickHideLatch)
            {
                int clearBand = (int)MathF.Ceiling(BarHeight * Math.Max(0.72f, _tbScale)) + BottomMargin + (int)MathF.Round(28.0f * _dockDpiScale);
                bool cursorClear = pt.Y < mon.Bottom - clearBand;
                bool elapsedAndPushed = (nowMs - _postClickLatchTimeMs) >= 600 && onTriggerEdge;
                if (cursorClear || elapsedAndPushed)
                {
                    _postClickHideLatch = false;
                }
                else
                {
                    _edgeRevealed = false;
                    _edgeDwellStartMs = 0;
                    _edgeLeaveStartMs = 0;
                }
            }

            bool cursorInsideDockZone = !_postClickHideLatch &&
                                        ((Visible && Bounds.Contains(pt)) ||
                                         (_edgeRevealed && pt.Y >= mon.Bottom - (BarHeight + TopWavePad + 24) &&
                                          pt.X >= Left - 16 && pt.X <= Right + 16));

            if (cursorInsideDockZone && _edgeRevealed)
            {
                _edgeLeaveStartMs = 0;
            }

            bool insideKeepZone = startupConfirming ||
                                  popupBlockingHide ||
                                  nowMs < _keyWakeUntilMs ||
                                  (_edgeRevealed && cursorInsideDockZone);

            if (!_postClickHideLatch && !_edgeRevealed)
            {
                if (onTriggerEdge)
                {
                    if (_edgeDwellStartMs == 0) _edgeDwellStartMs = nowMs;
                    if (nowMs - _edgeDwellStartMs >= 65)
                    {
                        _edgeRevealed = true;
                        _edgeDwellStartMs = 0;
                        _edgeLeaveStartMs = 0;
                    }
                    if (!_edgeCheckTimer.Enabled) _edgeCheckTimer.Start();
                }
                else
                {
                    _edgeDwellStartMs = 0;
                }
            }

            if (startupConfirming || popupBlockingHide)
            {
                _edgeRevealed = true;
                _edgeLeaveStartMs = 0;
                if (!_edgeCheckTimer.Enabled) _edgeCheckTimer.Start();
            }
            else if (_edgeRevealed)
            {
                if (onTriggerEdge || insideKeepZone)
                {
                    _edgeLeaveStartMs = 0;
                }
                else
                {
                    if (_edgeLeaveStartMs == 0) _edgeLeaveStartMs = nowMs;
                    else if (nowMs - _edgeLeaveStartMs >= 350)
                    {
                        _edgeRevealed = false;
                        _edgeLeaveStartMs = 0;
                    }
                }
                if (!_edgeCheckTimer.Enabled) _edgeCheckTimer.Start();
            }
            else if ((_edgeDwellStartMs == 0 || _postClickHideLatch) && _edgeCheckTimer.Enabled)
            {
                _edgeCheckTimer.Stop();
            }

            bool prevRevealed = _hideSlideTarget < 0.5f;
            _hideSlideTarget = _edgeRevealed ? 0.0f : 1.0f;
            if (!prevRevealed && _edgeRevealed)
            {
                _backdropCache.Invalidate();
                _paintPending = true;
            }
            else if (_edgeRevealed && Visible && _backdropCache.IsDirty)
            {
                _paintPending = true;
                WakeTaskbarAnimation();
            }
            bool blockEdgeInGame = isFs && _state.IsFullscreenGameActive && _state.Settings.HideNotchWhileGaming;
            if (!_edgeRevealed && !popupBlockingHide && !blockEdgeInGame)
            {
                _edgeTriggerForm ??= new TaskbarEdgeTriggerForm(OnEdgeStripTriggered);
                _edgeTriggerForm.ShowAtBottomEdge(mon);
            }
            else
            {
                _edgeTriggerForm?.HideStrip();
            }

            if (MathF.Abs(_hideSlideTarget - _hideSlide01) >= 0.001f)
            {
                if (_edgeRevealed)
                {
                    if (!_hasRenderedFrame) RenderNow();
                    else if (!Visible) Show();
                    Win32Layered.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
                WakeTaskbarAnimation();
            }
        }

        private void SyncAppBarReservation(bool shouldReserve)
        {
            if (!IsHandleCreated) return;
            Rectangle mon = TargetMonitor().Bounds;
            if (!shouldReserve)
            {
                if (_appBarRegistered)
                {
                    var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Handle };
                    try { SHAppBarMessage(ABM_REMOVE, ref abd); } catch { }
                    _appBarRegistered = false;
                    _appBarMonitor = Rectangle.Empty;
                }
                return;
            }

            if (_appBarRegistered && _appBarMonitor == mon) return;

            Rectangle wa = (Screen.PrimaryScreen ?? Screen.FromPoint(new Point(mon.Left + 10, mon.Top + 10))).WorkingArea;
            if (!_appBarRegistered && (mon.Bottom - wa.Bottom) >= 36)
                return;

            var data = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = Handle,
                uCallbackMessage = 0x8000 + 42,
                uEdge = ABE_BOTTOM,
                rc = new Win32Layered.RECT { left = mon.Left, right = mon.Right, top = mon.Bottom - BarHeight, bottom = mon.Bottom }
            };
            try
            {
                if (!_appBarRegistered)
                {
                    SHAppBarMessage(ABM_NEW, ref data);
                    _appBarRegistered = true;
                }
                SHAppBarMessage(ABM_QUERYPOS, ref data);
                data.rc.bottom = mon.Bottom;
                data.rc.top = mon.Bottom - BarHeight;
                SHAppBarMessage(ABM_SETPOS, ref data);
                _appBarMonitor = mon;
            }
            catch { }
        }

        private bool IsForegroundMaximized()
        {
            Screen mon = Screen.FromRectangle(TargetMonitor().Bounds);

            IntPtr fg = Win32Layered.GetForegroundWindow();
            if (fg == IntPtr.Zero || IsOwnTaskbarWindow(fg) || !IsWindowVisible(fg) || WindowsSystemHooks.IsCloaked(fg)) return false;
            Win32Layered.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            string cname = cls.ToString();
            if (cname == "Progman" || cname == "WorkerW" || cname == "Shell_TrayWnd" ||
                cname == "Shell_SecondaryTrayWnd" || cname == "NotifyIconOverflowWindow" ||
                cname == "tooltips_class32" || cname == "Windows.UI.Core.CoreWindow")
                return false;
            Screen fgScreen = Screen.FromHandle(fg);
            if (fgScreen != null && !string.Equals(fgScreen.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (IsZoomed(fg)) return true;
            if (!Win32Layered.GetWindowRect(fg, out Win32Layered.RECT r)) return false;
            Rectangle b = mon.Bounds;
            return r.left <= b.Left + 4 && r.top <= b.Top + 4 && r.right >= b.Right - 4 && r.bottom >= b.Bottom - 4;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        internal bool SaveSnapshotPng(string path)
        {
            try
            {
                if (_skSurf == null) return false;
                _skSurf.Flush();
                using SKImage snap = _skSurf.Snapshot();
                if (snap == null) return false;
                using SKData png = snap.Encode(SKEncodedImageFormat.Png, 100);
                if (png == null) return false;
                using var fs = File.OpenWrite(path);
                png.SaveTo(fs);
                return true;
            }
            catch { return false; }
        }

        private bool EnsureDockSurface(int w, int h)
        {
            if (w <= 4 || h <= 4 || w > 4096 || h > 4096) return false;
            if (_skSurf != null && _surfW == w && _surfH == h) return true;
            ReleaseDockSurface();
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            try
            {
                _memDc = Win32Layered.CreateCompatibleDC(screenDc);
                var bi = new Win32Layered.BITMAPINFO
                {
                    bmiHeader = new Win32Layered.BITMAPINFOHEADER
                    {
                        biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };
                _hBmp = Win32Layered.CreateDIBSection(_memDc, ref bi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_hBmp == IntPtr.Zero || _dibBits == IntPtr.Zero) { ReleaseDockSurface(); return false; }
                _oldBmp = Win32Layered.SelectObject(_memDc, _hBmp);
                _skSurf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), _dibBits, w * 4);
                _surfW = w;
                _surfH = h;
                return _skSurf != null;
            }
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseDockSurface()
        {
            _skSurf?.Dispose(); _skSurf = null;
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) { Win32Layered.SelectObject(_memDc, _oldBmp); _oldBmp = IntPtr.Zero; }
            if (_hBmp != IntPtr.Zero) { Win32Layered.DeleteObject(_hBmp); _hBmp = IntPtr.Zero; }
            if (_memDc != IntPtr.Zero) { Win32Layered.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            _dibBits = IntPtr.Zero;
            _surfW = 0; _surfH = 0;
            _hasRenderedFrame = false;
        }

        private void ParkTaskbarOffscreenZero(Rectangle mon)
        {
            _hoverPopup?.HidePopup();
            _dwmBacking.HideBacking();
            if (Handle == IntPtr.Zero || !Win32Layered.IsWindow(Handle) || _memDc == IntPtr.Zero) return;
            int offX = mon.Left;
            int offY = mon.Bottom + 48;
            if (_parkedHidden && _lastWinX == offX && _lastWinY == offY) return;
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc != IntPtr.Zero)
            {
                try
                {
                    var size = new Win32Layered.SIZE { cx = 1, cy = 1 };
                    var srcPt = new Win32Layered.POINT { x = 0, y = 0 };
                    var dstPt = new Win32Layered.POINT { x = offX, y = offY };
                    var blend = new Win32Layered.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 0, AlphaFormat = 1 };
                    Win32Layered.UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, 2);
                }
                finally
                {
                    Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
            _lastWinX = offX;
            _lastWinY = offY;
            _parkedHidden = true;
        }

        private void PresentDockSurfaceAlphaOnly()
        {
            if (Handle == IntPtr.Zero || !Win32Layered.IsWindow(Handle) || _memDc == IntPtr.Zero || _surfW <= 0 || _surfH <= 0)
                return;
            byte slideAlpha = _hideSlide01 <= 0.01f
                ? (byte)254
                : (byte)Math.Clamp((int)MathF.Round(254.0f * (1.0f - MathF.Pow(_hideSlide01, 2.2f))), 0, 254);
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            try
            {
                var size = new Win32Layered.SIZE { cx = _surfW, cy = _surfH };
                var srcPt = new Win32Layered.POINT { x = 0, y = 0 };
                var blend = new Win32Layered.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = slideAlpha, AlphaFormat = 1 };
                Win32Layered.UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, _memDc, ref srcPt, 0, ref blend, 2);
            }
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void PresentDockSurface(int w, int h)
        {
            if (Handle == IntPtr.Zero || !Win32Layered.IsWindow(Handle) || _memDc == IntPtr.Zero) return;
            byte slideAlpha = _hideSlide01 <= 0.01f
                ? (byte)254
                : (byte)Math.Clamp((int)MathF.Round(254.0f * (1.0f - MathF.Pow(_hideSlide01, 2.2f))), 0, 254);
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            try
            {
                var size = new Win32Layered.SIZE { cx = w, cy = h };
                var srcPt = new Win32Layered.POINT { x = 0, y = 0 };
                var blend = new Win32Layered.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = slideAlpha, AlphaFormat = 1 };
                Win32Layered.UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, _memDc, ref srcPt, 0, ref blend, 2);
                _hasRenderedFrame = true;
                _parkedHidden = false;
            }
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private int MeasureFixedWidth(int tray, float batterySlotW, float clockW)
        {
            int width = FlarePad * 2 + 34;
            width += 40 + 8;
            bool showUtil = _state?.Settings?.TaskbarShowUtilitySlot ?? true;
            if (showUtil && _state.Media.HasSession) width += 62;
            if (showUtil && _state.FocusTimerRunning) width += 58;
            width += 8 + 1 + 8;
            width += tray * 22;
            width += 24;
            width += 24 + 24 + (int)MathF.Ceiling(batterySlotW);
            width += 8 + (int)MathF.Ceiling(clockW);
            width += 8 + 1 + 8;
            width += 34 + 18;
            return width;
        }

        private SKPath GetOrCreateWavyBottomTaskbarSkPath(float x, float y, float w, float h, float r, float waveX, float waveAmp, bool dockedStyle)
        {
            if (_cachedDockSkPath != null &&
                _dockPathDocked == dockedStyle &&
                !float.IsNaN(_dockPathX) &&
                MathF.Abs(_dockPathX - x) < 0.01f &&
                MathF.Abs(_dockPathY - y) < 0.01f &&
                MathF.Abs(_dockPathW - w) < 0.01f &&
                MathF.Abs(_dockPathH - h) < 0.01f &&
                MathF.Abs(_dockPathR - r) < 0.01f &&
                MathF.Abs(_dockPathWaveX - waveX) < 0.05f &&
                MathF.Abs(_dockPathWaveAmp - waveAmp) < 0.01f)
            {
                return _cachedDockSkPath;
            }

            _dockPathX = x; _dockPathY = y; _dockPathW = w; _dockPathH = h;
            _dockPathR = r; _dockPathWaveX = waveX; _dockPathWaveAmp = waveAmp;
            _dockPathDocked = dockedStyle;
            SKPathBuilder path = _dockPathBuilder;
            path.Reset();
            float right = x + w;
            float bottom = y + h;

            if (!dockedStyle)
            {
                float pr = Math.Clamp(r, 6.0f, MathF.Min(w * 0.25f, h * 0.48f));
                path.AddRoundRect(new SKRect(x, y, right, bottom), pr, pr);
                _cachedDockSkPath?.Dispose();
                _cachedDockSkPath = path.Detach();
                return _cachedDockSkPath;
            }

            float flare = Math.Clamp(FlarePad, 8.0f, 16.0f);
            float rr = Math.Clamp(r, 6.0f, MathF.Min(w * 0.25f, 16.0f));

            path.MoveTo(x - flare, bottom);
            path.CubicTo(x - flare * 0.35f, bottom, x, bottom - flare * 0.35f, x, bottom - flare);
            path.LineTo(x, y + rr);
            path.ArcTo(new SKRect(x, y, x + rr * 2.0f, y + rr * 2.0f), 180.0f, 90.0f, false);

            float topStart = x + rr;
            float topEnd = right - rr;
            if (waveAmp > 0.05f && topEnd > topStart + 18.0f)
            {
                float halfSpan = MathF.Min(132.0f, (topEnd - topStart) * 0.48f);
                float clampedPeakX = Math.Clamp(waveX, topStart + 20.0f, topEnd - 20.0f);
                float wL = Math.Max(topStart, clampedPeakX - halfSpan);
                float wR = Math.Min(topEnd, clampedPeakX + halfSpan);
                float leftSpan = clampedPeakX - wL;
                float rightSpan = wR - clampedPeakX;

                float edgeRatio = MathF.Min(leftSpan, rightSpan) / MathF.Max(1.0f, halfSpan * 0.55f);
                float amp = waveAmp * Math.Clamp(edgeRatio, 0.25f, 1.0f);
                float peakY = y - amp;

                if (wL > topStart + 0.25f) path.LineTo(wL, y);
                path.CubicTo(wL + leftSpan * 0.50f, y, clampedPeakX - leftSpan * 0.48f, peakY, clampedPeakX, peakY);
                path.CubicTo(clampedPeakX + rightSpan * 0.48f, peakY, wR - rightSpan * 0.50f, y, wR, y);
                if (wR < topEnd - 0.25f) path.LineTo(topEnd, y);
            }
            else
            {
                path.LineTo(topEnd, y);
            }

            path.ArcTo(new SKRect(right - rr * 2.0f, y, right, y + rr * 2.0f), 270.0f, 90.0f, false);
            path.LineTo(right, bottom - flare);
            path.CubicTo(right, bottom - flare * 0.35f, right + flare * 0.35f, bottom, right + flare, bottom);
            path.Close();
            _cachedDockSkPath?.Dispose();
            _cachedDockSkPath = path.Detach();
            return _cachedDockSkPath;
        }

        private static GraphicsPath BuildPhysicalDockGdiPath(
            float x, float y, float w, float h, float r, float waveX, float waveAmp, float flare)
        {
            var gp = new GraphicsPath();
            float right = x + w;
            float bottom = y + h;
            float fl = Math.Max(4.0f, flare);
            float rr = Math.Clamp(r, 4.0f, MathF.Min(w * 0.25f, h * 0.45f));

            gp.StartFigure();
            gp.AddBezier(x - fl, bottom, x - fl * 0.35f, bottom, x, bottom - fl * 0.35f, x, bottom - fl);
            gp.AddLine(x, bottom - fl, x, y + rr);
            gp.AddArc(x, y, rr * 2.0f, rr * 2.0f, 180.0f, 90.0f);

            float topStart = x + rr;
            float topEnd = right - rr;
            if (waveAmp > 0.05f && topEnd > topStart + 18.0f)
            {
                float halfSpan = MathF.Min(132.0f * (fl / 14.0f), (topEnd - topStart) * 0.48f);
                float clampedPeakX = Math.Clamp(waveX, topStart + 20.0f, topEnd - 20.0f);
                float wL = Math.Max(topStart, clampedPeakX - halfSpan);
                float wR = Math.Min(topEnd, clampedPeakX + halfSpan);
                float leftSpan = clampedPeakX - wL;
                float rightSpan = wR - clampedPeakX;
                float edgeRatio = MathF.Min(leftSpan, rightSpan) / MathF.Max(1.0f, halfSpan * 0.55f);
                float amp = waveAmp * Math.Clamp(edgeRatio, 0.25f, 1.0f);
                float peakY = y - amp;

                if (wL > topStart + 0.25f) gp.AddLine(topStart, y, wL, y);
                gp.AddBezier(wL, y, wL + leftSpan * 0.50f, y, clampedPeakX - leftSpan * 0.48f, peakY, clampedPeakX, peakY);
                gp.AddBezier(clampedPeakX, peakY, clampedPeakX + rightSpan * 0.48f, peakY, wR - rightSpan * 0.50f, y, wR, y);
                if (wR < topEnd - 0.25f) gp.AddLine(wR, y, topEnd, y);
            }
            else
            {
                gp.AddLine(topStart, y, topEnd, y);
            }

            gp.AddArc(right - rr * 2.0f, y, rr * 2.0f, rr * 2.0f, 270.0f, 90.0f);
            gp.AddLine(right, y + rr, right, bottom - fl);
            gp.AddBezier(right, bottom - fl, right, bottom - fl * 0.35f, right + fl * 0.35f, bottom, right + fl, bottom);
            gp.CloseFigure();
            return gp;
        }

        private List<TrayEntry> ResolveInlineTrayEntries(IReadOnlyList<TrayEntry> tray)
        {
            var result = new List<TrayEntry>();
            if (tray == null || tray.Count == 0) return result;
            int mode = _state?.Settings?.TaskbarInlineTrayLimit ?? 0;
            if (mode == 0) return result; // None (all hidden in ^ drawer)

            if (mode < 0)
            {
                var pinned = _state?.Settings?.PinnedTrayAppNames;
                if (pinned == null || pinned.Count == 0) return result;
                for (int i = 0; i < tray.Count && result.Count < 4; ++i)
                {
                    string key = NormalizeTrayPinKey(tray[i]?.Tooltip);
                    if (string.IsNullOrEmpty(key)) continue;
                    foreach (string p in pinned)
                    {
                        if (string.Equals(key, NormalizeTrayPinKey(p), StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add(tray[i]);
                            break;
                        }
                    }
                }
                return result;
            }

            int cap = Math.Min(tray.Count, Math.Clamp(mode, 1, 3));
            for (int i = 0; i < tray.Count && result.Count < cap; ++i)
            {
                if (!tray[i].Hidden) result.Add(tray[i]);
            }
            for (int i = 0; i < tray.Count && result.Count < cap; ++i)
            {
                if (tray[i].Hidden) result.Add(tray[i]);
            }
            return result;
        }

        internal static string NormalizeTrayPinKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            int nl = s.IndexOfAny(new[] { '\r', '\n' });
            if (nl > 0) s = s.Substring(0, nl).Trim();
            return s;
        }

        private void SyncTraySkCache()
        {
            if (ReferenceEquals(_lastTrayCacheSrc, _cachedTray)) return;
            _lastTrayCacheSrc = _cachedTray;
            var liveSet = new HashSet<Bitmap>();
            for (int i = 0; i < _cachedTray.Count; ++i)
            {
                Bitmap b = _cachedTray[i].Icon;
                if (b != null) liveSet.Add(b);
            }
            var stale = new List<Bitmap>();
            foreach (var kv in _traySkCache)
            {
                if (!liveSet.Contains(kv.Key)) stale.Add(kv.Key);
            }
            foreach (var s in stale)
            {
                if (_traySkCache.TryGetValue(s, out var img)) { img?.Dispose(); _traySkCache.Remove(s); }
            }
        }

        private SKImage GetTraySkImage(Bitmap bmp)
        {
            if (bmp == null) return null;
            if (_traySkCache.TryGetValue(bmp, out SKImage img)) return img;
            SKImage created = BitmapToSkImage(bmp);
            if (created != null) _traySkCache[bmp] = created;
            return created;
        }

        private SKImage GetAlbumSkImage(Bitmap bmp)
        {
            if (bmp == null)
            {
                _lastAlbumBmpRef = null;
                _cachedAlbumSkImg?.Dispose();
                _cachedAlbumSkImg = null;
                return null;
            }
            if (ReferenceEquals(_lastAlbumBmpRef, bmp) && _cachedAlbumSkImg != null)
                return _cachedAlbumSkImg;
            _lastAlbumBmpRef = bmp;
            _cachedAlbumSkImg?.Dispose();
            _cachedAlbumSkImg = BitmapToSkImage(bmp);
            return _cachedAlbumSkImg;
        }

        private static SKImage BitmapToSkImage(Bitmap bmp)
        {
            try
            {
                int w = bmp.Width, h = bmp.Height;
                if (w <= 0 || h <= 0) return null;
                var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    return SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), bd.Scan0, bd.Stride);
                }
                finally { bmp.UnlockBits(bd); }
            }
            catch { return null; }
        }

            internal void InvalidateBackdropAndPaint()
            {
                _backdropCache.Invalidate();
                _paintPending = true;
                if (!_animTimer.Enabled) RenderNow();
                else WakeTaskbarAnimation();
            }

            public void RenderNow()
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                RenderNowCore();
                }
                catch (Exception ex) { ConfigManager.LogCrash("BottomTaskbarForm.RenderNow", ex); }
            }

            private void RenderNowCore()
            {
                _lastPaintTicks = Stopwatch.GetTimestamp();
                _paintPending = false;

                if (_hideSlide01 >= 0.999f && _hideSlideTarget >= 0.99f)
                {
                    ParkTaskbarOffscreenZero(TargetMonitor().Bounds);
                    return;
                }
                _parkedHidden = false;

            Rectangle monitor = TargetMonitor().Bounds;
            float dpiScale = DipMetrics.GetMonitorDpiScale(monitor);
            _dockDpiScale = dpiScale;
            float tbSizePct = Math.Clamp(_state.Settings.TaskbarSizePercent <= 0.1f ? 100.0f : _state.Settings.TaskbarSizePercent, 70.0f, 135.0f);
            float tbScale = Math.Clamp((tbSizePct / 100.0f) * 1.08f * dpiScale, 0.72f, 4.2f);
            _tbScale = tbScale;

            long nowTick = Environment.TickCount64;
            int maxLogicalW = (int)MathF.Floor((monitor.Width - 16) / tbScale);
            _cachedTray = TrayIcons.SnapshotEntries();
            SyncTraySkCache();
            List<TaskbarApp> nextDockApps = TaskbarApps.DockItems(64);
            if (nextDockApps.Count > 0 || _cachedDockApps.Count == 0)
                _cachedDockApps = nextDockApps;
            if (_cachedDockApps.Count == 0 && (nowTick - _lastAppsRefreshMs >= 300 || _lastAppsRefreshMs == 0))
            {
                _lastAppsRefreshMs = nowTick;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
            }

            IReadOnlyList<TrayEntry> tray = _cachedTray;
            List<TrayEntry> inlineTray = ResolveInlineTrayEntries(tray);
            int trayCount = inlineTray.Count;
            List<TaskbarApp> allApps = _cachedDockApps;

            DateTime nowClock = DateTime.Now;
            FormatClockStrings(nowClock, out string preTimeText, out string preDateText);
            float preClockW = MeasureClockBoxWidth(preTimeText, preDateText);
            float preBattW = MeasureBatterySlotWidth();

            int fixedW = MeasureFixedWidth(trayCount, preBattW, preClockW);
            int availAppsW = Math.Max(92, maxLogicalW - fixedW);
            _dockTotalApps = allApps.Count;

            float appStride = 49.0f;
            float slotW = 44.0f;
            float iconBase = 29.0f;
            bool needDockScroll = false;
            int visibleAppCount = allApps.Count;

            if (allApps.Count > 0 && allApps.Count * 49 > availAppsW)
            {
                if (allApps.Count * 35 <= availAppsW)
                {
                    appStride = MathF.Floor(availAppsW / (float)allApps.Count);
                    slotW = Math.Max(31.0f, appStride - 3.0f);
                    iconBase = Math.Clamp(slotW - 10.0f, 22.0f, 29.0f);
                    visibleAppCount = allApps.Count;
                }
                else
                {
                    needDockScroll = true;
                    appStride = 36.0f;
                    slotW = 33.0f;
                    iconBase = 23.0f;
                    visibleAppCount = Math.Max(2, (availAppsW - 36) / 36);
                }
            }

            _dockMaxVisibleApps = Math.Max(1, visibleAppCount);
            int maxDockScroll = Math.Max(0, allApps.Count - visibleAppCount);
            _dockScrollOffset = needDockScroll ? Math.Clamp(_dockScrollOffset, 0, maxDockScroll) : 0;

            int scrollChromeW = needDockScroll ? 36 : 0;
            int logicalW = Math.Min(maxLogicalW, fixedW + visibleAppCount * (int)MathF.Ceiling(appStride) + scrollChromeW);
            float logicalH = BarHeight + TopWavePad;
            int physW = Math.Min(monitor.Width - 8, (int)MathF.Round(logicalW * tbScale));
            int physH = (int)MathF.Round(logicalH * tbScale);
            int x = monitor.Left + (monitor.Width - physW) / 2;
            var (shownY, _, y) = ComputeDockY(monitor, physH, _hideSlide01);
            DiagLogger.ReportTaskbarShownY(_lastHideMode, shownY);
            _lastWinX = x;
            _lastWinY = y;

            bool resized = (physW != Width || physH != Height);
            if (resized) Bounds = new Rectangle(x, y, physW, physH);
            else if (Left != x || Top != y)
                Win32Layered.SetWindowPos(Handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

            if (!Visible) Show();
            if (!EnsureDockSurface(physW, physH)) return;

            if (_animTargets.Count > 96)
            {
                var settled = new List<string>();
                foreach (var kv in _animTargets)
                {
                    if (kv.Value < 0.002f && (!_animValues.TryGetValue(kv.Key, out float curVal) || curVal < 0.002f))
                        settled.Add(kv.Key);
                }
                for (int i = 0; i < settled.Count; ++i)
                {
                    _animTargets.Remove(settled[i]);
                    _animValues.Remove(settled[i]);
                }
            }

            _hitRegions.Clear();
            _dragZones.Clear();
            _hoverZones.Clear();
            _trayHitZones.Clear();
            _pinSlots.Clear();

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            _lastDockShownY = shownY;
            var barRect = new RectangleF(FlarePad, TopWavePad, logicalW - FlarePad * 2, BarHeight);
            float notchR = Math.Min((BarHeight - 4) * 0.45f, (IsDockedStyle ? 16.0f : 18.0f) * Math.Clamp(_state.Settings.CornerRadiusScale, 0.4f, 1.4f));
            bool dockHovered = _mouseX >= barRect.X && _mouseX <= barRect.Right && _mouseY >= 0 && _mouseY <= logicalH;
            _waveTargetAmp = (IsDockedStyle || !dockHovered) ? 0.0f : 5.5f;

            SKPath skPath = GetOrCreateWavyBottomTaskbarSkPath(barRect.X, barRect.Y, barRect.Width, barRect.Height, notchR, _waveX, _waveAmp, IsDockedStyle);
            SKCanvas canvas = _skSurf.Canvas;
            canvas.Save();
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(tbScale, tbScale);

            // Clip backdrop + legibility scrim + contents cleanly inside sub-pixel 256-level AA wavy path
            canvas.Save();
            canvas.ClipPath(skPath, SKClipOperation.Intersect, true);

            bool onBatteryEffectsOff = PowerAndDisplayProfile.IsBatterySaverActiveForEffects(_state);
            bool onBatteryNormal = PowerAndDisplayProfile.IsBatteryLowPowerActive(_state);
            // Optical Liquid Glass routes through cached Skia engine (zero milky DWM Acrylic glare, live Blur slider).
            bool wantsHwGlass = false;
            bool usedLiveGlass = false;
            if (wantsHwGlass)
            {
                _skFillPaint.Color = theme.IsLight ? new SKColor(238, 242, 248, 4) : new SKColor(8, 10, 15, 4);
                canvas.DrawRect(0, 0, logicalW, logicalH, _skFillPaint);
            }
            else
            {
                bool wantsGlassTheme = theme.IsGlass ||
                                       _state.Settings.Theme == SurfaceTheme.Rose ||
                                       _state.Settings.Theme == SurfaceTheme.Lavender ||
                                       _state.Settings.Theme == SurfaceTheme.Peach ||
                                       _state.Settings.Theme == SurfaceTheme.Sakura;
                bool isHoverOrSlideAnimating =
                    MathF.Abs(_hideSlide01 - _hideSlideTarget) >= 0.002f ||
                    _hideSlideTarget >= 0.5f ||
                    _hideSlide01 > 0.01f ||
                    _draggingPinActive ||
                    MathF.Abs(_waveAmp - _waveTargetAmp) >= 0.15f;
                SKImage backdropImg = onBatteryEffectsOff && wantsGlassTheme
                    ? null
                    : _backdropCache.GetBackdropImage(
                        new Rectangle(x, shownY, physW, physH),
                        physW, physH, logicalW, logicalH, tbScale, notchR, FlarePad,
                        _state.Settings.Theme, Math.Clamp(_state.Settings.GlassBlurRadius, 0.0f, 40.0f),
                        _tbIsFullscreen, isHoverOrSlideAnimating,
                        onBatteryEffectsOff, onBatteryNormal, out usedLiveGlass);

                DiagLogger.ReportTaskbarBackdrop(backdropImg != null);
                if (backdropImg != null)
                {
                    canvas.DrawImage(backdropImg, new SKRect(0, 0, logicalW, logicalH), LinearSampling, _skImgPaint);
                }
                else
                {
                    Color sf = theme.Fill;
                    _skFillPaint.Color = theme.IsGlass && onBatteryEffectsOff
                        ? (theme.IsLight ? new SKColor(232, 236, 244, 236) : new SKColor(8, 10, 15, 242))
                        : new SKColor(sf.R, sf.G, sf.B, 250);
                    canvas.DrawRect(0, 0, logicalW, logicalH, _skFillPaint);
                }

                if (usedLiveGlass && !theme.IsLight)
                {
                    float lum = Math.Clamp(_backdropCache.LastLuminance, 0.0f, 1.0f);
                    float t = Math.Clamp((lum - 0.20f) / 0.65f, 0.0f, 1.0f);
                    float smooth = t * t * (3.0f - 2.0f * t);
                    bool isSoftTint = _state.Settings.Theme == SurfaceTheme.Rose ||
                                      _state.Settings.Theme == SurfaceTheme.Lavender ||
                                      _state.Settings.Theme == SurfaceTheme.Peach ||
                                      _state.Settings.Theme == SurfaceTheme.Sakura;
                    byte scrimA = _state.Settings.Theme == SurfaceTheme.Acrylic
                        ? (byte)Math.Clamp((int)MathF.Round(86 + (134 - 86) * smooth), 0, 255)
                        : (isSoftTint
                            ? (byte)Math.Clamp((int)MathF.Round(24 + (68 - 24) * smooth), 0, 255)
                            : (byte)Math.Clamp((int)MathF.Round(22 + (72 - 22) * smooth), 0, 255));
                    Color tf = theme.Fill;
                    _skFillPaint.Color = _state.Settings.Theme == SurfaceTheme.CandyGlass
                        ? new SKColor(26, 10, 24, scrimA)
                        : (isSoftTint
                            ? new SKColor(tf.R, tf.G, tf.B, scrimA)
                            : new SKColor(8, 10, 15, scrimA));
                    canvas.DrawRect(0, 0, logicalW, logicalH, _skFillPaint);
                }
            }

            SKColor tbInk = theme.IsLight ? ToSk(theme.TextPrimary) : new SKColor(246, 246, 250, 255);
            SKColor tbMuted = theme.IsLight ? ToSk(theme.TextMuted) : new SKColor(214, 218, 228, 210);
            SKColor priInk = ToSk(theme.TextPrimary);

            float cy = barRect.Y + barRect.Height * 0.5f;
            float cursor = FlarePad + 17.0f;

            // Start button
            var startBtn = new RectangleF(cursor, cy - 20, 40, 40);
            _startBtnScreenX = Left + (int)(startBtn.X * tbScale);
            _hoverZones.Add((startBtn, "Start", null, false));
            float startHover = Animate("tb-start", startBtn.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            if (startHover > 0.01f || (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible))
            {
                bool sOpen = _startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible;
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(sOpen ? 46 : 40 * startHover));
                canvas.DrawRoundRect(ToSkRect(startBtn), 10, 10, _skFillPaint);
            }
            DrawStartGridGlyph(canvas, startBtn.X + 20, cy, priInk);
            _hitRegions.Add(("tb-start", startBtn, OpenStartMenu));
            cursor += 48.0f;

            // Pinned + running apps (dynamic stride / scroll chevrons / drag-to-reorder)
            float appsStartX = cursor;
            if (needDockScroll)
            {
                var prevBtn = new RectangleF(cursor, cy - 14, 16, 28);
                bool canPrev = _dockScrollOffset > 0;
                float pHov = canPrev ? Animate("tb-dprev", prevBtn.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f) : 0.0f;
                if (pHov > 0.01f)
                {
                    _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(36 * pHov));
                    canvas.DrawRoundRect(ToSkRect(prevBtn), 6, 6, _skFillPaint);
                }
                DrawChevron(canvas, prevBtn.X + 8, cy, 5.0f, dirX: -1, dirY: 0,
                    canPrev ? tbInk : new SKColor(tbInk.Red, tbInk.Green, tbInk.Blue, 65));
                if (canPrev) _hitRegions.Add(("tb-dprev", prevBtn, () => { _dockScrollOffset = Math.Max(0, _dockScrollOffset - 1); _paintPending = true; }));
                cursor += 18.0f;
            }

            int totalPinned = 0;
            for (int k = 0; k < allApps.Count; ++k) if (allApps[k].PinnedIndex >= 0) ++totalPinned;

            const float macRadius = 112.0f;
            TaskbarApp deferredDragApp = null;
            RectangleF deferredDragSlot = RectangleF.Empty;

            for (int vi = 0; vi < visibleAppCount && (_dockScrollOffset + vi) < allApps.Count; ++vi)
            {
                int i = _dockScrollOffset + vi;
                TaskbarApp app = allApps[i];
                var slot = new RectangleF(cursor, cy - 21, slotW, 42);
                _dragZones.Add((slot, app, false));
                if (app.PinnedIndex >= 0) _pinSlots.Add((app.PinnedIndex, app, cursor, slot));

                // Smooth horizontal neighbor shift while user drags a pinned icon left/right
                float dragOffset = 0.0f;
                if (_draggingPinActive && app.PinnedIndex >= 0 && !ReferenceEquals(app, _dragPinApp))
                {
                    int pi = app.PinnedIndex;
                    if (_dragCandidatePinnedIdx < _dragTargetPinnedIdx && pi > _dragCandidatePinnedIdx && pi <= _dragTargetPinnedIdx)
                        dragOffset = -appStride;
                    else if (_dragCandidatePinnedIdx > _dragTargetPinnedIdx && pi >= _dragTargetPinnedIdx && pi < _dragCandidatePinnedIdx)
                        dragOffset = appStride;
                }
                float smoothShift = Animate($"dshift-{i}", _draggingPinActive ? dragOffset : 0.0f);

                bool isDraggedItem = _draggingPinActive && ReferenceEquals(app, _dragPinApp);
                if (isDraggedItem)
                {
                    deferredDragApp = app;
                    deferredDragSlot = slot;
                }
                else
                {
                    DrawDockAppSlot(canvas, app, slot, smoothShift, iconBase, dockHovered, macRadius, tbInk);
                }

                TaskbarApp captured = app;
                _hoverZones.Add((slot, string.IsNullOrWhiteSpace(app.Label) ? "App" : app.Label, app, false));
                cursor += appStride;
            }

            // Draw dragged pinned icon floating cleanly above neighbors
            if (deferredDragApp != null)
            {
                float minX = appsStartX + (needDockScroll ? 18.0f : 0.0f);
                float maxX = Math.Max(minX, appsStartX + (needDockScroll ? 18.0f : 0.0f) + Math.Max(0, totalPinned - 1) * appStride);
                float dragSlotX = Math.Clamp(_dragCurrentLocalX - _dragGrabOffsetX, minX, maxX);
                var floatSlot = new RectangleF(dragSlotX, deferredDragSlot.Y - 4.0f, slotW, 42);
                DrawDockAppSlot(canvas, deferredDragApp, floatSlot, 0.0f, iconBase * 1.12f, false, macRadius, tbInk, forceHoverScale: 0.45f);
            }

            if (needDockScroll)
            {
                var nextBtn = new RectangleF(cursor, cy - 14, 16, 28);
                bool canNext = _dockScrollOffset < maxDockScroll;
                float nHov = canNext ? Animate("tb-dnext", nextBtn.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f) : 0.0f;
                if (nHov > 0.01f)
                {
                    _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(36 * nHov));
                    canvas.DrawRoundRect(ToSkRect(nextBtn), 6, 6, _skFillPaint);
                }
                DrawChevron(canvas, nextBtn.X + 8, cy, 5.0f, dirX: 1, dirY: 0,
                    canNext ? tbInk : new SKColor(tbInk.Red, tbInk.Green, tbInk.Blue, 65));
                if (canNext) _hitRegions.Add(("tb-dnext", nextBtn, () => { _dockScrollOffset = Math.Min(maxDockScroll, _dockScrollOffset + 1); _paintPending = true; }));
                cursor += 18.0f;
            }
            _dockAreaRect = new RectangleF(appsStartX, 0, Math.Max(40.0f, cursor - appsStartX), logicalH);

            // Inline mini music & focus timer utility chips
            bool showUtil = _state?.Settings?.TaskbarShowUtilitySlot ?? true;
            if (showUtil && _state.Media.HasSession)
            {
                var mediaZone = new RectangleF(cursor, cy - 17, 58, 34);
                float medHover = Animate("tb-media", mediaZone.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
                if (medHover > 0.01f)
                {
                    _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(36 * medHover));
                    canvas.DrawRoundRect(ToSkRect(mediaZone), 9, 9, _skFillPaint);
                }
                var artRect = new SKRect(cursor + 3, cy - 14, cursor + 31, cy + 14);
                SKImage skArt = GetAlbumSkImage(_state.Media.AlbumArt);
                if (skArt != null)
                {
                    canvas.Save();
                    _artRoundRect.SetRect(artRect, 7, 7);
                    canvas.ClipRoundRect(_artRoundRect, SKClipOperation.Intersect, true);
                    canvas.DrawImage(skArt, artRect, HighSampling, _skImgPaint);
                    canvas.Restore();
                }
                else
                {
                    _skFillPaint.Color = ToSk(_state.Media.DominantColor);
                    canvas.DrawRoundRect(artRect, 7, 7, _skFillPaint);
                }
                DrawPlayPauseGlyph(canvas, cursor + 45, cy, priInk, _state.Media.IsPlaying);
                string songLabel = string.IsNullOrWhiteSpace(_state.Media.Artist) ? _state.Media.Title : $"{_state.Media.Title} \u2013 {_state.Media.Artist}";
                _hoverZones.Add((mediaZone, string.IsNullOrWhiteSpace(songLabel) ? "Now Playing" : songLabel, null, false));
                _hitRegions.Add(("tb-media-toggle", mediaZone, () => { WindowsSystemHooks.MediaTogglePlayPause(_state); RenderNow(); }));
                cursor += 62;
            }
            if (showUtil && _state.FocusTimerRunning)
            {
                var focZone = new RectangleF(cursor, cy - 14, 54, 28);
                float focHov = Animate("tb-focus-chip", focZone.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(focHov > 0.01f ? 38 : 20));
                canvas.DrawRoundRect(ToSkRect(focZone), 8, 8, _skFillPaint);
                int rem = Math.Max(0, _state.FocusTimerRemainingSec);
                string remTxt = $"{rem / 60:D2}:{rem % 60:D2}";
                _skFillPaint.Color = ToSk(theme.Accent);
                canvas.DrawCircle(cursor + 9, cy, 2.5f, _skFillPaint);
                _skFillPaint.Color = tbInk;
                DrawTextVerticalCenter(canvas, remTxt, _fontBattPct, _skFillPaint, cursor + 33, cy, SKTextAlign.Center);
                _hoverZones.Add((focZone, $"Focus timer \u00B7 {remTxt}", null, false));
                _hitRegions.Add(("tb-focus-chip", focZone, () =>
                {
                    _state.FocusTimerRunning = !_state.FocusTimerRunning;
                    RenderNow();
                }));
                cursor += 58;
            }

            // Divider
            cursor += 8;
            _skStrokePaint.Color = new SKColor(255, 255, 255, 40);
            _skStrokePaint.StrokeWidth = 1.0f;
            canvas.DrawLine(cursor, cy - 12, cursor, cy + 12, _skStrokePaint);
            cursor += 9;

            // Tray icons (default Windows 16x16 size) + overflow chevron
            for (int i = 0; i < trayCount; ++i)
            {
                TrayEntry entry = inlineTray[i];
                var traySlot = new RectangleF(cursor, cy - 12, 20, 24);
                float tHov = Animate($"tb-tray-{i}", traySlot.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
                if (tHov > 0.01f)
                {
                    _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(34 * tHov));
                    canvas.DrawRoundRect(ToSkRect(traySlot), 6, 6, _skFillPaint);
                }
                SKImage skTray = GetTraySkImage(entry.Icon);
                if (skTray != null)
                {
                    canvas.DrawImage(skTray, new SKRect(cursor + 2, cy - 8, cursor + 18, cy + 8), HighSampling, _skImgPaint);
                }
                if (!string.IsNullOrWhiteSpace(entry.Tooltip))
                    _hoverZones.Add((traySlot, entry.Tooltip, null, false));
                TrayEntry capturedEntry = entry;
                float clickScreenX = Left + traySlot.X + traySlot.Width * 0.5f;
                float clickScreenY = Top + traySlot.Y + traySlot.Height * 0.5f;
                _trayHitZones.Add((traySlot, capturedEntry));
                _hitRegions.Add(($"tb-tray-{i}", traySlot, () =>
                    TrayIcons.InvokeClick(capturedEntry, rightClick: false, (int)clickScreenX, (int)clickScreenY)));
                cursor += 22;
            }

            var chevron = new RectangleF(cursor, cy - 12, 22, 24);
            _chevronScreenX = Left + (int)((chevron.X + chevron.Width * 0.5f) * tbScale);
            float chevHov = Animate("tb-chev", chevron.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            if (chevHov > 0.01f || _trayExpanded)
            {
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(_trayExpanded ? 46 : 34 * chevHov));
                canvas.DrawRoundRect(ToSkRect(chevron), 7, 7, _skFillPaint);
            }
            _hoverZones.Add((chevron, _trayExpanded ? "Hide hidden icons" : "Show hidden icons", null, false));
            DrawChevron(canvas, chevron.X + chevron.Width * 0.5f, cy, 4.6f, dirX: 0, dirY: _trayExpanded ? 1 : -1,
                _trayExpanded ? priInk : ToSk(theme.TextMuted));
            _hitRegions.Add(("tb-overflow", chevron, ToggleTrayOverflow));
            cursor += 24;

            // Status cluster: Network, Volume, Battery
            RefreshNetworkState();
            float clusterW = 24.0f + 24.0f + preBattW;
            var quickCluster = new RectangleF(cursor, cy - 16, clusterW, 32);
            _quickClusterCenterX = Left + (int)((quickCluster.X + quickCluster.Width * 0.5f) * tbScale);
            float qsHover = Animate("tb-qs", quickCluster.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            bool qcOpen = _quickControlCenter != null && !_quickControlCenter.IsDisposed && _quickControlCenter.Visible;
            if (qsHover > 0.01f || qcOpen)
            {
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(qcOpen ? 44 : 36 * qsHover));
                canvas.DrawRoundRect(ToSkRect(quickCluster), 9, 9, _skFillPaint);
            }
            // Register unified full-bar-height hit region so clicking anywhere across Wi-Fi / Speaker / Battery opens Control Center seamlessly
            var quickClusterHit = new RectangleF(cursor, barRect.Y, clusterW, barRect.Height);
            _hitRegions.Add(("tb-qs", quickClusterHit, OpenQuickSettings));

            var wifi = new RectangleF(cursor + 2, cy - 10, 20, 20);
            _hoverZones.Add((new RectangleF(cursor, cy - 16, 24, 32),
                _netWireless ? "Wi-Fi connected · Control Center" : (_netWired ? "Ethernet connected · Control Center" : "Network offline · Control Center"),
                null, false));
            DrawNetworkGlyph(canvas, wifi, priInk);
            cursor += 24;

            var volume = new RectangleF(cursor + 2, cy - 10, 20, 20);
            _hoverZones.Add((new RectangleF(cursor, cy - 16, 24, 32),
                _state.MasterOutputMuted ? "Audio muted · Control Center" : $"Speakers: {Math.Round(_state.MasterVolume)}% · Control Center",
                null, false));
            DrawVolumeGlyph(canvas, volume, priInk, _state.MasterOutputMuted ? 0 : _state.MasterVolume);
            cursor += 24;

            if (_state.Telemetry.HasBattery)
            {
                var battZone = new RectangleF(cursor, cy - 16, preBattW, 32);
                var battIconRect = new RectangleF(cursor + 2, cy - 8, 22, 16);
                DrawBatteryGlyph(canvas, battIconRect, priInk, _state.Telemetry.BatteryPercent, _state.Telemetry.IsCharging);
                if (_state.Settings.ShowBatteryPercentOnTaskbar)
                {
                    _skFillPaint.Color = tbInk;
                    DrawTextVerticalCenter(canvas, $"{_state.Telemetry.BatteryPercent}%", _fontBattPct, _skFillPaint,
                        battIconRect.Right + 3.0f, cy, SKTextAlign.Left);
                }
                _hoverZones.Add((battZone, $"Battery: {_state.Telemetry.BatteryPercent}%", null, true));
            }
            else
            {
                _hoverZones.Add((new RectangleF(cursor, cy - 16, preBattW, 32), "Control Center", null, false));
            }
            cursor += preBattW;

            // Clock & Date block
            cursor += 8;
            var clockZone = new RectangleF(cursor, cy - 18, preClockW, 36);
            _hoverZones.Add((clockZone, nowClock.ToString("dddd, MMMM d, yyyy"), null, false));
            float clkHover = Animate("tb-clock", clockZone.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            if (clkHover > 0.01f)
            {
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(36 * clkHover));
                canvas.DrawRoundRect(ToSkRect(clockZone), 9, 9, _skFillPaint);
            }
            if (string.IsNullOrEmpty(preDateText))
            {
                _skFillPaint.Color = tbInk;
                DrawTextVerticalCenter(canvas, preTimeText, _fontClockTime, _skFillPaint, cursor + preClockW * 0.5f, cy, SKTextAlign.Center);
            }
            else
            {
                _skFillPaint.Color = tbInk;
                DrawTextVerticalCenter(canvas, preTimeText, _fontClockTime, _skFillPaint, cursor + preClockW * 0.5f, cy - 8.0f, SKTextAlign.Center);
                _skFillPaint.Color = tbMuted;
                DrawTextVerticalCenter(canvas, preDateText, _fontClockDate, _skFillPaint, cursor + preClockW * 0.5f, cy + 9.0f, SKTextAlign.Center);
            }
            _hitRegions.Add(("tb-clock", clockZone, OpenNotificationCenter));
            cursor += preClockW;

            cursor += 8;
            _skStrokePaint.Color = new SKColor(255, 255, 255, 40);
            _skStrokePaint.StrokeWidth = 1.0f;
            canvas.DrawLine(cursor, cy - 12, cursor, cy + 12, _skStrokePaint);
            cursor += 9;

            var bell = new RectangleF(cursor, cy - 17, 34, 34);
            _hoverZones.Add((bell, "Notifications & Calendar", null, false));
            float bellHover = Animate("tb-bell", bell.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            if (bellHover > 0.01f)
            {
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(38 * bellHover));
                canvas.DrawRoundRect(ToSkRect(bell), 9, 9, _skFillPaint);
            }
            DrawBellGlyph(canvas, bell.X + 17, cy, priInk);
            if (_state.Notifications.Count > 0)
            {
                _skFillPaint.Color = new SKColor(255, 69, 58, 255);
                canvas.DrawCircle(bell.Right - 7, bell.Y + 6, 3.5f, _skFillPaint);
            }
            _hitRegions.Add(("tb-bell", bell, OpenNotificationCenter));
            cursor += 34;

            // Show Desktop edge strip (click or drag-over reveals desktop)
            var showDesk = new RectangleF(cursor, cy - 16, 14, 32);
            _hoverZones.Add((showDesk, "Show desktop", null, false));
            _dragZones.Add((showDesk, null, true));
            float sdHov = Animate("tb-showdesktop", showDesk.Contains(_mouseX, _mouseY) ? 1.0f : 0.0f);
            if (sdHov > 0.01f)
            {
                _skFillPaint.Color = new SKColor(255, 255, 255, (byte)(34 * sdHov));
                canvas.DrawRoundRect(ToSkRect(showDesk), 5, 5, _skFillPaint);
            }
            _skStrokePaint.Color = new SKColor(255, 255, 255, (byte)(52 + 80 * sdHov));
            _skStrokePaint.StrokeWidth = 1.3f;
            canvas.DrawLine(showDesk.X + 6, cy - 9, showDesk.X + 6, cy + 9, _skStrokePaint);
            _hitRegions.Add(("tb-showdesktop", showDesk, TriggerShowDesktop));

            canvas.Restore(); // end clip inside wavy contour

            // Subtle 1px optical specular rim fading downward (never a harsh white stripe over dark IDEs)
            SKColor outTop = theme.IsLight ? new SKColor(0, 0, 0, 26) : new SKColor(0, 0, 0, 64);
            SKColor outBot = new(0, 0, 0, 10);
            float rimGradTop = barRect.Y - _waveAmp;
            float rimGradBot = barRect.Bottom;
            _skOuterRimPaint.StrokeWidth = 1.4f;
            _skOuterRimPaint.Shader = GetOrCreateOuterRimShader(outTop, outBot, rimGradTop, rimGradBot);
            canvas.DrawPath(skPath, _skOuterRimPaint);

            SKColor rimTop = theme.IsLight
                ? new SKColor(255, 255, 255, 96)
                : new SKColor(255, 255, 255, (byte)(usedLiveGlass ? 38 : (theme.Edge.A > 20 ? 36 : 24)));
            SKColor rimBot = theme.IsLight ? new SKColor(255, 255, 255, 18) : new SKColor(255, 255, 255, 13);
            _skRimPaint.StrokeWidth = 1.0f;
            _skRimPaint.Shader = GetOrCreateInnerRimShader(rimTop, rimBot, rimGradTop, rimGradBot);
            canvas.DrawPath(skPath, _skRimPaint);

            canvas.Restore();
            canvas.Flush();
            PresentDockSurface(physW, physH);

            if (wantsHwGlass)
            {
                _backingOffX = Math.Max(0, (int)MathF.Round(barRect.X * tbScale) + 3);
                _backingOffY = Math.Max(0, (int)MathF.Round(barRect.Y * tbScale) + 2);
                int bw = Math.Max(24, (int)MathF.Floor(barRect.Width * tbScale) - 6);
                int bh = Math.Max(16, (int)MathF.Floor(barRect.Height * tbScale) - 5);
                var tightDockRect = new Rectangle(Bounds.Left + _backingOffX, Bounds.Top + _backingOffY, bw, bh);
                uint tintAbgr = theme.IsLight
                    ? DwmGlassBackingForm.PackAbgr(166, 236, 240, 248)
                    : (_state.Settings.Theme == SurfaceTheme.CandyGlass
                        ? DwmGlassBackingForm.PackAbgr(164, 26, 12, 32)
                        : (_state.Settings.Theme == SurfaceTheme.Acrylic
                            ? DwmGlassBackingForm.PackAbgr(206, 14, 17, 24)
                            : DwmGlassBackingForm.PackAbgr(174, 11, 14, 20)));
                long sig = ((long)bw & 0xFFFL)
                         | (((long)bh & 0x3FFL) << 12)
                         | (((long)Math.Round(notchR * tbScale) & 0xFFL) << 22);
                _dwmBacking.SyncBehindRounded(Handle, tightDockRect, notchR * tbScale, tintAbgr, _state.Settings.HideFromScreenshots, sig);
            }
            else
            {
                _dwmBacking.HideBacking();
            }
        }

        private void DrawDockAppSlot(
            SKCanvas canvas, TaskbarApp app, RectangleF slot, float shiftX,
            float iconBase, bool dockHovered, float macRadius, SKColor tbInk, float forceHoverScale = -1.0f)
        {
            float iconCenterX = slot.X + slot.Width * 0.5f;
            float signedDx = iconCenterX - _mouseX;
            float dist = dockHovered ? MathF.Abs(signedDx) : 999.0f;
            float cosT = Math.Clamp(dist / macRadius, 0.0f, 1.0f);
            float proximity = forceHoverScale >= 0.0f ? forceHoverScale : (dockHovered ? 0.5f * (1.0f + MathF.Cos(MathF.PI * cosT)) : 0.0f);
            string pinKey = TaskbarApps.GetCanonicalPinKey(app);
            string animKey = !string.IsNullOrEmpty(pinKey) ? "pin-" + pinKey : "win-" + app.Window.ToInt64();
            float hover = forceHoverScale >= 0.0f ? forceHoverScale : Animate(animKey, proximity);
            float mag = (_state.Settings.TaskbarDockMagnification ? iconBase * 0.24f : 3.2f) * hover;
            float nudge = (_state.Settings.TaskbarDockMagnification && dockHovered && dist > 1.0f && dist < macRadius)
                ? MathF.Sign(signedDx) * MathF.Sin(MathF.PI * cosT) * 3.8f * Math.Clamp(_waveAmp / 6.5f, 0.0f, 1.0f)
                : 0.0f;
            float liftY = 5.0f * hover + (_state.Settings.TaskbarDockMagnification ? mag * 0.15f : 0.0f);
            float drawXBase = slot.X + shiftX + nudge;

            if (hover > 0.03f && _state.Settings.TaskbarDockMagnification)
            {
                _skFillPaint.Color = new SKColor(app.Accent.R, app.Accent.G, app.Accent.B, (byte)(52 * hover));
                canvas.DrawOval(drawXBase + slot.Width * 0.5f, slot.Bottom - 2.5f, iconBase * (0.42f + 0.14f * hover), 2.8f, _skFillPaint);
            }

            SKImage skIcon = AppIcons.ForTaskbarAppSkiaCached(app, NotifyAppsUpdated);
            if (skIcon != null)
            {
                float side = iconBase + mag;
                float ix = drawXBase + (slot.Width - side) * 0.5f;
                float iy = slot.Y + (slot.Height - side) * 0.5f - liftY - 1.0f;
                canvas.DrawImage(skIcon, new SKRect(ix, iy, ix + side, iy + side), HighSampling, _skImgPaint);
            }
            else
            {
                _skFillPaint.Color = new SKColor(app.Accent.R, app.Accent.G, app.Accent.B, 185);
                canvas.DrawCircle(drawXBase + slot.Width * 0.5f, slot.Y + 20.0f - liftY, 9.0f + mag * 0.35f, _skFillPaint);
                _skFillPaint.Color = SKColors.White;
                DrawTextVerticalCenter(canvas, app.Initial, _fontInitial, _skFillPaint, drawXBase + slot.Width * 0.5f, slot.Y + 20.0f - liftY, SKTextAlign.Center);
            }

            if (app.Running)
            {
                float pillW = app.IsActive ? 16.0f : 9.0f;
                SKColor indCol = app.IsActive ? tbInk : new SKColor(tbInk.Red, tbInk.Green, tbInk.Blue, 180);
                if (app.Windows.Count > 1)
                {
                    float dotW = 3.5f, gap = 2.5f, totalW = pillW + gap + dotW;
                    float sx = drawXBase + (slot.Width - totalW) * 0.5f;
                    _skFillPaint.Color = indCol;
                    canvas.DrawRoundRect(new SKRect(sx, slot.Bottom - 2.6f, sx + pillW, slot.Bottom - 0.2f), 1.2f, 1.2f, _skFillPaint);
                    _skFillPaint.Color = new SKColor(tbInk.Red, tbInk.Green, tbInk.Blue, 145);
                    canvas.DrawRoundRect(new SKRect(sx + pillW + gap, slot.Bottom - 2.6f, sx + pillW + gap + dotW, slot.Bottom - 0.2f), 1.2f, 1.2f, _skFillPaint);
                }
                else
                {
                    float sx = drawXBase + (slot.Width - pillW) * 0.5f;
                    _skFillPaint.Color = indCol;
                    canvas.DrawRoundRect(new SKRect(sx, slot.Bottom - 2.6f, sx + pillW, slot.Bottom - 0.2f), 1.2f, 1.2f, _skFillPaint);
                }
            }

            if (app.UnreadCount > 0)
            {
                string badge = app.UnreadCount > 9 ? "9+" : app.UnreadCount.ToString();
                var bRect = new SKRect(slot.Right + shiftX - 15, slot.Top + 1, slot.Right + shiftX, slot.Top + 16);
                _skFillPaint.Color = new SKColor(255, 69, 58, 255);
                canvas.DrawRoundRect(bRect, 7.5f, 7.5f, _skFillPaint);
                _skFillPaint.Color = SKColors.White;
                DrawTextVerticalCenter(canvas, badge, _fontBadge, _skFillPaint, bRect.MidX, bRect.MidY, SKTextAlign.Center);
            }
        }

        private SKShader GetOrCreateInnerRimShader(SKColor topCol, SKColor botCol, float topY, float botY)
        {
            if (_cachedRimShader != null && _cachedRimTopCol == topCol && _cachedRimBotCol == botCol &&
                MathF.Abs(_cachedRimTopY - topY) < 0.1f && MathF.Abs(_cachedRimBotY - botY) < 0.1f)
                return _cachedRimShader;
            _skRimPaint.Shader = null;
            _cachedRimShader?.Dispose();
            _cachedRimShader = SKShader.CreateLinearGradient(new SKPoint(0, topY), new SKPoint(0, botY), new[] { topCol, botCol }, SKShaderTileMode.Clamp);
            _cachedRimTopCol = topCol; _cachedRimBotCol = botCol; _cachedRimTopY = topY; _cachedRimBotY = botY;
            return _cachedRimShader;
        }

        private SKShader GetOrCreateOuterRimShader(SKColor topCol, SKColor botCol, float topY, float botY)
        {
            if (_cachedOuterRimShader != null && _cachedOuterTopCol == topCol && _cachedOuterBotCol == botCol &&
                MathF.Abs(_cachedOuterTopY - topY) < 0.1f && MathF.Abs(_cachedOuterBotY - botY) < 0.1f)
                return _cachedOuterRimShader;
            _skOuterRimPaint.Shader = null;
            _cachedOuterRimShader?.Dispose();
            _cachedOuterRimShader = SKShader.CreateLinearGradient(new SKPoint(0, topY), new SKPoint(0, botY), new[] { topCol, botCol }, SKShaderTileMode.Clamp);
            _cachedOuterTopCol = topCol; _cachedOuterBotCol = botCol; _cachedOuterTopY = topY; _cachedOuterBotY = botY;
            return _cachedOuterRimShader;
        }

        private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);
        private static SKRect ToSkRect(RectangleF r) => new(r.Left, r.Top, r.Right, r.Bottom);

        private static void DrawTextVerticalCenter(SKCanvas c, string text, SKFont font, SKPaint paint, float x, float midY, SKTextAlign align)
        {
            if (string.IsNullOrEmpty(text)) return;
            var fm = font.Metrics;
            float baseY = midY - (fm.Ascent + fm.Descent) * 0.5f;
            c.DrawText(text, x, baseY, align, font, paint);
        }

        private void DrawStartGridGlyph(SKCanvas c, float cx, float cy, SKColor col)
        {
            _skStrokePaint.Color = col;
            _skStrokePaint.StrokeWidth = 1.6f;
            float g = 1.6f, b = 6.2f;
            c.DrawRoundRect(new SKRect(cx - g - b, cy - g - b, cx - g, cy - g), 1.6f, 1.6f, _skStrokePaint);
            c.DrawRoundRect(new SKRect(cx + g, cy - g - b, cx + g + b, cy - g), 1.6f, 1.6f, _skStrokePaint);
            c.DrawRoundRect(new SKRect(cx - g - b, cy + g, cx - g, cy + g + b), 1.6f, 1.6f, _skStrokePaint);
            c.DrawRoundRect(new SKRect(cx + g, cy + g, cx + g + b, cy + g + b), 1.6f, 1.6f, _skStrokePaint);
        }

        private void DrawChevron(SKCanvas c, float cx, float cy, float r, int dirX, int dirY, SKColor col)
        {
            _skStrokePaint.Color = col;
            _skStrokePaint.StrokeWidth = 1.8f;
            if (dirX != 0)
            {
                float tip = cx + dirX * r * 0.45f;
                float tail = cx - dirX * r * 0.35f;
                c.DrawLine(tail, cy - r * 0.85f, tip, cy, _skStrokePaint);
                c.DrawLine(tip, cy, tail, cy + r * 0.85f, _skStrokePaint);
            }
            else
            {
                float tip = cy + dirY * r * 0.45f;
                float tail = cy - dirY * r * 0.35f;
                c.DrawLine(cx - r * 0.85f, tail, cx, tip, _skStrokePaint);
                c.DrawLine(cx, tip, cx + r * 0.85f, tail, _skStrokePaint);
            }
        }

        private void DrawPlayPauseGlyph(SKCanvas c, float cx, float cy, SKColor col, bool playing)
        {
            _skFillPaint.Color = col;
            if (playing)
            {
                c.DrawRoundRect(new SKRect(cx - 4.2f, cy - 5.2f, cx - 1.4f, cy + 5.2f), 1.0f, 1.0f, _skFillPaint);
                c.DrawRoundRect(new SKRect(cx + 1.4f, cy - 5.2f, cx + 4.2f, cy + 5.2f), 1.0f, 1.0f, _skFillPaint);
            }
            else
            {
                _dockPathBuilder.Reset();
                _dockPathBuilder.MoveTo(cx - 3.6f, cy - 5.4f);
                _dockPathBuilder.LineTo(cx + 5.2f, cy);
                _dockPathBuilder.LineTo(cx - 3.6f, cy + 5.4f);
                _dockPathBuilder.Close();
                using SKPath tri = _dockPathBuilder.Detach();
                c.DrawPath(tri, _skFillPaint);
            }
        }

        private void DrawNetworkGlyph(SKCanvas c, RectangleF r, SKColor col)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            _skStrokePaint.StrokeCap = SKStrokeCap.Round;
            _skStrokePaint.StrokeWidth = 1.45f;

            if (!_netWireless && _netWired)
            {
                _skStrokePaint.Color = col;
                c.DrawRoundRect(new SKRect(cx - 6.5f, cy - 4.5f, cx + 6.5f, cy + 4.0f), 2.0f, 2.0f, _skStrokePaint);
                c.DrawLine(cx - 3.0f, cy + 4.0f, cx - 3.0f, cy + 6.5f, _skStrokePaint);
                c.DrawLine(cx + 3.0f, cy + 4.0f, cx + 3.0f, cy + 6.5f, _skStrokePaint);
                c.DrawLine(cx - 5.5f, cy + 6.5f, cx + 5.5f, cy + 6.5f, _skStrokePaint);
                return;
            }

            // Crisp 3-arc concentric Wi-Fi waves sharing one exact origin dot
            float oy = cy + 4.8f;
            bool connected = _netWireless;
            _skStrokePaint.Color = connected ? col : new SKColor(col.Red, col.Green, col.Blue, 130);
            c.DrawArc(new SKRect(cx - 9.6f, oy - 9.6f, cx + 9.6f, oy + 9.6f), 226, 88, false, _skStrokePaint);
            c.DrawArc(new SKRect(cx - 6.6f, oy - 6.6f, cx + 6.6f, oy + 6.6f), 225, 90, false, _skStrokePaint);
            c.DrawArc(new SKRect(cx - 3.6f, oy - 3.6f, cx + 3.6f, oy + 3.6f), 224, 92, false, _skStrokePaint);

            _skFillPaint.Color = _skStrokePaint.Color;
            c.DrawCircle(cx, oy, 1.35f, _skFillPaint);

            if (!connected)
            {
                _skStrokePaint.Color = new SKColor(255, 110, 102, 235);
                _skStrokePaint.StrokeWidth = 1.55f;
                c.DrawLine(cx - 6.2f, cy - 5.2f, cx + 6.2f, cy + 5.4f, _skStrokePaint);
            }
        }

        private void DrawVolumeGlyph(SKCanvas c, RectangleF r, SKColor col, float volumePercent)
        {
            float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f;
            _skStrokePaint.Color = col;
            _skStrokePaint.StrokeWidth = 1.45f;
            _dockPathBuilder.Reset();
            _dockPathBuilder.MoveTo(cx - 6.2f, cy - 2.4f);
            _dockPathBuilder.LineTo(cx - 3.2f, cy - 2.4f);
            _dockPathBuilder.LineTo(cx + 0.4f, cy - 5.5f);
            _dockPathBuilder.LineTo(cx + 0.4f, cy + 5.5f);
            _dockPathBuilder.LineTo(cx - 3.2f, cy + 2.4f);
            _dockPathBuilder.LineTo(cx - 6.2f, cy + 2.4f);
            _dockPathBuilder.Close();
            using (SKPath spk = _dockPathBuilder.Detach()) c.DrawPath(spk, _skStrokePaint);

            if (volumePercent <= 0.5f)
            {
                c.DrawLine(cx + 3.0f, cy - 2.4f, cx + 6.8f, cy + 2.4f, _skStrokePaint);
                c.DrawLine(cx + 6.8f, cy - 2.4f, cx + 3.0f, cy + 2.4f, _skStrokePaint);
            }
            else
            {
                c.DrawArc(new SKRect(cx - 0.5f, cy - 3.6f, cx + 4.5f, cy + 3.6f), -50, 100, false, _skStrokePaint);
                if (volumePercent > 55.0f)
                    c.DrawArc(new SKRect(cx - 1.0f, cy - 6.0f, cx + 7.4f, cy + 6.0f), -50, 100, false, _skStrokePaint);
            }
        }

        private void DrawBatteryGlyph(SKCanvas c, RectangleF r, SKColor col, int percent, bool charging)
        {
            var body = new SKRect(r.X, r.Y + 2.0f, r.Right - 2.5f, r.Bottom - 2.0f);
            _skStrokePaint.Color = new SKColor(col.Red, col.Green, col.Blue, 215);
            _skStrokePaint.StrokeWidth = 1.25f;
            c.DrawRoundRect(body, 2.8f, 2.8f, _skStrokePaint);

            _skFillPaint.Color = new SKColor(col.Red, col.Green, col.Blue, 200);
            float nubTop = body.Top + body.Height * 0.28f;
            c.DrawRoundRect(new SKRect(body.Right + 0.8f, nubTop, body.Right + 2.7f, nubTop + body.Height * 0.44f), 0.9f, 0.9f, _skFillPaint);

            float pct01 = Math.Clamp(percent, 0, 100) / 100.0f;
            float innerW = Math.Max(0, (body.Width - 3.6f) * pct01);
            if (innerW > 1.0f)
            {
                _skFillPaint.Color = percent <= 15
                    ? new SKColor(255, 92, 88, 245)
                    : new SKColor(col.Red, col.Green, col.Blue, charging ? (byte)220 : (byte)235);
                c.DrawRoundRect(new SKRect(body.Left + 1.8f, body.Top + 1.8f, body.Left + 1.8f + innerW, body.Bottom - 1.8f), 1.2f, 1.2f, _skFillPaint);
            }
            if (charging)
            {
                float bx = body.MidX, by = body.MidY;
                bool darkFill = col.Red + col.Green + col.Blue > 380;
                _skFillPaint.Color = darkFill ? new SKColor(14, 16, 22, 245) : new SKColor(255, 255, 255, 245);
                _dockPathBuilder.Reset();
                _dockPathBuilder.MoveTo(bx + 1.0f, by - 3.8f);
                _dockPathBuilder.LineTo(bx - 2.3f, by + 0.4f);
                _dockPathBuilder.LineTo(bx + 0.1f, by + 0.4f);
                _dockPathBuilder.LineTo(bx - 1.0f, by + 3.8f);
                _dockPathBuilder.LineTo(bx + 2.3f, by - 0.4f);
                _dockPathBuilder.LineTo(bx - 0.1f, by - 0.4f);
                _dockPathBuilder.Close();
                using SKPath bolt = _dockPathBuilder.Detach();
                c.DrawPath(bolt, _skFillPaint);
            }
        }

        private void DrawBellGlyph(SKCanvas c, float cx, float cy, SKColor col)
        {
            _skStrokePaint.Color = col;
            _skStrokePaint.StrokeWidth = 1.55f;
            _dockPathBuilder.Reset();
            _dockPathBuilder.MoveTo(cx - 5.2f, cy + 3.0f);
            _dockPathBuilder.LineTo(cx - 4.2f, cy - 2.0f);
            _dockPathBuilder.CubicTo(cx - 4.2f, cy - 6.2f, cx + 4.2f, cy - 6.2f, cx + 4.2f, cy - 2.0f);
            _dockPathBuilder.LineTo(cx + 5.2f, cy + 3.0f);
            _dockPathBuilder.Close();
            using (SKPath bell = _dockPathBuilder.Detach()) c.DrawPath(bell, _skStrokePaint);
            c.DrawLine(cx - 6.2f, cy + 3.0f, cx + 6.2f, cy + 3.0f, _skStrokePaint);
            c.DrawArc(new SKRect(cx - 2.0f, cy + 3.0f, cx + 2.0f, cy + 6.5f), 0, 180, false, _skStrokePaint);
        }

        internal void ToggleStartMenuFromHotkey() => OpenStartMenu();

        internal void ToggleSearchFromHotkey() => OpenSearchWindow();

        private void EnsureStartMenuCreated()
        {
            if (_startMenuForm == null || _startMenuForm.IsDisposed)
            {
                _startMenuForm = new StartMenuForm(_state, OpenTaskbarSettingsPanel, () =>
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (!IsDisposed) { RenderNow(); ReconcileVisibilityState(fromEvent: true); }
                        }));
                    }
                });
            }
        }

        private void OpenSearchWindow()
        {
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible && _startMenuForm.IsSearchMode)
            {
                _startMenuForm.HideMenu();
                RenderNow();
                return;
            }
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && Environment.TickCount64 - _startMenuForm.LastHiddenMs < 200)
                return;

            _hoverDwellTimer?.Stop();
            _hoverPopup?.HidePopup();
            _quickControlCenter?.HidePopup();
            _trayOverflowPopup?.HidePopup();
            try
            {
                EnsureStartMenuCreated();
                Rectangle mon = TargetMonitor().Bounds;
                _startMenuForm.ShowSearch(mon);
                RenderNow();
            }
            catch { }
        }

        private void OpenStartMenu()
        {
            if (_state?.Settings?.UseMeniqStartMenu == false)
            {
                _keyWakeUntilMs = Environment.TickCount64 + 1200;
                try
                {
                    Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                    Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero);
                }
                catch { }
                return;
            }

            if (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible && !_startMenuForm.IsSearchMode)
            {
                _startMenuForm.HideMenu();
                RenderNow();
                return;
            }
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && Environment.TickCount64 - _startMenuForm.LastHiddenMs < 200)
                return;

            if (_hideSlide01 > 0.001f)
            {
                _edgeRevealed = true;
                _hideSlideTarget = 0.0f;
                _hideSlide01 = 0.0f;
                _hideSlideSpring.Snap(0.0f);
            }
            _hoverDwellTimer?.Stop();
            _hoverPopup?.HidePopup();
            _quickControlCenter?.HidePopup();
            _trayOverflowPopup?.HidePopup();

            try
            {
                EnsureStartMenuCreated();
                Rectangle mon = TargetMonitor().Bounds;
                var (shownY, _, _) = ComputeDockY(mon, _surfH > 8 ? _surfH : Height, 0.0f);
                _startMenuForm.ShowStart(mon, shownY);
                RenderNow();
            }
            catch { }
        }

        private void ToggleTrayOverflow()
        {
            if (_trayExpanded && _trayOverflowPopup != null && _trayOverflowPopup.Visible)
            {
                _trayOverflowPopup.HidePopup();
                return;
            }
            if (_trayOverflowPopup != null && Environment.TickCount64 - _trayOverflowPopup.LastHiddenMs < 240)
                return;

            // Snap taskbar cleanly to full shownY before opening ^ popup so chevron anchor & dock never sit halfway
            if (_hideSlide01 > 0.001f)
            {
                _edgeRevealed = true;
                _hideSlideTarget = 0.0f;
                _hideSlide01 = 0.0f;
                _hideSlideSpring.Snap(0.0f);
            }
            _hoverDwellTimer?.Stop();
            _hoverPopup?.HidePopup();
            _quickControlCenter?.HidePopup();
            _startMenuForm?.HideMenu();
            _trayExpanded = true;
            RenderNow();
            try
            {
                if (_trayOverflowPopup == null || _trayOverflowPopup.IsDisposed)
                {
                    _trayOverflowPopup = new TrayOverflowPopupForm(_state, () =>
                    {
                        if (_trayExpanded)
                        {
                            _trayExpanded = false;
                            if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(RenderNow));
                        }
                        ReconcileVisibilityState(fromEvent: true);
                    });
                }
                Rectangle monitor = TargetMonitor().Bounds;
                int anchorX = _chevronScreenX > 0 ? _chevronScreenX : (Left + Width - 180);
                var (shownY, _, _) = ComputeDockY(monitor, _surfH > 8 ? _surfH : Height, 0.0f);
                _trayOverflowPopup.ShowAt(anchorX, shownY, monitor);
            }
            catch { }
        }

        private void OpenQuickSettings()
        {
            _pendingHoverKey = "";
            _hoverDwellTimer?.Stop();
            _hoverHideGraceTimer?.Stop();
            _hoverPopup?.HidePopup();

            if (_quickControlCenter != null && !_quickControlCenter.IsDisposed && _quickControlCenter.Visible)
            {
                _quickControlCenter.HidePopup();
                RenderNow();
                return;
            }
            if (_quickControlCenter != null && Environment.TickCount64 - _quickControlCenter.LastHiddenMs < 240)
                return;

            if (_hideSlide01 > 0.001f)
            {
                _edgeRevealed = true;
                _hideSlideTarget = 0.0f;
                _hideSlide01 = 0.0f;
                _hideSlideSpring.Snap(0.0f);
            }
            _hoverDwellTimer?.Stop();
            _hoverPopup?.HidePopup();
            _trayOverflowPopup?.HidePopup();
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible)
                _startMenuForm.HideMenu();

            try
            {
                if (_quickControlCenter == null || _quickControlCenter.IsDisposed)
                {
                    _quickControlCenter = new QuickControlCenterForm(_state, () =>
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(() =>
                            {
                                if (!IsDisposed) { RenderNow(); ReconcileVisibilityState(fromEvent: true); }
                            }));
                        }
                    }, OpenTaskbarSettingsPanel);
                }
                Rectangle mon = TargetMonitor().Bounds;
                var (shownY, _, _) = ComputeDockY(mon, _surfH > 8 ? _surfH : Height, 0.0f);
                int centerX = _quickClusterCenterX > 0 ? _quickClusterCenterX : (Left + Width - 130);
                _quickControlCenter.ShowAt(centerX, shownY, mon);
                RenderNow();
            }
            catch
            {
                try
                {
                    Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                    Win32Layered.keybd_event(0x41, 0, 0, UIntPtr.Zero);
                    Win32Layered.keybd_event(0x41, 0, 2, UIntPtr.Zero);
                    Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero);
                }
                catch { }
            }
        }

        private static void OpenNotificationCenter()
        {
            try
            {
                Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                Win32Layered.keybd_event(0x4E, 0, 0, UIntPtr.Zero);
                Win32Layered.keybd_event(0x4E, 0, 2, UIntPtr.Zero);
                Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero);
            }
            catch { }
        }

        private static void RefreshNetworkState()
        {
            long now = Environment.TickCount64;
            if (now - _netCheckMs < 5000) return;
            if (Interlocked.CompareExchange(ref _netRefreshInFlight, 1, 0) != 0) return;
            _netCheckMs = now;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    bool wired = false;
                    bool wireless = false;
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) wireless = true;
                        else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                                 ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) wired = true;
                    }
                    _netWired = wired;
                    _netWireless = wireless;
                }
                catch { }
                finally { Volatile.Write(ref _netRefreshInFlight, 0); }
            });
        }

        private void FormatClockStrings(DateTime now, out string timeText, out string dateText)
        {
            timeText = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm tt");
            string mode = (_state.Settings.TaskbarDateFormat ?? "short").Trim().ToLowerInvariant();
            dateText = mode switch
            {
                "compact" => now.ToString("d MMM"),
                "hidden" => "",
                _ => now.ToShortDateString()
            };
        }

        private float MeasureClockBoxWidth(string timeText, string dateText)
        {
            float tW = _fontClockTime.MeasureText(timeText ?? "12:00 PM");
            float dW = string.IsNullOrEmpty(dateText) ? 0.0f : _fontClockDate.MeasureText(dateText);
            return Math.Clamp(MathF.Ceiling(MathF.Max(tW, dW)) + 18.0f, 64.0f, 158.0f);
        }

        private float MeasureBatterySlotWidth()
        {
            if (!_state.Telemetry.HasBattery || !_state.Settings.ShowBatteryPercentOnTaskbar)
                return 26.0f;
            float tw = _fontBattPct.MeasureText($"{_state.Telemetry.BatteryPercent}%");
            return 30.0f + MathF.Ceiling(tw);
        }

        private void DismissAllTaskbarPopups()
        {
            _hoverDwellTimer?.Stop();
            _hoverHideGraceTimer?.Stop();
            _hoverPopup?.HidePopup();
            _glassContextMenu?.DismissMenu();
            _trayOverflowPopup?.HidePopup();
            _quickControlCenter?.HidePopup();
            if (_startMenuForm != null && !_startMenuForm.IsDisposed && _startMenuForm.Visible)
                _startMenuForm.HideMenu();
            _lastHoverKey = "";
            _pendingHoverKey = "";
        }

        private void EnsureHoverPopupCreated()
        {
            if (_hoverPopup != null && !_hoverPopup.IsDisposed) return;
            _hoverPopup = new TaskbarHoverPopupForm(_state);
            _hoverPopup.MouseEnteredPopup += () => _hoverHideGraceTimer?.Stop();
            _hoverPopup.MouseLeftPopup += () => ScheduleHideHoverPopup();
            _hoverPopup.CardActivated += TriggerPostClickHideLatch;
            _hoverPopup.WindowClosedFromPopup += () =>
            {
                _lastAppsRefreshMs = 0;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                ReconcileVisibilityState(fromEvent: true);
            };
            _hoverPopup.AllCardsDismissed += () =>
            {
                _lastHoverKey = "";
                _pendingHoverKey = "";
                _lastAppsRefreshMs = 0;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                ReconcileVisibilityState(fromEvent: true);
            };
        }

        private void UpdateHoverPopup(float mx, float my)
        {
            if (_draggingPinActive || AnyNonHoverPopupOpen())
                return;

            foreach (var z in _hoverZones)
            {
                if (!z.Rect.Contains(mx, my)) continue;
                string key = z.IsBattery
                    ? "battery"
                    : (z.App != null
                        ? $"app:{z.App.Label}:{z.App.AppUserModelId}:{z.App.Window}:{z.App.Windows.Count}"
                        : $"lbl:{z.Label}");
                if (key == _lastHoverKey && _hoverPopup != null && _hoverPopup.Visible)
                {
                    _hoverHideGraceTimer?.Stop();
                    return;
                }
                if (key == _pendingHoverKey && _hoverDwellTimer != null && _hoverDwellTimer.Enabled)
                {
                    _hoverHideGraceTimer?.Stop();
                    return;
                }

                _hoverHideGraceTimer?.Stop();
                _pendingHoverKey = key;
                _pendingHoverLabel = z.Label;
                _pendingHoverIsBattery = z.IsBattery;
                _pendingHoverApp = (_state.Settings.TaskbarLiveHoverPreviews && z.App != null && z.App.Running && z.App.Window != IntPtr.Zero) ? z.App : null;
                _pendingHoverX = Left + (int)((z.Rect.X + z.Rect.Width * 0.5f) * _tbScale);
                _pendingHoverTop = Top + (int)(TopWavePad * _tbScale) - 6;

                if (_hoverDwellTimer == null)
                {
                    _hoverDwellTimer = new System.Windows.Forms.Timer { Interval = 200 };
                    _hoverDwellTimer.Tick += (_, _) =>
                    {
                        _hoverDwellTimer.Stop();
                        if (IsDisposed || string.IsNullOrEmpty(_pendingHoverKey) || _draggingPinActive || AnyNonHoverPopupOpen()) return;
                        _lastHoverKey = _pendingHoverKey;
                        _activeHoverScreenX = _pendingHoverX;
                        EnsureHoverPopupCreated();
                        if (_pendingHoverIsBattery)
                            _hoverPopup.ShowBattery(_state, _pendingHoverX, _pendingHoverTop, _tbScale);
                        else
                            _hoverPopup.ShowFor(_pendingHoverLabel, _pendingHoverApp, _pendingHoverX, _pendingHoverTop, _tbScale);
                    };
                }

                bool alreadyShowing = _hoverPopup != null && _hoverPopup.Visible;
                _hoverDwellTimer.Stop();
                _hoverDwellTimer.Interval = alreadyShowing ? 20 : (_pendingHoverApp != null ? 65 : 55);
                _hoverDwellTimer.Start();
                return;
            }
            ScheduleHideHoverPopup();
        }

        private void ScheduleHideHoverPopup()
        {
            _hoverDwellTimer?.Stop();
            _pendingHoverKey = "";
            if (_hoverPopup == null || !_hoverPopup.Visible)
            {
                _lastHoverKey = "";
                return;
            }

            if (_hoverHideGraceTimer == null)
            {
                _hoverHideGraceTimer = new System.Windows.Forms.Timer { Interval = 180 };
                _hoverHideGraceTimer.Tick += (_, _) =>
                {
                    if (IsDisposed || _hoverPopup == null || !_hoverPopup.Visible)
                    {
                        _hoverHideGraceTimer.Stop();
                        _lastHoverKey = "";
                        return;
                    }

                    Point pt = Cursor.Position;
                    Rectangle bridge = Rectangle.FromLTRB(
                        Math.Min(_hoverPopup.Left, _activeHoverScreenX - 30) - 10,
                        _hoverPopup.Top - 4,
                        Math.Max(_hoverPopup.Right, _activeHoverScreenX + 30) + 10,
                        Bottom + 4);

                    if (_hoverPopup.Bounds.Contains(pt) ||
                        (Bounds.Contains(pt) && !string.IsNullOrEmpty(_pendingHoverKey)) ||
                        (bridge.Contains(pt) && _hoverPopup.ContainsBridgeZone(pt, Top)))
                    {
                        return;
                    }

                    _hoverHideGraceTimer.Stop();
                    _lastHoverKey = "";
                    _hoverPopup.HidePopup();
                };
            }
            _hoverHideGraceTimer.Stop();
            _hoverHideGraceTimer.Start();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float sc = Math.Max(0.5f, _tbScale);
            float lx = e.X / sc;
            float ly = e.Y / sc;
            if (_dockTotalApps > _dockMaxVisibleApps && _dockAreaRect.Contains(lx, ly))
            {
                int maxScroll = Math.Max(0, _dockTotalApps - _dockMaxVisibleApps);
                int deltaSteps = e.Delta > 0 ? -1 : 1;
                int next = Math.Clamp(_dockScrollOffset + deltaSteps, 0, maxScroll);
                if (next != _dockScrollOffset)
                {
                    _dockScrollOffset = next;
                    _paintPending = true;
                    WakeTaskbarAnimation();
                    RenderNow();
                }
            }
        }

        private void TriggerShowDesktop()
        {
            try
            {
                OpenPixel.Services.LocalNetworkServers.ShowDesktopLive();
            }
            catch { }
            BeginInvoke(new Action(async () =>
            {
                await System.Threading.Tasks.Task.Delay(120).ConfigureAwait(true);
                if (!IsDisposed) ReconcileVisibilityState(fromEvent: true);
            }));
        }

        protected override void OnDragOver(DragEventArgs drgevent)
        {
            base.OnDragOver(drgevent);
            drgevent.Effect = DragDropEffects.Move;
            Point client = PointToClient(new Point(drgevent.X, drgevent.Y));
            float sc = Math.Max(0.5f, _tbScale);
            float lx = client.X / sc, ly = client.Y / sc;
            foreach (var z in _dragZones)
            {
                if (!z.Rect.Contains(lx, ly)) continue;
                if (z.IsShowDesktop)
                {
                    if (!_dragHoverShowDesktop)
                    {
                        _dragHoverShowDesktop = true;
                        _dragHoverApp = null;
                        _dragHoverTimer.Stop();
                        _dragHoverTimer.Start();
                    }
                    return;
                }
                if (z.App != null && !ReferenceEquals(_dragHoverApp, z.App))
                {
                    _dragHoverApp = z.App;
                    _dragHoverShowDesktop = false;
                    _dragHoverTimer.Stop();
                    _dragHoverTimer.Start();
                }
                return;
            }
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnDragDrop(DragEventArgs drgevent)
        {
            base.OnDragDrop(drgevent);
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_draggingPinActive && e.X == _lastMovePxX && e.Y == _lastMovePxY)
                return;
            _lastMovePxX = e.X;
            _lastMovePxY = e.Y;
            float sc = Math.Max(0.5f, _tbScale);
            _mouseX = e.X / sc;
            _mouseY = e.Y / sc;

            if (_dragPinApp != null && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                _dragCurrentLocalX = _mouseX;
                if (!_draggingPinActive && MathF.Abs(_mouseX - _dragDownLocalX) >= 6.0f)
                {
                    _draggingPinActive = true;
                    _hoverDwellTimer?.Stop();
                    _hoverPopup?.HidePopup();
                }
                if (_draggingPinActive && _pinSlots.Count > 0)
                {
                    int target = _dragTargetPinnedIdx;
                    float bestDist = float.MaxValue;
                    for (int i = 0; i < _pinSlots.Count; ++i)
                    {
                        float center = _pinSlots[i].Slot.X + _pinSlots[i].Slot.Width * 0.5f;
                        float d = MathF.Abs(_mouseX - center);
                        if (d < bestDist) { bestDist = d; target = _pinSlots[i].PinnedIdx; }
                    }
                    _dragTargetPinnedIdx = target;
                }
                _paintPending = true;
                WakeTaskbarAnimation();
                RenderNow();
                return;
            }

            _paintPending = true;
            WakeTaskbarAnimation();
            UpdateHoverPopup(_mouseX, _mouseY);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_draggingPinActive)
            {
                _lastMovePxX = int.MinValue;
                _lastMovePxY = int.MinValue;
                _mouseX = -1000.0f;
                _mouseY = -1000.0f;
                _waveTargetAmp = 0.0f;
                _paintPending = true;
                WakeTaskbarAnimation();
                ScheduleHideHoverPopup();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_hoverPopup != null && _hoverPopup.Visible) _hoverPopup.HidePopup();
            float sc = Math.Max(0.5f, _tbScale);
            float lx = e.X / sc;
            float ly = e.Y / sc;

            if (e.Button == MouseButtons.Right)
            {
                for (int i = 0; i < _trayHitZones.Count; ++i)
                {
                    if (_trayHitZones[i].Rect.Contains(lx, ly))
                    {
                        Point spt = PointToScreen(e.Location);
                        TrayEntry te = _trayHitZones[i].Entry;
                        uint tpid = 0;
                        if (te?.Hwnd != IntPtr.Zero) Win32Layered.GetWindowThreadProcessId(te.Hwnd, out tpid);
                        _inlineTrayMenuPid = tpid;
                        _inlineTrayMenuUntilMs = Environment.TickCount64 + 1800;
                        TrayIcons.InvokeClick(te, rightClick: true, spt.X, spt.Y);
                        return;
                    }
                }
                ShowGlassContextMenuAt(lx, ly);
                return;
            }

            if (e.Button == MouseButtons.Middle)
            {
                foreach (var z in _hoverZones)
                {
                    if (z.App != null && z.Rect.Contains(lx, ly))
                    {
                        TaskbarApps.LaunchApp(z.App);
                        return;
                    }
                }
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                foreach (var z in _hoverZones)
                {
                    if (z.App != null && z.Rect.Contains(lx, ly))
                    {
                        _dragPinApp = z.App;
                        _dragCandidatePinnedIdx = z.App.PinnedIndex;
                        _dragTargetPinnedIdx = z.App.PinnedIndex;
                        _dragDownLocalX = lx;
                        _dragCurrentLocalX = lx;
                        _dragGrabOffsetX = lx - z.Rect.X;
                        _draggingPinActive = false;
                        if (z.App.PinnedIndex < 0)
                        {
                            // Unpinned dock app cannot reorder -> activate immediately or track normal click on Up
                        }
                        return;
                    }
                }

                for (int i = _hitRegions.Count - 1; i >= 0; --i)
                {
                    if (_hitRegions[i].Rect.Contains(lx, ly))
                    {
                        try { _hitRegions[i].OnClick?.Invoke(); } catch { }
                        break;
                    }
                }
                RenderNow();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _dragPinApp != null)
            {
                TaskbarApp app = _dragPinApp;
                bool wasDragging = _draggingPinActive;
                int fromIdx = _dragCandidatePinnedIdx;
                int toIdx = _dragTargetPinnedIdx;
                _dragPinApp = null;
                _draggingPinActive = false;
                _dragCandidatePinnedIdx = -1;
                _dragTargetPinnedIdx = -1;

                if (wasDragging && fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
                {
                    TaskbarApps.ReorderPinned(_state, fromIdx, toIdx);
                    for (int k = 0; k < 64; ++k) _animValues[$"dshift-{k}"] = 0.0f;
                    _lastAppsRefreshMs = 0;
                    TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                }
                else if (!wasDragging)
                {
                    bool shift = (Control.ModifierKeys & Keys.Shift) != 0;
                    _hoverDwellTimer?.Stop();
                    _hoverPopup?.HidePopup();
                    _lastHoverKey = "";
                    _pendingHoverKey = "";
                    TaskbarApps.Activate(app, forceNewInstance: shift);
                    TriggerPostClickHideLatch();
                    _lastAppsRefreshMs = 0;
                    TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                }
                RenderNow();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_dragPinApp != null)
            {
                _dragPinApp = null;
                _draggingPinActive = false;
                _dragCandidatePinnedIdx = -1;
                _dragTargetPinnedIdx = -1;
                RenderNow();
            }
        }

        private void ShowGlassContextMenuAt(float lx, float ly)
        {
            _hoverDwellTimer?.Stop();
            _hoverHideGraceTimer?.Stop();
            _hoverPopup?.HidePopup();
            _trayOverflowPopup?.HidePopup();
            _lastHoverKey = "";
            _pendingHoverKey = "";
            TaskbarApp hitApp = null;
            float anchorLocalX = lx;
            foreach (var z in _hoverZones)
            {
                if (z.App != null && z.Rect.Contains(lx, ly))
                {
                    hitApp = z.App;
                    anchorLocalX = z.Rect.X + z.Rect.Width * 0.5f;
                    break;
                }
            }

            var items = new List<TaskbarMenuItemSpec>();
            if (hitApp != null)
            {
                string title = string.IsNullOrWhiteSpace(hitApp.Label) ? "Application" : hitApp.Label;
                items.Add(new TaskbarMenuItemSpec { Label = title, IsHeader = true });
                items.Add(new TaskbarMenuItemSpec { IsSeparator = true });

                TaskbarApp targetApp = hitApp;
                items.Add(new TaskbarMenuItemSpec
                {
                    Label = targetApp.Running ? "Bring to front" : "Open",
                    Icon = "open",
                    OnClick = () => TaskbarApps.Activate(targetApp)
                });

                if (!string.IsNullOrWhiteSpace(targetApp.LaunchPath) ||
                    !string.IsNullOrWhiteSpace(targetApp.AppUserModelId) ||
                    !string.IsNullOrWhiteSpace(targetApp.ExePath))
                {
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = "New window",
                        Icon = "new-window",
                        OnClick = () => TaskbarApps.LaunchApp(targetApp)
                    });
                }

                if (TaskbarApps.CanRunAsAdmin(targetApp))
                {
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = "Run as administrator",
                        Icon = "admin",
                        OnClick = () => TaskbarApps.RunAsAdministrator(targetApp)
                    });
                }

                if (TaskbarApps.CanOpenFileLocation(targetApp))
                {
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = "Open file location",
                        Icon = "folder",
                        OnClick = () => TaskbarApps.OpenFileLocation(targetApp)
                    });
                }

                if (TaskbarApps.CanPinOrUnpin(targetApp))
                {
                    bool isPinned = TaskbarApps.IsPinnedApp(targetApp);
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = isPinned ? "Unpin from taskbar" : "Pin to taskbar",
                        Icon = isPinned ? "unpin" : "pin",
                        OnClick = () =>
                        {
                            if (isPinned) TaskbarApps.UnpinApp(_state, targetApp);
                            else TaskbarApps.PinApp(_state, targetApp);
                            _lastAppsRefreshMs = 0;
                            TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                            RenderNow();
                        }
                    });
                }

                if (targetApp.Running && targetApp.Window != IntPtr.Zero)
                {
                    if (targetApp.Windows.Count > 1)
                    {
                        items.Add(new TaskbarMenuItemSpec { IsSeparator = true });
                        foreach (IntPtr winHwnd in targetApp.Windows)
                        {
                            IntPtr wCopy = winHwnd;
                            var sb = new System.Text.StringBuilder(96);
                            Win32Layered.GetWindowTextW(wCopy, sb, sb.Capacity);
                            string wTitle = sb.ToString();
                            if (string.IsNullOrWhiteSpace(wTitle)) wTitle = title;
                            items.Add(new TaskbarMenuItemSpec
                            {
                                Label = wTitle,
                                Icon = "open",
                                OnClick = () => TaskbarApps.ActivateWindow(wCopy)
                            });
                        }
                    }

                    items.Add(new TaskbarMenuItemSpec { IsSeparator = true });
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = targetApp.Windows.Count > 1 ? $"Close all windows ({targetApp.Windows.Count})" : "Close window",
                        Icon = "close",
                        OnClick = () =>
                        {
                            if (targetApp.Windows.Count > 1)
                            {
                                foreach (IntPtr w in targetApp.Windows)
                                    try { PostMessageW(w, 0x0010, IntPtr.Zero, IntPtr.Zero); } catch { }
                            }
                            else
                            {
                                try { PostMessageW(targetApp.Window, 0x0010, IntPtr.Zero, IntPtr.Zero); } catch { }
                            }
                            _lastAppsRefreshMs = 0;
                            TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                        }
                    });

                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = "End task",
                        Icon = "close",
                        IsDanger = true,
                        OnClick = () =>
                        {
                            try
                            {
                                Win32Layered.GetWindowThreadProcessId(targetApp.Window, out uint pid);
                                if (pid > 0 && pid != (uint)Environment.ProcessId)
                                {
                                    using var p = Process.GetProcessById((int)pid);
                                    p.Kill(entireProcessTree: true);
                                }
                            }
                            catch { }
                            _lastAppsRefreshMs = 0;
                            TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                        }
                    });
                }
            }
            else
            {
                items.Add(new TaskbarMenuItemSpec
                {
                    Label = "Task Manager",
                    Icon = "admin",
                    OnClick = () => { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } }
                });
                items.Add(new TaskbarMenuItemSpec
                {
                    Label = "Taskbar settings",
                    Icon = "settings",
                    OnClick = OpenTaskbarSettingsPanel
                });
                var curAuto = GetEffectiveAutoHideMode();
                void AddAutoMode(string lbl, TaskbarAutoHideMode modeVal)
                {
                    items.Add(new TaskbarMenuItemSpec
                    {
                        Label = lbl,
                        Icon = "check",
                        Checked = curAuto == modeVal,
                        OnClick = () =>
                        {
                            _state.Settings.TaskbarAutoHideMode = modeVal;
                            _state.Settings.TaskbarAutoHideMaximized = modeVal != TaskbarAutoHideMode.AlwaysVisible;
                            _ = System.Threading.Tasks.Task.Run(() => { try { ConfigManager.SaveAtomic(_state); } catch { } });
                            NotifyAutoHideModeChanged();
                            RenderNow();
                        }
                    });
                }
                AddAutoMode("Always visible", TaskbarAutoHideMode.AlwaysVisible);
                AddAutoMode("Smart auto-hide (overlap)", TaskbarAutoHideMode.SmartIntellihide);
                AddAutoMode("Always auto-hide", TaskbarAutoHideMode.AlwaysAutoHide);
                items.Add(new TaskbarMenuItemSpec { IsSeparator = true });
                items.Add(new TaskbarMenuItemSpec
                {
                    Label = "Show desktop",
                    Icon = "desktop",
                    OnClick = TriggerShowDesktop
                });
            }

            if (_glassContextMenu == null || _glassContextMenu.IsDisposed)
                _glassContextMenu = new TaskbarContextMenuForm(_state);

            int screenX = Left + (int)(anchorLocalX * _tbScale);
            int screenTopY = Top + (int)(TopWavePad * _tbScale);
            _glassContextMenu.ShowMenu(items, screenX, screenTopY, _tbScale, onDismissed: () =>
            {
                _edgeLeaveStartMs = Environment.TickCount64;
                if (!IsDisposed) ReconcileVisibilityState(fromEvent: false);
            });
        }

        private void OpenTaskbarSettingsPanel()
        {
            _state.ActiveSettingsCat = SettingsCategory.Taskbar;
            foreach (Form f in Application.OpenForms)
            {
                if (f is SettingsWindow sw && !sw.IsDisposed)
                {
                    if (!sw.Visible) sw.ToggleVisibility();
                    else { sw.Activate(); sw.BringToFront(); sw.RenderNow(); }
                    return;
                }
            }
            if (_taskbarSettingsWnd == null || _taskbarSettingsWnd.IsDisposed)
                _taskbarSettingsWnd = new SettingsWindow(_state, () => AuxiliaryWindows.UpdateBottomTaskbar(_state));
            if (!_taskbarSettingsWnd.Visible) _taskbarSettingsWnd.ToggleVisibility();
            else { _taskbarSettingsWnd.Activate(); _taskbarSettingsWnd.BringToFront(); _taskbarSettingsWnd.RenderNow(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (_tbFgHook != IntPtr.Zero) { try { UnhookWinEvent(_tbFgHook); } catch { } _tbFgHook = IntPtr.Zero; }
                if (_tbMinHook != IntPtr.Zero) { try { UnhookWinEvent(_tbMinHook); } catch { } _tbMinHook = IntPtr.Zero; }
                if (_tbObjHook != IntPtr.Zero) { try { UnhookWinEvent(_tbObjHook); } catch { } _tbObjHook = IntPtr.Zero; }
                if (_tbLocHook != IntPtr.Zero) { try { UnhookWinEvent(_tbLocHook); } catch { } _tbLocHook = IntPtr.Zero; }
                _tbWinEventProc = null;
                _edgeTriggerForm?.Dispose();
                _edgeTriggerForm = null;

                SyncAppBarReservation(false);
                _tbPacer?.Dispose();
                _tbPacer = null;
                _animTimer.Dispose();
                _safetyTimer.Dispose();
                _edgeCheckTimer.Dispose();
                _dragHoverTimer.Dispose();
                _reconcileDebounceTimer.Dispose();
                _hoverDwellTimer?.Dispose();
                _hoverHideGraceTimer?.Dispose();
                _hoverPopup?.Dispose();
                _glassContextMenu?.Dispose();
                _trayOverflowPopup?.Dispose();
                _startMenuForm?.Dispose();
                _quickControlCenter?.Dispose();
                _taskbarSettingsWnd?.Dispose();

                foreach (var img in _traySkCache.Values) img?.Dispose();
                _traySkCache.Clear();
                _cachedAlbumSkImg?.Dispose();
                _cachedAlbumSkImg = null;
                _skRimPaint.Shader = null;
                _skOuterRimPaint.Shader = null;
                _cachedRimShader?.Dispose(); _cachedRimShader = null;
                _cachedOuterRimShader?.Dispose(); _cachedOuterRimShader = null;
                _skFillPaint.Dispose();
                _skStrokePaint.Dispose();
                _skImgPaint.Dispose();
                _skRimPaint.Dispose();
                _skOuterRimPaint.Dispose();
                _fontClockTime.Dispose();
                _fontClockDate.Dispose();
                _fontBadge.Dispose();
                _fontInitial.Dispose();
                _fontBattPct.Dispose();
                _cachedDockSkPath?.Dispose(); _cachedDockSkPath = null;
                _artRoundRect.Dispose();
                _dockPathBuilder.Dispose();
                _backdropCache.Dispose();
                _dwmBacking.Dispose();
                ReleaseDockSurface();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Zero-Overhead 2px Bottom-Edge Trigger Window (Replaces WH_MOUSE_LL)
    // Invisible (alpha=1) layered strip active ONLY when taskbar is hidden over
    // fullscreen / auto-hide; receives native WM_MOUSEMOVE with 0ms cursor lag.
    // ========================================================================
    internal sealed class TaskbarEdgeTriggerForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        private readonly Action _onEdgeHovered;
        private Rectangle _lastRect = Rectangle.Empty;

        public TaskbarEdgeTriggerForm(Action onEdgeHovered)
        {
            _onEdgeHovered = onEdgeHovered;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetLayeredWindowAttributes(Handle, 0, 1, 2 /* LWA_ALPHA */); } catch { }
        }

        public void ShowAtBottomEdge(Rectangle mon)
        {
            if (IsDisposed) return;
            var target = new Rectangle(mon.Left, Math.Max(mon.Top, mon.Bottom - 2), Math.Max(40, mon.Width), 2);
            if (!IsHandleCreated) CreateControl();
            if (_lastRect != target)
            {
                _lastRect = target;
                Bounds = target;
            }
            if (!Visible) Show();
            Win32Layered.SetWindowPos(Handle, new IntPtr(-1), target.Left, target.Top, target.Width, target.Height, 0x0010 | 0x0040);
        }

        public void HideStrip()
        {
            if (IsDisposed) return;
            if (Visible) Hide();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _onEdgeHovered?.Invoke();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _onEdgeHovered?.Invoke();
        }
    }

    // ========================================================================
    // Floating Taskbar Tooltip, Live Multi-Window DWM Preview & Battery Popover
    // (Native non-WS_EX_LAYERED DWM popup: 100% compatible with DwmRegisterThumbnail,
    //  zero UpdateLayeredWindow contention, native Win11 rounded corners.)
    // ========================================================================
    public sealed class TaskbarHoverPopupForm : Form
    {
        private enum PopupMode { Label, Windows, Battery }

        private sealed class WindowCard
        {
            public IntPtr Hwnd;
            public string Title = "";
            public RectangleF CardRect;
            public RectangleF CloseRect;
            public RectangleF ThumbRect;
            public IntPtr DwmThumbId;
            public Bitmap FallbackThumb;
            public bool IsMinimized;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public Win32Layered.RECT rcDestination;
            public Win32Layered.RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PSIZE
        {
            public int cx;
            public int cy;
        }

        private const uint DWM_TNP_RECTDESTINATION = 0x00000001;
        private const uint DWM_TNP_OPACITY = 0x00000004;
        private const uint DWM_TNP_VISIBLE = 0x00000008;
        private const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;
        private const uint WM_CLOSE = 0x0010;

        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr hwndDestination, IntPtr hwndSource, out IntPtr phThumbnailId);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr hThumbnailId);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr hThumbnailId, out PSIZE pSize);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

        private readonly GlobalAppState _state;
        private readonly List<WindowCard> _cards = new();
        private readonly System.Windows.Forms.Timer _outsideDismissTimer = new() { Interval = 40 };
        private bool _wasMouseBtnDown;
        private long _popupShownAtMs;
        private PopupMode _mode = PopupMode.Label;
        private string _label = "";
        private TaskbarApp _app;
        private float _scale = 1.0f;
        private int _anchorCenterX;
        private int _anchorBottomY;
        private int _hoverCardIdx = -1;
        private int _hoverCloseIdx = -1;

        private readonly Font _fontTitle = new("Segoe UI", 9.0f, FontStyle.Bold);
        private readonly Font _fontClose = new("Segoe UI", 10.5f, FontStyle.Bold);
        private readonly Font _fontHint = new("Segoe UI", 8.2f, FontStyle.Regular);
        private readonly Font _fontPct = new("Segoe UI", 14.0f, FontStyle.Bold);
        private readonly Font _fontBattStatus = new("Segoe UI", 9.4f, FontStyle.Regular);
        private readonly Font _fontBattSub = new("Segoe UI", 8.8f, FontStyle.Regular);
        private readonly Font _fontLabel = new("Segoe UI", 9.2f, FontStyle.Regular);

        public event Action MouseEnteredPopup;
        public event Action MouseLeftPopup;
        public event Action WindowClosedFromPopup;
        public event Action AllCardsDismissed;
        public event Action CardActivated;

        public bool IsBatteryMode => _mode == PopupMode.Battery;
        public int RegisteredThumbnailCount
        {
            get
            {
                int c = 0;
                foreach (var card in _cards) if (card.DwmThumbId != IntPtr.Zero) ++c;
                return c;
            }
        }

        public TaskbarHoverPopupForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(14, 16, 22);
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);

            _outsideDismissTimer.Tick += (_, _) =>
            {
                if (IsDisposed || !Visible) { _outsideDismissTimer.Stop(); return; }
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
                if (down && !_wasMouseBtnDown && Environment.TickCount64 - _popupShownAtMs > 120)
                {
                    Point cur = Cursor.Position;
                    if (!Bounds.Contains(cur) && !ContainsBridgeZone(cur, _anchorBottomY))
                    {
                        HidePopup();
                        AllCardsDismissed?.Invoke();
                    }
                }
                _wasMouseBtnDown = down;
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // Strictly NON-WS_EX_LAYERED so hardware DwmRegisterThumbnail never contends with UpdateLayeredWindow
                cp.ExStyle |= 0x00000080 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int cornerPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
                int darkMode = 1; // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Prevent GDI background erase flicker; OnPaint draws the entire double-buffered frame
        }

        public bool ContainsBridgeZone(Point cursorScreen, int taskbarTopY)
        {
            if (!Visible) return false;
            var corridor = Rectangle.FromLTRB(Left - 8, Top - 4, Right + 8, Math.Max(Bottom, taskbarTopY + 12));
            return corridor.Contains(cursorScreen);
        }

        private float MeasureTextWidthDip(string text, Font font)
        {
            if (string.IsNullOrEmpty(text) || font == null) return 0.0f;
            try
            {
                Size sz = TextRenderer.MeasureText(text, font, new Size(600, 40), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                return Math.Max(8.0f, sz.Width);
            }
            catch { return text.Length * 7.0f; }
        }

        public void ShowFor(string label, TaskbarApp previewApp, int anchorCenterX, int anchorBottomY, float scale = 1.0f)
        {
            if (IsDisposed) return;
            try
            {
                UnregisterAllThumbnails();
                _cards.Clear();
                _hoverCardIdx = -1;
                _hoverCloseIdx = -1;
                _label = label ?? "";
                _app = previewApp;
                _scale = Math.Clamp(scale, 0.72f, 2.5f);
                _anchorCenterX = anchorCenterX;
                _anchorBottomY = anchorBottomY;

                if (_app != null)
                {
                    var seenHwnds = new HashSet<IntPtr>();
                    void AddIfValid(IntPtr hwnd)
                    {
                        if (hwnd == IntPtr.Zero || !seenHwnds.Add(hwnd)) return;
                        if (!IsWindow(hwnd)) return;
                        if (_cards.Count >= 6) return;
                        var sb = new System.Text.StringBuilder(160);
                        Win32Layered.GetWindowTextW(hwnd, sb, sb.Capacity);
                        string wTitle = sb.ToString();
                        if (string.IsNullOrWhiteSpace(wTitle)) wTitle = _label;
                        _cards.Add(new WindowCard
                        {
                            Hwnd = hwnd,
                            Title = wTitle,
                            IsMinimized = Win32Layered.IsIconic(hwnd)
                        });
                    }

                    for (int i = 0; i < _app.Windows.Count; ++i) AddIfValid(_app.Windows[i]);
                    if (_cards.Count == 0 && _app.Window != IntPtr.Zero) AddIfValid(_app.Window);
                }

                if (_cards.Count > 0)
                {
                    _mode = PopupMode.Windows;
                    LayoutAndPositionWindowCards();
                    EnsureShownNoActivate();
                    RenderNow();
                    try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible && _mode == PopupMode.Windows) { AttachWindowThumbnails(); RenderNow(); } })); }
                    catch { }
                }
                else
                {
                    _mode = PopupMode.Label;
                    float textW = Math.Clamp(MathF.Ceiling(MeasureTextWidthDip(_label, _fontLabel)) + 28.0f, 64.0f, 320.0f);
                    ApplyPopupBounds(textW, 30.0f);
                    EnsureShownNoActivate();
                    RenderNow();
                }
                _popupShownAtMs = Environment.TickCount64;
                _wasMouseBtnDown = false;
                if (!_outsideDismissTimer.Enabled) _outsideDismissTimer.Start();
            }
            catch (Exception ex) { ConfigManager.LogCrash("TaskbarHoverPopupForm.ShowFor", ex); }
        }

        public void ShowBattery(GlobalAppState state, int anchorCenterX, int anchorBottomY, float scale = 1.0f)
        {
            if (IsDisposed) return;
            try
            {
                UnregisterAllThumbnails();
                _cards.Clear();
                _app = null;
                _hoverCardIdx = -1;
                _hoverCloseIdx = -1;
                _mode = PopupMode.Battery;
                _scale = Math.Clamp(scale, 0.72f, 2.5f);
                _anchorCenterX = anchorCenterX;
                _anchorBottomY = anchorBottomY;
                RefreshBattery(state);
            }
            catch (Exception ex) { ConfigManager.LogCrash("TaskbarHoverPopupForm.ShowBattery", ex); }
        }

        public void RefreshBattery(GlobalAppState state)
        {
            if (IsDisposed || _mode != PopupMode.Battery) return;
            try
            {
                WindowsSystemHooks.RefreshBatteryState(state, allowToast: false);
                WindowsSystemHooks.FormatBatteryStatus(state.Telemetry, out string statusLine, out string timeLine);
                string pctText = $"{state.Telemetry.BatteryPercent}%";

                float w1 = MeasureTextWidthDip(pctText, _fontPct) + 38.0f;
                float w2 = MeasureTextWidthDip(statusLine, _fontBattStatus);
                float w3 = string.IsNullOrEmpty(timeLine) ? 0.0f : MeasureTextWidthDip(timeLine, _fontBattSub);
                float logicalW = Math.Clamp(MathF.Ceiling(Math.Max(w1, Math.Max(w2, w3))) + 30.0f, 156.0f, 296.0f);
                float logicalH = string.IsNullOrEmpty(timeLine) ? 58.0f : 76.0f;

                ApplyPopupBounds(logicalW, logicalH);
                EnsureShownNoActivate();
                _popupShownAtMs = Environment.TickCount64;
                _wasMouseBtnDown = false;
                if (!_outsideDismissTimer.Enabled) _outsideDismissTimer.Start();
                RenderNow();
            }
            catch (Exception ex) { ConfigManager.LogCrash("TaskbarHoverPopupForm.RefreshBattery", ex); }
        }

        private void EnsureShownNoActivate()
        {
            if (!IsHandleCreated) CreateControl();
            WindowsSystemHooks.ApplyWindowCaptureAffinity(Handle, _state);
            if (!Visible) Show();
            Win32Layered.SetWindowPos(Handle, new IntPtr(-1), Left, Top, Width, Height, 0x0010 | 0x0040);
        }

        public void HidePopup()
        {
            _outsideDismissTimer.Stop();
            UnregisterAllThumbnails();
            _cards.Clear();
            _app = null;
            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            if (Visible) Hide();
        }

        internal bool SaveSnapshotPng(string path)
        {
            try
            {
                if (Width <= 0 || Height <= 0) return false;
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(path, ImageFormat.Png);
                return true;
            }
            catch { return false; }
        }

        private void LayoutAndPositionWindowCards()
        {
            Rectangle mon = Screen.FromPoint(new Point(_anchorCenterX, _anchorBottomY)).Bounds;
            int maxMonDipW = (int)MathF.Floor((mon.Width - 24) / _scale);
            int n = _cards.Count;
            float pad = 8.0f;
            float gap = 8.0f;
            float cardW = n <= 3 ? 216.0f : (n == 4 ? 190.0f : 168.0f);
            float cardH = n <= 3 ? 150.0f : (n == 4 ? 138.0f : 128.0f);

            int maxCols = Math.Max(1, (int)((maxMonDipW - pad * 2 + gap) / (cardW + gap)));
            int cols = Math.Min(n, maxCols);
            int rows = (int)Math.Ceiling(n / (float)cols);

            float logicalW = pad * 2 + cols * cardW + (cols - 1) * gap;
            float logicalH = pad * 2 + rows * cardH + (rows - 1) * gap;

            for (int i = 0; i < n; ++i)
            {
                int col = i % cols;
                int row = i / cols;
                float cx = pad + col * (cardW + gap);
                float cy = pad + row * (cardH + gap);
                WindowCard card = _cards[i];
                card.CardRect = new RectangleF(cx, cy, cardW, cardH);
                card.CloseRect = new RectangleF(cx + cardW - 23.0f, cy + 4.0f, 18.0f, 18.0f);
                card.ThumbRect = new RectangleF(cx + 6.0f, cy + 26.0f, cardW - 12.0f, cardH - 32.0f);
            }

            ApplyPopupBounds(logicalW, logicalH);
        }

        private void ApplyPopupBounds(float logicalW, float logicalH)
        {
            int physW = Math.Max(40, (int)MathF.Ceiling(logicalW * _scale));
            int physH = Math.Max(28, (int)MathF.Ceiling(logicalH * _scale));
            Rectangle mon = Screen.FromPoint(new Point(_anchorCenterX, _anchorBottomY)).Bounds;
            int x = Math.Clamp(_anchorCenterX - physW / 2, mon.Left + 8, Math.Max(mon.Left + 8, mon.Right - physW - 8));
            int y = Math.Max(mon.Top + 8, _anchorBottomY - physH);
            Bounds = new Rectangle(x, y, physW, physH);
        }

        private void AttachWindowThumbnails()
        {
            if (IsDisposed || !IsHandleCreated) return;
            foreach (WindowCard card in _cards)
            {
                try
                {
                    IntPtr tid = IntPtr.Zero;
                    if (IsWindow(card.Hwnd) &&
                        Win32Layered.IsWindowVisible(card.Hwnd) &&
                        (card.IsMinimized || !WindowsSystemHooks.IsCloaked(card.Hwnd)) &&
                        DwmRegisterThumbnail(Handle, card.Hwnd, out tid) == 0 && tid != IntPtr.Zero)
                    {
                        try
                        {
                            if (DwmQueryThumbnailSourceSize(tid, out PSIZE srcSz) == 0 && srcSz.cx > 2 && srcSz.cy > 2)
                            {
                                card.DwmThumbId = tid;
                                UpdateCardThumbnailRect(card, srcSz);
                                continue;
                            }
                        }
                        finally
                        {
                            if (card.DwmThumbId != tid)
                                try { DwmUnregisterThumbnail(tid); } catch { }
                        }
                    }
                }
                catch { }
                card.FallbackThumb = null;
            }
        }

        private void UpdateCardThumbnailRect(WindowCard card, PSIZE srcSz)
        {
            if (card.DwmThumbId == IntPtr.Zero) return;
            float availW = card.ThumbRect.Width * _scale;
            float availH = card.ThumbRect.Height * _scale;
            float fit = Math.Min(availW / Math.Max(1, srcSz.cx), availH / Math.Max(1, srcSz.cy));
            float dw = Math.Max(8.0f, srcSz.cx * fit);
            float dh = Math.Max(8.0f, srcSz.cy * fit);
            float cx = card.ThumbRect.X + card.ThumbRect.Width * 0.5f;
            float cy = card.ThumbRect.Y + card.ThumbRect.Height * 0.5f;
            int left = (int)MathF.Round(cx * _scale - dw * 0.5f);
            int top = (int)MathF.Round(cy * _scale - dh * 0.5f);

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Win32Layered.RECT
                {
                    left = left,
                    top = top,
                    right = left + (int)MathF.Round(dw),
                    bottom = top + (int)MathF.Round(dh)
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };
            DwmUpdateThumbnailProperties(card.DwmThumbId, ref props);
        }

        private void UnregisterAllThumbnails()
        {
            foreach (WindowCard card in _cards)
            {
                if (card.DwmThumbId != IntPtr.Zero)
                {
                    try { DwmUnregisterThumbnail(card.DwmThumbId); } catch { }
                    card.DwmThumbId = IntPtr.Zero;
                }
                card.FallbackThumb?.Dispose();
                card.FallbackThumb = null;
            }
        }

        private static Bitmap CaptureWindowThumb(IntPtr hwnd, int dstW, int dstH) => null;

        private void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            Invalidate();
            Update();
        }

        private static GraphicsPath CreateRoundedPath(RectangleF r, float rad)
        {
            var gp = new GraphicsPath();
            float d = Math.Max(1.0f, Math.Min(rad * 2.0f, Math.Min(r.Width, r.Height)));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            try
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                g.ScaleTransform(_scale, _scale);

                float lw = Width / Math.Max(0.5f, _scale);
                float lh = Height / Math.Max(0.5f, _scale);

                ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
                bool light = theme.IsLight;
                Color outerBg = light ? Color.FromArgb(255, 242, 244, 248) : Color.FromArgb(255, 14, 16, 22);
                Color outerRim = light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(52, 255, 255, 255);
                Color ink = light ? Color.FromArgb(255, 22, 24, 30) : Color.FromArgb(255, 242, 244, 248);
                Color muted = light ? Color.FromArgb(210, 72, 76, 86) : Color.FromArgb(205, 178, 184, 198);

                g.Clear(outerBg);
                var box = new RectangleF(0.5f, 0.5f, lw - 1.0f, lh - 1.0f);
                float r = _mode == PopupMode.Windows ? 10.0f : (_mode == PopupMode.Battery ? 10.0f : 8.0f);
                using (var rimPen = new Pen(outerRim, 1.0f))
                using (var outerGp = CreateRoundedPath(box, r))
                {
                    g.DrawPath(rimPen, outerGp);
                }

                if (_mode == PopupMode.Windows)
                {
                    Bitmap appIcon = _app != null
                        ? AppIcons.ForTaskbarAppCached(_app, () =>
                        {
                            if (IsHandleCreated && !IsDisposed)
                            {
                                try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); })); }
                                catch { }
                            }
                        })
                        : null;

                    using var inkBr = new SolidBrush(ink);
                    using var mutedBr = new SolidBrush(muted);
                    using var whiteBr = new SolidBrush(Color.White);
                    using var trimFmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
                    using var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

                    for (int i = 0; i < _cards.Count; ++i)
                    {
                        WindowCard card = _cards[i];
                        bool cardHover = _hoverCardIdx == i;
                        bool closeHover = _hoverCloseIdx == i;

                        Color cardBg = light
                            ? Color.FromArgb(cardHover ? 255 : 240, 232, 236, 242)
                            : Color.FromArgb(cardHover ? 255 : 245, 24, 26, 33);
                        using (var cardGp = CreateRoundedPath(card.CardRect, 8.0f))
                        using (var cardBr = new SolidBrush(cardBg))
                        {
                            g.FillPath(cardBr, cardGp);
                            if (cardHover)
                            {
                                using var hovPen = new Pen(Color.FromArgb(110, 255, 255, 255), 1.1f);
                                g.DrawPath(hovPen, cardGp);
                            }
                        }

                        float titleX = card.CardRect.X + 7.0f;
                        if (appIcon != null)
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(appIcon, card.CardRect.X + 7.0f, card.CardRect.Y + 6.0f, 14.0f, 14.0f);
                            titleX = card.CardRect.X + 25.0f;
                        }
                        float titleW = Math.Max(30.0f, card.CloseRect.X - titleX - 4.0f);
                        g.DrawString(card.Title, _fontTitle, inkBr, new RectangleF(titleX, card.CardRect.Y + 4.0f, titleW, 18.0f), trimFmt);

                        Color closeBg = closeHover
                            ? Color.FromArgb(240, 226, 56, 68)
                            : Color.FromArgb(cardHover ? 64 : 28, light ? 0 : 255, light ? 0 : 255, light ? 0 : 255);
                        using (var closeGp = CreateRoundedPath(card.CloseRect, 4.5f))
                        using (var closeBr = new SolidBrush(closeBg))
                        {
                            g.FillPath(closeBr, closeGp);
                        }
                        g.DrawString("\u00D7", _fontClose, closeHover ? whiteBr : (cardHover ? inkBr : mutedBr), card.CloseRect, centerFmt);

                        Color thumbBg = card.DwmThumbId != IntPtr.Zero
                            ? Color.FromArgb(255, 16, 17, 22)
                            : Color.FromArgb(255, 26, 28, 34);
                        using (var thumbGp = CreateRoundedPath(card.ThumbRect, 6.0f))
                        using (var thumbBr = new SolidBrush(thumbBg))
                        using (var thumbRim = new Pen(Color.FromArgb(38, 255, 255, 255), 0.9f))
                        {
                            g.FillPath(thumbBr, thumbGp);
                            if (card.DwmThumbId == IntPtr.Zero)
                            {
                                float cx = card.ThumbRect.X + card.ThumbRect.Width * 0.5f;
                                float cy = card.ThumbRect.Y + card.ThumbRect.Height * 0.5f - 8.0f;
                                if (appIcon != null)
                                {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.DrawImage(appIcon, cx - 18.0f, cy - 18.0f, 36.0f, 36.0f);
                                }
                                string hint = card.IsMinimized ? "Minimized \u00B7 Click to restore" : "Click to focus";
                                g.DrawString(hint, _fontHint, mutedBr,
                                    new RectangleF(card.ThumbRect.X + 4, card.ThumbRect.Bottom - 24.0f, card.ThumbRect.Width - 8, 16), centerFmt);
                            }
                            g.DrawPath(thumbRim, thumbGp);
                        }
                    }
                }
                else if (_mode == PopupMode.Battery)
                {
                    HardwareTelemetry tel = _state.Telemetry;
                    WindowsSystemHooks.FormatBatteryStatus(tel, out string statusLine, out string timeLine);
                    string pctStr = $"{tel.BatteryPercent}%";
                    Color pillCol = tel.IsCharging
                        ? Color.FromArgb(255, 52, 211, 122)
                        : (tel.BatteryPercent <= 15 ? Color.FromArgb(255, 255, 82, 74) : theme.Accent);

                    using (var trackGp = CreateRoundedPath(new RectangleF(13, 14, 18, 11), 3.0f))
                    using (var trackBr = new SolidBrush(Color.FromArgb(46, ink.R, ink.G, ink.B)))
                        g.FillPath(trackBr, trackGp);
                    float fillW = Math.Max(2.0f, 14.0f * (Math.Clamp(tel.BatteryPercent, 0, 100) / 100.0f));
                    using (var fillGp = CreateRoundedPath(new RectangleF(15, 16, fillW, 7), 1.8f))
                    using (var fillBr = new SolidBrush(pillCol))
                        g.FillPath(fillBr, fillGp);
                    using (var tipBr = new SolidBrush(Color.FromArgb(180, ink.R, ink.G, ink.B)))
                        g.FillRectangle(tipBr, 31.5f, 17, 1.8f, 5);

                    using var inkBr = new SolidBrush(ink);
                    using var mutedBr = new SolidBrush(muted);
                    g.DrawString(pctStr, _fontPct, inkBr, 38, 8);
                    g.DrawString(statusLine, _fontBattStatus, inkBr, 13, 30);
                    if (!string.IsNullOrEmpty(timeLine))
                        g.DrawString(timeLine, _fontBattSub, mutedBr, 13, 48);
                }
                else
                {
                    using var inkBr = new SolidBrush(ink);
                    using var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                    g.DrawString(_label, _fontLabel, inkBr, new RectangleF(6, 3, lw - 12, lh - 6), centerFmt);
                }
            }
            catch (Exception ex) { ConfigManager.LogCrash("TaskbarHoverPopupForm.OnPaint", ex); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            MouseEnteredPopup?.Invoke();
            if (_mode != PopupMode.Windows) return;

            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            int nextCard = -1;
            int nextClose = -1;
            for (int i = 0; i < _cards.Count; ++i)
            {
                if (_cards[i].CardRect.Contains(lx, ly))
                {
                    nextCard = i;
                    if (_cards[i].CloseRect.Contains(lx, ly)) nextClose = i;
                    break;
                }
            }
            if (nextCard != _hoverCardIdx || nextClose != _hoverCloseIdx)
            {
                _hoverCardIdx = nextCard;
                _hoverCloseIdx = nextClose;
                RenderNow();
            }
        }

        private void CloseCardAt(int index)
        {
            if (index < 0 || index >= _cards.Count) return;
            WindowCard card = _cards[index];
            if (card.DwmThumbId != IntPtr.Zero)
            {
                try { DwmUnregisterThumbnail(card.DwmThumbId); } catch { }
                card.DwmThumbId = IntPtr.Zero;
            }
            card.FallbackThumb?.Dispose();
            card.FallbackThumb = null;

            try { PostMessageW(card.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            _app?.Windows.Remove(card.Hwnd);
            if (_app != null && _app.Window == card.Hwnd)
                _app.Window = _app.Windows.Count > 0 ? _app.Windows[0] : IntPtr.Zero;
            _cards.RemoveAt(index);

            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            WindowClosedFromPopup?.Invoke();

            if (_cards.Count == 0)
            {
                HidePopup();
                AllCardsDismissed?.Invoke();
                return;
            }

            LayoutAndPositionWindowCards();
            for (int i = 0; i < _cards.Count; ++i)
            {
                WindowCard c = _cards[i];
                if (c.DwmThumbId != IntPtr.Zero && DwmQueryThumbnailSourceSize(c.DwmThumbId, out PSIZE sz) == 0)
                    UpdateCardThumbnailRect(c, sz);
            }
            RenderNow();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_mode != PopupMode.Windows || _cards.Count == 0)
            {
                HidePopup();
                AllCardsDismissed?.Invoke();
                return;
            }

            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            for (int i = 0; i < _cards.Count; ++i)
            {
                WindowCard card = _cards[i];
                if (!card.CardRect.Contains(lx, ly)) continue;

                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && card.CloseRect.Contains(lx, ly)))
                {
                    CloseCardAt(i);
                    return;
                }

                if (e.Button == MouseButtons.Left)
                {
                    IntPtr target = card.Hwnd;
                    HidePopup();
                    AllCardsDismissed?.Invoke();
                    TaskbarApps.ActivateWindow(target);
                    CardActivated?.Invoke();
                    return;
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverCardIdx != -1 || _hoverCloseIdx != -1)
            {
                _hoverCardIdx = -1;
                _hoverCloseIdx = -1;
                if (Visible && _mode == PopupMode.Windows) RenderNow();
            }
            MouseLeftPopup?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _outsideDismissTimer.Dispose();
                UnregisterAllThumbnails();
                _cards.Clear();
                _fontTitle.Dispose();
                _fontClose.Dispose();
                _fontHint.Dispose();
                _fontPct.Dispose();
                _fontBattStatus.Dispose();
                _fontBattSub.Dispose();
                _fontLabel.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Start panel, anchored above the notch so no window is pushed around.
    // ========================================================================
    public sealed class StartMenuForm : Form
    {
        private const float StartW = 640.0f;
        private const float StartH = 665.0f;
        private const float SearchW = 780.0f;
        private const float SearchH = 560.0f;
        private const string WindowsSettingsAppsFolderId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

        private enum SearchResultKind { App, Settings, File, Command, Web }

        private sealed class StartAppEntry
        {
            public string Name = "";
            public string LaunchPath = "";
            public string AppsFolderId = "";
            public bool IsStoreApp;
            public TaskbarApp RunningApp;
            public bool IsPinnedOrRunning;
            public Color Accent = Color.FromArgb(255, 10, 132, 255);
        }

        private sealed class SearchResultItem
        {
            public SearchResultKind Kind;
            public string Section = "";
            public string Title = "";
            public string Subtitle = "";
            public string Category = "";
            public string IconName = "open";
            public StartAppEntry App;
            public string FilePath = "";
            public string WebUrl = "";
            public string SettingsUri = "";
            public Action CustomRun;
            public Color Accent = Color.FromArgb(255, 10, 132, 255);
            public int Score;
        }

        private static readonly object _appsCacheLock = new();
        private static List<StartAppEntry> _cachedInstalledApps;
        private static long _appsCacheTicks;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bitmap> _shortcutIconCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _shortcutIconEnqueued = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentQueue<(string CacheKey, string AppsFolderId, string Path)> _iconWorkQueue = new();

        private readonly GlobalAppState _state;
        private readonly Action _onOpenSettings;
        private readonly Action _onClosed;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly DwmGlassBackingForm _dwmBacking = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
        private readonly Dictionary<string, float> _hover = new();
        private readonly Dictionary<string, float> _hoverTarget = new();
        private readonly List<StartAppEntry> _allApps = new();
        private readonly List<StartAppEntry> _startPinned = new();
        private readonly List<StartAppEntry> _startGridApps = new();
        private readonly List<(string Name, string FullPath, DateTime ModifiedUtc)> _recentFiles = new();
        private readonly List<SearchResultItem> _searchResults = new();
        private readonly List<(RectangleF Rect, StartAppEntry Entry)> _tileHits = new();
        private string _searchQuery = "";
        private bool _querySelectedAll = false;
        private bool _searchFocused = true;
        private long _caretBlinkStartMs;
        private bool _lastCaretVisible = true;
        private string _calcResult = "";
        private string _calcCopiedFlash = "";
        private float _scrollY = 0.0f;
        private float _dpiScale = 1.0f;
        private int _selectedIdx = 0;
        private string _lastHoverHitKey = "";
        private long _openedMs;
        private long _lastMs;
        public long OpenedMs => _openedMs;
        public long LastHiddenMs { get; private set; }
        public bool IsSearchMode { get; private set; }
        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;
        private bool _powerMenuOpen = false;
        private bool _contextMenuOpen = false;
        private bool _showAllAppsView = false;
        private int _iconBatchQueued = 0;
        private int _filesScanQueued = 0;
        private TaskbarContextMenuForm _ctxMenu;

        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);

        public StartMenuForm(GlobalAppState state, Action onOpenSettings = null, Action onClosed = null)
        {
            _state = state;
            _onOpenSettings = onOpenSettings;
            _onClosed = onClosed;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, (int)StartW, (int)StartH);

            LoadAllInstalledAppsAsyncFirst();
            RefreshRecentFilesAsync();
            ApplyFilter();
            _openedMs = Environment.TickCount64;
            _timer.Tick += (_, _) => Step();
            Shown += (_, _) => { ForceForegroundFocus(); RenderNow(); };
            FormClosing += (s, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    HideMenu();
                }
            };
        }

        public void ForceFocusIfVisible()
        {
            if (!IsDisposed && Visible) ForceForegroundFocus();
        }

        private void ForceForegroundFocus()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                AllowSetForegroundWindow(-1);
                IntPtr fg = GetForegroundWindow();
                uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
                uint myTid = GetCurrentThreadId();
                bool attached = fgTid != 0 && fgTid != myTid && AttachThreadInput(myTid, fgTid, true);
                try
                {
                    Win32Layered.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
                    SetForegroundWindow(Handle);
                    Activate();
                    Focus();
                }
                finally
                {
                    if (attached) AttachThreadInput(myTid, fgTid, false);
                }
                if (GetForegroundWindow() != Handle)
                {
                    Win32Layered.keybd_event(0xFF, 0, 0, AuxiliaryWindows.MeniqExtraInfo);
                    Win32Layered.keybd_event(0xFF, 0, 2, AuxiliaryWindows.MeniqExtraInfo);
                    SetForegroundWindow(Handle);
                    Activate();
                    Focus();
                }
            }
            catch { }
        }

        public void HideMenu()
        {
            if (IsDisposed) return;
            _timer.Stop();
            _powerMenuOpen = false;
            _contextMenuOpen = false;
            _showAllAppsView = false;
            _mouseX = -1000.0f;
            _mouseY = -1000.0f;
            _lastHoverHitKey = "";
            _dwmBacking.HideBacking();
            if (Visible) Hide();
            LastHiddenMs = Environment.TickCount64;
            try { _onClosed?.Invoke(); } catch { }
        }

        private void LoadAllInstalledAppsAsyncFirst()
        {
            _allApps.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var app in TaskbarApps.DockItems(48))
            {
                if (string.IsNullOrWhiteSpace(app.Label)) continue;
                if (seen.Add(app.Label))
                {
                    _allApps.Add(new StartAppEntry
                    {
                        Name = app.Label,
                        LaunchPath = app.LaunchPath ?? app.ExePath ?? "",
                        RunningApp = app,
                        IsPinnedOrRunning = true,
                        Accent = app.Accent
                    });
                }
            }

            List<StartAppEntry> cached = null;
            bool needRefresh = false;
            lock (_appsCacheLock)
            {
                if (_cachedInstalledApps != null && _cachedInstalledApps.Count > 0)
                {
                    cached = new List<StartAppEntry>(_cachedInstalledApps);
                    needRefresh = (Environment.TickCount64 - _appsCacheTicks) > 300_000;
                }
                else
                {
                    needRefresh = true;
                }
            }

            if (cached != null)
            {
                foreach (var entry in cached)
                {
                    if (seen.Add(entry.Name))
                        _allApps.Add(entry);
                }
            }

            if (needRefresh)
            {
                RunOnStaThread(() =>
                {
                    var scanned = ScanStartMenuShortcuts();
                    lock (_appsCacheLock)
                    {
                        _cachedInstalledApps = scanned;
                        _appsCacheTicks = Environment.TickCount64;
                    }
                    // Pre-warm top icons on the STA thread before notifying UI so Start/Search opens crisp
                    for (int i = 0; i < Math.Min(24, scanned.Count); ++i)
                    {
                        var e = scanned[i];
                        string ik = GetEntryIconKey(e);
                        if (!string.IsNullOrEmpty(ik) && !_shortcutIconCache.ContainsKey(ik))
                        {
                            try
                            {
                                Bitmap bmp = !string.IsNullOrEmpty(e.AppsFolderId)
                                    ? AppIcons.ForAppsFolderId(e.AppsFolderId, e.LaunchPath)
                                    : AppIcons.ForPinnedShortcut(e.LaunchPath, IntPtr.Zero);
                                if (bmp != null) _shortcutIconCache[ik] = bmp;
                            }
                            catch { }
                        }
                    }
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try
                        {
                            BeginInvoke(new Action(() =>
                            {
                                if (IsDisposed) return;
                                var curSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                foreach (var x in _allApps) curSeen.Add(x.Name);
                                bool added = false;
                                foreach (var entry in scanned)
                                {
                                    if (curSeen.Add(entry.Name)) { _allApps.Add(entry); added = true; }
                                }
                                if (added) ApplyFilter();
                                if (Visible) RenderNow();
                            }));
                        }
                        catch { }
                    }
                }, "meniq-start-scan");
            }
        }

        private static void RunOnStaThread(Action work, string threadName)
        {
            var th = new System.Threading.Thread(() =>
            {
                try { work?.Invoke(); } catch { }
            })
            {
                IsBackground = true,
                Name = threadName
            };
            try { th.SetApartmentState(System.Threading.ApartmentState.STA); } catch { }
            th.Start();
        }

        private void RefreshRecentFilesAsync()
        {
            if (System.Threading.Interlocked.Exchange(ref _filesScanQueued, 1) == 1) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                var found = new List<(string Name, string FullPath, DateTime ModifiedUtc)>();
                try
                {
                    string[] dirs =
                    {
                        ConfigManager.GetWindowsDownloadsDirectory(),
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                    };
                    var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string d in dirs)
                    {
                        if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) continue;
                        try
                        {
                            foreach (string f in Directory.EnumerateFiles(d, "*.*", SearchOption.TopDirectoryOnly))
                            {
                                string name = Path.GetFileName(f);
                                if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".", StringComparison.Ordinal) ||
                                    name.StartsWith("~$", StringComparison.Ordinal) ||
                                    name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                                    name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                                    name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase))
                                    continue;
                                if (!seenPaths.Add(f)) continue;
                                try
                                {
                                    var fi = new FileInfo(f);
                                    if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                                    found.Add((name, f, fi.LastWriteTimeUtc));
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                    found.Sort((a, b) => b.ModifiedUtc.CompareTo(a.ModifiedUtc));
                    if (found.Count > 36) found.RemoveRange(36, found.Count - 36);
                }
                catch { }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _filesScanQueued, 0);
                }

                if (!IsDisposed && IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (IsDisposed) return;
                            _recentFiles.Clear();
                            _recentFiles.AddRange(found);
                            if (IsSearchMode || !string.IsNullOrEmpty(_searchQuery))
                            {
                                ApplyFilter();
                            }
                            if (Visible) RenderNow();
                        }));
                    }
                    catch { }
                }
            });
        }

        private static bool IsClutterShortcut(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string lower = name.Trim().ToLowerInvariant();
            string[] noise =
            {
                "uninstall", "readme", "read me", "help", "license", "website", "visit ", "manual",
                "about java", "configure java", "check for update", "release notes", "changelog", "change log",
                "documentation", "app recovery", "application verifier", "attach digital", "administrative",
                "component services", "odbc ", "iscsi", "recovery drive", "steps recorder", "memory diagnostic",
                "sdk command", "developer command", "native tools command", "powershell ise",
                "speech recognition", "narrator", "magnifier", "on-screen keyboard", "support"
            };
            foreach (string n in noise)
                if (lower.Contains(n, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsDefaultHiddenUtility(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string lower = name.Trim().ToLowerInvariant();
            string[] hidden =
            {
                "dfrgui", "computer management", "developer powershell", "debuggable", "character map",
                "disk cleanup", "defragment", "event viewer", "registry editor", "system information",
                "task scheduler", "resource monitor", "performance monitor", "windows tools",
                "control panel", "remote desktop", "windows fax", "wordpad", "quick assist"
            };
            foreach (string h in hidden)
                if (lower.Contains(h, StringComparison.Ordinal)) return true;
            return false;
        }

        private static string GetEntryIconKey(StartAppEntry entry)
        {
            if (entry == null) return "";
            if (!string.IsNullOrWhiteSpace(entry.AppsFolderId)) return "appsf:" + entry.AppsFolderId;
            if (!string.IsNullOrWhiteSpace(entry.LaunchPath)) return "path:" + entry.LaunchPath;
            return "";
        }

        private void EnqueueIconLoad(string cacheKey, string appsFolderId, string path)
        {
            if (string.IsNullOrWhiteSpace(cacheKey)) return;
            if (_shortcutIconCache.ContainsKey(cacheKey)) return;
            if (!_shortcutIconEnqueued.TryAdd(cacheKey, 1)) return;
            _iconWorkQueue.Enqueue((cacheKey, appsFolderId ?? "", path ?? ""));
            TriggerStaIconWorker();
        }

        private void TriggerStaIconWorker()
        {
            if (System.Threading.Interlocked.Exchange(ref _iconBatchQueued, 1) == 1) return;

            RunOnStaThread(() =>
            {
                try
                {
                    int loaded = 0;
                    while (true)
                    {
                        while (_iconWorkQueue.TryDequeue(out var job))
                        {
                            _shortcutIconEnqueued.TryRemove(job.CacheKey, out _);
                            if (_shortcutIconCache.ContainsKey(job.CacheKey)) continue;
                            try
                            {
                                Bitmap bmp = !string.IsNullOrEmpty(job.AppsFolderId)
                                    ? AppIcons.ForAppsFolderId(job.AppsFolderId, job.Path)
                                    : AppIcons.ForPinnedShortcut(job.Path, IntPtr.Zero);
                                _shortcutIconCache[job.CacheKey] = bmp;
                                if (bmp != null)
                                {
                                    loaded++;
                                    if (loaded % 8 == 0 && !IsDisposed && IsHandleCreated)
                                    {
                                        try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); })); } catch { }
                                    }
                                }
                            }
                            catch { _shortcutIconCache[job.CacheKey] = null; }
                        }

                        System.Threading.Interlocked.Exchange(ref _iconBatchQueued, 0);
                        if (_iconWorkQueue.IsEmpty || System.Threading.Interlocked.Exchange(ref _iconBatchQueued, 1) == 1)
                            break;
                    }
                    if (loaded > 0 && !IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); })); } catch { }
                    }
                }
                catch
                {
                    System.Threading.Interlocked.Exchange(ref _iconBatchQueued, 0);
                }
            }, "meniq-icon-sta");
        }

        private static List<StartAppEntry> ScanStartMenuShortcuts()
        {
            var installed = new List<StartAppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Color[] palette =
            {
                Color.FromArgb(255, 10, 132, 255), Color.FromArgb(255, 48, 209, 88),
                Color.FromArgb(255, 255, 159, 10), Color.FromArgb(255, 191, 90, 242),
                Color.FromArgb(255, 255, 69, 58),  Color.FromArgb(255, 100, 210, 255)
            };

            // 1. Enumerate shell:AppsFolder on STA thread to capture all Store/UWP/PWA + Win32 apps
            try
            {
                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType != null)
                {
                    dynamic shell = Activator.CreateInstance(shellType);
                    dynamic folder = null;
                    dynamic items = null;
                    try
                    {
                        folder = shell.NameSpace("shell:AppsFolder");
                        if (folder != null)
                        {
                            items = folder.Items();
                            foreach (dynamic item in items)
                            {
                                try
                                {
                                    string name = (string)item.Name;
                                    string appId = (string)item.Path;
                                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appId)) continue;
                                    if (appId.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase)) continue;
                                    if (IsClutterShortcut(name)) continue;
                                    if (!seen.Add(name)) continue;

                                    bool isFile = appId.Contains('\\') && File.Exists(appId);
                                    installed.Add(new StartAppEntry
                                    {
                                        Name = name,
                                        LaunchPath = isFile ? appId : "",
                                        AppsFolderId = appId,
                                        IsStoreApp = appId.Contains('!'),
                                        IsPinnedOrRunning = false,
                                        Accent = palette[Math.Abs(name.GetHashCode()) % palette.Length]
                                    });
                                }
                                catch { }
                                finally
                                {
                                    try { if (item != null) Marshal.ReleaseComObject(item); } catch { }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (items != null) try { Marshal.ReleaseComObject(items); } catch { }
                        if (folder != null) try { Marshal.ReleaseComObject(folder); } catch { }
                        if (shell != null) try { Marshal.ReleaseComObject(shell); } catch { }
                    }
                }
            }
            catch { }

            // 2. Supplement with Start Menu *.lnk shortcuts for any remaining desktop entries
            string[] roots =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            };
            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(lnk);
                        if (IsClutterShortcut(name)) continue;
                        if (!seen.Add(name)) continue;
                        installed.Add(new StartAppEntry
                        {
                            Name = name,
                            LaunchPath = lnk,
                            IsPinnedOrRunning = false,
                            Accent = palette[Math.Abs(name.GetHashCode()) % palette.Length]
                        });
                    }
                }
                catch { }
            }

            installed.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return installed;
        }

        private List<(string Title, string Subtitle, string Icon, Action Act)> BuildQuickCommands()
        {
            return new List<(string, string, string, Action)>
            {
                ("meniq Settings", "Open desktop, glass & notch controls", "settings", () => { HideMenu(); IslandMainForm.OpenSettingsWindow(); }),
                ("Wallpapers Studio", "Browse 4K templates, videos & local walls", "image", () => { HideMenu(); _state.ActiveSettingsCat = SettingsCategory.Wallpaper; IslandMainForm.OpenSettingsWindow(); }),
                ("Widgets Studio", "Pin Flip Clock, Weather, Smart Stack & Stats", "grid", () => { HideMenu(); _state.ActiveSettingsCat = SettingsCategory.Widgets; IslandMainForm.OpenSettingsWindow(); }),
                ("Lyrics & Audio", "Customize multi-language lyrics overlay", "music", () => { HideMenu(); _state.ActiveSettingsCat = SettingsCategory.Lyrics; IslandMainForm.OpenSettingsWindow(); }),
                ("Open Downloads", "Open your Windows Downloads folder", "folder", () => { HideMenu(); try { Process.Start("explorer.exe", ConfigManager.GetWindowsDownloadsDirectory()); } catch { } }),
                ("Lock PC", "Windows Lock Screen (Win+L)", "lock", () => { HideMenu(); try { LockWorkStation(); } catch { } }),
                ("Sleep PC", "Put PC into low-power sleep mode", "moon", () => { HideMenu(); try { Application.SetSuspendState(PowerState.Suspend, false, false); } catch { } }),
                ("Restart PC", "Reboot Windows immediately", "refresh-cw", () => { HideMenu(); try { Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } }),
                ("Shut Down PC", "Power off Windows immediately", "power", () => { HideMenu(); try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } })
            };
        }

        private static readonly (string Title, string Uri)[] WindowsSettingsCatalog =
        {
            ("Printers & scanners", "ms-settings:printers"),
            ("Primary mouse button", "ms-settings:mousetouchpad"),
            ("Mouse settings", "ms-settings:mousetouchpad"),
            ("Touchpad settings", "ms-settings:devices-touchpad"),
            ("Task privacy settings", "ms-settings:privacy-tasks"),
            ("Calls privacy settings", "ms-settings:privacy-phonecalls"),
            ("Email privacy settings", "ms-settings:privacy-email"),
            ("Privacy & security", "ms-settings:privacy"),
            ("Bluetooth & devices", "ms-settings:bluetooth"),
            ("Wi-Fi settings", "ms-settings:network-wifi"),
            ("Network & internet", "ms-settings:network-status"),
            ("Sound settings", "ms-settings:sound"),
            ("Display settings", "ms-settings:display"),
            ("Personalization", "ms-settings:personalization"),
            ("Background settings", "ms-settings:personalization-background"),
            ("Taskbar settings", "ms-settings:taskbar"),
            ("Apps & features", "ms-settings:appsfeatures"),
            ("Installed apps", "ms-settings:appsfeatures"),
            ("Default apps", "ms-settings:defaultapps"),
            ("Startup apps", "ms-settings:startupapps"),
            ("Accounts", "ms-settings:yourinfo"),
            ("Time & language", "ms-settings:dateandtime"),
            ("Battery & power", "ms-settings:powersleep"),
            ("Storage settings", "ms-settings:storagesense"),
            ("Windows Update", "ms-settings:windowsupdate"),
            ("Notifications", "ms-settings:notifications")
        };

        private bool IsEntryPinnedToStart(StartAppEntry entry)
        {
            if (entry == null) return false;
            var pins = _state?.Settings?.PinnedStartAppNames;
            if (pins != null && pins.Count > 0)
                return pins.Exists(p => string.Equals(p, entry.Name, StringComparison.OrdinalIgnoreCase));
            return entry.IsPinnedOrRunning;
        }

        private void TogglePinToStart(StartAppEntry entry)
        {
            if (entry == null || _state?.Settings == null) return;
            var pins = _state.Settings.PinnedStartAppNames ??= new List<string>();
            if (pins.Count == 0)
            {
                foreach (var p in _startPinned)
                {
                    if (!pins.Exists(x => string.Equals(x, p.Name, StringComparison.OrdinalIgnoreCase)))
                        pins.Add(p.Name);
                }
            }
            int existing = pins.FindIndex(x => string.Equals(x, entry.Name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) pins.RemoveAt(existing);
            else pins.Insert(0, entry.Name);
            _ = System.Threading.Tasks.Task.Run(() => { try { ConfigManager.SaveAtomic(_state); } catch { } });
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            _startPinned.Clear();
            _startGridApps.Clear();
            _searchResults.Clear();
            _calcCopiedFlash = "";
            string q = _searchQuery.Trim();
            _calcResult = TryEvaluateMath(q, out string res) ? res : "";

            // Populate Start mode Pinned (up to 18) + clean All Apps list
            var customPins = _state?.Settings?.PinnedStartAppNames;
            bool hasCustomPins = customPins != null && customPins.Count > 0;
            if (hasCustomPins)
            {
                foreach (string pinName in customPins)
                {
                    var match = _allApps.Find(a => string.Equals(a.Name, pinName, StringComparison.OrdinalIgnoreCase));
                    if (match != null && _startPinned.Count < 18 && !_startPinned.Contains(match))
                        _startPinned.Add(match);
                }
            }

            foreach (var app in _allApps)
            {
                if (!hasCustomPins && app.IsPinnedOrRunning && _startPinned.Count < 18 && !_startPinned.Contains(app))
                    _startPinned.Add(app);
                if (!IsDefaultHiddenUtility(app.Name))
                    _startGridApps.Add(app);
            }
            if (!hasCustomPins && _startPinned.Count < 12)
            {
                string[] preferredDefaults = { "Microsoft Store", "Prime Video", "Settings", "Antigravity IDE", "Prism Launcher", "Calculator", "Notepad", "Terminal", "Photos", "Spotify", "Discord" };
                foreach (string defName in preferredDefaults)
                {
                    if (_startPinned.Count >= 18) break;
                    var m = _allApps.Find(a => string.Equals(a.Name, defName, StringComparison.OrdinalIgnoreCase));
                    if (m != null && !_startPinned.Contains(m)) _startPinned.Add(m);
                }
                for (int i = 0; i < _startGridApps.Count && _startPinned.Count < 12; ++i)
                {
                    if (!_startPinned.Contains(_startGridApps[i])) _startPinned.Add(_startGridApps[i]);
                }
            }

            bool spotlightActive = IsSearchMode || !string.IsNullOrEmpty(q);
            if (spotlightActive)
            {
                if (string.IsNullOrEmpty(q))
                {
                    for (int i = 0; i < Math.Min(6, _allApps.Count); ++i)
                    {
                        var app = _allApps[i];
                        _searchResults.Add(new SearchResultItem
                        {
                            Kind = SearchResultKind.App,
                            Section = i == 0 ? "Best match" : "Apps",
                            Title = app.Name,
                            Subtitle = "App",
                            Category = "App",
                            App = app,
                            Accent = app.Accent
                        });
                    }
                    for (int i = 0; i < Math.Min(5, _recentFiles.Count); ++i)
                    {
                        var rf = _recentFiles[i];
                        _searchResults.Add(new SearchResultItem
                        {
                            Kind = SearchResultKind.File,
                            Section = "Files",
                            Title = rf.Name,
                            Subtitle = FormatRelativeTimeUtc(rf.ModifiedUtc),
                            Category = "File",
                            IconName = "file",
                            FilePath = rf.FullPath
                        });
                    }
                }
                else
                {
                    var appHits = new List<SearchResultItem>();
                    var settingHits = new List<SearchResultItem>();
                    var fileHits = new List<SearchResultItem>();
                    var cmdHits = new List<SearchResultItem>();

                    foreach (var app in _allApps)
                    {
                        int s = FuzzyScore(app.Name, q);
                        if (s > 0)
                        {
                            appHits.Add(new SearchResultItem
                            {
                                Kind = SearchResultKind.App,
                                Title = app.Name,
                                Subtitle = "App",
                                Category = "App",
                                App = app,
                                Accent = app.Accent,
                                Score = s + (app.IsPinnedOrRunning ? 14 : 0) + (app.IsStoreApp ? 4 : 0)
                            });
                        }
                    }
                    appHits.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title));

                    foreach (var ws in WindowsSettingsCatalog)
                    {
                        int s = FuzzyScore(ws.Title, q);
                        if (s > 0)
                        {
                            string uri = ws.Uri;
                            settingHits.Add(new SearchResultItem
                            {
                                Kind = SearchResultKind.Settings,
                                Title = ws.Title,
                                Subtitle = "System settings",
                                Category = "Settings",
                                IconName = "settings",
                                SettingsUri = uri,
                                CustomRun = () =>
                                {
                                    HideMenu();
                                    try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
                                },
                                Score = s
                            });
                        }
                    }
                    foreach (var cmd in BuildQuickCommands())
                    {
                        int s = FuzzyScore(cmd.Title, q);
                        if (s > 0)
                        {
                            bool isSettingCmd = cmd.Title.Contains("Settings", StringComparison.OrdinalIgnoreCase) || cmd.Title.Contains("Studio", StringComparison.OrdinalIgnoreCase);
                            var targetList = isSettingCmd ? settingHits : cmdHits;
                            targetList.Add(new SearchResultItem
                            {
                                Kind = isSettingCmd ? SearchResultKind.Settings : SearchResultKind.Command,
                                Title = cmd.Title,
                                Subtitle = isSettingCmd ? "meniq settings" : cmd.Subtitle,
                                Category = isSettingCmd ? "Settings" : "Command",
                                IconName = cmd.Icon,
                                CustomRun = cmd.Act,
                                Score = s - 2
                            });
                        }
                    }
                    settingHits.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title));

                    foreach (var rf in _recentFiles)
                    {
                        int s = FuzzyScore(rf.Name, q);
                        if (s > 0)
                        {
                            fileHits.Add(new SearchResultItem
                            {
                                Kind = SearchResultKind.File,
                                Title = rf.Name,
                                Subtitle = Path.GetDirectoryName(rf.FullPath) ?? rf.FullPath,
                                Category = "File",
                                IconName = "file",
                                FilePath = rf.FullPath,
                                Score = s - 4
                            });
                        }
                    }
                    fileHits.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title));

                    // Pick single highest-scoring match across all categories for "Best match"
                    SearchResultItem best = null;
                    foreach (var candidate in new[] { appHits.Count > 0 ? appHits[0] : null, settingHits.Count > 0 ? settingHits[0] : null, fileHits.Count > 0 ? fileHits[0] : null, cmdHits.Count > 0 ? cmdHits[0] : null })
                    {
                        if (candidate != null && (best == null || candidate.Score > best.Score))
                            best = candidate;
                    }
                    if (best != null)
                    {
                        appHits.Remove(best);
                        settingHits.Remove(best);
                        fileHits.Remove(best);
                        cmdHits.Remove(best);
                        best.Section = "Best match";
                        _searchResults.Add(best);
                    }

                    for (int i = 0; i < Math.Min(4, appHits.Count); ++i)
                    {
                        appHits[i].Section = "Apps";
                        _searchResults.Add(appHits[i]);
                    }
                    for (int i = 0; i < Math.Min(5, settingHits.Count); ++i)
                    {
                        settingHits[i].Section = "Settings";
                        _searchResults.Add(settingHits[i]);
                    }
                    for (int i = 0; i < Math.Min(4, fileHits.Count); ++i)
                    {
                        fileHits[i].Section = "Documents";
                        _searchResults.Add(fileHits[i]);
                    }
                    for (int i = 0; i < Math.Min(2, cmdHits.Count); ++i)
                    {
                        cmdHits[i].Section = "Commands";
                        _searchResults.Add(cmdHits[i]);
                    }

                    _searchResults.Add(new SearchResultItem
                    {
                        Kind = SearchResultKind.Web,
                        Section = "Search",
                        Title = $"Search the web for \"{q}\"",
                        Subtitle = "Web search",
                        Category = "Search",
                        IconName = "globe",
                        WebUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(q),
                        Score = 1
                    });
                    _searchResults.Add(new SearchResultItem
                    {
                        Kind = SearchResultKind.Web,
                        Section = "Search",
                        Title = $"Search files for \"{q}\"",
                        Subtitle = "File Explorer search",
                        Category = "Search",
                        IconName = "folder",
                        WebUrl = "search-ms:displayname=Search%20Results&crumb=System.Generic.String%3A" + Uri.EscapeDataString(q),
                        Score = 0
                    });
                }
            }

            _scrollY = 0.0f;
            _selectedIdx = 0;
        }

        private static int FuzzyScore(string text, string query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return 0;
            if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 100;
            if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return 70;
            int qi = 0;
            for (int ti = 0; ti < text.Length && qi < query.Length; ++ti)
            {
                if (char.ToLowerInvariant(text[ti]) == char.ToLowerInvariant(query[qi])) qi++;
            }
            return qi == query.Length ? 40 : 0;
        }

        private static bool TryEvaluateMath(string raw, out string result)
        {
            result = "";
            string s = (raw ?? "").Trim();
            if (s.StartsWith('=')) s = s.Substring(1).Trim();
            if (s.Length < 2) return false;
            bool hasOp = false;
            foreach (char ch in s)
            {
                if ("+-*/%^".IndexOf(ch) >= 0) hasOp = true;
                else if (!char.IsDigit(ch) && ch != '.' && ch != '(' && ch != ')' && !char.IsWhiteSpace(ch))
                    return false;
            }
            if (!hasOp) return false;
            try
            {
                int pos = 0;
                double val = ParseExpr(s, ref pos);
                if (pos < s.Length || double.IsNaN(val) || double.IsInfinity(val)) return false;
                result = Math.Abs(val - Math.Round(val)) < 1e-9
                    ? ((long)Math.Round(val)).ToString()
                    : val.ToString("G10");
                return true;
            }
            catch { return false; }

            static double ParseExpr(string expr, ref int p)
            {
                double v = ParseTerm(expr, ref p);
                while (p < expr.Length)
                {
                    while (p < expr.Length && char.IsWhiteSpace(expr[p])) p++;
                    if (p < expr.Length && expr[p] == '+') { p++; v += ParseTerm(expr, ref p); }
                    else if (p < expr.Length && expr[p] == '-') { p++; v -= ParseTerm(expr, ref p); }
                    else break;
                }
                return v;
            }
            static double ParseTerm(string expr, ref int p)
            {
                double v = ParsePow(expr, ref p);
                while (p < expr.Length)
                {
                    while (p < expr.Length && char.IsWhiteSpace(expr[p])) p++;
                    if (p < expr.Length && expr[p] == '*') { p++; v *= ParsePow(expr, ref p); }
                    else if (p < expr.Length && expr[p] == '/') { p++; double d = ParsePow(expr, ref p); v = Math.Abs(d) < 1e-12 ? double.NaN : v / d; }
                    else if (p < expr.Length && expr[p] == '%') { p++; v %= ParsePow(expr, ref p); }
                    else break;
                }
                return v;
            }
            static double ParsePow(string expr, ref int p)
            {
                double v = ParsePrimary(expr, ref p);
                while (p < expr.Length && char.IsWhiteSpace(expr[p])) p++;
                if (p < expr.Length && expr[p] == '^') { p++; v = Math.Pow(v, ParsePow(expr, ref p)); }
                return v;
            }
            static double ParsePrimary(string expr, ref int p)
            {
                while (p < expr.Length && char.IsWhiteSpace(expr[p])) p++;
                if (p >= expr.Length) return double.NaN;
                if (expr[p] == '-') { p++; return -ParsePrimary(expr, ref p); }
                if (expr[p] == '+') { p++; return ParsePrimary(expr, ref p); }
                if (expr[p] == '(')
                {
                    p++;
                    double inner = ParseExpr(expr, ref p);
                    while (p < expr.Length && char.IsWhiteSpace(expr[p])) p++;
                    if (p < expr.Length && expr[p] == ')') p++;
                    return inner;
                }
                int start = p;
                while (p < expr.Length && (char.IsDigit(expr[p]) || expr[p] == '.')) p++;
                return p > start && double.TryParse(expr.Substring(start, p - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
            }
        }

        public void ShowAt(Point location) => ShowStart(Screen.FromPoint(location).Bounds, location.Y + Height);

        public void ShowStart(Rectangle monitorBounds, int dockTopY) => ShowAtInternal(monitorBounds, searchMode: false, dockTopY: dockTopY);

        public void ShowSearch(Rectangle monitorBounds) => ShowAtInternal(monitorBounds, searchMode: true, dockTopY: 0);

        private void ShowAtInternal(Rectangle monitorBounds, bool searchMode, int dockTopY)
        {
            if (!IsHandleCreated) CreateHandle();
            IsSearchMode = searchMode;
            _searchQuery = "";
            _querySelectedAll = false;
            _searchFocused = true;
            _caretBlinkStartMs = Environment.TickCount64;
            _lastCaretVisible = true;
            _calcResult = "";
            _calcCopiedFlash = "";
            _scrollY = 0.0f;
            _selectedIdx = 0;
            _powerMenuOpen = false;
            _contextMenuOpen = false;
            _showAllAppsView = false;
            _mouseX = -1000.0f;
            _mouseY = -1000.0f;
            _lastHoverHitKey = "";

            _dpiScale = Math.Clamp(DeviceDpi / 96.0f, 1.0f, 2.5f);
            Rectangle wa = Screen.FromRectangle(monitorBounds).WorkingArea;
            if (wa.Width < 100 || wa.Height < 100) wa = monitorBounds;

            float baseW = searchMode ? SearchW : StartW;
            float baseH = searchMode ? SearchH : StartH;
            int w = Math.Min(Math.Max(360, wa.Width - 16), (int)MathF.Round(baseW * _dpiScale));
            int h = Math.Min(Math.Max(320, wa.Height - 16), (int)MathF.Round(baseH * _dpiScale));
            Size = new Size(w, h);

            int x = wa.Left + (wa.Width - w) / 2;
            int y = searchMode
                ? wa.Top + Math.Clamp((int)(wa.Height * 0.16f), 28, Math.Max(28, wa.Height - h - 20))
                : Math.Clamp((dockTopY > wa.Top + 60 ? dockTopY : wa.Bottom) - h - 10, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - h - 8));
            Location = new Point(x, y);

            LoadAllInstalledAppsAsyncFirst();
            RefreshRecentFilesAsync();
            ApplyFilter();

            _openedMs = Environment.TickCount64;
            _lastMs = 0;
            SkiaLiquidGlass.NotifySceneChanged();
            RenderNow();
            if (!Visible) Show();
            if (!_timer.Enabled) _timer.Start();
            ForceForegroundFocus();
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && Visible) ForceForegroundFocus();
                }));
            }
            catch { }
        }

        private float OpenProgress
        {
            get
            {
                float raw = Math.Clamp((Environment.TickCount64 - _openedMs) / 180.0f, 0.0f, 1.0f);
                return SpringPresets.CubicEaseOut(raw);
            }
        }

        private void Step()
        {
            if (IsDisposed || !Visible) { _timer.Stop(); return; }
            long now = Environment.TickCount64;
            float dt = _lastMs > 0 ? Math.Clamp((now - _lastMs) / 1000.0f, 0.001f, 0.08f) : 0.016f;
            _lastMs = now;

            bool moved = OpenProgress < 1.0f;
            bool caretVisible = _searchFocused && !_querySelectedAll && !_powerMenuOpen && !_contextMenuOpen &&
                                (((now - _caretBlinkStartMs) / 530L) % 2L == 0L);
            if (caretVisible != _lastCaretVisible)
            {
                _lastCaretVisible = caretVisible;
                moved = true;
            }
            foreach (KeyValuePair<string, float> pair in _hoverTarget)
            {
                _hover.TryGetValue(pair.Key, out float current);
                float next = current + (pair.Value - current) * Math.Min(1.0f, dt * 16.0f);
                if (MathF.Abs(next - pair.Value) < 0.004f) { next = pair.Value; if (MathF.Abs(current - pair.Value) > 0.001f) moved = true; }
                else moved = true;
                _hover[pair.Key] = next;
            }
            if (moved) RenderNow();
        }

        private float Hover(string key, bool hovered)
        {
            _hoverTarget[key] = hovered ? 1.0f : 0.0f;
            if (!_hover.ContainsKey(key)) _hover[key] = 0.0f;
            return _hover[key];
        }

        private Bitmap ResolveEntryIcon(StartAppEntry entry)
        {
            if (entry == null) return null;
            if (entry.RunningApp != null)
            {
                Bitmap live = AppIcons.ForTaskbarApp(entry.RunningApp);
                if (live != null) return live;
            }
            string ik = GetEntryIconKey(entry);
            if (!string.IsNullOrEmpty(ik))
            {
                if (_shortcutIconCache.TryGetValue(ik, out var bmp) && bmp != null) return bmp;
                if (!_shortcutIconCache.ContainsKey(ik))
                    EnqueueIconLoad(ik, entry.AppsFolderId, entry.LaunchPath);
            }
            return null;
        }

        private Bitmap ResolveFileIcon(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            string ik = "file:" + filePath;
            if (_shortcutIconCache.TryGetValue(ik, out var bmp) && bmp != null) return bmp;
            if (!_shortcutIconCache.ContainsKey(ik))
                EnqueueIconLoad(ik, "", filePath);
            return null;
        }

        private Bitmap ResolveSettingsIcon()
        {
            string ik = "appsf:" + WindowsSettingsAppsFolderId;
            if (_shortcutIconCache.TryGetValue(ik, out var bmp) && bmp != null) return bmp;
            if (!_shortcutIconCache.ContainsKey(ik))
                EnqueueIconLoad(ik, WindowsSettingsAppsFolderId, "");
            return null;
        }

        private void DrawSearchItemIcon(SearchResultItem item, RectangleF box, float lucideSize, ThemeSpec theme)
        {
            if (item == null) return;
            Bitmap icon = null;
            if (item.App != null) icon = ResolveEntryIcon(item.App);
            else if (item.Kind == SearchResultKind.Settings) icon = ResolveSettingsIcon();
            else if (item.Kind == SearchResultKind.File && !string.IsNullOrWhiteSpace(item.FilePath)) icon = ResolveFileIcon(item.FilePath);

            if (icon != null)
            {
                _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                _renderer.G.DrawImage(icon, box);
                return;
            }

            string glyph = item.Kind switch
            {
                SearchResultKind.Settings => "settings",
                SearchResultKind.File => "file",
                SearchResultKind.Web => string.IsNullOrEmpty(item.IconName) ? "globe" : item.IconName,
                SearchResultKind.Command => string.IsNullOrEmpty(item.IconName) ? "terminal" : item.IconName,
                _ => "app-window"
            };
            Color col = item.Kind == SearchResultKind.App ? Color.FromArgb(205, 220, 232, 248) : Color.FromArgb(225, 232, 236, 244);
            _renderer.DrawLucideIcon(glyph, box.X + box.Width * 0.5f, box.Y + box.Height * 0.5f, lucideSize, col);
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            float dpi = Math.Clamp(_dpiScale, 1.0f, 2.5f);
            if (!_renderer.BeginLayeredFrame(Width, Height, dpi)) return;
            _renderer.ClearHitRegions();

            float logW = Width / dpi;
            float logH = Height / dpi;
            ThemeSpec theme = _state.CurrentTheme;
            float t = OpenProgress;
            float offsetY = (1.0f - t) * 12.0f;
            var bgView = new ThemeSpec
            {
                Name = theme.Name,
                Fill = Color.FromArgb(0, 0, 0, 0),
                Edge = Color.FromArgb(0, 0, 0, 0),
                Accent = Color.FromArgb(0, 0, 0, 0),
                TextPrimary = Color.FromArgb(0, 0, 0, 0),
                TextMuted = Color.FromArgb(0, 0, 0, 0),
                TextFaint = Color.FromArgb(0, 0, 0, 0),
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
            ThemeSpec fx = ThemeSpec.Lerp(bgView, theme, t);

            _dwmBacking.HideBacking();
            var panel = new RectangleF(4, offsetY + 4, logW - 8, logH - 12);
            float panelRad = Math.Clamp(16.0f * Math.Clamp(_state.Settings.CornerRadiusScale, 0.4f, 1.4f), 8.0f, 22.0f);
            bool drewGlass = false;
            if (!_state.Settings.DrawWithProcessor && theme.IsGlass)
            {
                using var gp = new GraphicsPath();
                float d = panelRad * 2.0f;
                gp.AddArc(panel.X, panel.Y, d, d, 180, 90);
                gp.AddArc(panel.Right - d, panel.Y, d, d, 270, 90);
                gp.AddArc(panel.Right - d, panel.Bottom - d, d, d, 0, 90);
                gp.AddArc(panel.X, panel.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                Region prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(gp, CombineMode.Replace);
                drewGlass = _renderer.RenderLiquidGlassBackdrop(
                    new Rectangle(
                        Left + (int)MathF.Round(panel.X * dpi),
                        Top + (int)MathF.Round(panel.Y * dpi),
                        Math.Max(16, (int)MathF.Round(panel.Width * dpi)),
                        Math.Max(16, (int)MathF.Round(panel.Height * dpi))),
                    panel.X, panel.Y, panel.Width, panel.Height,
                    Math.Clamp(_state.Settings.GlassBlurRadius, 10.0f, 36.0f),
                    _state.Settings.Theme,
                    cornerRadiusPx: panelRad,
                    cornerSheen: 0.7f,
                    reuseWithoutCaptureMs: 60000.0f);
                if (drewGlass && !theme.IsLight)
                    _renderer.ApplyAdaptiveGlassLegibilityScrim(panel, panelRad, _state.Settings.Theme, minAlpha: 34, maxAlpha: 148);
                else if (drewGlass && theme.IsLight)
                    _renderer.FillRoundedRect(panel, panelRad, Color.FromArgb(132, 244, 246, 250));
                _renderer.G.Clip = prevClip;
            }
            if (!drewGlass)
            {
                _renderer.FillRoundedRect(panel, panelRad, theme.IsGlass ? Color.FromArgb(228, 16, 18, 24) : theme.Fill);
            }
            _renderer.DrawRoundedRect(panel, panelRad, Color.FromArgb(theme.IsLight ? 52 : 68, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255), 1.0f);

            // Top Windows 11 Search Pill
            var searchBox = new RectangleF(28, offsetY + 22, logW - 56, 38);
            bool searchHov = _renderer.IsHovered(searchBox, _mouseX, _mouseY);
            float sHovAnim = Hover("sm-searchbox", searchHov);
            _renderer.FillRoundedRect(searchBox, 19, _querySelectedAll && !string.IsNullOrEmpty(_searchQuery)
                ? Color.FromArgb(52, theme.Accent.R, theme.Accent.G, theme.Accent.B)
                : Color.FromArgb((theme.IsLight ? 18 : 26) + (int)(10 * sHovAnim), theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255));
            Color searchBorder = _searchFocused && !_powerMenuOpen && !_contextMenuOpen
                ? Color.FromArgb(theme.IsLight ? 120 : 145, theme.Accent.R, theme.Accent.G, theme.Accent.B)
                : Color.FromArgb(theme.IsLight ? 36 : 44, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255);
            _renderer.DrawRoundedRect(searchBox, 19, searchBorder, _searchFocused && !_powerMenuOpen && !_contextMenuOpen ? 1.2f : 1.0f);
            _renderer.DrawLucideIcon("search", searchBox.X + 20, searchBox.Y + 19, 14.5f, fx.TextMuted);

            bool hasQuery = !string.IsNullOrEmpty(_searchQuery);
            string searchPlaceholder = "Search apps, settings and files";
            var searchTextRect = new RectangleF(searchBox.X + 40, searchBox.Y + 7, searchBox.Width - 76, 24);
            _renderer.DrawTextStr(hasQuery ? _searchQuery : searchPlaceholder,
                searchTextRect,
                10.6f, false, hasQuery ? fx.TextPrimary : fx.TextMuted);

            bool showCaret = _searchFocused && !_querySelectedAll && !_powerMenuOpen && !_contextMenuOpen &&
                             (((Environment.TickCount64 - _caretBlinkStartMs) / 530L) % 2L == 0L);
            if (showCaret)
            {
                float caretX = hasQuery
                    ? _renderer.MeasureTextEndX(_searchQuery, searchTextRect, 10.6f, false) + 2.0f
                    : searchTextRect.X + 1.0f;
                caretX = Math.Min(searchTextRect.Right - 1.0f, caretX);
                _renderer.DrawLine(caretX, searchTextRect.Y + 4.0f, caretX, searchTextRect.Bottom - 4.0f, fx.TextPrimary, 1.4f);
            }

            _renderer.AddHitRegion("sm-searchbox", searchBox, () =>
            {
                _powerMenuOpen = false;
                _querySelectedAll = false;
                _searchFocused = true;
                _caretBlinkStartMs = Environment.TickCount64;
                _lastCaretVisible = true;
                ForceForegroundFocus();
            });

            if (hasQuery)
            {
                var clrBtn = new RectangleF(searchBox.Right - 34, searchBox.Y + 5, 28, 28);
                float cHov = Hover("sm-clr", _renderer.IsHovered(clrBtn, _mouseX, _mouseY));
                if (cHov > 0.01f)
                    _renderer.FillRoundedRect(clrBtn, 14, Color.FromArgb((int)(28 * cHov), 255, 255, 255));
                _renderer.DrawLucideIcon("x", clrBtn.X + 14, clrBtn.Y + 14, 12, fx.TextMuted);
                _renderer.AddHitRegion("sm-clr", clrBtn, () =>
                {
                    _searchQuery = "";
                    _querySelectedAll = false;
                    _searchFocused = true;
                    _caretBlinkStartMs = Environment.TickCount64;
                    _lastCaretVisible = true;
                    ApplyFilter();
                    RenderNow();
                });
            }

            _tileHits.Clear();
            float contentTop = offsetY + 78.0f;
            float footerTop = logH - 56.0f;
            float contentBottom = footerTop - 8.0f;

            if (!hasQuery && !IsSearchMode)
            {
                RenderStartGridContent(logW, contentTop, contentBottom, theme, fx);
            }
            else
            {
                RenderSpotlightContent(logW, contentTop, contentBottom, theme, fx, hasQuery);
            }

            // Footer Rail: User avatar + username on left; Folder, Settings, Power icons on right
            _renderer.DrawLine(20, footerTop - 2, logW - 20, footerTop - 2, Color.FromArgb(26, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255), 1.0f);
            string userName = string.IsNullOrWhiteSpace(Environment.UserName) ? "User" : Environment.UserName;
            string userInit = userName.Substring(0, 1).ToUpperInvariant();
            _renderer.FillCircle(42, footerTop + 23, 13, Color.FromArgb(46, 255, 255, 255));
            _renderer.DrawTextStr(userInit, new RectangleF(29, footerTop + 13, 26, 20), 10.0f, true, fx.TextPrimary, hAlign: StringAlignment.Center);
            _renderer.DrawTextStr(userName, new RectangleF(62, footerTop + 14, 160, 18), 9.8f, false, fx.TextPrimary);

            var dlBtn = new RectangleF(logW - 142, footerTop + 8, 34, 30);
            float dlH = Hover("sm-downloads", _renderer.IsHovered(dlBtn, _mouseX, _mouseY));
            if (dlH > 0.01f) _renderer.FillRoundedRect(dlBtn, 8, Color.FromArgb((int)(28 * dlH), 255, 255, 255));
            _renderer.DrawLucideIcon("folder", dlBtn.X + 17, dlBtn.Y + 15, 14.5f, fx.TextPrimary);
            _renderer.AddHitRegion("sm-downloads", dlBtn, () =>
            {
                HideMenu();
                try { Process.Start("explorer.exe", ConfigManager.GetWindowsDownloadsDirectory()); } catch { }
            });

            var setBtn = new RectangleF(logW - 102, footerTop + 8, 34, 30);
            float setH = Hover("sm-settings", _renderer.IsHovered(setBtn, _mouseX, _mouseY));
            if (setH > 0.01f) _renderer.FillRoundedRect(setBtn, 8, Color.FromArgb((int)(28 * setH), 255, 255, 255));
            _renderer.DrawLucideIcon("settings", setBtn.X + 17, setBtn.Y + 15, 14.5f, fx.TextPrimary);
            _renderer.AddHitRegion("sm-settings", setBtn, () =>
            {
                HideMenu();
                try { _onOpenSettings?.Invoke(); } catch { }
            });

            var pwrBtn = new RectangleF(logW - 62, footerTop + 8, 34, 30);
            float pwrH = Hover("sm-power", _renderer.IsHovered(pwrBtn, _mouseX, _mouseY));
            if (_powerMenuOpen || pwrH > 0.01f)
                _renderer.FillRoundedRect(pwrBtn, 8, Color.FromArgb((int)(_powerMenuOpen ? 44 : 28 * pwrH), 255, 255, 255));
            _renderer.DrawLucideIcon("power", pwrBtn.X + 17, pwrBtn.Y + 15, 14.5f, fx.TextPrimary);
            _renderer.AddHitRegion("sm-power", pwrBtn, () =>
            {
                _powerMenuOpen = !_powerMenuOpen;
                RenderNow();
            });

            if (_powerMenuOpen)
            {
                var pMenu = new RectangleF(logW - 166, footerTop - 134, 142, 128);
                _renderer.FillRoundedRect(pMenu, 12, Color.FromArgb(248, 18, 20, 26));
                _renderer.DrawRoundedRect(pMenu, 12, Color.FromArgb(56, 255, 255, 255), 1.0f);
                var pItems = new (string Label, string Icon, Action Act)[]
                {
                    ("Lock", "lock", () => { HideMenu(); try { LockWorkStation(); } catch { } }),
                    ("Sleep", "moon", () => { HideMenu(); try { Application.SetSuspendState(PowerState.Suspend, false, false); } catch { } }),
                    ("Restart", "refresh-cw", () => { HideMenu(); try { Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } }),
                    ("Shut down", "power", () => { HideMenu(); try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } }),
                };
                for (int pi = 0; pi < pItems.Length; ++pi)
                {
                    var pr = new RectangleF(pMenu.X + 6, pMenu.Y + 6 + pi * 29, pMenu.Width - 12, 27);
                    float ph = Hover($"sm-pwr-{pi}", _renderer.IsHovered(pr, _mouseX, _mouseY));
                    if (ph > 0.01f)
                        _renderer.FillRoundedRect(pr, 7, Color.FromArgb((int)(28 * ph), 255, 255, 255));
                    _renderer.DrawLucideIcon(pItems[pi].Icon, pr.X + 14, pr.Y + 13.5f, 12.5f, fx.TextMuted);
                    _renderer.DrawTextStr(pItems[pi].Label, new RectangleF(pr.X + 28, pr.Y + 4, pr.Width - 32, 18), 9.4f, false, fx.TextPrimary);
                    Action capAct = pItems[pi].Act;
                    _renderer.AddHitRegion($"sm-pwr-{pi}", pr, capAct);
                }
            }

            _renderer.EndLayeredFrame(Handle, Location, 254);
        }

        private void RenderStartGridContent(float logW, float topY, float bottomY, ThemeSpec theme, ThemeSpec fx)
        {
            float y = topY;
            const int cols = 6;
            const float gap = 8.0f;
            float tileW = (logW - 64.0f - (cols - 1) * gap) / cols;
            const float tileH = 74.0f;

            if (_showAllAppsView)
            {
                _renderer.DrawTextStr($"All apps ({_startGridApps.Count})", new RectangleF(32, y + 2, 200, 20), 10.6f, true, fx.TextPrimary);
                var backBtn = new RectangleF(logW - 104, y, 72, 24);
                float bHov = Hover("sm-back-pins", _renderer.IsHovered(backBtn, _mouseX, _mouseY));
                _renderer.FillRoundedRect(backBtn, 12, Color.FromArgb((int)(22 + 24 * bHov), 255, 255, 255));
                _renderer.DrawTextStr("< Back", backBtn, 8.8f, false, fx.TextPrimary, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion("sm-back-pins", backBtn, () => { _showAllAppsView = false; _scrollY = 0; RenderNow(); });
                y += 30.0f;

                float gridTop = y;
                float gridH = Math.Max(70.0f, bottomY - gridTop);
                int allRows = (_startGridApps.Count + cols - 1) / cols;
                float contentH = allRows * (tileH + gap);
                float maxScroll = Math.Max(0.0f, contentH - gridH);
                _scrollY = Math.Clamp(_scrollY, 0.0f, maxScroll);

                Region prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(new RectangleF(28, gridTop, logW - 52, gridH), CombineMode.Replace);
                for (int i = 0; i < _startGridApps.Count; ++i)
                {
                    int col = i % cols, row = i / cols;
                    float tx = 32 + col * (tileW + gap);
                    float ty = gridTop + row * (tileH + gap) - _scrollY;
                    if (ty + tileH < gridTop - 4 || ty > bottomY + 4) continue;
                    DrawBorderlessAppTile(i, _startGridApps[i], new RectangleF(tx, ty, tileW, tileH), theme, fx);
                }
                _renderer.G.Clip = prevClip;

                if (maxScroll > 1.0f)
                {
                    float barH = Math.Max(28.0f, gridH * (gridH / contentH));
                    float barY = gridTop + (_scrollY / maxScroll) * (gridH - barH);
                    _renderer.FillRoundedRect(new RectangleF(logW - 14, barY, 4, barH), 2, Color.FromArgb(88, 255, 255, 255));
                }
                return;
            }

            // Windows 11 Start view: Pinned + All apps pill button
            _renderer.DrawTextStr("Pinned", new RectangleF(32, y + 2, 160, 20), 10.6f, true, fx.TextPrimary);
            var allBtn = new RectangleF(logW - 108, y, 76, 24);
            float aHov = Hover("sm-all-apps", _renderer.IsHovered(allBtn, _mouseX, _mouseY));
            _renderer.FillRoundedRect(allBtn, 12, Color.FromArgb((int)(22 + 24 * aHov), 255, 255, 255));
            _renderer.DrawTextStr("All apps", allBtn, 8.8f, false, fx.TextPrimary, hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("sm-all-apps", allBtn, () => { _showAllAppsView = true; _scrollY = 0; RenderNow(); });
            y += 30.0f;

            int pinCount = Math.Min(18, _startPinned.Count);
            if (pinCount > 0) _selectedIdx = Math.Clamp(_selectedIdx, 0, pinCount - 1);

            for (int i = 0; i < pinCount; ++i)
            {
                int col = i % cols, row = i / cols;
                float tx = 32 + col * (tileW + gap);
                float ty = y + row * (tileH + gap);
                DrawBorderlessAppTile(i, _startPinned[i], new RectangleF(tx, ty, tileW, tileH), theme, fx);
            }

            // Recommended section (2 columns x 3 rows = recent apps + recent files with real icons)
            float recHeaderY = Math.Max(y + 3 * (tileH + gap) + 6.0f, bottomY - 196.0f);
            if (recHeaderY + 66.0f < bottomY)
            {
                _renderer.DrawTextStr("Recommended", new RectangleF(32, recHeaderY, 200, 20), 10.6f, true, fx.TextPrimary);
                float recY = recHeaderY + 28.0f;
                float recColW = (logW - 76.0f) * 0.5f;
                const float recRowH = 46.0f;

                var recItems = new List<(string Name, string Sub, StartAppEntry App, string FilePath)>();
                foreach (var a in _allApps)
                {
                    if (recItems.Count >= 2) break;
                    if (a.RunningApp != null || a.IsStoreApp)
                        recItems.Add((a.Name, "Recently opened", a, ""));
                }
                foreach (var rf in _recentFiles)
                {
                    if (recItems.Count >= 6) break;
                    recItems.Add((rf.Name, FormatRelativeTimeUtc(rf.ModifiedUtc), null, rf.FullPath));
                }

                for (int ri = 0; ri < recItems.Count; ++ri)
                {
                    int rCol = ri % 2, rRow = ri / 2;
                    float rx = 32 + rCol * (recColW + 12.0f);
                    float ry = recY + rRow * (recRowH + 4.0f);
                    if (ry + recRowH > bottomY) break;

                    var rec = recItems[ri];
                    var recR = new RectangleF(rx, ry, recColW, recRowH);
                    float rHov = Hover($"sm-rec-{ri}", _renderer.IsHovered(recR, _mouseX, _mouseY));
                    if (rHov > 0.01f)
                        _renderer.FillRoundedRect(recR, 8, Color.FromArgb((int)(22 * rHov), 255, 255, 255));

                    Bitmap rBmp = rec.App != null ? ResolveEntryIcon(rec.App) : ResolveFileIcon(rec.FilePath);
                    if (rBmp != null)
                    {
                        _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        _renderer.G.DrawImage(rBmp, rx + 8, ry + 8, 28, 28);
                    }
                    else
                    {
                        _renderer.FillRoundedRect(new RectangleF(rx + 8, ry + 9, 26, 26), 6, Color.FromArgb(24, 255, 255, 255));
                        _renderer.DrawLucideIcon(rec.App != null ? "app-window" : "file", rx + 21, ry + 22, 14, fx.TextMuted);
                    }

                    _renderer.DrawTextStr(rec.Name, new RectangleF(rx + 44, ry + 6, recColW - 52, 18), 9.2f, false, fx.TextPrimary);
                    _renderer.DrawTextStr(rec.Sub, new RectangleF(rx + 44, ry + 24, recColW - 52, 14), 8.0f, false, fx.TextMuted);

                    StartAppEntry capApp = rec.App;
                    string fPath = rec.FilePath;
                    _renderer.AddHitRegion($"sm-rec-{ri}", recR, () =>
                    {
                        if (capApp != null) LaunchEntry(capApp);
                        else { try { Process.Start(new ProcessStartInfo(fPath) { UseShellExecute = true }); } catch { } }
                        HideMenu();
                    });
                }
            }
        }

        private static string FormatRelativeTimeUtc(DateTime utc)
        {
            TimeSpan diff = DateTime.UtcNow - utc;
            if (diff.TotalMinutes < 2) return "Just now";
            if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} min ago";
            if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} h ago";
            return $"{(int)diff.TotalDays} d ago";
        }

        private void DrawBorderlessAppTile(int globalIdx, StartAppEntry entry, RectangleF tile, ThemeSpec theme, ThemeSpec fx)
        {
            _tileHits.Add((tile, entry));
            bool isSel = globalIdx == _selectedIdx && !IsSearchMode;
            float hover = Hover($"tile-{globalIdx}", _renderer.IsHovered(tile, _mouseX, _mouseY));
            if (isSel || hover > 0.01f)
            {
                Color bg = isSel
                    ? Color.FromArgb((int)(34 + 16 * hover), theme.Accent.R, theme.Accent.G, theme.Accent.B)
                    : Color.FromArgb((int)(24 * hover), 255, 255, 255);
                _renderer.FillRoundedRect(tile, 12, bg);
                if (isSel)
                    _renderer.DrawRoundedRect(tile, 12, Color.FromArgb(145, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.2f);
            }

            Bitmap icon = ResolveEntryIcon(entry);
            if (icon != null)
            {
                _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                _renderer.G.DrawImage(icon, tile.X + (tile.Width - 36) * 0.5f, tile.Y + 7, 36, 36);
            }
            else
            {
                _renderer.FillRoundedRect(new RectangleF(tile.X + (tile.Width - 34) * 0.5f, tile.Y + 8, 34, 34), 8, Color.FromArgb(24, 255, 255, 255));
                _renderer.DrawLucideIcon("app-window", tile.X + tile.Width * 0.5f, tile.Y + 25, 17, fx.TextMuted);
            }

            if (entry.RunningApp?.Running == true)
                _renderer.FillCircle(tile.X + tile.Width * 0.5f, tile.Y + 45.5f, 2.0f, theme.Accent);

            string label = entry.Name.Length > 15 ? entry.Name.Substring(0, 14) + "\u2026" : entry.Name;
            _renderer.DrawTextStr(label, new RectangleF(tile.X + 4, tile.Y + 48, tile.Width - 8, 20), 9.2f, false, fx.TextPrimary, hAlign: StringAlignment.Center);

            StartAppEntry captured = entry;
            _renderer.AddHitRegion($"start-{globalIdx}", tile, () =>
            {
                LaunchEntry(captured);
                HideMenu();
            });
        }

        private void RenderSpotlightContent(float logW, float topY, float bottomY, ThemeSpec theme, ThemeSpec fx, bool hasQuery)
        {
            float splitX = logW * 0.55f;
            float leftW = splitX - 32.0f;
            float y = topY;

            if (!string.IsNullOrEmpty(_calcResult))
            {
                var calcR = new RectangleF(24, y, logW - 48, 34);
                float chov = Hover("calc-res", _renderer.IsHovered(calcR, _mouseX, _mouseY));
                _renderer.FillRoundedRect(calcR, 10, Color.FromArgb((int)(24 + 24 * chov), theme.Accent.R, theme.Accent.G, theme.Accent.B));
                _renderer.DrawRoundedRect(calcR, 10, Color.FromArgb(80, theme.Accent.R, theme.Accent.G, theme.Accent.B), 1.0f);
                _renderer.DrawTextStr($"= {_calcResult}", new RectangleF(calcR.X + 14, calcR.Y + 5, calcR.Width - 150, 24), 12.2f, true, fx.TextPrimary, mono: true);
                _renderer.DrawTextStr(string.IsNullOrEmpty(_calcCopiedFlash) ? "Enter or click to copy" : _calcCopiedFlash,
                    new RectangleF(calcR.Right - 152, calcR.Y + 8, 138, 18), 8.6f, false, fx.TextMuted, hAlign: StringAlignment.Far);
                _renderer.AddHitRegion("calc-copy", calcR, () =>
                {
                    try { Clipboard.SetText(_calcResult); _calcCopiedFlash = "Copied"; } catch { }
                    RenderNow();
                });
                y += 42.0f;
            }

            if (!hasQuery)
            {
                _renderer.DrawTextStr("Top apps", new RectangleF(24, y, leftW, 18), 10.2f, true, fx.TextPrimary);
                _renderer.DrawTextStr("Quick settings", new RectangleF(splitX + 14, y, logW - splitX - 38, 18), 10.2f, true, fx.TextPrimary);
                y += 26.0f;

                if (_searchResults.Count > 0) _selectedIdx = Math.Clamp(_selectedIdx, 0, _searchResults.Count - 1);
                float listH = Math.Max(60.0f, bottomY - y);
                float rowH = 38.0f;
                float contentH = _searchResults.Count * (rowH + 3);
                float maxScroll = Math.Max(0.0f, contentH - listH);
                _scrollY = Math.Clamp(_scrollY, 0.0f, maxScroll);

                Region prevClip = _renderer.G.Clip;
                _renderer.G.SetClip(new RectangleF(22, y, leftW + 4, listH), CombineMode.Replace);
                for (int i = 0; i < _searchResults.Count; ++i)
                {
                    float ry = y + i * (rowH + 3) - _scrollY;
                    if (ry + rowH < y - 4 || ry > bottomY + 4) continue;
                    var item = _searchResults[i];
                    var rowR = new RectangleF(24, ry, leftW, rowH);
                    if (item.App != null) _tileHits.Add((rowR, item.App));
                    DrawSpotlightRow(i, item, rowR, theme, fx, isBest: false);
                }
                _renderer.G.Clip = prevClip;

                var cmds = BuildQuickCommands();
                float qy = y;
                for (int qi = 0; qi < Math.Min(8, cmds.Count); ++qi)
                {
                    if (qy + 38 > bottomY) break;
                    var cmd = cmds[qi];
                    var cr = new RectangleF(splitX + 14, qy, logW - splitX - 38, 34);
                    float cH = Hover($"sqa-{qi}", _renderer.IsHovered(cr, _mouseX, _mouseY));
                    _renderer.FillRoundedRect(cr, 8, Color.FromArgb((int)(10 + 22 * cH), 255, 255, 255));
                    _renderer.DrawLucideIcon(cmd.Icon, cr.X + 18, cr.Y + 17, 14, fx.TextPrimary);
                    _renderer.DrawTextStr(cmd.Title, new RectangleF(cr.X + 36, cr.Y + 7, cr.Width - 46, 20), 9.6f, false, fx.TextPrimary);
                    Action capAct = cmd.Act;
                    _renderer.AddHitRegion($"sqa-{qi}", cr, capAct);
                    qy += 38.0f;
                }
                return;
            }

            // Categorized Windows 11 Search results on left + floating detail card on right
            if (_searchResults.Count > 0) _selectedIdx = Math.Clamp(_selectedIdx, 0, _searchResults.Count - 1);

            var layoutRows = new List<(bool IsHeader, string Header, int Index, float RelY, float RowH)>();
            float curRelY = 0.0f;
            string activeSection = null;
            for (int i = 0; i < _searchResults.Count; ++i)
            {
                string sec = string.IsNullOrEmpty(_searchResults[i].Section) ? _searchResults[i].Category : _searchResults[i].Section;
                if (!string.Equals(sec, activeSection, StringComparison.Ordinal))
                {
                    if (activeSection != null) curRelY += 8.0f;
                    activeSection = sec;
                    layoutRows.Add((true, sec, -1, curRelY, 24.0f));
                    curRelY += 26.0f;
                }
                bool isBestRow = string.Equals(sec, "Best match", StringComparison.Ordinal);
                float rH = isBestRow ? 54.0f : 34.0f;
                layoutRows.Add((false, sec, i, curRelY, rH));
                curRelY += rH + 2.0f;
            }

            float availH = Math.Max(60.0f, bottomY - y);
            float maxSc = Math.Max(0.0f, curRelY - availH);
            _scrollY = Math.Clamp(_scrollY, 0.0f, maxSc);

            Region clipPrev = _renderer.G.Clip;
            _renderer.G.SetClip(new RectangleF(20, y, leftW + 8, availH), CombineMode.Replace);
            foreach (var entry in layoutRows)
            {
                float ry = y + entry.RelY - _scrollY;
                if (ry + entry.RowH < y - 4 || ry > bottomY + 4) continue;
                if (entry.IsHeader)
                {
                    _renderer.DrawTextStr(entry.Header, new RectangleF(26, ry + 2, leftW - 6, 20), 9.8f, true, fx.TextPrimary);
                }
                else
                {
                    var item = _searchResults[entry.Index];
                    var rowR = new RectangleF(24, ry, leftW, entry.RowH);
                    if (item.App != null) _tileHits.Add((rowR, item.App));
                    bool isBestRow = string.Equals(entry.Header, "Best match", StringComparison.Ordinal);
                    DrawSpotlightRow(entry.Index, item, rowR, theme, fx, isBest: isBestRow);
                }
            }
            _renderer.G.Clip = clipPrev;

            if (_searchResults.Count > 0)
            {
                float cardW = logW - splitX - 36.0f;
                float cardH = Math.Min(316.0f, Math.Max(220.0f, bottomY - y - 10.0f));
                DrawSpotlightInspector(_searchResults[_selectedIdx], new RectangleF(splitX + 12, y + 6, cardW, cardH), theme, fx);
            }
        }

        private void DrawSpotlightRow(int idx, SearchResultItem item, RectangleF rowR, ThemeSpec theme, ThemeSpec fx, bool isBest)
        {
            bool isSel = idx == _selectedIdx;
            float hover = Hover($"sr-{idx}", _renderer.IsHovered(rowR, _mouseX, _mouseY));
            if (isBest || isSel || hover > 0.01f)
            {
                int bgAlpha = isSel ? (int)(30 + 10 * hover) : (isBest ? (int)(18 + 12 * hover) : (int)(18 * hover));
                _renderer.FillRoundedRect(rowR, 8, Color.FromArgb(bgAlpha, 255, 255, 255));
                if (isSel && !isBest)
                    _renderer.DrawRoundedRect(rowR, 8, Color.FromArgb(52, 255, 255, 255), 1.0f);
                else if (isBest)
                    _renderer.DrawRoundedRect(rowR, 8, Color.FromArgb(isSel ? 54 : 26, 255, 255, 255), 1.0f);
            }

            if (isBest)
            {
                DrawSearchItemIcon(item, new RectangleF(rowR.X + 12, rowR.Y + 11, 32, 32), 18.0f, theme);
                _renderer.DrawTextStr(item.Title, new RectangleF(rowR.X + 54, rowR.Y + 9, rowR.Width - 64, 19), 10.2f, true, fx.TextPrimary);
                _renderer.DrawTextStr(item.Subtitle, new RectangleF(rowR.X + 54, rowR.Y + 29, rowR.Width - 64, 15), 8.4f, false, fx.TextMuted);
            }
            else
            {
                DrawSearchItemIcon(item, new RectangleF(rowR.X + 10, rowR.Y + (rowR.Height - 20) * 0.5f, 20, 20), 14.0f, theme);
                _renderer.DrawTextStr(item.Title, new RectangleF(rowR.X + 38, rowR.Y + (rowR.Height - 18) * 0.5f, rowR.Width - 46, 18), 9.4f, isSel, fx.TextPrimary);
            }

            SearchResultItem capItem = item;
            _renderer.AddHitRegion($"sr-{idx}", rowR, () =>
            {
                ExecuteSearchResult(capItem);
            });
        }

        private void DrawSpotlightInspector(SearchResultItem item, RectangleF card, ThemeSpec theme, ThemeSpec fx)
        {
            if (item == null || card.Width < 120 || card.Height < 120) return;

            _renderer.FillRoundedRect(card, 10, Color.FromArgb(theme.IsLight ? 165 : 96, theme.IsLight ? 250 : 255, theme.IsLight ? 250 : 255, theme.IsLight ? 252 : 255));
            _renderer.DrawRoundedRect(card, 10, Color.FromArgb(theme.IsLight ? 46 : 52, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255), 1.0f);

            float cx = card.X + card.Width * 0.5f;
            float y = card.Y + 22.0f;

            DrawSearchItemIcon(item, new RectangleF(cx - 26, y, 52, 52), 28.0f, theme);
            y += 62.0f;

            _renderer.DrawTextStr(item.Title, new RectangleF(card.X + 14, y, card.Width - 28, 22), 11.8f, true, fx.TextPrimary, hAlign: StringAlignment.Center);
            y += 22.0f;
            _renderer.DrawTextStr(item.Subtitle, new RectangleF(card.X + 14, y, card.Width - 28, 18), 8.8f, false, fx.TextMuted, hAlign: StringAlignment.Center);
            y += 28.0f;

            _renderer.DrawLine(card.X + 16, y, card.Right - 16, y, Color.FromArgb(24, 255, 255, 255), 1.0f);
            y += 10.0f;

            void ActionRow(string id, string label, Action onClick)
            {
                if (y + 34 > card.Bottom - 6) return;
                var br = new RectangleF(card.X + 12, y, card.Width - 24, 32);
                float bh = Hover(id, _renderer.IsHovered(br, _mouseX, _mouseY));
                if (bh > 0.01f)
                    _renderer.FillRoundedRect(br, 6, Color.FromArgb((int)(22 * bh), 255, 255, 255));
                _renderer.DrawTextStr(label, br, 9.4f, false, fx.TextPrimary, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion(id, br, onClick);
                y += 34.0f;
            }

            ActionRow("sp-open", "Open", () => ExecuteSearchResult(item));

            if (item.Kind == SearchResultKind.App && item.App != null)
            {
                var app = item.App;
                bool isPinnedStart = IsEntryPinnedToStart(app);
                ActionRow("sp-pinst", isPinnedStart ? "Unpin from Start" : "Pin to Start", () =>
                {
                    TogglePinToStart(app);
                    RenderNow();
                });

                TaskbarApp pinTarget = app.RunningApp ?? new TaskbarApp
                {
                    Label = app.Name,
                    LaunchPath = app.LaunchPath,
                    AppUserModelId = app.AppsFolderId,
                    ExePath = app.LaunchPath,
                    Accent = app.Accent
                };
                if (TaskbarApps.CanPinOrUnpin(pinTarget))
                {
                    bool isPinnedTb = TaskbarApps.IsPinnedApp(pinTarget);
                    ActionRow("sp-pin", isPinnedTb ? "Unpin from taskbar" : "Pin to taskbar", () =>
                    {
                        if (isPinnedTb) TaskbarApps.UnpinApp(_state, pinTarget);
                        else TaskbarApps.PinApp(_state, pinTarget);
                        AuxiliaryWindows.UpdateBottomTaskbar(_state);
                        HideMenu();
                    });
                }

                if (!string.IsNullOrWhiteSpace(app.LaunchPath) && File.Exists(app.LaunchPath))
                {
                    string lp = app.LaunchPath;
                    ActionRow("sp-admin", "Run as administrator", () =>
                    {
                        try { Process.Start(new ProcessStartInfo(lp) { UseShellExecute = true, Verb = "runas" }); } catch { }
                        HideMenu();
                    });
                }

                ActionRow("sp-uninst", "Uninstall", () =>
                {
                    HideMenu();
                    try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); } catch { }
                });
            }
            else if (item.Kind == SearchResultKind.File && !string.IsNullOrWhiteSpace(item.FilePath))
            {
                string fp = item.FilePath;
                ActionRow("sp-floc", "Open file location", () =>
                {
                    try { if (File.Exists(fp)) Process.Start("explorer.exe", $"/select,\"{fp}\""); } catch { }
                    HideMenu();
                });
            }
        }

        private static Color MixColor(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return Color.FromArgb(a.A,
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        private void ExecuteSearchResult(SearchResultItem item)
        {
            if (item == null) return;
            if (item.Kind == SearchResultKind.App && item.App != null)
            {
                LaunchEntry(item.App);
                HideMenu();
            }
            else if (item.Kind == SearchResultKind.File && !string.IsNullOrWhiteSpace(item.FilePath))
            {
                try { Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); } catch { }
                HideMenu();
            }
            else if (item.Kind == SearchResultKind.Command || item.Kind == SearchResultKind.Settings)
            {
                item.CustomRun?.Invoke();
            }
            else if (item.Kind == SearchResultKind.Web && !string.IsNullOrWhiteSpace(item.WebUrl))
            {
                try { Process.Start(new ProcessStartInfo(item.WebUrl) { UseShellExecute = true }); } catch { }
                HideMenu();
            }
        }

        protected override bool ShowWithoutActivation => false;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        private static void LaunchEntry(StartAppEntry entry)
        {
            if (entry == null) return;
            if (entry.RunningApp != null)
            {
                TaskbarApps.Activate(entry.RunningApp);
            }
            else if (!string.IsNullOrWhiteSpace(entry.LaunchPath))
            {
                try { Process.Start(new ProcessStartInfo(entry.LaunchPath) { UseShellExecute = true }); } catch { }
            }
            else if (!string.IsNullOrWhiteSpace(entry.AppsFolderId))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{entry.AppsFolderId}") { UseShellExecute = true }); } catch { }
            }
        }

        private void EnsureSelectedTileVisible()
        {
            float logH = Height / Math.Clamp(_dpiScale, 1.0f, 2.5f);
            float footerTop = logH - 50.0f;
            float bottomY = footerTop - 8.0f;
            if (IsSearchMode || !string.IsNullOrEmpty(_searchQuery))
            {
                if (_searchResults.Count == 0) return;
                float yTop = 96.0f + (!string.IsNullOrEmpty(_calcResult) ? 42.0f : 0.0f);
                float availH = Math.Max(60.0f, bottomY - yTop);
                float itemStride = (!string.IsNullOrEmpty(_searchQuery) ? 44.0f : 40.0f);
                float rowTop = _selectedIdx * itemStride;
                float rowBot = rowTop + itemStride;
                if (rowTop < _scrollY) _scrollY = rowTop;
                else if (rowBot > _scrollY + availH) _scrollY = rowBot - availH;
                return;
            }

            if (_showAllAppsView)
            {
                const int cols = 6;
                const float tileH = 74.0f, gap = 8.0f;
                float gridTop = 80.0f + 30.0f;
                float gridH = Math.Max(70.0f, bottomY - gridTop);
                int row = Math.Max(0, _selectedIdx) / cols;
                float rTop = row * (tileH + gap);
                float rBot = rTop + tileH;
                if (rTop < _scrollY) _scrollY = rTop;
                else if (rBot > _scrollY + gridH) _scrollY = rBot - gridH;
                return;
            }

            _scrollY = 0.0f;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Return || k == Keys.Escape)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                if (AuxiliaryWindows.WasSyntheticEscRecent(400) || (Environment.TickCount64 - _openedMs < 350))
                {
                    e.Handled = true;
                    return;
                }
                if (!string.IsNullOrEmpty(_searchQuery))
                {
                    _searchQuery = "";
                    _querySelectedAll = false;
                    _searchFocused = true;
                    _caretBlinkStartMs = Environment.TickCount64;
                    _lastCaretVisible = true;
                    ApplyFilter();
                    RenderNow();
                }
                else
                {
                    HideMenu();
                }
                e.Handled = true;
                return;
            }
            if (e.Control && e.KeyCode == Keys.A)
            {
                _querySelectedAll = _searchQuery.Length > 0;
                RenderNow();
                e.Handled = true;
                return;
            }
            if (e.Control && e.KeyCode == Keys.V)
            {
                try
                {
                    string paste = Clipboard.GetText()?.Replace("\r", " ").Replace("\n", " ").Trim() ?? "";
                    if (!string.IsNullOrEmpty(paste))
                    {
                        _searchQuery = _querySelectedAll ? paste : (_searchQuery + paste);
                        if (_searchQuery.Length > 48) _searchQuery = _searchQuery.Substring(0, 48);
                        _querySelectedAll = false;
                        _searchFocused = true;
                        _caretBlinkStartMs = Environment.TickCount64;
                        _lastCaretVisible = true;
                        ApplyFilter();
                        RenderNow();
                    }
                }
                catch { }
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Back)
            {
                if (_querySelectedAll || _searchQuery.Length <= 1) _searchQuery = "";
                else _searchQuery = _searchQuery.Substring(0, _searchQuery.Length - 1);
                _querySelectedAll = false;
                _searchFocused = true;
                _caretBlinkStartMs = Environment.TickCount64;
                _lastCaretVisible = true;
                ApplyFilter();
                RenderNow();
                e.Handled = true;
                return;
            }
            bool spotlightActive = IsSearchMode || !string.IsNullOrEmpty(_searchQuery);
            int totalNavCount = spotlightActive
                ? _searchResults.Count
                : (_showAllAppsView ? _startGridApps.Count : Math.Min(18, _startPinned.Count));
            if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && totalNavCount > 0)
            {
                int delta = spotlightActive
                    ? (e.KeyCode == Keys.Up ? -1 : (e.KeyCode == Keys.Down ? 1 : 0))
                    : (e.KeyCode == Keys.Left ? -1 : (e.KeyCode == Keys.Right ? 1 : (e.KeyCode == Keys.Up ? -6 : 6)));
                if (delta != 0)
                {
                    _selectedIdx = Math.Clamp(_selectedIdx + delta, 0, totalNavCount - 1);
                    EnsureSelectedTileVisible();
                    RenderNow();
                }
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                if (!string.IsNullOrEmpty(_calcResult) && (_searchResults.Count == 0 || _searchQuery.TrimStart().StartsWith('=')))
                {
                    try { Clipboard.SetText(_calcResult); _calcCopiedFlash = "Copied"; } catch { }
                    RenderNow();
                    return;
                }
                if (spotlightActive && _searchResults.Count > 0)
                {
                    ExecuteSearchResult(_searchResults[Math.Clamp(_selectedIdx, 0, _searchResults.Count - 1)]);
                }
                else if (!spotlightActive && totalNavCount > 0)
                {
                    int idx = Math.Clamp(_selectedIdx, 0, totalNavCount - 1);
                    var entry = _showAllAppsView ? _startGridApps[idx] : _startPinned[idx];
                    LaunchEntry(entry);
                    HideMenu();
                }
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsControl(e.KeyChar) && _searchQuery.Length < 48)
            {
                if (_querySelectedAll) { _searchQuery = ""; _querySelectedAll = false; }
                _searchQuery += e.KeyChar;
                _searchFocused = true;
                _caretBlinkStartMs = Environment.TickCount64;
                _lastCaretVisible = true;
                ApplyFilter();
                RenderNow();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollY = Math.Max(0.0f, _scrollY - (e.Delta / Math.Clamp(_dpiScale, 1.0f, 2.5f)) * 0.5f);
            RenderNow();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float dpi = Math.Clamp(_dpiScale, 1.0f, 2.5f);
            _mouseX = e.X / dpi;
            _mouseY = e.Y / dpi;
            string hit = _renderer.HoverId(_mouseX, _mouseY) ?? "";
            if (!string.Equals(hit, _lastHoverHitKey, StringComparison.Ordinal))
            {
                _lastHoverHitKey = hit;
                Cursor = string.Equals(hit, "sm-searchbox", StringComparison.Ordinal) ? Cursors.IBeam : Cursors.Default;
                RenderNow();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float dpi = Math.Clamp(_dpiScale, 1.0f, 2.5f);
            _mouseX = e.X / dpi;
            _mouseY = e.Y / dpi;
            if (e.Button == MouseButtons.Right)
            {
                foreach (var item in _tileHits)
                {
                    if (item.Rect.Contains(_mouseX, _mouseY))
                    {
                        ShowStartAppContextMenu(item.Entry, PointToScreen(e.Location));
                        return;
                    }
                }
                return;
            }
            bool handled = false;
            try { handled = _renderer.DispatchClick(_mouseX, _mouseY); } catch { }
            if (handled)
            {
                if (!IsDisposed && Visible) RenderNow();
            }
            else
            {
                bool changed = _powerMenuOpen || _querySelectedAll;
                _powerMenuOpen = false;
                _querySelectedAll = false;
                ForceForegroundFocus();
                if (changed && !IsDisposed && Visible) RenderNow();
            }
        }

        private void ShowStartAppContextMenu(StartAppEntry entry, Point screenPt)
        {
            if (entry == null) return;
            _ctxMenu ??= new TaskbarContextMenuForm(_state);
            var menuItems = new List<TaskbarMenuItemSpec>
            {
                new()
                {
                    Label = "Open",
                    Icon = "open",
                    OnClick = () =>
                    {
                        LaunchEntry(entry);
                        HideMenu();
                    }
                }
            };
            if (!string.IsNullOrWhiteSpace(entry.LaunchPath))
            {
                menuItems.Add(new TaskbarMenuItemSpec
                {
                    Label = "Run as administrator",
                    Icon = "open",
                    OnClick = () =>
                    {
                        try { Process.Start(new ProcessStartInfo(entry.LaunchPath) { UseShellExecute = true, Verb = "runas" }); } catch { }
                        HideMenu();
                    }
                });
                menuItems.Add(new TaskbarMenuItemSpec
                {
                    Label = "Open file location",
                    Icon = "folder",
                    OnClick = () =>
                    {
                        try
                        {
                            if (File.Exists(entry.LaunchPath))
                                Process.Start("explorer.exe", $"/select,\"{entry.LaunchPath}\"");
                        }
                        catch { }
                        HideMenu();
                    }
                });
            }
            bool isPinnedStart = IsEntryPinnedToStart(entry);
            menuItems.Add(new TaskbarMenuItemSpec
            {
                Label = isPinnedStart ? "Unpin from Start" : "Pin to Start",
                Icon = isPinnedStart ? "unpin" : "pin",
                OnClick = () =>
                {
                    TogglePinToStart(entry);
                    RenderNow();
                }
            });
            TaskbarApp pinTarget = entry.RunningApp ?? new TaskbarApp
            {
                Label = entry.Name,
                LaunchPath = entry.LaunchPath,
                AppUserModelId = entry.AppsFolderId,
                ExePath = entry.LaunchPath,
                Accent = entry.Accent
            };
            if (TaskbarApps.CanPinOrUnpin(pinTarget))
            {
                bool isPinned = TaskbarApps.IsPinnedApp(pinTarget);
                menuItems.Add(new TaskbarMenuItemSpec
                {
                    Label = isPinned ? "Unpin from taskbar" : "Pin to taskbar",
                    Icon = isPinned ? "unpin" : "pin",
                    OnClick = () =>
                    {
                        if (isPinned) TaskbarApps.UnpinApp(_state, pinTarget);
                        else TaskbarApps.PinApp(_state, pinTarget);
                        AuxiliaryWindows.UpdateBottomTaskbar(_state);
                        HideMenu();
                    }
                });
            }
            _contextMenuOpen = true;
            _ctxMenu.ShowMenu(menuItems, screenPt.X, screenPt.Y, Math.Clamp(_dpiScale, 1.0f, 2.5f), onDismissed: () => _contextMenuOpen = false);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_contextMenuOpen || IsDisposed || !Visible) return;
            IntPtr fg = GetForegroundWindow();
            if (fg == Handle || (_dwmBacking.IsHandleCreated && fg == _dwmBacking.Handle) ||
                (_ctxMenu != null && !_ctxMenu.IsDisposed && _ctxMenu.IsHandleCreated && fg == _ctxMenu.Handle))
                return;
            long ageMs = Environment.TickCount64 - _openedMs;
            if (ageMs < 550)
            {
                bool clickedOutside = (Control.MouseButtons & (MouseButtons.Left | MouseButtons.Right)) != 0
                                      && !Bounds.Contains(Cursor.Position);
                if (!clickedOutside || ageMs < 180)
                {
                    try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) ForceForegroundFocus(); })); } catch { }
                    return;
                }
            }
            HideMenu();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _ctxMenu?.Dispose();
                _dwmBacking.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Detachable drawers: synced lyrics, movable stream chat
    // ========================================================================
    public sealed class DrawerForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly int _kind;
        private readonly LiquidGlassRenderer _renderer = new();
        private bool _dragging;
        private int _offX, _offY;

        public DrawerForm(GlobalAppState state, int kind)
        {
            _state = state;
            _kind = kind;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            int scrW = Screen.PrimaryScreen?.Bounds.Width ?? 1920;
            Bounds = kind == 1
                ? new Rectangle(scrW - 340, 90, 310, 210)
                : new Rectangle((scrW - 400) / 2, 244, 400, 210);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // NOACTIVATE: never steals game focus
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            var box = new RectangleF(2, 2, Width - 4, Height - 4);
            _renderer.FillRoundedRect(box, 18, theme.IsGlass ? Color.FromArgb(238, 14, 16, 22) : theme.Fill);
            _renderer.DrawRoundedRect(box, 18, theme.Edge, 1.0f);

            if (_kind == 0)
            {
                _renderer.DrawTextStr("Synced Lyrics (LRCLIB)", new RectangleF(16, 12, Width - 32, 22), 12.5f, true, theme.Accent, hAlign: StringAlignment.Center);
                string body = _state.Media.HasSession
                    ? $"Playing: {_state.Media.Title} - {_state.Media.Artist}"
                    : "Play a track to display synchronized time-coded lyrics.";
                _renderer.DrawTextStr(body, new RectangleF(16, 48, Width - 32, Height - 64), 12.0f, false, theme.TextMuted, hAlign: StringAlignment.Center, noWrap: false);
            }
            else
            {
                string title = "LIVE CHAT DRAWER";
                float titleW = title.Length * 7.6f;
                float groupX = (Width - (12.0f + 8.0f + titleW)) * 0.5f;
                _renderer.FillCircle(groupX + 5.0f, 22.0f, 4.5f, Color.FromArgb(255, 255, 69, 58));
                _renderer.DrawTextStr(title, new RectangleF(groupX + 16.0f, 11.0f, titleW + 24.0f, 22.0f), 11.5f, true, Color.FromArgb(255, 255, 69, 58));
                string msg = _state.ChatMessages.Count > 0
                    ? $"{_state.ChatMessages[0].Username}: {_state.ChatMessages[0].Message}"
                    : "Connected \u00B7 Waiting for new Twitch / YouTube messages...";
                _renderer.DrawTextStr(msg, new RectangleF(18, 48, Width - 36, Height - 64), 11.5f, false, theme.TextMuted, hAlign: StringAlignment.Center, noWrap: false);
            }

            _renderer.EndLayeredFrame(Handle, Location, 248);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Point pt = Cursor.Position;
                _offX = pt.X - Left;
                _offY = pt.Y - Top;
                _dragging = true;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point pt = Cursor.Position;
                Location = new Point(pt.X - _offX, pt.Y - _offY);
                RenderNow();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _renderer.Dispose();
            base.Dispose(disposing);
        }
    }
}
