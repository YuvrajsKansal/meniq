using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPixel.Core;
using OpenPixel.Rendering;

namespace OpenPixel.Services
{
    /// <summary>
    /// Exact 1:1 iOS / iPadOS Liquid Glass Web App (PWA) for meniq Link,
    /// served directly by meniq PC over local Wi-Fi, USB Tether, or HTTPS Tunnel at /ios.
    /// Reuses LocalNetworkServers + MeniqLinkProtocol for real-time WebSocket clipboard,
    /// bidirectional file shelf transfers, media, trackpad, apps, modes, and power control.
    /// </summary>
    public static class IosDeckWebApp
    {
        private static readonly object SessionLock = new();
        private static readonly HashSet<string> AuthorizedTokens = new(StringComparer.Ordinal);

        public static string BuildIosUrl(GlobalAppState state)
            => LocalNetworkServers.BuildPhoneLinkUrl(state);

        public static bool IsIssuedSessionToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return false;
            lock (SessionLock) return AuthorizedTokens.Contains(tok);
        }

        private static bool IsAuthorized(GlobalAppState state, string remoteIp, Dictionary<string, string> queryParams, out string issuedToken)
        {
            issuedToken = "";
            if (remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1")
                return true;

            string permTok = LocalNetworkServers.EnsurePhoneLinkToken(state);
            if (queryParams.TryGetValue("token", out string urlTok) && !string.IsNullOrEmpty(urlTok))
            {
                if (string.Equals(urlTok, permTok, StringComparison.Ordinal))
                {
                    issuedToken = urlTok;
                    return true;
                }
            }

            if (queryParams.TryGetValue("tok", out string tok) && !string.IsNullOrEmpty(tok))
            {
                if (string.Equals(tok, permTok, StringComparison.Ordinal)) return true;
                lock (SessionLock)
                {
                    if (AuthorizedTokens.Contains(tok)) return true;
                }
            }

            if (queryParams.TryGetValue("pin", out string pin) && !string.IsNullOrWhiteSpace(pin))
            {
                string expectedPin = LocalNetworkServers.EnsurePhonePairingPin(state);
                if (!string.IsNullOrWhiteSpace(expectedPin) &&
                    string.Equals(pin.Trim(), expectedPin.Trim(), StringComparison.Ordinal))
                {
                    issuedToken = permTok;
                    return true;
                }
            }

            if (queryParams.TryGetValue("_cookieTok", out string cTok) && !string.IsNullOrEmpty(cTok))
            {
                if (string.Equals(cTok, permTok, StringComparison.Ordinal))
                {
                    issuedToken = cTok;
                    return true;
                }
                lock (SessionLock)
                {
                    if (AuthorizedTokens.Contains(cTok)) return true;
                }
            }

            return false;
        }

        public static bool TryHandleRequest(
            GlobalAppState state,
            string path,
            Dictionary<string, string> queryParams,
            string remoteIp,
            out (string Status, string ContentType, byte[] Body, string ExtraHeaders) response)
        {
            response = default;
            if (!path.Equals("/ios", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("/ios/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (path.Equals("/ios/manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                string tokQ = queryParams.TryGetValue("token", out string tq1) && !string.IsNullOrEmpty(tq1)
                    ? tq1.Trim()
                    : (queryParams.TryGetValue("tok", out string tq) ? tq.Trim() : "");
                string startUrl = string.IsNullOrEmpty(tokQ) ? "/ios" : $"/ios?token={Uri.EscapeDataString(tokQ)}";
                string manifest = JsonSerializer.Serialize(new
                {
                    name = "meniq Link",
                    short_name = "meniq",
                    start_url = startUrl,
                    display = "standalone",
                    background_color = "#090A0D",
                    theme_color = "#090A0D",
                    orientation = "portrait",
                    icons = new[]
                    {
                        new { src = "/ios/icon.svg", sizes = "any", type = "image/svg+xml", purpose = "any maskable" }
                    }
                });
                response = ("200 OK", "application/manifest+json", Encoding.UTF8.GetBytes(manifest), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/icon.svg", StringComparison.OrdinalIgnoreCase))
            {
                const string svg = @"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 512 512'>
  <defs><linearGradient id='g' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='#12141C'/><stop offset='100%' stop-color='#08090D'/></linearGradient></defs>
  <rect width='512' height='512' rx='116' fill='url(#g)'/>
  <path d='M104 344 C104 188 188 156 238 242 C264 288 286 286 312 242 C360 158 408 192 408 344' fill='none' stroke='#F4F6FA' stroke-width='46' stroke-linecap='round' stroke-linejoin='round'/>
  <path d='M196 196 C234 252 278 252 316 196' fill='none' stroke='#2BE4EA' stroke-width='18' stroke-linecap='round'/>
</svg>";
                response = ("200 OK", "image/svg+xml", Encoding.UTF8.GetBytes(svg), "");
                return true;
            }

            if (path.Equals("/ios", StringComparison.OrdinalIgnoreCase))
            {
                IsAuthorized(state, remoteIp, queryParams, out string initialToken);
                if (string.IsNullOrEmpty(initialToken) && (remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1"))
                    initialToken = LocalNetworkServers.EnsurePhoneLinkToken(state);
                bool isLocal = remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1";
                string extra = "Cache-Control: no-store\r\n";
                if (!string.IsNullOrEmpty(initialToken))
                    extra += $"Set-Cookie: meniq_tok={Uri.EscapeDataString(initialToken)}; Path=/; Max-Age=31536000; SameSite=Lax\r\n";
                string html = BuildIosHtml(Environment.MachineName, initialToken, isLocal);
                response = ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), extra);
                return true;
            }

            if (path.Equals("/ios/api/pair", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAuthorized(state, remoteIp, queryParams, out string tok))
                {
                    if (string.IsNullOrEmpty(tok)) tok = LocalNetworkServers.EnsurePhoneLinkToken(state);
                    string json = JsonSerializer.Serialize(new { ok = true, token = tok, pcName = Environment.MachineName });
                    string extra = $"Cache-Control: no-store\r\nSet-Cookie: meniq_tok={Uri.EscapeDataString(tok)}; Path=/; Max-Age=31536000; SameSite=Lax\r\n";
                    response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), extra);
                }
                else
                {
                    response = ("401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid 6-digit PIN\"}"), "");
                }
                return true;
            }

            if (!IsAuthorized(state, remoteIp, queryParams, out _))
            {
                response = ("401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"needPin\":true}"), "");
                return true;
            }

            if (path.Equals("/ios/api/state", StringComparison.OrdinalIgnoreCase))
            {
                string json = BuildStateJson(state);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/pad", StringComparison.OrdinalIgnoreCase))
            {
                string act = queryParams.TryGetValue("a", out string a) ? a : "";
                int.TryParse(queryParams.TryGetValue("dx", out string sdx) ? sdx : "0", out int dx);
                int.TryParse(queryParams.TryGetValue("dy", out string sdy) ? sdy : "0", out int dy);
                string txt = queryParams.TryGetValue("text", out string tx) ? tx : "";
                LocalNetworkServers.ExecutePadCommand(act, dx, dy, txt);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/otp", StringComparison.OrdinalIgnoreCase))
            {
                string raw = queryParams.TryGetValue("text", out string t) ? t : (queryParams.TryGetValue("code", out string c) ? c : "");
                string src = queryParams.TryGetValue("sender", out string sn) ? sn : (queryParams.TryGetValue("from", out string f) ? f : "iPhone");
                string via = queryParams.TryGetValue("source", out string vs) ? vs : "SMS / Mail";
                bool copied = HandleOtpOrNotify(state, src, via, raw, isOtp: true);
                string json = JsonSerializer.Serialize(new { ok = true, copied });
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/notify", StringComparison.OrdinalIgnoreCase))
            {
                string title = queryParams.TryGetValue("title", out string t) ? t : (queryParams.TryGetValue("app", out string ap) ? ap : "iPhone");
                string body = queryParams.TryGetValue("body", out string b) ? b : (queryParams.TryGetValue("text", out string tx) ? tx : "");
                HandleOtpOrNotify(state, title, "iPhone", body, isOtp: false);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/action", StringComparison.OrdinalIgnoreCase))
            {
                string cmd = queryParams.TryGetValue("cmd", out string c) ? c : "";
                string val = queryParams.TryGetValue("val", out string v) ? v : "";
                string extra = queryParams.TryGetValue("extra", out string ex) ? ex : "";
                var (ok, err) = HandleAction(state, cmd, val, extra);
                string json = ok
                    ? "{\"ok\":true}"
                    : JsonSerializer.Serialize(new { ok = false, error = err });
                response = (ok ? "200 OK" : "400 Bad Request", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            response = ("404 Not Found", "text/plain", Encoding.UTF8.GetBytes("Not found"), "");
            return true;
        }

        private static bool HandleOtpOrNotify(GlobalAppState state, string sender, string source, string text, bool isOtp)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string code = "";
            var m = Regex.Match(text, @"\b\d{4,8}\b");
            if (m.Success) code = m.Value;

            if (isOtp || !string.IsNullOrEmpty(code))
            {
                string copyVal = !string.IsNullOrEmpty(code) ? code : text.Trim();
                string safeSender = string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim();
                string headerLabel = (!string.IsNullOrEmpty(source) && !safeSender.Equals(source, StringComparison.OrdinalIgnoreCase))
                    ? $"{safeSender} \u00B7 {source}"
                    : safeSender;

                bool copiedNow = SetClipboardSta(copyVal, waitMs: 450);
                long nowMs = ConfigManager.GetTickMs();
                lock (state.SyncRoot)
                {
                    state.SetToastPreviewImage(null);
                    state.ToastPopupType = TopPopupType.VerificationCode;
                    state.ToastAppName = safeSender;
                    state.ToastTitle = headerLabel;
                    state.ToastSubtitle = string.IsNullOrEmpty(source) ? "Verification code" : source;
                    state.ToastOtpCode = copyVal;
                    state.ToastOtpCopied = true;
                    state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                    state.ToastIsReminder = false;
                    state.ToastStartMs = nowMs;
                    state.ToastExpireMs = nowMs + 14_000;
                    state.ToastActive = true;
                }
                WindowsSystemHooks.PushNotification(
                    state,
                    safeSender,
                    $"{headerLabel} \u00B7 {copyVal}",
                    copiedNow ? "Copied to clipboard automatically" : "Verification code received from phone",
                    Color.FromArgb(255, 48, 209, 88),
                    processId: 0,
                    showNotchToast: false);
                WindowsSystemHooks.RequestUiWake();
                return copiedNow;
            }

            WindowsSystemHooks.PushNotification(
                state,
                string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim(),
                string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim(),
                text.Trim(),
                Color.FromArgb(255, 88, 166, 255),
                processId: 0,
                showNotchToast: true);
            WindowsSystemHooks.RequestUiWake();
            return false;
        }

        private static bool SetClipboardSta(string text, int waitMs = 300)
        {
            bool ok = false;
            try
            {
                WindowsSystemHooks.SuppressNextClipboardUpdate(1500);
                var th = new System.Threading.Thread(() =>
                {
                    try { System.Windows.Forms.Clipboard.SetText(text); ok = true; } catch { }
                });
                th.SetApartmentState(System.Threading.ApartmentState.STA);
                th.Start();
                if (waitMs > 0) th.Join(waitMs);
            }
            catch { }
            return ok;
        }

        private static (bool Ok, string Error) HandleAction(GlobalAppState state, string cmd, string val, string extra)
        {
            switch (cmd)
            {
                // Media
                case "playpause": WindowsSystemHooks.MediaTogglePlayPause(state); break;
                case "prev": WindowsSystemHooks.MediaPreviousTrack(state); break;
                case "next": WindowsSystemHooks.MediaNextTrack(state); break;
                case "seek":
                    if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sec))
                        WindowsSystemHooks.SeekMediaPosition(state, Math.Max(0.0, sec));
                    break;
                case "mute_out": WindowsSystemHooks.ToggleMasterOutputMute(state, showPopup: true); break;
                case "vol":
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vol))
                        WindowsSystemHooks.SetMasterVolume(state, Math.Clamp(vol, 0, 100), showPopup: true);
                    break;
                case "test_audio":
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                    break;

                // Modes (identical to Android /deck/mode)
                case "gamebar":
                case "screenshot":
                case "clip":
                case "record":
                case "switch":
                case "mic":
                case "mute_mic":
                case "slide_start":
                case "slide_next":
                case "slide_prev":
                case "slide_black":
                case "slide_end":
                case "movie_play":
                case "movie_back":
                case "movie_fwd":
                case "movie_full":
                case "movie_mute":
                case "work_copy":
                case "work_paste":
                case "work_undo":
                    LocalNetworkServers.ExecuteModeCommand(state, cmd == "mute_mic" ? "mic" : cmd);
                    break;

                case "focus":
                    WindowsSystemHooks.SetFocusModeEnabled(state, !state.FocusModeEnabled);
                    break;
                case "nightlight":
                    state.NightLightEnabled = !state.NightLightEnabled;
                    WindowsSystemHooks.SetNightLightEnabled(state.NightLightEnabled);
                    break;
                case "game_overlay":
                    state.Settings.GameOverlayMasterEnabled = !state.Settings.GameOverlayMasterEnabled;
                    ConfigManager.SaveAtomic(state);
                    break;
                case "awake":
                    FileMagicService.CycleKeepAwake(state);
                    break;
                case "easy_snap":
                    state.Settings.EasySnapEnabled = !state.Settings.EasySnapEnabled;
                    ConfigManager.SaveAtomic(state);
                    break;
                case "show_desktop":
                    LocalNetworkServers.ExecuteActiveWindowCommand("show_desktop");
                    break;
                case "task_view":
                    LocalNetworkServers.ExecuteActiveWindowCommand("task_view");
                    break;
                case "alt_back":
                    LocalNetworkServers.ExecuteActiveWindowCommand("alt_back");
                    break;

                // Apps
                case "launch_app":
                    if (int.TryParse(val, out int slotIdx) && slotIdx >= 0 && slotIdx < state.LauncherSlots.Length)
                    {
                        string target;
                        lock (state.SyncRoot) target = state.LauncherSlots[slotIdx]?.TargetPath ?? "";
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
                        }
                    }
                    break;
                case "add_app":
                    return LocalNetworkServers.ExecuteAddAppSlot(state, val, extra);

                // To-Do / Clipboard / Optimizers
                case "todo_toggle":
                    if (int.TryParse(val, out int tidx))
                    {
                        lock (state.SyncRoot)
                        {
                            if (tidx >= 0 && tidx < state.TodoList.Count)
                                state.TodoList[tidx].Done = !state.TodoList[tidx].Done;
                        }
                        ConfigManager.SaveAtomic(state);
                    }
                    break;
                case "todo_add":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        string t = val.Trim();
                        if (t.Length > 120) t = t.Substring(0, 120);
                        lock (state.SyncRoot)
                        {
                            state.TodoList.Insert(0, new TodoItem { Text = t, Done = false });
                        }
                        ConfigManager.SaveAtomic(state);
                    }
                    break;
                case "clip_send":
                    if (!string.IsNullOrWhiteSpace(val)) SetClipboardSta(val, waitMs: 250);
                    break;
                case "clean_ram":
                    MemoryOptimizerService.CleanAsync(MemoryCleanAreas.SmartDefault, protectForeground: true);
                    break;
                case "clean_storage":
                    StorageOptimizerService.CleanAsync();
                    break;

                // Power (identical 30s grace & Lid-Close sleep)
                case "power_lock": LocalNetworkServers.ExecutePowerCommand(state, "lock"); break;
                case "power_sleep": LocalNetworkServers.ExecutePowerCommand(state, "sleep"); break;
                case "power_restart": LocalNetworkServers.ExecutePowerCommand(state, "restart"); break;
                case "power_shutdown": LocalNetworkServers.ExecutePowerCommand(state, "shutdown"); break;
                case "power_abort": LocalNetworkServers.ExecutePowerCommand(state, "abort"); break;
            }
            WindowsSystemHooks.RequestUiWake();
            return (true, "");
        }

        internal static string BuildStateJson(GlobalAppState state)
        {
            var mem = MemoryOptimizerService.GetSnapshot(refreshTopApps: false);
            try { WindowsSystemHooks.RefreshAudioEndpoints(state); } catch { }
            try { WindowsSystemHooks.RefreshAppAudioSessions(state); } catch { }
            bool brightSupported = false;
            float curBright = 80.0f;
            try { brightSupported = WindowsSystemHooks.ReadMonitorBrightnessLevel(state, out curBright); } catch { }
            var (fgTitle, fgMax) = LocalNetworkServers.GetForegroundWindowSummary();

            var apps = new List<object>();
            var shelf = MeniqLinkProtocol.BuildShelfListObjects(state);
            var clipboard = MeniqLinkProtocol.BuildClipboardObjects(state);
            var todos = new List<object>();
            var audioDevs = new List<object>();
            var mixerApps = new List<object>();
            var tpls = new List<object>();
            foreach (var t in DesktopTemplateService.GetBuiltInTemplates())
            {
                tpls.Add(new { id = t.Id, name = t.Name, tag = string.IsNullOrWhiteSpace(t.Description) ? "Desktop Template" : t.Description });
            }

            lock (state.SyncRoot)
            {
                for (int i = 0; i < 6 && i < state.LauncherSlots.Length; ++i)
                {
                    var slot = state.LauncherSlots[i];
                    bool cfg = slot != null && !string.IsNullOrEmpty(slot.TargetPath);
                    apps.Add(new
                    {
                        index = i,
                        label = slot?.Label ?? "",
                        configured = cfg,
                        iconB64 = cfg ? LocalNetworkServers.EncodeSlotIconPngBase64(slot.IconPath) : ""
                    });
                }

                for (int i = 0; i < Math.Min(20, state.TodoList.Count); ++i)
                {
                    var ti = state.TodoList[i];
                    if (ti != null)
                    {
                        todos.Add(new { index = i, text = ti.Text ?? "", done = ti.Done });
                    }
                }

                for (int i = 0; i < Math.Min(8, state.AudioOutputDevices.Count); ++i)
                {
                    var d = state.AudioOutputDevices[i];
                    if (d != null)
                    {
                        audioDevs.Add(new
                        {
                            id = d.Id,
                            name = !string.IsNullOrWhiteSpace(d.ShortName) ? d.ShortName : d.FriendlyName,
                            active = d.IsActive
                        });
                    }
                }

                for (int i = 0; i < Math.Min(10, state.AppAudioSessions.Count); ++i)
                {
                    var m = state.AppAudioSessions[i];
                    if (m != null)
                    {
                        mixerApps.Add(new
                        {
                            pid = m.ProcessId,
                            proc = m.ProcessName ?? "",
                            name = !string.IsNullOrWhiteSpace(m.DisplayName) ? m.DisplayName : m.ProcessName,
                            vol = (int)MathF.Round(m.Volume01 * 100.0f),
                            muted = m.Muted
                        });
                    }
                }

                string lyricLine = "";
                if (state.Media.HasSession && state.Media.Lyrics != null && state.Media.Lyrics.Count > 0)
                {
                    int offMs = state.Settings.LyricsStudio?.GetTrackOffsetMs(state.Media.LyricsTrackKey) ?? 0;
                    double pSec = state.Media.GetInterpolatedPositionSec(offMs);
                    for (int li = 0; li < state.Media.Lyrics.Count; ++li)
                    {
                        if (state.Media.Lyrics[li].TimestampSec <= pSec + 0.15)
                            lyricLine = state.Media.Lyrics[li].Text ?? "";
                        else break;
                    }
                }

                int audioLvl = Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(state.AudioPeakSmoothed * 3.8f, 0f, 1f), 0.72f) * 100f), 0, 100);
                ThemeSpec activeTheme = ThemeSpec.Get(state.Settings.Theme);
                Color activeAccent = state.Settings.AccentColorArgb != 0
                    ? Color.FromArgb(255, Color.FromArgb(state.Settings.AccentColorArgb))
                    : activeTheme.Accent;
                bool themeIsLight = state.Settings.Theme == SurfaceTheme.PureWhite
                    || state.Settings.Theme == SurfaceTheme.Rose
                    || state.Settings.Theme == SurfaceTheme.Lavender
                    || state.Settings.Theme == SurfaceTheme.Peach
                    || state.Settings.Theme == SurfaceTheme.Sakura;
                bool themeIsGlass = state.Settings.Theme == SurfaceTheme.LiquidGlass
                    || state.Settings.Theme == SurfaceTheme.CandyGlass
                    || state.Settings.Theme == SurfaceTheme.Acrylic;

                string artB64 = LocalNetworkServers.EncodeAlbumArtJpegBase64(state.Media.AlbumArt);
                string mediaAccentHex = $"#{state.Media.DominantColor.R:X2}{state.Media.DominantColor.G:X2}{state.Media.DominantColor.B:X2}";
                string themeAccentHex = $"#{activeAccent.R:X2}{activeAccent.G:X2}{activeAccent.B:X2}";

                return JsonSerializer.Serialize(new
                {
                    pcName = Environment.MachineName,
                    ip = state.LocalPrivateIp ?? "",
                    port = state.ActiveLinkPort > 0 ? state.ActiveLinkPort : (state.Settings.PcDeckPort > 0 ? state.Settings.PcDeckPort : 47821),
                    adapter = state.SelectedAdapterLabel ?? "LAN",
                    tunnelUrl = state.TunnelPublicUrl ?? "",
                    hostelMode = state.Settings.HostelTunnelEnabled,
                    activeTemplateId = state.Settings.ActiveDesktopTemplateId ?? "",
                    mac = state.LocalMacAddress ?? "",
                    cpu = (int)MathF.Round(state.Telemetry.CpuPercent),
                    gpu = (int)MathF.Round(state.Telemetry.GpuPercent),
                    ram = (int)MathF.Round(mem.LoadPercent),
                    ramFree = MemoryOptimizerService.FormatBytes(mem.AvailableBytes),
                    bat = state.Telemetry.BatteryPercent,
                    batChg = state.Telemetry.IsCharging,
                    cpuTempAvailable = state.Telemetry.CpuTempAvailable,
                    cpuTempC = (int)MathF.Round(state.Telemetry.CpuTempC),
                    gpuTempAvailable = state.Telemetry.GpuTempAvailable,
                    gpuTempC = (int)MathF.Round(state.Telemetry.GpuTempC),
                    recording = state.IsRecordingScreen,
                    recordingSec = state.IsRecordingScreen ? (int)((ConfigManager.GetTickMs() - state.RecordingStartMs) / 1000) : 0,
                    micMuted = state.GlobalMicMuted,
                    volume = (int)MathF.Round(state.MasterVolume),
                    muted = state.MasterOutputMuted,
                    brightness = (int)MathF.Round(curBright),
                    brightnessSupported = brightSupported,
                    dndOn = state.DoNotDisturbEnabled,
                    powerTimer = new
                    {
                        active = state.PowerTimerRemainingSec > 0,
                        mode = state.PowerTimerMode ?? "",
                        remainingSec = state.PowerTimerRemainingSec
                    },
                    activeWindow = new
                    {
                        title = fgTitle,
                        isMaximized = fgMax
                    },
                    focusOn = state.FocusModeEnabled,
                    nightOn = state.NightLightEnabled,
                    awakeOn = FileMagicService.IsKeepAwakeActive,
                    snapOn = state.Settings.EasySnapEnabled,
                    gameOn = state.Settings.GameOverlayMasterEnabled,
                    theme = new
                    {
                        name = state.Settings.Theme.ToString(),
                        isLight = themeIsLight,
                        isGlass = themeIsGlass,
                        blurRadius = (int)state.Settings.GlassBlurRadius,
                        accentHex = themeAccentHex
                    },
                    media = new
                    {
                        hasSession = state.Media.HasSession,
                        isPlaying = state.Media.IsPlaying,
                        title = state.Media.Title ?? "",
                        artist = state.Media.Artist ?? "",
                        lyricLine,
                        app = state.Media.SourceAppName ?? "",
                        posSec = (int)state.Media.PositionSec,
                        durSec = (int)state.Media.DurationSec,
                        accentHex = mediaAccentHex,
                        albumArtB64 = artB64,
                        audioLevel = audioLvl
                    },
                    audioDevices = audioDevs,
                    mixerApps,
                    templates = tpls,
                    apps,
                    shelf,
                    clipboard,
                    todos
                });
            }
        }

        private static string BuildIosHtml(string pcName, string initialToken, bool isLoopback)
        {
            string cleanPc = string.IsNullOrWhiteSpace(pcName) ? "DESK-PC" : pcName.Trim();
            string safePc = WebUtility.HtmlEncode(cleanPc);
            string hostUpper = cleanPc.ToUpperInvariant();
            if (hostUpper.Length > 16) hostUpper = hostUpper.Substring(0, 16);
            string safeHostUpper = WebUtility.HtmlEncode(hostUpper);
            string safeTok = WebUtility.HtmlEncode(initialToken ?? "");
            string manifestHref = string.IsNullOrEmpty(initialToken)
                ? "/manifest.webmanifest?v=6"
                : $"/manifest.webmanifest?token={Uri.EscapeDataString(initialToken)}&v=6";
            string localFlag = isLoopback ? "true" : "false";

            return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no,viewport-fit=cover">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
<meta name="apple-mobile-web-app-title" content="meniq">
<meta name="theme-color" content="#14161A">
<link rel="apple-touch-icon" sizes="180x180" href="/icons/apple-touch-icon.png?v=meniq4">
<link rel="icon" type="image/png" sizes="192x192" href="/icons/icon-192.png?v=meniq4">
<link rel="icon" href="/favicon.ico?v=meniq4">
<link rel="manifest" id="manifestLink" href="{{manifestHref}}">
<title>meniq Link</title>
<style>
  :root {
    --chassis-top: #1D1F25;
    --chassis-mid: #16181D;
    --chassis-bot: #111317;
    --well: #0A0B0E;
    --well-deep: #07080A;
    --seam-dark: #08090B;
    --seam-light: rgba(255, 255, 255, 0.065);
    --keycap: linear-gradient(180deg, #272A32 0%, #17191E 100%);
    --keycap-press: linear-gradient(180deg, #13151A 0%, #1B1D24 100%);
    --plate: linear-gradient(180deg, #22252C 0%, #17191E 100%);
    --spec: rgba(255, 255, 255, 0.13);
    --edge: rgba(255, 255, 255, 0.065);
    --ink: #F5F7FA;
    --alabaster: #E6E3DC;
    --titanium: #888E9B;
    --muted: #585D68;
    --orange: #FF5500;
    --emerald: #22C55E;
    --crimson: #DC2626;
    --safe-top: env(safe-area-inset-top, 10px);
    --safe-bot: env(safe-area-inset-bottom, 12px);
    --mono: ui-monospace, "SF Mono", "JetBrains Mono", Menlo, Consolas, monospace;
    --sans: -apple-system, BlinkMacSystemFont, "SF Pro Display", "SF Pro Text", sans-serif;
  }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body {
    margin: 0; padding: 0; width: 100%; height: 100dvh; overflow: hidden;
    background: #0C0D10; color: var(--ink);
    font-family: var(--sans); overscroll-behavior: none;
    -webkit-font-smoothing: antialiased;
  }
  svg { display: block; flex-shrink: 0; }
  button, input { font-family: inherit; }

  .shell {
    position: relative; z-index: 2; max-width: 480px; width: 100%; height: 100dvh;
    margin: 0 auto; display: flex; flex-direction: column; overflow: hidden; min-width: 0;
    background: linear-gradient(180deg, var(--chassis-top) 0%, var(--chassis-mid) 45%, var(--chassis-bot) 100%);
    box-shadow: 0 0 60px rgba(0,0,0,0.85);
  }
  .grain {
    position: absolute; inset: 0; z-index: 1; pointer-events: none; opacity: 0.032;
    background-image: url("data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='160' height='160'><filter id='n'><feTurbulence type='fractalNoise' baseFrequency='0.88' numOctaves='2' stitchTiles='stitch'/></filter><rect width='160' height='160' filter='url(%23n)'/></svg>");
  }
  .shell > header, .shell > main, .shell > nav { position: relative; z-index: 2; }

  .mono { font-family: var(--mono); font-variant-numeric: tabular-nums; letter-spacing: 0.06em; }
  .engraved {
    font-family: var(--mono); font-size: 9px; font-weight: 650;
    letter-spacing: 0.08em; text-transform: uppercase; color: var(--titanium);
  }
  .seam-h {
    flex: 0 0 auto; width: 100%; height: 2px;
    border-top: 1px solid var(--seam-dark);
    border-bottom: 1px solid var(--seam-light);
  }

  .led-pin {
    width: 5px; height: 5px; border-radius: 50%; flex: 0 0 auto;
    background: #0C0D10;
    box-shadow: inset 0 1px 1.5px rgba(0,0,0,0.95), 0 1px 0 rgba(255,255,255,0.08);
    transition: background .14s ease, box-shadow .14s ease;
  }
  .led-pin.orange {
    background: var(--orange);
    box-shadow: 0 0 8px rgba(255,85,0,0.95), inset 0 0 2px rgba(255,220,180,0.6);
  }
  .led-pin.green {
    background: var(--emerald);
    box-shadow: 0 0 8px rgba(34,197,94,0.9), inset 0 0 2px rgba(220,255,230,0.6);
  }

  /* Unified Top Hardware Header */
  .topbar {
    flex: 0 0 auto; width: 100%; min-width: 0;
    display: grid; grid-template-columns: auto 1fr auto; align-items: center; gap: 8px;
    padding: max(10px, var(--safe-top)) 14px 10px;
    background: linear-gradient(180deg, #21242B 0%, #17191E 100%);
    border-bottom: 1px solid var(--seam-dark);
    box-shadow: 0 1px 0 var(--seam-light);
  }
  .brand-row { display: flex; align-items: center; gap: 8px; min-width: 0; }
  .brand-badge {
    width: 22px; height: 22px; border-radius: 6px;
    background: #0B0C0F; border: 1px solid rgba(255,255,255,0.12);
    box-shadow: inset 0 1px 1px rgba(255,255,255,0.06), 0 2px 4px rgba(0,0,0,0.55);
    display: flex; align-items: center; justify-content: center;
  }
  .brand-title { font-size: 16px; font-weight: 700; letter-spacing: -0.03em; color: var(--ink); line-height: 1; }

  .hud-slot {
    justify-self: center;
    display: inline-flex; align-items: center; justify-content: center; gap: 5px;
    min-width: 70px; max-width: 130px; height: 20px; padding: 0 9px; border-radius: 999px;
    background: var(--well-deep); border: 1px solid rgba(255,85,0,0.34);
    font-family: var(--mono); font-size: 9px; font-weight: 650; letter-spacing: 0.07em;
    color: var(--ink); opacity: 0; transform: scale(0.94); white-space: nowrap; overflow: hidden;
    transition: opacity .15s ease, transform .15s ease; pointer-events: none;
  }
  .hud-slot.show { opacity: 1; transform: scale(1); }

  .conn-btn {
    justify-self: end; border: none; background: transparent; padding: 3px 0; cursor: pointer;
    display: inline-flex; align-items: center; gap: 7px; min-width: 0;
    font-family: var(--mono); font-size: 10.5px; color: var(--titanium);
    letter-spacing: 0.05em; font-variant-numeric: tabular-nums;
  }
  .conn-btn:active { opacity: 0.72; }
  .host-tag { color: var(--titanium); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 112px; }
  .conn-btn.live .led-pin {
    width: 6px; height: 6px; background: var(--emerald);
    box-shadow: 0 0 8px rgba(34,197,94,0.9);
    animation: pulseLed 2.6s ease-in-out infinite;
  }
  .conn-btn.warn .led-pin { width: 6px; height: 6px; background: var(--orange); box-shadow: 0 0 8px rgba(255,85,0,0.9); }
  .conn-btn.warn #connTxt { color: #FFB38A; }
  @keyframes pulseLed { 0%, 100% { opacity: 1; } 50% { opacity: 0.55; } }

  /* Viewport Stage */
  .stage {
    flex: 1 1 auto; min-height: 0; min-width: 0; width: 100%;
    overflow: hidden; padding: 10px 14px 8px;
    display: flex; flex-direction: column;
  }
  .tab-pane {
    display: none; flex-direction: column; width: 100%; max-width: 100%;
    min-width: 0; min-height: 0; flex: 1 1 auto;
  }
  .tab-pane.active {
    display: flex;
    animation: tabIn 140ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  @keyframes tabIn { from { opacity: 0; transform: translateY(3px); } to { opacity: 1; transform: none; } }

  /* Machined Keycaps & Recessed Cutouts */
  .key-well {
    background: var(--well-deep);
    padding: 3px;
    border-radius: 13px;
    border: 1px solid rgba(0,0,0,0.85);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .hw-btn {
    background: var(--keycap);
    border: 1px solid rgba(255,255,255,0.06);
    border-top-color: var(--spec);
    border-bottom-color: rgba(0,0,0,0.75);
    color: var(--ink);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.12), inset 0 -4px 10px rgba(0,0,0,0.28), 0 4px 10px rgba(0,0,0,0.55);
    cursor: pointer; user-select: none; -webkit-user-select: none;
    transition: transform 95ms cubic-bezier(0.2, 0.8, 0.2, 1), box-shadow 95ms ease, border-color 110ms ease;
  }
  .hw-btn:active {
    transform: translateY(1.5px) scale(0.98);
    background: var(--keycap-press);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.65), 0 1px 3px rgba(0,0,0,0.6);
  }
  .recessed {
    background: var(--well);
    border: 1px solid rgba(0,0,0,0.9);
    border-bottom-color: rgba(255,255,255,0.065);
    box-shadow: inset 0 2px 8px rgba(0,0,0,0.9);
  }

  /* =========================================================
     TAB 1: DECK
     ========================================================= */
  #tab-deck.active { justify-content: space-between; gap: 8px; }
  .oled-bezel {
    flex: 0 0 auto; border-radius: 14px; padding: 4px;
    background: linear-gradient(180deg, #101216 0%, #1B1E25 100%);
    border: 1px solid rgba(0,0,0,0.85);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .oled-window {
    position: relative; overflow: hidden; border-radius: 10px; padding: 10px 12px 8px;
    background: #0A0B0E; border: 1px solid rgba(255,255,255,0.065);
    box-shadow: inset 0 2px 14px rgba(0,0,0,0.96);
  }
  .oled-window::after {
    content: ''; position: absolute; inset: 0; pointer-events: none; z-index: 2;
    background: linear-gradient(128deg, rgba(255,255,255,0.045) 0%, rgba(255,255,255,0.015) 38%, transparent 38.5%);
  }
  .oled-glow {
    position: absolute; inset: -30px; z-index: 0; pointer-events: none;
    background-size: cover; background-position: center;
    filter: blur(42px) saturate(1.1); opacity: 0; transition: opacity .35s ease;
  }
  .oled-inner { position: relative; z-index: 1; display: flex; flex-direction: column; gap: 8px; }
  .oled-meta { display: flex; align-items: center; justify-content: space-between; gap: 8px; min-width: 0; }
  .oled-route-btn {
    border: none; background: transparent; padding: 0; margin: 0; cursor: pointer;
    display: inline-flex; align-items: center; gap: 5px; min-width: 0; max-width: 80%;
    font-family: var(--mono); font-size: 9px; font-weight: 600; letter-spacing: 0.06em;
    color: var(--titanium); text-transform: uppercase;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  }
  .oled-route-btn b { color: var(--alabaster); font-weight: 650; }
  .oled-chip {
    padding: 2px 7px; border-radius: 4px;
    background: rgba(255,255,255,0.04); border: 1px solid rgba(255,255,255,0.12);
    font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.08em; color: var(--alabaster);
  }
  .oled-body { display: flex; align-items: center; gap: 11px; min-width: 0; }
  .oled-art {
    width: 46px; height: 46px; border-radius: 7px; overflow: hidden; flex: 0 0 auto;
    background: #111318; border: 1px solid rgba(255,255,255,0.10);
    display: flex; align-items: center; justify-content: center;
  }
  .oled-art img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .vinyl-disc {
    width: 32px; height: 32px; border-radius: 50%;
    background: repeating-radial-gradient(circle at 50% 50%, #1F222C 0 2px, #090A0D 2px 4px);
    border: 1px solid rgba(255,255,255,0.14);
    display: flex; align-items: center; justify-content: center;
  }
  .vinyl-disc::after { content: ''; width: 7px; height: 7px; border-radius: 50%; background: var(--orange); }
  .oled-track { font-size: 14px; font-weight: 650; letter-spacing: -0.02em; color: var(--ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .oled-artist { font-size: 11.5px; color: var(--titanium); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .oled-lyric { font-size: 10px; color: #C5C1B8; margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .oled-lyric:empty { display: none; }
  .ruler-wrap { display: flex; flex-direction: column; gap: 3px; }
  .ruler-track { position: relative; height: 22px; display: flex; align-items: center; cursor: pointer; touch-action: none; }
  .ruler-canvas { width: 100%; height: 22px; display: block; }
  .ruler-times {
    display: flex; justify-content: space-between; font-family: var(--mono);
    font-size: 9px; color: var(--titanium); font-variant-numeric: tabular-nums; letter-spacing: 0.06em;
  }

  /* Centerpiece: Brushed Click Wheel + 4 Corner Satellite Buttons */
  .wheel-stage {
    position: relative; width: 100%; max-width: 344px; flex: 1 1 auto; min-height: 210px; max-height: 268px;
    margin: 0 auto; display: flex; align-items: center; justify-content: center;
  }
  .corner-unit {
    position: absolute; display: flex; flex-direction: column; align-items: center; gap: 5px;
  }
  .corner-unit.tl { top: 4px; left: 4px; }
  .corner-unit.tr { top: 4px; right: 4px; }
  .corner-unit.bl { bottom: 4px; left: 4px; }
  .corner-unit.br { bottom: 4px; right: 4px; }
  .corner-lbl { font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.08em; color: var(--titanium); }
  .corner-row { display: flex; align-items: center; gap: 7px; }
  .corner-well {
    width: 44px; height: 44px; border-radius: 50%; padding: 3px;
    background: var(--well-deep); border: 1px solid rgba(0,0,0,0.85);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.06);
  }
  .corner-btn {
    width: 100%; height: 100%; border-radius: 50%;
    display: flex; align-items: center; justify-content: center;
    background: radial-gradient(circle at 38% 28%, #282C34 0%, #15171C 72%);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.45), inset 0 1px 0 rgba(255,255,255,0.14);
  }

  .click-wheel-bezel {
    position: relative; width: clamp(190px, 52vw, 214px); height: clamp(190px, 52vw, 214px);
    border-radius: 50%; padding: 6px;
    background: var(--well-deep); border: 1px solid rgba(0,0,0,0.9);
    box-shadow: inset 0 4px 12px rgba(0,0,0,0.95), 0 2px 0 rgba(255,255,255,0.06);
  }
  .click-wheel {
    position: relative; width: 100%; height: 100%; border-radius: 50%;
    background:
      conic-gradient(from 25deg, #272B33 0deg, #1A1D23 55deg, #2B2F38 115deg, #16181E 185deg, #2C3039 245deg, #181B21 315deg, #272B33 360deg);
    border: 1px solid rgba(255,255,255,0.12);
    box-shadow: inset 0 1px 2px rgba(255,255,255,0.16), inset 0 -5px 14px rgba(0,0,0,0.75), 0 14px 28px rgba(0,0,0,0.65);
    display: flex; align-items: center; justify-content: center;
    touch-action: none; user-select: none; -webkit-user-select: none; overflow: hidden;
  }
  .click-wheel.spinning { border-color: rgba(255,85,0,0.55); }
  .wheel-groove {
    position: absolute; inset: 0; pointer-events: none;
  }
  .wheel-groove::before, .wheel-groove::after {
    content: ''; position: absolute; left: 50%; top: 50%; width: 100%; height: 1px;
    background: linear-gradient(90deg, transparent 8%, rgba(0,0,0,0.65) 14%, rgba(0,0,0,0.65) 30%, transparent 32%, transparent 68%, rgba(0,0,0,0.65) 70%, rgba(0,0,0,0.65) 86%, transparent 92%);
    box-shadow: 0 1px 0 rgba(255,255,255,0.05);
  }
  .wheel-groove::before { transform: translate(-50%, -50%) rotate(45deg); }
  .wheel-groove::after { transform: translate(-50%, -50%) rotate(-45deg); }

  .wheel-dir {
    position: absolute; z-index: 2; border: none; background: transparent; color: var(--alabaster);
    width: 58px; height: 38px; border-radius: 14px; cursor: pointer;
    display: flex; align-items: center; justify-content: center; gap: 3px;
    font-family: var(--mono); font-size: 9.5px; font-weight: 650; letter-spacing: 0.04em;
  }
  .wheel-dir:active { color: var(--orange); }
  .wheel-n { top: 8px; left: 50%; transform: translateX(-50%); font-size: 16px; font-weight: 500; }
  .wheel-s { bottom: 8px; left: 50%; transform: translateX(-50%); font-size: 16px; font-weight: 500; }
  .wheel-w { left: 6px; top: 50%; transform: translateY(-50%); }
  .wheel-e { right: 6px; top: 50%; transform: translateY(-50%); }

  .wheel-center-moat {
    position: relative; z-index: 3; width: 78px; height: 78px; border-radius: 50%; padding: 4px;
    background: #090A0D;
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.08);
  }
  .wheel-center {
    width: 100%; height: 100%; border-radius: 50%;
    background: radial-gradient(circle at 42% 32%, #1D2027 0%, #101217 82%);
    border: 1px solid rgba(255,255,255,0.14);
    box-shadow: inset 0 3px 8px rgba(0,0,0,0.55), 0 2px 8px rgba(0,0,0,0.65);
    color: var(--ink); cursor: pointer;
    display: flex; align-items: center; justify-content: center;
    transition: transform 100ms ease, border-color 110ms ease;
  }
  .wheel-center:active { transform: scale(0.95); border-color: rgba(255,85,0,0.55); }

  .deck-sub-pills {
    flex: 0 0 auto; display: grid; grid-template-columns: 1fr 1fr; gap: 10px;
    width: 100%; max-width: 280px; margin: 0 auto;
  }
  .deck-pill-well {
    border-radius: 10px; padding: 3px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.85);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .deck-pill {
    width: 100%; border-radius: 7px; padding: 8px 8px;
    display: flex; align-items: center; justify-content: center; gap: 7px;
    font-family: var(--mono); font-size: 9.5px; font-weight: 650; letter-spacing: 0.08em;
  }

  /* Bottom Segmented Telemetry Bar */
  .telem-strip {
    flex: 0 0 auto; border-radius: 10px; padding: 8px 10px;
    background: #0A0B0E; border: 1px solid rgba(255,255,255,0.075);
    box-shadow: inset 0 2px 8px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.05);
    display: flex; align-items: center; justify-content: space-between; gap: 4px;
    overflow: hidden;
  }
  .telem-item {
    display: inline-flex; align-items: center; gap: 4px; min-width: 0;
    font-family: var(--mono); font-size: 8px; letter-spacing: 0.03em; font-variant-numeric: tabular-nums;
  }
  .telem-k { color: var(--titanium); font-weight: 650; }
  .telem-v { color: var(--ink); font-weight: 650; }
  .seg-box {
    display: inline-flex; align-items: center; gap: 1px; padding: 2px 3px;
    border-radius: 3px; border: 1px solid rgba(255,255,255,0.16); background: #060709;
  }
  .seg-bar { width: 2px; height: 6px; border-radius: 0.5px; background: rgba(255,255,255,0.14); }
  .seg-bar.on { background: var(--alabaster); }
  .seg-bar.hot { background: var(--orange); }

  /* =========================================================
     TAB 2: PAD
     ========================================================= */
  #tab-pad.active { gap: 8px; }
  .pad-stack {
    flex: 1 1 auto; min-height: 0; display: flex; flex-direction: column; gap: 8px;
  }
  .pad-stack.bottom-clicks { flex-direction: column-reverse; }

  .mouse-head-frame {
    flex: 0 0 100px; width: 100%; border-radius: 16px; padding: 4px;
    background: var(--well-deep); border: 1px solid rgba(0,0,0,0.9);
    box-shadow: inset 0 2px 8px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.06);
  }
  .mouse-head {
    width: 100%; height: 100%; border-radius: 12px; overflow: hidden;
    display: grid; grid-template-columns: minmax(0, 1fr) 54px minmax(0, 1fr); gap: 3px;
    background: #08090C;
  }
  .trigger-btn {
    position: relative; border-radius: 10px;
    background: linear-gradient(180deg, #272A32 0%, #181A20 100%);
    border: 1px solid rgba(255,255,255,0.07); border-top-color: rgba(255,255,255,0.15);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.12), inset 0 -4px 10px rgba(0,0,0,0.35);
    color: var(--titanium); cursor: pointer; touch-action: manipulation;
    user-select: none; -webkit-user-select: none;
    display: flex; align-items: center; justify-content: center;
    transition: transform 80ms ease, filter 80ms ease;
  }
  .trigger-btn:active { transform: translateY(1.5px); filter: brightness(0.92); color: var(--ink); }
  .trigger-btn.left-trig::after {
    content: ''; position: absolute; right: 0; top: 10px; bottom: 10px; width: 34px;
    border-radius: 18px 0 0 18px;
    background: linear-gradient(90deg, rgba(0,0,0,0.04) 0%, rgba(0,0,0,0.52) 100%);
    box-shadow: inset 1px 0 6px rgba(0,0,0,0.5); pointer-events: none;
  }
  .trigger-btn.right-trig::after {
    content: ''; position: absolute; left: 0; top: 10px; bottom: 10px; width: 34px;
    border-radius: 0 18px 18px 0;
    background: linear-gradient(270deg, rgba(0,0,0,0.04) 0%, rgba(0,0,0,0.52) 100%);
    box-shadow: inset -1px 0 6px rgba(0,0,0,0.5); pointer-events: none;
  }
  .trig-lbl {
    position: relative; z-index: 2; font-family: var(--mono); font-size: 13px; font-weight: 600;
    letter-spacing: 0.08em; margin-right: 14px;
  }
  .right-trig .trig-lbl { margin-right: 0; margin-left: 14px; }

  .scroll-well {
    position: relative; border-radius: 10px; background: #08090C; padding: 6px 5px;
    box-shadow: inset 0 3px 10px rgba(0,0,0,0.95);
    display: flex; align-items: center; justify-content: center;
    touch-action: none; cursor: ns-resize;
  }
  .scroll-cyl {
    position: relative; width: 100%; height: 100%; border-radius: 7px; overflow: hidden;
    background: linear-gradient(90deg, #1E2128 0%, #555A66 30%, #98A0B0 50%, #444854 74%, #1A1C22 100%);
    border: 1px solid rgba(255,255,255,0.16);
    box-shadow: inset 0 6px 10px rgba(0,0,0,0.78), inset 0 -6px 10px rgba(0,0,0,0.82), 0 2px 6px rgba(0,0,0,0.7);
  }
  .scroll-knurl {
    position: absolute; inset: 0; pointer-events: none;
    background-image: repeating-linear-gradient(180deg, rgba(255,255,255,0.28) 0 1.5px, rgba(0,0,0,0.82) 1.5px 5.5px);
    background-position: 0 0;
  }

  .touch-bezel {
    flex: 1 1 auto; min-height: 170px; border-radius: 16px; padding: 4px;
    background: var(--well-deep); border: 1px solid rgba(0,0,0,0.9);
    box-shadow: inset 0 2px 8px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.06);
  }
  .touch-deck {
    position: relative; width: 100%; height: 100%; border-radius: 12px;
    background: radial-gradient(circle at 50% 45%, #191B21 0%, #121418 75%, #0E1014 100%);
    border: 1px solid rgba(255,255,255,0.055);
    box-shadow: inset 0 2px 14px rgba(0,0,0,0.75);
    touch-action: none; overscroll-behavior: none; user-select: none; -webkit-user-select: none;
    overflow: hidden;
  }
  .reticle-cross {
    position: absolute; left: 50%; top: 50%; width: 22px; height: 22px;
    transform: translate(-50%, -50%); pointer-events: none; opacity: 0.14;
  }
  .reticle-cross::before, .reticle-cross::after { content: ''; position: absolute; background: var(--titanium); }
  .reticle-cross::before { left: 10.5px; top: 0; width: 1px; height: 22px; }
  .reticle-cross::after { top: 10.5px; left: 0; width: 22px; height: 1px; }
  .deck-tick { position: absolute; width: 11px; height: 11px; pointer-events: none; border-color: rgba(255,255,255,0.16); border-style: solid; border-radius: 1px; }
  .dt-tl { top: 11px; left: 11px; border-width: 1.5px 0 0 1.5px; }
  .dt-bl { bottom: 11px; left: 11px; border-width: 0 0 1.5px 1.5px; }
  .dt-br { bottom: 11px; right: 11px; border-width: 0 1.5px 1.5px 0; }

  .pad-gear-btn {
    position: absolute; top: 10px; left: 10px; z-index: 6;
    width: 24px; height: 24px; border-radius: 6px; border: 1px solid rgba(255,255,255,0.09);
    background: rgba(12,13,17,0.75); color: var(--titanium);
    display: flex; align-items: center; justify-content: center; cursor: pointer; opacity: 0.72;
  }
  .pad-gear-btn.active { border-color: rgba(255,85,0,0.55); color: var(--orange); opacity: 1; }
  .pad-status-tag {
    position: absolute; top: 11px; right: 12px; z-index: 6; pointer-events: none;
    display: inline-flex; align-items: center; gap: 5px;
    padding: 4px 8px; border-radius: 5px;
    background: rgba(255, 85, 0, 0.12); border: 1px solid rgba(255, 85, 0, 0.42);
    font-family: var(--mono); font-size: 9px; font-weight: 700; letter-spacing: 0.08em;
    color: #FF7B3D;
  }
  .pad-status-tag .dot { width: 5px; height: 5px; border-radius: 50%; background: var(--orange); box-shadow: 0 0 7px var(--orange); }
  .pad-hint {
    position: absolute; left: 0; right: 0; bottom: 10px; z-index: 3; pointer-events: none;
    text-align: center; font-family: var(--mono); font-size: 8px; letter-spacing: 0.06em; color: rgba(136,142,155,0.65);
  }
  .pad-halo {
    position: absolute; width: 84px; height: 84px; border-radius: 50%; pointer-events: none;
    background: radial-gradient(circle, rgba(255,248,238,0.92) 0%, rgba(255,214,178,0.65) 18%, rgba(255,105,30,0.28) 38%, rgba(255,85,0,0.06) 62%, transparent 74%);
    transform: translate(-50%,-50%); opacity: 0; transition: opacity .14s ease;
  }
  .pad-ripple {
    position: absolute; width: 32px; height: 32px; border-radius: 50%; pointer-events: none;
    border: 1.5px solid rgba(255,85,0,0.8); transform: translate(-50%,-50%) scale(0.45); opacity: 0.9;
    animation: rip .28s ease-out forwards;
  }
  @keyframes rip { to { transform: translate(-50%,-50%) scale(1.9); opacity: 0; } }

  /* Bottom 5-Key Mechanical Function Bar */
  .fn-bar {
    flex: 0 0 auto; display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 6px; width: 100%;
    padding-top: 2px;
  }
  .fn-well {
    border-radius: 11px; padding: 2.5px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.88);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .fn-key {
    width: 100%; border-radius: 8.5px; padding: 8px 2px; min-width: 0;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
    font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.05em; color: var(--alabaster);
  }
  .fn-key.active { border-color: rgba(255,85,0,0.55); color: var(--orange); }

  .pad-popover, .kbd-drawer {
    flex: 0 0 auto; display: none; flex-direction: column; gap: 7px; padding: 9px;
    border-radius: 12px; background: #14161B; border: 1px solid var(--spec);
  }
  .pad-popover.open, .kbd-drawer.open { display: flex; }
  .pill-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; min-width: 0; }
  .pill-key {
    border: 1px solid rgba(255,255,255,0.08); background: var(--well); color: var(--titanium);
    border-radius: 7px; padding: 6px 9px; font-family: var(--mono); font-size: 9.5px;
    font-weight: 650; letter-spacing: 0.05em; cursor: pointer; white-space: nowrap;
  }
  .pill-key.active { border-color: rgba(255,85,0,0.55); color: var(--ink); }
  .text-bar { display: flex; gap: 6px; width: 100%; min-width: 0; align-items: center; }
  .text-in {
    flex: 1 1 0; width: 0; min-width: 0; padding: 8px 10px; border-radius: 8px;
    border: 1px solid rgba(255,255,255,0.08); background: var(--well); color: var(--ink);
    font-size: 13px; outline: none;
  }
  .text-in:focus { border-color: rgba(255,85,0,0.5); }

  /* =========================================================
     TAB 3: DROP
     ========================================================= */
  #tab-clip.active { gap: 9px; }
  .drop-hero {
    flex: 0 0 auto; display: grid; grid-template-columns: 1fr 1fr; gap: 10px; width: 100%;
  }
  .screw-plate {
    position: relative; border-radius: 14px; padding: 11px 10px;
    background: var(--plate); border: 1px solid rgba(255,255,255,0.08);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.12), inset 0 -3px 8px rgba(0,0,0,0.35), 0 6px 14px rgba(0,0,0,0.55);
  }
  .screw {
    position: absolute; width: 5px; height: 5px; border-radius: 50%; pointer-events: none;
    background: #0A0B0E; border: 1px solid rgba(255,255,255,0.09);
    box-shadow: inset 0 1px 2px rgba(0,0,0,0.95);
  }
  .screw.tl { top: 7px; left: 7px; }
  .screw.tr { top: 7px; right: 7px; }
  .screw.bl { bottom: 7px; left: 7px; }
  .screw.br { bottom: 7px; right: 7px; }

  .drop-disc-panel {
    display: flex; align-items: center; justify-content: center; cursor: pointer;
    min-height: 146px; border: none; color: inherit;
  }
  .drop-disc-panel:active .disc-moat { transform: scale(0.97); }
  .drop-panel-led { position: absolute; top: 11px; right: 17px; }
  .disc-moat {
    position: relative; width: 118px; height: 118px; border-radius: 50%;
    background: radial-gradient(circle at 50% 42%, #23262E 0%, #15171D 76%);
    box-shadow: 0 0 0 4px #0A0B0E, inset 0 2px 6px rgba(255,255,255,0.09), 0 6px 14px rgba(0,0,0,0.65);
    display: flex; flex-direction: column; align-items: center; justify-content: center;
    transition: transform 95ms ease;
  }
  .disc-ring-svg { position: absolute; inset: -3px; width: 124px; height: 124px; pointer-events: none; }
  .disc-center-txt {
    position: relative; z-index: 2; display: flex; flex-direction: column; align-items: center; gap: 3px;
    margin-top: 12px;
  }
  .drop-title { font-family: var(--mono); font-size: 10px; font-weight: 700; letter-spacing: 0.08em; color: var(--ink); }
  .drop-sub { font-family: var(--mono); font-size: 7.5px; letter-spacing: 0.05em; color: var(--titanium); max-width: 96px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }

  .clip-unit-plate {
    padding: 0; display: flex; flex-direction: column; overflow: hidden; min-height: 146px;
  }
  .clip-top-half { flex: 1 1 54%; padding: 12px 12px 9px; display: flex; align-items: center; justify-content: center; }
  .send-clip-well {
    width: 100%; border-radius: 11px; padding: 3px; background: var(--well-deep);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.06);
  }
  .send-clip-btn {
    width: 100%; border-radius: 8.5px; padding: 12px 8px;
    display: flex; align-items: center; justify-content: center; gap: 7px;
    font-family: var(--mono); font-size: 10.5px; font-weight: 700; letter-spacing: 0.08em; color: var(--ink);
  }
  .clip-bot-half {
    flex: 1 1 46%; padding: 8px 12px 10px;
    border-top: 1px solid var(--seam-dark); box-shadow: inset 0 1px 0 var(--seam-light);
    display: flex; align-items: center; justify-content: center; gap: 10px;
  }
  .mech-slot {
    width: 50px; height: 26px; border-radius: 999px; border: 1px solid rgba(0,0,0,0.95);
    background: #08090C; box-shadow: inset 0 2px 7px rgba(0,0,0,0.96), 0 1px 0 rgba(255,255,255,0.07);
    position: relative; cursor: pointer; padding: 0; flex: 0 0 auto;
    display: flex; align-items: center;
  }
  .mech-slot-led { position: absolute; left: 7px; width: 5px; height: 5px; border-radius: 50%; background: rgba(255,255,255,0.12); transition: all .15s ease; }
  .mech-slot.on .mech-slot-led { background: var(--orange); box-shadow: 0 0 8px rgba(255,85,0,0.95); }
  .mech-knob {
    position: absolute; top: 2.5px; left: 3px; width: 19px; height: 19px; border-radius: 50%;
    background: radial-gradient(circle at 38% 30%, #606674 0%, #2B2E38 62%, #181A20 100%);
    border: 1px solid rgba(255,255,255,0.18);
    box-shadow: 0 2px 5px rgba(0,0,0,0.8);
    transition: transform 160ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  .mech-slot.on .mech-knob { transform: translateX(24px); }
  .auto-meta { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
  .shortcut-link {
    border: none; background: transparent; padding: 0; color: var(--titanium); cursor: pointer;
    font-family: var(--mono); font-size: 8px; letter-spacing: 0.06em; text-align: left;
  }

  .term-bar {
    flex: 0 0 auto; display: flex; align-items: center; gap: 6px;
    padding: 4px 5px 4px 11px; border-radius: 10px;
  }
  .term-in {
    flex: 1 1 0; width: 0; min-width: 0; border: none; background: transparent;
    color: var(--ink); font-size: 12.5px; outline: none; padding: 6px 0;
  }
  .term-btn {
    border-radius: 7px; padding: 6px 9px; display: inline-flex; align-items: center; gap: 3px;
    font-family: var(--mono); font-size: 9.5px; font-weight: 700; letter-spacing: 0.05em; white-space: nowrap;
  }

  .drawer-tray {
    flex: 1 1 auto; min-height: 0; border-radius: 14px; padding: 8px;
    background: var(--plate); border: 1px solid rgba(255,255,255,0.08);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.10), 0 6px 14px rgba(0,0,0,0.5);
    display: flex; flex-direction: column; gap: 7px; overflow: hidden;
  }
  .drawer-seg {
    flex: 0 0 auto; display: grid; grid-template-columns: 1fr 1fr; gap: 4px;
    padding: 3px; border-radius: 9px; background: var(--well-deep); border: 1px solid rgba(0,0,0,0.9);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.92);
  }
  .drawer-seg-btn {
    border: 1px solid transparent; background: transparent; color: var(--titanium); border-radius: 6.5px;
    padding: 6px 4px; font-family: var(--mono); font-size: 9px; font-weight: 650;
    letter-spacing: 0.05em; cursor: pointer; display: flex; align-items: center; justify-content: center; gap: 6px;
  }
  .drawer-seg-btn.active {
    background: var(--keycap); border-color: rgba(255,255,255,0.09); color: var(--ink);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.12), 0 2px 5px rgba(0,0,0,0.5);
  }
  .count-chip {
    padding: 1.5px 5px; border-radius: 4px; background: var(--orange);
    font-size: 8.5px; font-weight: 700; color: #0A0B0E;
  }
  .drawer-seg-btn:not(.active) .count-chip {
    background: rgba(255,85,0,0.18); color: #FF7B3D; border: 1px solid rgba(255,85,0,0.35);
  }
  .drawer-scroll {
    flex: 1 1 auto; min-height: 0; border-radius: 10px; padding: 8px;
    background: #0B0C0F; border: 1px solid rgba(0,0,0,0.92);
    box-shadow: inset 0 2px 10px rgba(0,0,0,0.95);
    overflow-y: auto; overflow-x: hidden; -webkit-overflow-scrolling: touch;
  }
  .drawer-scroll::-webkit-scrollbar { display: none; }
  .feed-list { display: flex; flex-direction: column; gap: 7px; }
  .feed-row {
    display: flex; align-items: center; justify-content: space-between; gap: 9px;
    padding: 7px 9px; border-radius: 9px;
    background: #14161C; border: 1px solid rgba(255,255,255,0.075);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.05);
  }
  .feed-thumb {
    width: 30px; height: 30px; border-radius: 6px; background: #0A0B0E;
    border: 1px solid rgba(255,255,255,0.09); flex: 0 0 auto;
    display: flex; align-items: center; justify-content: center; overflow: hidden;
  }
  .feed-thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .feed-main { min-width: 0; flex: 1; }
  .feed-title { font-family: var(--mono); font-size: 10.5px; color: var(--ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; letter-spacing: 0.02em; }
  .feed-sub { font-family: var(--mono); font-size: 8.5px; color: var(--titanium); margin-top: 2px; }
  .feed-act {
    border: none; background: transparent; color: var(--titanium); cursor: pointer;
    font-family: var(--mono); font-size: 9.5px; font-weight: 600; text-decoration: none;
    display: inline-flex; align-items: center; gap: 4px; padding: 4px 5px;
  }
  .empty-reticle {
    height: 100%; min-height: 140px; display: flex; flex-direction: column;
    align-items: center; justify-content: center; gap: 8px; text-align: center; padding: 12px;
  }

  /* =========================================================
     TAB 4: CTRL (Machined Studio Console)
     ========================================================= */
  #tab-ctrl.active { justify-content: space-between; gap: 7px; }
  .ctrl-top {
    flex: 0 0 auto; display: grid; grid-template-columns: 45% 1fr; gap: 0;
    margin: 0 -14px; width: calc(100% + 28px);
    padding: 4px 14px 10px;
    border-bottom: 1px solid var(--seam-dark);
    box-shadow: 0 1px 0 var(--seam-light);
  }
  .fader-pair {
    display: grid; grid-template-columns: 1fr 1fr; gap: 8px; padding-right: 12px;
    border-right: 1px solid var(--seam-dark);
    box-shadow: 1px 0 0 var(--seam-light);
  }
  .fader-chan {
    position: relative; height: 190px;
    display: flex; flex-direction: column; align-items: center; justify-content: space-between;
    touch-action: none; user-select: none; -webkit-user-select: none; cursor: ns-resize;
  }
  .fader-chan.disabled { opacity: 0.4; cursor: not-allowed; }
  .fader-lbl { font-family: var(--mono); font-size: 9px; font-weight: 700; letter-spacing: 0.08em; color: var(--titanium); }
  .fader-stage { position: relative; flex: 1 1 auto; width: 100%; margin: 5px 0; display: flex; justify-content: center; }
  .fader-slot {
    width: 10px; height: 100%; border-radius: 5px;
    background: #07080A; border: 1px solid rgba(255,255,255,0.06);
    box-shadow: inset 0 2px 7px rgba(0,0,0,0.96);
  }
  .fader-ticks-l, .fader-ticks-r {
    position: absolute; top: 8px; bottom: 8px; width: 10px; pointer-events: none;
    background-image:
      repeating-linear-gradient(180deg, rgba(255,255,255,0.34) 0 1px, transparent 1px 22px),
      repeating-linear-gradient(180deg, rgba(255,255,255,0.14) 0 1px, transparent 1px 4.4px);
  }
  .fader-ticks-l { left: calc(50% - 20px); }
  .fader-ticks-r { left: calc(50% + 10px); width: 7px; }
  .fader-knob {
    position: absolute; left: 50%; bottom: 50%; transform: translate(-50%, 50%);
    width: 30px; height: 22px; border-radius: 4px; pointer-events: none;
    background:
      linear-gradient(180deg, #4E535F 0%, #272A32 42%, #14161B 48%, #2E323C 56%, #454954 100%);
    border: 1px solid rgba(255,255,255,0.22);
    box-shadow: 0 4px 10px rgba(0,0,0,0.82), inset 0 1px 0 rgba(255,255,255,0.25);
    display: flex; align-items: center; justify-content: center;
  }
  .fader-knob::before {
    content: ''; position: absolute; inset: 1px 2px; pointer-events: none; opacity: 0.45;
    background: repeating-linear-gradient(90deg, rgba(255,255,255,0.35) 0 1px, rgba(0,0,0,0.6) 1px 2.5px);
  }
  .fader-knob::after {
    content: ''; position: relative; z-index: 2; width: 26px; height: 2.5px; border-radius: 1px;
    background: var(--orange); box-shadow: 0 0 7px rgba(255,85,0,0.95);
  }
  .fader-chan.muted .fader-knob::after { background: var(--titanium); box-shadow: none; }
  .fader-readout {
    position: absolute; left: calc(50% + 18px); bottom: 50%; transform: translateY(50%);
    font-family: var(--mono); font-size: 9px; font-weight: 700; color: var(--ink);
    pointer-events: none; white-space: nowrap;
  }
  .fader-ico-btn {
    border: none; background: transparent; color: var(--titanium); padding: 2px 6px; cursor: pointer;
    display: flex; align-items: center; justify-content: center;
  }

  .keycap-2x2 { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; padding-left: 12px; align-content: center; }
  .mech-well {
    border-radius: 13px; padding: 3px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.9);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.92), 0 1px 0 rgba(255,255,255,0.06);
  }
  .mech-cap {
    position: relative; width: 100%; border-radius: 10px; padding: 7px 6px; height: 84px;
    display: flex; flex-direction: column; align-items: center; justify-content: space-between;
  }
  .mech-cap .led-pin { position: absolute; top: 8px; right: 8px; }
  .mech-dish {
    width: 100%; flex: 1 1 auto; border-radius: 8px;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
  }
  .mech-cap-lbl { font-family: var(--mono); font-size: 9.5px; font-weight: 700; letter-spacing: 0.08em; color: var(--ink); }
  .mech-cap-sub { font-family: var(--mono); font-size: 8px; font-weight: 650; letter-spacing: 0.07em; color: var(--titanium); }
  .mech-cap-sub.live { color: #4ADE80; }
  .mech-cap-sub.hot { color: var(--orange); }
  .mech-cap.flash { border-color: rgba(245,247,250,0.75); }

  .ctrl-band {
    flex: 0 0 auto; width: calc(100% + 28px); margin: 0 -14px; padding: 8px 14px;
    border-bottom: 1px solid var(--seam-dark); box-shadow: 0 1px 0 var(--seam-light);
  }
  .util-pair { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
  .util-well {
    border-radius: 10px; padding: 2.5px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.88);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .util-bar {
    width: 100%; border-radius: 7.5px; padding: 8px 8px; min-width: 0;
    display: flex; align-items: center; justify-content: center; gap: 4px;
  }
  .util-txt { font-family: var(--mono); font-size: 9px; font-weight: 650; letter-spacing: 0.04em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: var(--ink); }

  .quick-3 { display: flex; align-items: center; gap: 6px; }
  .quick-well {
    flex: 1 1 0; min-width: 0; border-radius: 9px; padding: 2.5px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.88);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .quick-cap {
    width: 100%; border-radius: 6.5px; padding: 8px 3px; position: relative;
    display: flex; align-items: center; justify-content: center; gap: 4px;
    font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.04em; color: var(--alabaster);
  }
  .dot-sep { color: var(--titanium); opacity: 0.55; font-size: 10px; }

  .pwr-row { flex: 0 0 auto; display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 6px; padding-top: 2px; }
  .pwr-well {
    border-radius: 12px; padding: 2.5px; background: var(--well-deep);
    border: 1px solid rgba(0,0,0,0.88);
    box-shadow: inset 0 2px 5px rgba(0,0,0,0.9), 0 1px 0 rgba(255,255,255,0.06);
  }
  .pwr-key {
    width: 100%; position: relative; overflow: hidden; border-radius: 9.5px; padding: 9px 2px;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
    font-family: var(--mono); font-size: 8px; font-weight: 650; letter-spacing: 0.05em; color: var(--alabaster);
  }
  .pwr-key.safety {
    border-color: rgba(220,38,38,0.42);
    background: radial-gradient(circle at 50% 42%, rgba(220,38,38,0.22) 0%, #191519 72%);
    box-shadow: inset 0 1px 0 rgba(255,140,140,0.16), 0 0 12px rgba(220,38,38,0.28);
  }

  /* Precision Horizontal Sleep Timer Slider */
  .timer-console {
    flex: 0 0 auto; display: flex; flex-direction: column; gap: 4px; padding-top: 2px;
  }
  .timer-stops-row {
    display: flex; align-items: center; justify-content: space-between; padding: 0 4px;
  }
  .timer-stop-btn {
    border: none; background: transparent; padding: 1px 4px; cursor: pointer;
    font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.06em; color: var(--titanium);
  }
  .timer-stop-btn.active { color: var(--orange); }
  .timer-aux-row {
    display: flex; align-items: center; justify-content: space-between; padding: 0 4px;
  }
  .timer-mode-pill {
    border: 1px solid rgba(255,255,255,0.09); background: var(--well); color: var(--titanium);
    border-radius: 5px; padding: 2px 6px; font-family: var(--mono); font-size: 8px; font-weight: 650;
    letter-spacing: 0.06em; cursor: pointer;
  }
  .timer-live { font-family: var(--mono); font-size: 8.5px; font-weight: 700; color: var(--orange); }
  .timer-track {
    position: relative; height: 22px; border-radius: 8px; padding: 0 26px;
    background: #090A0D; border: 1px solid rgba(0,0,0,0.92);
    box-shadow: inset 0 2px 7px rgba(0,0,0,0.95), 0 1px 0 rgba(255,255,255,0.06);
    display: flex; align-items: center; touch-action: none; cursor: ew-resize;
  }
  .timer-ticks {
    width: 100%; height: 10px; pointer-events: none;
    background-image:
      repeating-linear-gradient(90deg, rgba(255,255,255,0.34) 0 1px, transparent 1px 25%),
      repeating-linear-gradient(90deg, rgba(255,255,255,0.16) 0 1px, transparent 1px 4%);
  }
  .timer-thumb {
    position: absolute; top: 2.5px; left: 10%; transform: translateX(-50%);
    width: 48px; height: 15px; border-radius: 4px; pointer-events: none;
    background: linear-gradient(90deg, #272A32 0%, #444854 44%, #1A1C22 50%, #444854 56%, #272A32 100%);
    border: 1px solid rgba(255,255,255,0.20);
    box-shadow: 0 2px 6px rgba(0,0,0,0.85), inset 0 1px 0 rgba(255,255,255,0.22);
    display: flex; align-items: center; justify-content: center;
    transition: left 120ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  .timer-thumb::after {
    content: ''; width: 3px; height: 11px; border-radius: 1px;
    background: var(--orange); box-shadow: 0 0 7px rgba(255,85,0,0.95);
  }

  /* Unified Machined Bottom Navigation Rail */
  .dock-rail {
    flex: 0 0 auto; position: relative; width: 100%;
    padding: 6px 10px max(12px, var(--safe-bot));
    background: linear-gradient(180deg, #16181D 0%, #101216 100%);
    border-top: 1px solid var(--seam-dark);
    box-shadow: inset 0 1px 0 var(--seam-light);
  }
  .dock-track {
    position: relative; display: grid; grid-template-columns: repeat(4, 1fr);
    max-width: 460px; margin: 0 auto;
  }
  .dock-edge-bar {
    position: absolute; bottom: 0; left: 0; width: 25%; height: 3.5px;
    display: flex; justify-content: center; pointer-events: none;
    transition: transform 210ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  .dock-edge-bar::after {
    content: ''; width: 52px; height: 3.5px; border-radius: 3px 3px 0 0;
    background: var(--orange);
    box-shadow: 0 -2px 12px rgba(255,85,0,0.9), 0 0 6px rgba(255,85,0,0.85);
  }
  .dock-detent {
    border: none; background: transparent; color: var(--titanium); cursor: pointer;
    padding: 3px 4px 2px; display: flex; flex-direction: column; align-items: center; gap: 3px;
    font-family: var(--mono); font-size: 8.5px; font-weight: 650; letter-spacing: 0.08em;
    transition: color 120ms ease, transform 100ms ease;
  }
  .dock-detent:active { transform: scale(0.94); }
  .dock-detent.active { color: var(--ink); }

  /* Frosted Obsidian Bottom Sheets & Modals */
  .sheet-bg, .modal-bg {
    position: fixed; inset: 0; z-index: 110; background: rgba(0,0,0,0.72);
    backdrop-filter: blur(22px); -webkit-backdrop-filter: blur(22px);
    display: none; align-items: flex-end; justify-content: center;
    padding: 14px 14px max(16px, var(--safe-bot));
  }
  .modal-bg { align-items: center; }
  .sheet-bg.open, .modal-bg.open { display: flex; animation: sheetFade 140ms ease-out; }
  @keyframes sheetFade { from { opacity: 0; } to { opacity: 1; } }
  .sheet-box { width: 100%; max-width: 440px; display: flex; flex-direction: column; gap: 8px; }
  .sheet-card {
    background: linear-gradient(180deg, #1B1E25 0%, #121419 100%);
    border: 1px solid rgba(255,255,255,0.11);
    border-radius: 18px; padding: 12px 16px 16px;
    box-shadow: 0 20px 50px rgba(0,0,0,0.8);
  }
  .drag-pill { width: 36px; height: 4px; border-radius: 2px; background: rgba(255,255,255,0.2); margin: 0 auto 12px; }
  .sheet-title { font-size: 15px; font-weight: 650; letter-spacing: -0.02em; text-align: center; }
  .sheet-sub { font-size: 12px; color: var(--titanium); text-align: center; margin: 5px 0 14px; line-height: 1.4; }
  .sheet-confirm {
    width: 100%; padding: 12px; border-radius: 12px; border: none;
    background: var(--crimson); color: #FFFFFF; font-size: 13.5px; font-weight: 650; cursor: pointer;
  }
  .sheet-confirm.orange { background: var(--orange); color: #0A0B0E; }
  .sheet-cancel {
    width: 100%; padding: 12px; border-radius: 14px; border: 1px solid var(--spec);
    background: #14161C; color: var(--ink); font-size: 13.5px; font-weight: 600; cursor: pointer;
  }
  .modal-card {
    width: 100%; max-width: 500px; background: #14161C; border: 1px solid var(--spec);
    border-radius: 16px; padding: 14px; text-align: center;
  }
  .modal-card img { width: 100%; max-height: 60vh; object-fit: contain; border-radius: 10px; border: 1px solid rgba(255,255,255,0.08); }
  .btn-alabaster {
    padding: 9px 14px; border-radius: 9px; border: none; background: var(--ink); color: #0A0B0E;
    font-family: var(--mono); font-size: 10px; font-weight: 700; letter-spacing: 0.06em;
    text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; justify-content: center;
  }
  input[type=range].studio-range {
    -webkit-appearance: none; appearance: none; flex: 1; height: 4px;
    border-radius: 2px; background: rgba(255,255,255,0.14); outline: none; touch-action: none;
  }
  input[type=range].studio-range::-webkit-slider-thumb {
    -webkit-appearance: none; width: 14px; height: 14px; border-radius: 50%;
    background: var(--ink); border: 2px solid var(--orange);
  }
</style>
</head>
<body>

<!-- Screenshot Modal -->
<div id="shotModal" class="modal-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="modal-card">
    <div style="display:flex;align-items:center;justify-content:space-between;margin-bottom:10px;">
      <span class="engraved">CAPTURE FRAME</span>
      <button class="pill-key" onclick="document.getElementById('shotModal').classList.remove('open')">CLOSE</button>
    </div>
    <img id="shotImg" src="" alt="Capture">
    <div style="display:flex;gap:8px;justify-content:center;margin-top:12px;">
      <a id="shotDl" class="btn-alabaster" download="meniq-capture.jpg" href="#">SAVE PHOTO</a>
      <button class="pill-key" onclick="copyShotImg()">COPY IMAGE</button>
    </div>
  </div>
</div>

<!-- Audio & App Mixer Bottom Sheet -->
<div id="audioSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div class="sheet-title" style="margin-bottom:10px;">Audio Output &amp; App Mixer</div>
      <div class="engraved" style="margin-bottom:6px;">OUTPUT DEVICES</div>
      <div id="audioSheetList" style="display:flex;flex-direction:column;gap:6px;margin-bottom:12px;"></div>
      <div class="engraved" style="margin-bottom:6px;">ACTIVE STREAMS</div>
      <div id="mixerList" style="max-height:190px;overflow-y:auto;display:flex;flex-direction:column;gap:8px;"></div>
    </div>
    <button class="sheet-cancel" onclick="document.getElementById('audioSheet').classList.remove('open')">Done</button>
  </div>
</div>

<!-- Active Window Bottom Sheet -->
<div id="winSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div id="winSheetTitle" class="sheet-title">Active Window</div>
      <div class="sheet-sub" id="winSheetSub">Focused application control</div>
      <div style="display:grid;grid-template-columns:repeat(4,1fr);gap:7px;">
        <button class="hw-btn quick-cap" onclick="winAct('minimize');closeWinSheet();">MIN</button>
        <button class="hw-btn quick-cap" onclick="winAct('maximize');closeWinSheet();">MAX</button>
        <button class="hw-btn quick-cap" onclick="winAct('switch');closeWinSheet();">SWITCH</button>
        <button class="hw-btn quick-cap" style="color:#FF738B;border-color:rgba(220,38,38,0.45);" onclick="closeWinSheet();openWinCloseSheet();">CLOSE</button>
      </div>
    </div>
    <button class="sheet-cancel" onclick="closeWinSheet()">Cancel</button>
  </div>
</div>

<!-- Connection / Re-link Sheet -->
<div id="connSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div class="sheet-title">{{safePc}}</div>
      <div id="connSheetSub" class="sheet-sub">Live WebSocket hardware link</div>
      <div style="display:flex;flex-direction:column;gap:8px;margin-bottom:10px;">
        <div class="text-bar">
          <input id="pinInput" class="text-in mono" type="tel" inputmode="numeric" maxlength="6" placeholder="6-DIGIT PIN" onkeydown="if(event.key==='Enter'){submitRelinkPin();}">
          <button class="btn-alabaster" onclick="submitRelinkPin()">PAIR</button>
        </div>
        <div id="pinErr" class="mono" style="display:none;font-size:10px;color:#FF738B;text-align:center;"></div>
      </div>
      <button class="hw-btn quick-cap" style="width:100%;" onclick="forceReconnectNow();pollState();document.getElementById('connSheet').classList.remove('open');">RECONNECT SOCKET</button>
    </div>
    <button class="sheet-cancel" onclick="document.getElementById('connSheet').classList.remove('open')">Close</button>
  </div>
</div>

<!-- Power / Window Confirmation Sheet -->
<div id="confirmSheet" class="sheet-bg" onclick="if(event.target===this)closeSheet()">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div id="sheetTitle" class="sheet-title">Confirm</div>
      <div id="sheetSub" class="sheet-sub">Runs immediately on your PC.</div>
      <button id="sheetConfirmBtn" class="sheet-confirm" onclick="runSheetAction()">Confirm</button>
    </div>
    <button class="sheet-cancel" onclick="closeSheet()">Cancel</button>
  </div>
</div>

<div class="shell">
  <div class="grain"></div>

  <header class="topbar">
    <div class="brand-row">
      <div class="brand-badge">
        <svg width="13" height="13" viewBox="0 0 24 24" fill="none">
          <path d="M5 17V9.5C5 7.8 6.3 7 7.6 7C8.9 7 10 8 10 9.6V17M10 10.2C10 8.1 11.4 7 13 7C14.7 7 16 8.2 16 10.2V17" stroke="#F5F7FA" stroke-width="2.5" stroke-linecap="round"/>
        </svg>
      </div>
      <span class="brand-title">meniq</span>
    </div>

    <div id="hudSlot" class="hud-slot">
      <span class="led-pin orange"></span>
      <span id="hudTxt">READY</span>
    </div>

    <button id="connPill" class="conn-btn warn" onclick="openConnSheet()">
      <span id="hostTag" class="host-tag">{{safeHostUpper}}</span>
      <span class="led-pin"></span>
      <span id="connTxt">SYNC</span>
    </button>
  </header>

  <main class="stage">
    <!-- TAB 1: DECK -->
    <section id="tab-deck" class="tab-pane active">
      <div class="oled-bezel">
        <div class="oled-window">
          <div id="npGlow" class="oled-glow"></div>
          <div class="oled-inner">
            <div class="oled-meta">
              <button class="oled-route-btn" onclick="openAudioSheet()">
                <span id="npApp">AUDIO</span>
                <span>&middot;</span>
                <b id="outDevPill">DEFAULT</b>
              </button>
              <span id="oledPlayState" class="oled-chip">IDLE</span>
            </div>
            <div class="oled-body">
              <div id="npArt" class="oled-art"><div class="vinyl-disc"></div></div>
              <div style="min-width:0;flex:1;">
                <div id="npTitle" class="oled-track">Nothing Playing</div>
                <div id="npArtist" class="oled-artist">Standby</div>
                <div id="npLyric" class="oled-lyric"></div>
              </div>
            </div>
            <div class="ruler-wrap">
              <div id="scrubTrack" class="ruler-track">
                <canvas id="oledWaveCanvas" class="ruler-canvas" width="640" height="44"></canvas>
              </div>
              <div class="ruler-times"><span id="posTxt">0:00</span><span id="durTxt">0:00</span></div>
            </div>
          </div>
        </div>
      </div>

      <div class="wheel-stage">
        <div class="corner-unit tl">
          <div class="corner-row">
            <div class="corner-well">
              <button id="muteOutBtn" class="hw-btn corner-btn" onclick="act('mute_out')" aria-label="Mute">
                <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/></svg>
              </button>
            </div>
            <span id="muteOutLed" class="led-pin"></span>
          </div>
          <span class="corner-lbl">MUTE</span>
        </div>

        <div class="corner-unit tr">
          <div class="corner-well">
            <button class="hw-btn corner-btn" onclick="mediaRemote('fullscreen')" aria-label="Fullscreen">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polyline points="15 3 21 3 21 9"/><polyline points="9 21 3 21 3 15"/><polyline points="21 15 21 21 15 21"/><polyline points="3 9 3 3 9 3"/></svg>
            </button>
          </div>
          <span class="corner-lbl">FULL</span>
        </div>

        <div class="corner-unit bl">
          <span class="corner-lbl">PREV</span>
          <div class="corner-well">
            <button class="hw-btn corner-btn" onclick="act('prev')" aria-label="Previous">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="currentColor"><rect x="4" y="5" width="2.5" height="14"/><polygon points="19 5 9 12 19 19 19 5"/></svg>
            </button>
          </div>
        </div>

        <div class="corner-unit br">
          <span class="corner-lbl">NEXT</span>
          <div class="corner-well">
            <button class="hw-btn corner-btn" onclick="act('next')" aria-label="Next">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="currentColor"><polygon points="5 5 15 12 5 19 5 5"/><rect x="17.5" y="5" width="2.5" height="14"/></svg>
            </button>
          </div>
        </div>

        <div class="click-wheel-bezel">
          <div id="clickWheel" class="click-wheel">
            <div class="wheel-groove"></div>
            <button class="wheel-dir wheel-n" aria-label="Volume Up" onclick="stepVol(6)">+</button>
            <button class="wheel-dir wheel-s" aria-label="Volume Down" onclick="stepVol(-6)">&minus;</button>
            <button class="wheel-dir wheel-w" aria-label="Back 10s" onclick="mediaRemote('back10')">
              <span>&#9664;&#9664; 10s</span>
            </button>
            <button class="wheel-dir wheel-e" aria-label="Forward 10s" onclick="mediaRemote('fwd10')">
              <span>10s &#9654;&#9654;</span>
            </button>
            <div class="wheel-center-moat">
              <button id="playBtn" class="wheel-center" aria-label="Play or Pause" onclick="act('playpause')">
                <svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>
              </button>
            </div>
          </div>
        </div>
      </div>

      <div class="deck-sub-pills">
        <div class="deck-pill-well">
          <button class="hw-btn deck-pill" onclick="captureShot()">
            <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>
            <span>CAPTURE</span>
          </button>
        </div>
        <div class="deck-pill-well">
          <button id="deckMicTile" class="hw-btn deck-pill" onclick="act('mute_mic')">
            <span class="led-pin green"></span>
            <span id="deckMicLbl">MIC LIVE</span>
          </button>
        </div>
      </div>

      <div class="telem-strip">
        <div class="telem-item"><span class="telem-k">CPU</span><span id="segCpu" class="seg-box"></span><span id="ledCpuTxt" class="telem-v">0%</span></div>
        <div class="telem-item"><span class="telem-k">GPU</span><span id="segGpu" class="seg-box"></span><span id="ledGpuTxt" class="telem-v">0%</span></div>
        <div class="telem-item"><span class="telem-k">RAM</span><span id="segRam" class="seg-box"></span><span id="ledRamTxt" class="telem-v">0%</span></div>
        <div class="telem-item"><span class="telem-k">BAT</span><span id="segBat" class="seg-box"></span><span id="ledBatTxt" class="telem-v">--</span></div>
      </div>
    </section>

    <!-- TAB 2: PAD -->
    <section id="tab-pad" class="tab-pane">
      <div id="padChassis" class="pad-stack">
        <div class="mouse-head-frame">
          <div class="mouse-head">
            <button class="trigger-btn left-trig" onclick="sendPad('lclick')"><span class="trig-lbl">L</span></button>
            <div id="wheelStrip" class="scroll-well" title="Scroll or tap for Middle Click">
              <div class="scroll-cyl">
                <div id="scrollKnurl" class="scroll-knurl"></div>
              </div>
            </div>
            <button class="trigger-btn right-trig" onclick="sendPad('rclick')"><span class="trig-lbl">R</span></button>
          </div>
        </div>

        <div class="touch-bezel">
          <div id="padSurface" class="touch-deck">
            <div class="reticle-cross"></div>
            <div class="deck-tick dt-tl"></div>
            <div class="deck-tick dt-bl"></div>
            <div class="deck-tick dt-br"></div>
            <button id="padCfgBtn" class="pad-gear-btn" onclick="togglePadSettings()" aria-label="Trackpad Settings">
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 4.68 15a1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.68a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
            </button>
            <div id="padGestureBadge" class="pad-status-tag"><span class="dot"></span><span id="padBadgeTxt">CURSOR</span></div>
            <div id="padHalo" class="pad-halo"></div>
            <div id="padHalo2" class="pad-halo"></div>
            <div class="pad-hint">TOUCH ANYWHERE &middot; 2-FINGER SCROLL &middot; PINCH ZOOM</div>
          </div>
        </div>
      </div>

      <div id="padSettingsPopover" class="pad-popover">
        <div style="display:flex;align-items:center;justify-content:space-between;">
          <span class="engraved">PERIPHERAL TUNING</span>
          <button class="pill-key" onclick="togglePadSettings()">DONE</button>
        </div>
        <div class="pill-row">
          <button id="sensBtn" class="pill-key active" onclick="cycleSens()">SPEED 1.4X</button>
          <button id="invScrollBtn" class="pill-key" onclick="toggleInvertScroll()">INVERT SCROLL</button>
          <button id="clickPosBtn" class="pill-key" onclick="toggleClicksPos()">BUTTONS: TOP</button>
        </div>
      </div>

      <div id="kbdDrawer" class="kbd-drawer">
        <div class="pill-row">
          <button class="pill-key" onclick="sendPad('key',0,0,'ctrl_z')">UNDO</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'ctrl_y')">REDO</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'esc')">ESC</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'win')">WIN</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'tab')">TAB</button>
          <button class="pill-key" onclick="act('task_view')">TASK VIEW</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'enter')">ENTER</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'backspace')">DEL</button>
        </div>
        <div class="text-bar">
          <input id="padTypeIn" class="text-in" type="text" placeholder="Type onto PC..." onkeydown="if(event.key==='Enter'){sendTypedText();}">
          <button class="btn-alabaster" onclick="sendTypedText()">SEND</button>
        </div>
      </div>

      <div class="fn-bar">
        <div class="fn-well"><button class="hw-btn fn-key" onclick="act('alt_back')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M9 14L4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5v0a5.5 5.5 0 0 1-5.5 5.5H11"/></svg>
          <span>BACK</span>
        </button></div>
        <div class="fn-well"><button class="hw-btn fn-key" onclick="act('switch')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="4" width="12" height="12" rx="2"/><path d="M9 20h10a2 2 0 0 0 2-2V8"/></svg>
          <span>APP</span>
        </button></div>
        <div class="fn-well"><button class="hw-btn fn-key" onclick="sendPad('key',0,0,'ctrl_c')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
          <span>COPY</span>
        </button></div>
        <div class="fn-well"><button class="hw-btn fn-key" onclick="sendPad('key',0,0,'ctrl_v')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>
          <span>PASTE</span>
        </button></div>
        <div class="fn-well"><button id="kbdToggleBtn" class="hw-btn fn-key" onclick="toggleKbd()">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2" y="6" width="20" height="12" rx="2"/><path d="M6 10h.01M10 10h.01M14 10h.01M18 10h.01M7 14h10"/></svg>
          <span>KEYS</span>
        </button></div>
      </div>
    </section>

    <!-- TAB 3: DROP -->
    <section id="tab-clip" class="tab-pane">
      <div class="drop-hero">
        <button class="screw-plate drop-disc-panel" onclick="document.getElementById('filePick').click()">
          <span class="screw tl"></span><span class="screw tr"></span><span class="screw bl"></span><span class="screw br"></span>
          <span id="dropPanelLed" class="led-pin orange drop-panel-led"></span>
          <div class="disc-moat">
            <svg class="disc-ring-svg" viewBox="0 0 124 124">
              <circle cx="62" cy="62" r="57" fill="none" stroke="rgba(255,85,0,0.22)" stroke-width="2"/>
              <path d="M36 42 A34 34 0 0 1 88 42" fill="none" stroke="rgba(255,255,255,0.14)" stroke-width="1"/>
              <path d="M42 47 A26 26 0 0 1 82 47" fill="none" stroke="rgba(255,255,255,0.12)" stroke-width="1"/>
              <path d="M48 52 A18 18 0 0 1 76 52" fill="none" stroke="rgba(255,255,255,0.10)" stroke-width="1"/>
              <circle id="dropProgRing" cx="62" cy="62" r="57" fill="none" stroke="#FF5500" stroke-width="2.6" stroke-linecap="round"
                stroke-dasharray="358.14" stroke-dashoffset="358.14" transform="rotate(-90 62 62)" style="transition:stroke-dashoffset 85ms linear, stroke 180ms ease;"/>
              <path d="M62 56V40M56 46l6-6 6 6" fill="none" stroke="#F5F7FA" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
            </svg>
            <div class="disc-center-txt">
              <span class="drop-title">DROP FILES</span>
              <span id="upStatus" class="drop-sub">HEIC &middot; PHOTO &middot; FILE</span>
            </div>
          </div>
        </button>
        <input id="filePick" type="file" multiple style="display:none" onchange="uploadPickedFiles(this.files)">

        <div class="screw-plate clip-unit-plate">
          <span class="screw tl"></span><span class="screw tr"></span><span class="screw bl"></span><span class="screw br"></span>
          <div class="clip-top-half">
            <div class="send-clip-well">
              <button class="hw-btn send-clip-btn" onclick="pasteFromIphone()">
                <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>
                <span>SEND CLIP</span>
              </button>
            </div>
          </div>
          <div class="clip-bot-half">
            <button id="autoPastePill" class="mech-slot on" onclick="toggleAutoPaste()" aria-label="Auto-Paste">
              <span id="autoPasteLed" class="mech-slot-led"></span>
              <span class="mech-knob"></span>
            </button>
            <div class="auto-meta">
              <span class="engraved" style="color:var(--ink);font-size:8.5px;">AUTO-PASTE</span>
              <button class="shortcut-link" onclick="copyShortcutUrl()">SHORTCUT &#8599;</button>
            </div>
          </div>
        </div>
      </div>

      <div class="term-bar recessed">
        <input id="clipInput" class="term-in" type="text" placeholder="Type note or paste URL..." onpaste="handleDirectPaste(event)" onkeydown="if(event.key==='Enter'){sendManualClip();}">
        <button class="hw-btn term-btn" style="color:var(--ink);" onclick="openInputLinkOnPc()" title="Open URL on PC"><span style="color:var(--orange);">&#8599;</span> OPEN</button>
        <button class="hw-btn term-btn" onclick="sendManualClip()" title="Send to Clipboard"><span style="color:var(--titanium);">&#8629;</span> SEND</button>
      </div>

      <div class="drawer-tray">
        <div class="drawer-seg">
          <button id="segShelfBtn" class="drawer-seg-btn active" onclick="setSyncView('shelf')">
            <span>[ NOTCH SHELF ]</span>
            <span id="shelfCountChip" class="count-chip">00</span>
          </button>
          <button id="segClipBtn" class="drawer-seg-btn" onclick="setSyncView('clip')">
            <span>[ PC CLIPBOARD ]</span>
            <span id="clipCountChip" class="count-chip">00</span>
          </button>
        </div>
        <div class="drawer-scroll">
          <div id="shelfList" class="feed-list"></div>
          <div id="clipList" class="feed-list" style="display:none;"></div>
        </div>
      </div>
    </section>

    <!-- TAB 4: CTRL -->
    <section id="tab-ctrl" class="tab-pane">
      <div class="ctrl-top">
        <div class="fader-pair">
          <div id="ccBrightPill" class="fader-chan">
            <span class="fader-lbl">BRT</span>
            <div class="fader-stage">
              <div class="fader-ticks-l"></div>
              <div class="fader-slot"></div>
              <div class="fader-ticks-r"></div>
              <div id="ccBrightFill" class="fader-knob"></div>
              <span id="brightNum" class="fader-readout">80%</span>
            </div>
            <button class="fader-ico-btn" aria-label="Brightness">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32l1.41 1.41M2 12h2m16 0h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"/></svg>
            </button>
            <input id="brightSlider" type="range" min="0" max="100" value="80" style="display:none">
          </div>

          <div id="ccVolPill" class="fader-chan">
            <span class="fader-lbl">VOL</span>
            <div class="fader-stage">
              <div class="fader-ticks-l"></div>
              <div class="fader-slot"></div>
              <div class="fader-ticks-r"></div>
              <div id="ccVolFill" class="fader-knob"></div>
              <span id="ctrlVolNum" class="fader-readout">50%</span>
            </div>
            <button class="fader-ico-btn" onclick="event.stopPropagation();act('mute_out');" title="Toggle Mute">
              <svg id="volFaderIco" width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/></svg>
            </button>
            <input id="ctrlVolSlider" type="range" min="0" max="100" value="50" style="display:none">
          </div>
        </div>

        <div class="keycap-2x2">
          <div class="mech-well"><button id="ctrlMicBtn" class="hw-btn mech-cap" onclick="act('mute_mic')">
            <span id="ctrlMicLed" class="led-pin green"></span>
            <div class="mech-dish">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="23"/></svg>
              <span class="mech-cap-lbl">MIC</span>
            </div>
            <div id="ctrlMicSub" class="mech-cap-sub live">LIVE</div>
          </button></div>

          <div class="mech-well"><button id="dndToggleBtn" class="hw-btn mech-cap" onclick="toggleDnd()">
            <span id="dndLed" class="led-pin"></span>
            <div class="mech-dish">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>
              <span class="mech-cap-lbl">DND</span>
            </div>
            <div id="dndSub" class="mech-cap-sub">OFF</div>
          </button></div>

          <div class="mech-well"><button id="awakeTileBtn" class="hw-btn mech-cap" onclick="act('awake')">
            <span id="awakeLed" class="led-pin"></span>
            <div class="mech-dish">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>
              <span class="mech-cap-lbl">AWAKE</span>
            </div>
            <div id="awakeSub" class="mech-cap-sub">OFF</div>
          </button></div>

          <div class="mech-well"><button id="snapFlashBtn" class="hw-btn mech-cap" onclick="triggerSnapFlash()">
            <span class="led-pin"></span>
            <div class="mech-dish">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>
              <span class="mech-cap-lbl">SNAP</span>
            </div>
            <div class="mech-cap-sub">CAPTURE</div>
          </button></div>
        </div>
      </div>

      <div class="ctrl-band">
        <div class="util-pair">
          <div class="util-well"><button class="hw-btn util-bar" onclick="openAudioSheet()">
            <span class="util-txt">[ <span style="color:var(--titanium);">AUDIO &middot; </span><span id="ctrlOutName">DEFAULT</span> &#9662; ]</span>
          </button></div>
          <div class="util-well"><button class="hw-btn util-bar" onclick="openWinSheet()">
            <span class="util-txt">[ <span style="color:var(--titanium);">WIN &middot; </span><span id="fgWinTitle">DESKTOP</span> &#9662; ]</span>
          </button></div>
        </div>
      </div>

      <div class="ctrl-band">
        <div class="quick-3">
          <div class="quick-well"><button id="nightLightBtn" class="hw-btn quick-cap" onclick="act('nightlight')">
            <span id="nightLed" class="led-pin" style="width:4px;height:4px;"></span>
            <span>[ NIGHT LIGHT ]</span>
          </button></div>
          <span class="dot-sep">&middot;</span>
          <div class="quick-well"><button class="hw-btn quick-cap" onclick="act('show_desktop')"><span>[ DESKTOP ]</span></button></div>
          <span class="dot-sep">&middot;</span>
          <div class="quick-well"><button class="hw-btn quick-cap" onclick="act('task_view')"><span>[ TASK VIEW ]</span></button></div>
        </div>
      </div>

      <div class="pwr-row">
        <div class="pwr-well"><button class="hw-btn pwr-key" onclick="pwrCmd('lock')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
          <span>LOCK</span>
        </button></div>
        <div class="pwr-well"><button class="hw-btn pwr-key" onclick="pwrCmd('display_off')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
          <span>DISPLAY</span>
        </button></div>
        <div class="pwr-well"><button class="hw-btn pwr-key" onclick="openPowerSheet('sleep','Put {{safePc}} to sleep?','Suspends session to RAM.',true)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>
          <span>SLEEP</span>
        </button></div>
        <div class="pwr-well"><button class="hw-btn pwr-key" onclick="openPowerSheet('restart','Restart {{safePc}}?','Closes active apps and reboots Windows.',true)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 2v6h-6"/><path d="M21 13a9 9 0 1 1-3-7.7L21 8"/></svg>
          <span>REBOOT</span>
        </button></div>
        <div class="pwr-well"><button class="hw-btn pwr-key safety" onclick="openPowerSheet('shutdown','Shut down {{safePc}}?','Turns off your PC completely.',false)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#EF4444" stroke-width="1.8" stroke-linecap="round"><path d="M18.36 6.64a9 9 0 1 1-12.73 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg>
          <span>POWER</span>
        </button></div>
      </div>

      <div class="timer-console">
        <div class="timer-aux-row">
          <span class="engraved" style="font-size:7.5px;">POWER TIMER</span>
          <div style="display:flex;align-items:center;gap:6px;">
            <span id="pwrTimerLive" class="timer-live" style="display:none;"></span>
            <button id="timerModeBtn" class="timer-mode-pill" onclick="toggleTimerMode()">SLEEP</button>
          </div>
        </div>
        <div class="timer-stops-row">
          <button class="timer-stop-btn active" data-stop="0" data-min="0" onclick="selectTimerStop(0)">OFF</button>
          <span style="color:var(--muted);font-size:8px;">&middot;</span>
          <button class="timer-stop-btn" data-stop="1" data-min="15" onclick="selectTimerStop(1)">15M</button>
          <span style="color:var(--muted);font-size:8px;">&middot;</span>
          <button class="timer-stop-btn" data-stop="2" data-min="30" onclick="selectTimerStop(2)">30M</button>
          <span style="color:var(--muted);font-size:8px;">&middot;</span>
          <button class="timer-stop-btn" data-stop="3" data-min="60" onclick="selectTimerStop(3)">1H</button>
          <span style="color:var(--muted);font-size:8px;">&middot;</span>
          <button class="timer-stop-btn" data-stop="4" data-min="120" onclick="selectTimerStop(4)">2H</button>
        </div>
        <div id="timerTrack" class="timer-track">
          <div class="timer-ticks"></div>
          <div id="timerThumb" class="timer-thumb"></div>
        </div>
      </div>
    </section>
  </main>

  <nav class="dock-rail">
    <div class="dock-track">
      <button class="dock-detent active" onclick="switchTab('deck',0,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><path d="M12 7a5 5 0 0 1 5 5"/><circle cx="12" cy="12" r="2"/></svg>
        <span>DECK</span>
      </button>
      <button class="dock-detent" onclick="switchTab('pad',1,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><rect x="4" y="4" width="6.5" height="6.5" rx="1"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="1"/></svg>
        <span>PAD</span>
      </button>
      <button class="dock-detent" onclick="switchTab('clip',2,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M12 15V4"/><polyline points="7 10 12 15 17 10"/><path d="M4 16v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2"/></svg>
        <span>DROP</span>
      </button>
      <button class="dock-detent" onclick="switchTab('ctrl',3,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><line x1="6" y1="20" x2="6" y2="14"/><line x1="6" y1="10" x2="6" y2="4"/><line x1="12" y1="20" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="4"/><line x1="18" y1="20" x2="18" y2="16"/><line x1="18" y1="12" x2="18" y2="4"/><line x1="3.5" y1="14" x2="8.5" y2="14"/><line x1="9.5" y1="8" x2="14.5" y2="8"/><line x1="15.5" y1="16" x2="20.5" y2="16"/></svg>
        <span>CTRL</span>
      </button>
    </div>
    <div id="dockEdgeBar" class="dock-edge-bar"></div>
  </nav>
</div>

<script>
const URL_PARAMS = new URLSearchParams(location.search);
const SVG_PLAY = '<svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>';
const SVG_PAUSE = '<svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><rect x="6" y="5" width="4" height="14" rx="1"/><rect x="14" y="5" width="4" height="14" rx="1"/></svg>';
const SVG_VOL_ON = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>';
const SVG_VOL_MUTE = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/>';
const SVG_VINYL = '<div class="vinyl-disc"></div>';

function getCookieTok(name) {
  const m = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
  return m ? decodeURIComponent(m[1]) : '';
}
function persistToken(t) {
  tok = (t || '').trim();
  if (!tok) return;
  try { localStorage.setItem('meniq_tok', tok); } catch {}
  try { document.cookie = 'meniq_tok=' + encodeURIComponent(tok) + '; path=/; max-age=31536000; SameSite=Lax'; } catch {}
  const ml = document.getElementById('manifestLink');
  if (ml) ml.href = '/manifest.webmanifest?token=' + encodeURIComponent(tok) + '&v=6';
}
let tok = URL_PARAMS.get('token') || URL_PARAMS.get('tok') || (() => { try { return localStorage.getItem('meniq_tok'); } catch { return ''; } })() || getCookieTok('meniq_tok') || "{{safeTok}}";
if (tok) persistToken(tok);
let authFailed = !tok && !{{localFlag}};
let st = null;
let ws = null;
let wsConnected = false;
let latencyMs = 0;
let invertScroll = localStorage.getItem('meniq_inv_scroll') === '1';
let clicksBottom = localStorage.getItem('meniq_clicks_bot') === '1';
let autoPaste = localStorage.getItem('meniq_autopaste') !== '0';
const speeds = [1.0, 1.4, 2.0, 2.6];
let speedIdx = parseInt(localStorage.getItem('meniq_speed_idx') || '1', 10) % speeds.length;
let draggingBright = false, draggingVol = false, draggingTimer = false, curVol = 50, curDurSec = 0;
let syncTab = 'shelf';

function hudToast(msg) {
  const slot = document.getElementById('hudSlot');
  const txt = document.getElementById('hudTxt');
  if (!slot || !txt) return;
  txt.textContent = (msg || '').toUpperCase();
  slot.classList.add('show');
  clearTimeout(slot._t);
  slot._t = setTimeout(() => slot.classList.remove('show'), 2000);
}
function esc(s) {
  const m = { '&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;' };
  return (s||'').replace(/[&<>"']/g, ch => m[ch]);
}
function tokQS() { return tok ? ('token=' + encodeURIComponent(tok)) : ''; }
async function api(url, opts) {
  const sep = url.includes('?') ? '&' : '?';
  return fetch(url + (tok ? sep + tokQS() : ''), opts);
}
async function act(cmd, val='', extra='') {
  try { await api('/ios/api/action?cmd=' + encodeURIComponent(cmd) + '&val=' + encodeURIComponent(val) + '&extra=' + encodeURIComponent(extra)); } catch {}
}
const EPHEMERAL_PAD_ACTS = new Set(['move', 'fscroll', 'scroll', 'pinch', 'app_switch_keepalive']);
function sendPad(a, dx=0, dy=0, text='') {
  const isEphemeral = EPHEMERAL_PAD_ACTS.has(a);
  if (ws && ws.readyState === WebSocket.OPEN) {
    if (isEphemeral && ws.bufferedAmount > 8192) return;
    const msg = { type: 'pad', a, dx: Math.round(dx), dy: Math.round(dy), text };
    try { ws.send(JSON.stringify(msg)); return; } catch {}
  }
  if (isEphemeral) return;
  const ctrl = (typeof AbortController !== 'undefined') ? new AbortController() : null;
  const timer = ctrl ? setTimeout(() => { try { ctrl.abort(); } catch {} }, 600) : 0;
  api('/ios/api/pad?a=' + encodeURIComponent(a) + '&dx=' + Math.round(dx) + '&dy=' + Math.round(dy) + '&text=' + encodeURIComponent(text), ctrl ? { signal: ctrl.signal } : undefined)
    .catch(()=>{})
    .finally(() => { if (timer) clearTimeout(timer); });
}
function switchTab(id, idx, btn) {
  document.querySelectorAll('.tab-pane').forEach(p => p.classList.remove('active'));
  document.querySelectorAll('.dock-detent').forEach(b => b.classList.remove('active'));
  const pane = document.getElementById('tab-' + id);
  if (pane) pane.classList.add('active');
  if (btn) btn.classList.add('active');
  const bar = document.getElementById('dockEdgeBar');
  if (bar) bar.style.transform = `translateX(${idx * 100}%)`;
}
function setSyncView(which) {
  syncTab = which;
  document.getElementById('segShelfBtn').classList.toggle('active', which === 'shelf');
  document.getElementById('segClipBtn').classList.toggle('active', which === 'clip');
  document.getElementById('shelfList').style.display = which === 'shelf' ? 'flex' : 'none';
  document.getElementById('clipList').style.display = which === 'clip' ? 'flex' : 'none';
}
function updatePrefPills() {
  document.getElementById('invScrollBtn').classList.toggle('active', invertScroll);
  document.getElementById('sensBtn').textContent = 'SPEED ' + speeds[speedIdx] + 'X';
  document.getElementById('clickPosBtn').textContent = clicksBottom ? 'BUTTONS: BOT' : 'BUTTONS: TOP';
  document.getElementById('padChassis').classList.toggle('bottom-clicks', clicksBottom);
  document.getElementById('autoPastePill').classList.toggle('on', autoPaste);
}
function togglePadSettings() {
  const p = document.getElementById('padSettingsPopover');
  p.classList.toggle('open');
  document.getElementById('padCfgBtn').classList.toggle('active', p.classList.contains('open'));
}
function toggleInvertScroll() { invertScroll = !invertScroll; localStorage.setItem('meniq_inv_scroll', invertScroll ? '1' : '0'); updatePrefPills(); }
function toggleClicksPos() { clicksBottom = !clicksBottom; localStorage.setItem('meniq_clicks_bot', clicksBottom ? '1' : '0'); updatePrefPills(); }
function cycleSens() { speedIdx = (speedIdx + 1) % speeds.length; localStorage.setItem('meniq_speed_idx', String(speedIdx)); updatePrefPills(); }
function toggleAutoPaste() { autoPaste = !autoPaste; localStorage.setItem('meniq_autopaste', autoPaste ? '1' : '0'); updatePrefPills(); }
function toggleKbd() {
  const d = document.getElementById('kbdDrawer');
  d.classList.toggle('open');
  document.getElementById('kbdToggleBtn').classList.toggle('active', d.classList.contains('open'));
  if (d.classList.contains('open')) setTimeout(() => document.getElementById('padTypeIn').focus(), 60);
}
function sendTypedText() {
  const inp = document.getElementById('padTypeIn');
  if (!inp.value) return;
  sendPad('type', 0, 0, inp.value);
  inp.value = '';
}

function positionFader(knobEl, txtEl, pct) {
  const p = Math.max(0, Math.min(100, pct));
  const clampedTxt = Math.max(7, Math.min(93, p));
  if (knobEl) knobEl.style.bottom = p + '%';
  if (txtEl) txtEl.style.bottom = clampedTxt + '%';
}

function setVol(v, silentHud) {
  curVol = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('ctrlVolSlider').value = curVol;
  const vt = document.getElementById('ctrlVolNum');
  vt.textContent = curVol + '%';
  positionFader(document.getElementById('ccVolFill'), vt, curVol);
  if (!silentHud) hudToast('VOL ' + curVol + '%');
  clearTimeout(window._vt);
  window._vt = setTimeout(() => act('vol', curVol), 42);
}
function stepVol(delta) { setVol(curVol + delta); }

function setBrightness(v) {
  const iv = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('brightSlider').value = iv;
  const bt = document.getElementById('brightNum');
  bt.textContent = iv + '%';
  positionFader(document.getElementById('ccBrightFill'), bt, iv);
  hudToast('BRT ' + iv + '%');
  clearTimeout(window._bt);
  window._bt = setTimeout(() => api('/api/system/brightness?level=' + iv, { method: 'POST' }), 55);
}

(function initFaderChannels() {
  function bindChan(elId, getDisabled, onChange, setDrag) {
    const el = document.getElementById(elId);
    if (!el) return;
    const stage = el.querySelector('.fader-stage') || el;
    let active = false;
    function applyY(clientY) {
      if (getDisabled()) return;
      const r = stage.getBoundingClientRect();
      const pad = 10;
      const usable = Math.max(1, r.height - pad * 2);
      const pct = Math.max(0, Math.min(100, Math.round((((r.bottom - pad) - clientY) / usable) * 100)));
      onChange(pct);
    }
    el.addEventListener('pointerdown', e => {
      if (e.target.closest('.fader-ico-btn')) return;
      if (getDisabled()) return;
      active = true; setDrag(true);
      try { el.setPointerCapture(e.pointerId); } catch {}
      applyY(e.clientY);
    });
    el.addEventListener('pointermove', e => { if (active) applyY(e.clientY); });
    const end = () => { if (active) { active = false; setDrag(false); } };
    el.addEventListener('pointerup', end);
    el.addEventListener('pointercancel', end);
  }
  bindChan('ccBrightPill', () => document.getElementById('brightSlider').disabled, setBrightness, v => { draggingBright = v; });
  bindChan('ccVolPill', () => false, setVol, v => { draggingVol = v; });
})();

/* Horizontal Sleep Timer Slider */
const TIMER_STOPS = [0, 15, 30, 60, 120];
function setTimerThumbStop(stopIdx) {
  const thumb = document.getElementById('timerThumb');
  const pct = 8 + (stopIdx / 4) * 84;
  if (thumb) thumb.style.left = pct.toFixed(1) + '%';
  document.querySelectorAll('.timer-stop-btn').forEach((b, i) => b.classList.toggle('active', i === stopIdx));
}
function selectTimerStop(idx) {
  const safeIdx = Math.max(0, Math.min(4, idx));
  setTimerThumbStop(safeIdx);
  setPwrTimer(TIMER_STOPS[safeIdx]);
}
(function initTimerSlider() {
  const trk = document.getElementById('timerTrack');
  if (!trk) return;
  let active = false, lastIdx = -1;
  function stopFromX(clientX, commit) {
    const r = trk.getBoundingClientRect();
    const usableL = r.left + 24, usableW = Math.max(1, r.width - 48);
    const norm = Math.max(0, Math.min(1, (clientX - usableL) / usableW));
    const idx = Math.round(norm * 4);
    setTimerThumbStop(idx);
    if (commit || idx !== lastIdx) {
      lastIdx = idx;
      if (commit) setPwrTimer(TIMER_STOPS[idx]);
    }
  }
  trk.addEventListener('pointerdown', e => { active = true; draggingTimer = true; try { trk.setPointerCapture(e.pointerId); } catch {} stopFromX(e.clientX, false); });
  trk.addEventListener('pointermove', e => { if (active) stopFromX(e.clientX, false); });
  const end = e => { if (active) { active = false; draggingTimer = false; stopFromX(e.clientX, true); } };
  trk.addEventListener('pointerup', end);
  trk.addEventListener('pointercancel', end);
})();

/* Precision Waveform Scrubber */
let curScrubPct = 0, curWaveformSeed = 'meniq';
function hashStr(s) {
  let h = 2166136261;
  for (let i = 0; i < s.length; ++i) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); }
  return h >>> 0;
}
function drawRuler() {
  const cv = document.getElementById('oledWaveCanvas');
  if (!cv) return;
  const ctx = cv.getContext('2d');
  const w = cv.width, h = cv.height, cy = h * 0.52;
  ctx.clearRect(0, 0, w, h);
  const splitX = Math.max(0, Math.min(w - 2, curScrubPct * w));
  const seed = hashStr(curWaveformSeed || 'meniq');
  const step = 6;
  for (let i = 0, x = 2; x <= w - 2; x += step, ++i) {
    const n1 = Math.abs(Math.sin((i + (seed % 97)) * 0.43) * Math.cos((i + 3) * 0.19));
    const n2 = ((i * 7 + seed) % 11) / 10;
    const barH = 7 + Math.round((n1 * 0.7 + n2 * 0.3) * 26);
    ctx.strokeStyle = x <= splitX ? 'rgba(245,247,250,0.92)' : 'rgba(136,142,155,0.34)';
    ctx.lineWidth = 2.2;
    ctx.beginPath();
    ctx.moveTo(x, cy - barH * 0.5);
    ctx.lineTo(x, cy + barH * 0.5);
    ctx.stroke();
  }
  const nx = Math.max(3, Math.min(w - 3, splitX));
  ctx.fillStyle = '#FF5500';
  ctx.fillRect(nx - 1.5, 2, 3, h - 4);
}
drawRuler();

(function initScrub() {
  const track = document.getElementById('scrubTrack');
  if (!track) return;
  let down = false;
  function seekAt(clientX) {
    if (curDurSec <= 0.5) return;
    const r = track.getBoundingClientRect();
    const pct = Math.max(0, Math.min(1, (clientX - r.left) / Math.max(1, r.width)));
    curScrubPct = pct;
    drawRuler();
    const targetSec = pct * curDurSec;
    document.getElementById('posTxt').textContent = fmtClockSec(targetSec);
    clearTimeout(window._skt);
    window._skt = setTimeout(() => act('seek', targetSec.toFixed(1)), 50);
  }
  track.addEventListener('pointerdown', e => { down = true; try { track.setPointerCapture(e.pointerId); } catch {} seekAt(e.clientX); });
  track.addEventListener('pointermove', e => { if (down) seekAt(e.clientX); });
  const end = () => { down = false; };
  track.addEventListener('pointerup', end); track.addEventListener('pointercancel', end);
})();

/* Circular Click-Wheel Thumb Drag Rotation */
(function initClickWheelRotate() {
  const wheel = document.getElementById('clickWheel');
  if (!wheel) return;
  let tracking = false, lastAng = 0, accum = 0, spun = false;
  function getAngle(cx, cy) {
    const r = wheel.getBoundingClientRect();
    return Math.atan2(cy - (r.top + r.height * 0.5), cx - (r.left + r.width * 0.5));
  }
  function isInRing(cx, cy) {
    const r = wheel.getBoundingClientRect();
    const d = Math.hypot(cx - (r.left + r.width * 0.5), cy - (r.top + r.height * 0.5));
    return d >= 40 && d <= r.width * 0.54;
  }
  wheel.addEventListener('touchstart', e => {
    if (e.touches.length !== 1) return;
    const t = e.touches[0];
    if (!isInRing(t.clientX, t.clientY)) return;
    tracking = true; spun = false; accum = 0;
    lastAng = getAngle(t.clientX, t.clientY);
  }, { passive: true });
  wheel.addEventListener('touchmove', e => {
    if (!tracking || e.touches.length !== 1) return;
    const t = e.touches[0];
    const ang = getAngle(t.clientX, t.clientY);
    let dAng = ang - lastAng;
    if (dAng > Math.PI) dAng -= Math.PI * 2;
    if (dAng < -Math.PI) dAng += Math.PI * 2;
    lastAng = ang;
    accum += dAng;
    if (Math.abs(accum) > 0.24) {
      e.preventDefault();
      if (!spun) { spun = true; wheel.classList.add('spinning'); }
      const steps = Math.trunc(accum / 0.24);
      accum -= steps * 0.24;
      setVol(curVol + steps * 2);
    }
  }, { passive: false });
  const stopSpin = e => {
    if (spun && e.cancelable) e.preventDefault();
    tracking = false; spun = false; accum = 0;
    wheel.classList.remove('spinning');
  };
  wheel.addEventListener('touchend', stopSpin, { passive: false });
  wheel.addEventListener('touchcancel', stopSpin);
})();

/* Knurled Scroll Cylinder */
(function initWheel() {
  const wheel = document.getElementById('wheelStrip');
  const knurl = document.getElementById('scrollKnurl');
  if (!wheel) return;
  let lastY = 0, moved = 0, down = false, knurlPos = 0;
  wheel.addEventListener('touchstart', e => {
    e.preventDefault();
    down = true; moved = 0; lastY = e.touches[0].clientY;
  }, { passive: false });
  wheel.addEventListener('touchmove', e => {
    if (!down) return;
    e.preventDefault();
    const y = e.touches[0].clientY;
    const dy = y - lastY; lastY = y; moved += Math.abs(dy);
    knurlPos = (knurlPos + dy) % 30;
    if (knurl) knurl.style.backgroundPosition = `0 ${knurlPos.toFixed(1)}px`;
    const out = invertScroll ? -dy * 5.0 : dy * 5.0;
    if (Math.abs(out) >= 1) sendPad('fscroll', 0, out);
  }, { passive: false });
  wheel.addEventListener('touchend', e => {
    e.preventDefault();
    if (down && moved < 6) sendPad('mclick');
    down = false;
  }, { passive: false });
})();

/* Precision 60-120Hz Trackpad */
(function initTrackpad() {
  const pad = document.getElementById('padSurface');
  const halo1 = document.getElementById('padHalo');
  const halo2 = document.getElementById('padHalo2');
  const gTxt = document.getElementById('padBadgeTxt');
  function setGestureBadge(txt) {
    if (gTxt) gTxt.textContent = txt.toUpperCase();
  }
  let mode = '', maxTouches = 0, t0Ms = 0, lastTapMs = 0, moved = 0;
  let lastPt = null, lastMid = null, lastDist = 0, s0Mid = null;
  let startMid2 = null, startDist2 = 0, startP0 = null, startP1 = null, twoFingerMode = '', pinchAccum = 0;
  let lastMid3 = null, altTabActive = false, altTabAccumX = 0, altTabAccumY = 0, altTabTimer = 0, swipe3ActionDone = false;
  let velX = 0, velY = 0, rafId = 0;
  let moveBufX = 0, moveBufY = 0, moveScheduled = false;

  function centroid(touches) {
    let sx = 0, sy = 0;
    const len = touches.length;
    for (let i = 0; i < len; i++) { sx += touches[i].clientX; sy += touches[i].clientY; }
    return len ? { x: sx / len, y: sy / len } : null;
  }
  function stopAltTabKeepalive() {
    if (altTabTimer) { clearInterval(altTabTimer); altTabTimer = 0; }
  }
  function startAltTabKeepalive() {
    if (altTabTimer) return;
    altTabTimer = setInterval(() => {
      if (altTabActive) sendPad('app_switch_keepalive');
      else stopAltTabKeepalive();
    }, 2000);
  }
  function finishAltTab() {
    stopAltTabKeepalive();
    if (altTabActive) {
      altTabActive = false;
      sendPad('app_switch_end');
    }
    altTabAccumX = 0;
    altTabAccumY = 0;
    lastMid3 = null;
  }

  function placeHalo(el, cx, cy, show) {
    if (!el) return;
    if (!show) { el.style.opacity = '0'; return; }
    const r = pad.getBoundingClientRect();
    el.style.left = (cx - r.left) + 'px';
    el.style.top = (cy - r.top) + 'px';
    el.style.opacity = '1';
  }
  function ripple(clientX, clientY) {
    const r = pad.getBoundingClientRect();
    const el = document.createElement('div');
    el.className = 'pad-ripple';
    el.style.left = (clientX - r.left) + 'px';
    el.style.top = (clientY - r.top) + 'px';
    pad.appendChild(el);
    setTimeout(() => el.remove(), 340);
  }
  function flushMove() {
    moveScheduled = false;
    if (Math.abs(moveBufX) >= 1 || Math.abs(moveBufY) >= 1) {
      const dx = Math.trunc(moveBufX), dy = Math.trunc(moveBufY);
      moveBufX -= dx; moveBufY -= dy;
      if (dx || dy) sendPad('move', dx, dy);
    }
  }
  function dist(t1, t2) { return Math.hypot(t1.clientX - t2.clientX, t1.clientY - t2.clientY); }
  function mid(t1, t2) { return { x: (t1.clientX + t2.clientX) * 0.5, y: (t1.clientY + t2.clientY) * 0.5 }; }
  function stopInertia() { if (rafId) { cancelAnimationFrame(rafId); rafId = 0; } }
  function startInertia() {
    stopInertia();
    function step() {
      velX *= 0.89; velY *= 0.89;
      if (Math.abs(velX) < 1.2 && Math.abs(velY) < 1.2) return;
      const sx = Math.round(velX), sy = Math.round(velY);
      if (sx || sy) sendPad('fscroll', invertScroll ? -sx : sx, invertScroll ? -sy : sy);
      rafId = requestAnimationFrame(step);
    }
    if (Math.abs(velX) >= 3 || Math.abs(velY) >= 3) rafId = requestAnimationFrame(step);
  }

  pad.addEventListener('touchstart', e => {
    if (e.target.closest('button')) return;
    e.preventDefault();
    stopInertia();
    const n = e.touches.length;
    maxTouches = Math.max(maxTouches, n);
    if (n === 1 && mode === '') {
      t0Ms = performance.now(); moved = 0;
      lastPt = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      placeHalo(halo1, lastPt.x, lastPt.y, true);
      placeHalo(halo2, 0, 0, false);
      if (t0Ms - lastTapMs < 240) { mode = 'drag1'; sendPad('drag_start'); setGestureBadge('DRAG'); }
      else { mode = 'move1'; setGestureBadge('CURSOR'); }
    } else if (n === 2) {
      if (mode === 'drag1') sendPad('drag_end');
      mode = 'scroll2'; t0Ms = performance.now(); moved = 0;
      startP0 = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      startP1 = { x: e.touches[1].clientX, y: e.touches[1].clientY };
      startMid2 = mid(e.touches[0], e.touches[1]);
      lastMid = startMid2;
      startDist2 = dist(e.touches[0], e.touches[1]);
      lastDist = startDist2;
      twoFingerMode = ''; pinchAccum = 0;
      placeHalo(halo1, e.touches[0].clientX, e.touches[0].clientY, true);
      placeHalo(halo2, e.touches[1].clientX, e.touches[1].clientY, true);
      setGestureBadge('SCROLL');
      velX = 0; velY = 0;
    } else if (n >= 3) {
      if (mode === 'drag1') sendPad('drag_end');
      if (mode !== 'swipe3') {
        mode = 'swipe3'; t0Ms = performance.now(); moved = 0;
        altTabActive = false; altTabAccumX = 0; altTabAccumY = 0; swipe3ActionDone = false;
        s0Mid = centroid(e.touches);
        lastMid3 = s0Mid;
        setGestureBadge('3F SWIPE');
      } else {
        lastMid3 = centroid(e.touches);
      }
    }
  }, { passive: false });

  pad.addEventListener('touchmove', e => {
    if (mode === '') return;
    e.preventDefault();
    const spd = speeds[speedIdx];
    if (e.touches.length === 1 && (mode === 'move1' || mode === 'drag1') && lastPt) {
      const cx = e.touches[0].clientX, cy = e.touches[0].clientY;
      const dx = cx - lastPt.x, dy = cy - lastPt.y;
      lastPt = { x: cx, y: cy };
      placeHalo(halo1, cx, cy, true);
      moved += Math.hypot(dx, dy);
      const gain = spd * (1.0 + Math.min(1.6, Math.hypot(dx, dy) * 0.035));
      moveBufX += dx * gain; moveBufY += dy * gain;
      if (!moveScheduled) { moveScheduled = true; requestAnimationFrame(flushMove); }
    } else if (e.touches.length === 2 && mode === 'scroll2' && lastMid) {
      const curMid = mid(e.touches[0], e.touches[1]);
      const curDist = dist(e.touches[0], e.touches[1]);
      const dx = curMid.x - lastMid.x, dy = curMid.y - lastMid.y;
      const dd = curDist - lastDist;
      moved += Math.hypot(dx, dy);
      lastMid = curMid; lastDist = curDist;
      placeHalo(halo1, e.touches[0].clientX, e.touches[0].clientY, true);
      placeHalo(halo2, e.touches[1].clientX, e.touches[1].clientY, true);

      if (twoFingerMode === '') {
        const totalDd = curDist - startDist2;
        const totalD = Math.abs(totalDd);
        const totalM = startMid2 ? Math.hypot(curMid.x - startMid2.x, curMid.y - startMid2.y) : 0;
        let cos = 0;
        if (startP0 && startP1) {
          const d0x = e.touches[0].clientX - startP0.x, d0y = e.touches[0].clientY - startP0.y;
          const d1x = e.touches[1].clientX - startP1.x, d1y = e.touches[1].clientY - startP1.y;
          const l0 = Math.hypot(d0x, d0y), l1 = Math.hypot(d1x, d1y);
          if (l0 > 4 && l1 > 4) cos = (d0x * d1x + d0y * d1y) / (l0 * l1);
        }
        if (totalD >= 22 && totalD > totalM * 1.5 && cos < 0.2) {
          twoFingerMode = 'pinch';
          velX = 0; velY = 0;
          pinchAccum = totalDd;
          setGestureBadge('ZOOM');
        } else if (totalM >= 10 && (cos >= 0.25 || totalM > totalD * 0.9)) {
          twoFingerMode = 'scroll';
          setGestureBadge('SCROLL');
        } else {
          return;
        }
      } else if (twoFingerMode === 'pinch') {
        pinchAccum += dd;
      }

      if (twoFingerMode === 'pinch') {
        setGestureBadge('ZOOM');
        velX = 0; velY = 0;
        const stepPx = 22;
        const steps = Math.trunc(pinchAccum / stepPx);
        if (steps !== 0) {
          pinchAccum -= steps * stepPx;
          sendPad('pinch', 0, Math.max(-4, Math.min(4, steps)) * 120);
        }
      } else {
        setGestureBadge('SCROLL');
        const wheelY = dy * 4.2, wheelX = dx * 3.4;
        velX = wheelX; velY = wheelY;
        const outY = invertScroll ? -wheelY : wheelY;
        const outX = invertScroll ? -wheelX : wheelX;
        if (Math.abs(outY) >= 1 || Math.abs(outX) >= 1) sendPad('fscroll', outX, outY);
      }
    } else if (e.touches.length >= 3 && mode === 'swipe3') {
      const curMid = centroid(e.touches);
      if (!curMid) return;
      if (!s0Mid) s0Mid = curMid;
      if (!lastMid3) lastMid3 = curMid;
      const dx = curMid.x - lastMid3.x;
      const dy = curMid.y - lastMid3.y;
      lastMid3 = curMid;
      moved += Math.hypot(dx, dy);
      const totalDx = curMid.x - s0Mid.x;
      const totalDy = curMid.y - s0Mid.y;
      if (swipe3ActionDone) return;
      if (!altTabActive) {
        if (Math.abs(totalDx) >= 16 && Math.abs(totalDx) >= Math.abs(totalDy) * 0.9) {
          altTabActive = true;
          const dir = totalDx > 0 ? 1 : -1;
          const excess = totalDx - dir * 16;
          const extraSteps = Math.trunc(excess / 38);
          altTabAccumX = excess - extraSteps * 38;
          altTabAccumY = 0;
          setGestureBadge('ALT+TAB');
          sendPad('app_switch_step', dir + extraSteps, 0);
          startAltTabKeepalive();
        } else if (Math.abs(totalDy) >= 20 && Math.abs(totalDy) > Math.abs(totalDx)) {
          setGestureBadge(totalDy > 0 ? 'DESKTOP' : 'TASK VIEW');
          if (totalDy >= 38) {
            swipe3ActionDone = true;
            sendPad('show_desktop');
          } else if (totalDy <= -38) {
            swipe3ActionDone = true;
            sendPad('task_view');
          }
        }
      } else {
        altTabAccumX += dx;
        altTabAccumY += dy;
        const stepX = 38, stepY = 40;
        const sx = Math.trunc(altTabAccumX / stepX);
        const sy = Math.trunc(altTabAccumY / stepY);
        if (sx !== 0 || sy !== 0) {
          if (sx !== 0) {
            altTabAccumX -= sx * stepX;
            altTabAccumY = 0;
          }
          if (sy !== 0) {
            altTabAccumY -= sy * stepY;
            altTabAccumX = 0;
          }
          sendPad('app_switch_step', sx, sy);
        }
      }
    }
  }, { passive: false });

  pad.addEventListener('touchend', e => {
    if (mode === '') return;
    e.preventDefault();
    const dt = performance.now() - t0Ms;
    if (e.touches.length === 0) {
      placeHalo(halo1, 0, 0, false);
      placeHalo(halo2, 0, 0, false);
      setGestureBadge('CURSOR');
      if (mode === 'drag1') sendPad('drag_end');
      else if (mode === 'move1' && maxTouches === 1 && dt < 220 && moved < 10) {
        sendPad('lclick');
        lastTapMs = performance.now();
        if (e.changedTouches[0]) ripple(e.changedTouches[0].clientX, e.changedTouches[0].clientY);
      } else if (mode === 'scroll2' && maxTouches === 2 && dt < 190 && moved < 18 && twoFingerMode !== 'pinch') {
        sendPad('rclick');
        if (e.changedTouches[0]) ripple(e.changedTouches[0].clientX, e.changedTouches[0].clientY);
      } else if (mode === 'scroll2' && twoFingerMode !== 'pinch') {
        startInertia();
      } else if (mode === 'swipe3') {
        if (altTabActive) {
          finishAltTab();
        } else if (!swipe3ActionDone && s0Mid) {
          const endPt = lastMid3 || (e.changedTouches[0] ? { x: e.changedTouches[0].clientX, y: e.changedTouches[0].clientY } : null);
          if (endPt) {
            const dx = endPt.x - s0Mid.x;
            const dy = endPt.y - s0Mid.y;
            if (Math.abs(dx) > 35 && Math.abs(dx) > Math.abs(dy)) sendPad(dx > 0 ? 'app_next' : 'app_prev');
            else if (dy <= -20 && Math.abs(dy) > Math.abs(dx)) sendPad('task_view');
            else if (dy >= 20 && Math.abs(dy) > Math.abs(dx)) sendPad('show_desktop');
          }
        }
      }
      mode = ''; maxTouches = 0; lastPt = null; lastMid = null; s0Mid = null; lastMid3 = null; swipe3ActionDone = false;
      startMid2 = null; startDist2 = 0; startP0 = null; startP1 = null; twoFingerMode = ''; pinchAccum = 0;
    }
  }, { passive: false });

  function resetPadTouch() {
    placeHalo(halo1, 0, 0, false);
    placeHalo(halo2, 0, 0, false);
    setGestureBadge('CURSOR');
    if (mode === 'drag1') sendPad('drag_end');
    finishAltTab();
    mode = ''; maxTouches = 0; lastPt = null; lastMid = null; s0Mid = null; lastMid3 = null; swipe3ActionDone = false;
    startMid2 = null; startDist2 = 0; startP0 = null; startP1 = null; twoFingerMode = ''; pinchAccum = 0;
  }
  window.addEventListener('meniq-ws-reconnect', () => {
    stopInertia();
    moveBufX = 0; moveBufY = 0; velX = 0; velY = 0;
  });
  pad.addEventListener('touchcancel', resetPadTouch);
  window.addEventListener('pagehide', finishAltTab);
  window.addEventListener('blur', finishAltTab);
  document.addEventListener('visibilitychange', () => { if (document.hidden) finishAltTab(); });
})();

/* Clipboard & Magnetic File Drop */
async function pushClipboardText(text, useAutoPaste) {
  if (!text) return;
  const r = await api('/api/clipboard', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text, autoPaste: useAutoPaste })
  });
  hudToast(r.ok ? (useAutoPaste ? 'PASTED' : 'COPIED') : 'SYNC ERR');
}
async function pasteFromIphone() {
  if (navigator.clipboard && navigator.clipboard.readText) {
    try {
      const txt = await navigator.clipboard.readText();
      if (txt) { await pushClipboardText(txt, autoPaste); return; }
    } catch {}
  }
  const inp = document.getElementById('clipInput');
  inp.focus();
  hudToast('PASTE HERE');
}
async function handleDirectPaste(ev) {
  const cd = ev.clipboardData || window.clipboardData;
  if (!cd) return;
  if (cd.items) {
    for (const it of cd.items) {
      if (it.type && it.type.startsWith('image/')) {
        ev.preventDefault();
        const blob = it.getAsFile();
        const fr = new FileReader();
        fr.onload = async () => {
          const r = await api('/api/clipboard', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ imageDataUrl: fr.result, autoPaste })
          });
          hudToast(r.ok ? 'IMG SENT' : 'SEND ERR');
        };
        fr.readAsDataURL(blob);
        return;
      }
    }
  }
  const txt = cd.getData('text');
  if (txt) {
    ev.preventDefault();
    document.getElementById('clipInput').value = '';
    await pushClipboardText(txt, autoPaste);
  }
}
async function sendManualClip() {
  const inp = document.getElementById('clipInput');
  if (!inp.value.trim()) return;
  const t = inp.value; inp.value = '';
  await pushClipboardText(t, autoPaste);
}
async function openInputLinkOnPc() {
  const inp = document.getElementById('clipInput');
  const u = (inp.value || '').trim();
  if (!u) { hudToast('NO URL'); inp.focus(); return; }
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) { inp.value = ''; hudToast('URL OPENED'); }
  else hudToast('BAD URL');
}
async function openPcClipUrl(idx) {
  if (!st || !st.clipboard[idx]) return;
  const u = (st.clipboard[idx].text || '').trim();
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) hudToast('URL OPENED');
}
function cleanClipLink(idx) {
  if (!st || !st.clipboard[idx]) return;
  let txt = (st.clipboard[idx].text || '').trim();
  try {
    const u = new URL(txt.includes('://') ? txt : ('https://' + txt));
    ['utm_source','utm_medium','utm_campaign','utm_term','utm_content','fbclid','gclid','si','igshid','ref'].forEach(k => u.searchParams.delete(k));
    txt = u.toString();
  } catch {}
  pushClipboardText(txt, false);
}
function isLikelyUrl(s) { return /^https?:\/\/\S+/i.test((s || '').trim()); }
function copyShortcutUrl() {
  const url = location.origin + '/api/clipboard?autoPaste=true&' + tokQS();
  if (navigator.clipboard) navigator.clipboard.writeText(url).then(() => hudToast('URL COPIED')).catch(() => prompt('Shortcut URL:', url));
  else prompt('Shortcut URL:', url);
}
async function copyPcClip(idx) {
  if (!st || !st.clipboard[idx]) return;
  const txt = st.clipboard[idx].text || '';
  if (navigator.clipboard) {
    try { await navigator.clipboard.writeText(txt); hudToast('COPIED'); return; } catch {}
  }
  prompt('Copy:', txt);
}

function setDropRing(pct, done) {
  const ring = document.getElementById('dropProgRing');
  const led = document.getElementById('dropPanelLed');
  if (!ring) return;
  const circ = 358.14;
  ring.style.strokeDashoffset = (circ * (1 - Math.max(0, Math.min(1, pct)))).toFixed(2);
  ring.style.stroke = done ? '#22C55E' : '#FF5500';
  if (led) {
    led.classList.toggle('green', !!done);
    led.classList.toggle('orange', !done);
  }
}
function uploadSingleXhr(file, idx, total) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    const sep = '/api/files/upload?name=' + encodeURIComponent(file.name);
    xhr.open('POST', sep + (tok ? '&' + tokQS() : ''), true);
    xhr.upload.onprogress = e => {
      if (e.lengthComputable && e.total > 0) {
        const overall = (idx + e.loaded / e.total) / total;
        setDropRing(overall, false);
      }
    };
    xhr.onload = () => (xhr.status >= 200 && xhr.status < 300) ? resolve() : reject(new Error('HTTP ' + xhr.status));
    xhr.onerror = () => reject(new Error('Network error'));
    xhr.send(file);
  });
}
async function uploadPickedFiles(files) {
  if (!files || !files.length) return;
  const stEl = document.getElementById('upStatus');
  try {
    for (let i = 0; i < files.length; ++i) {
      stEl.textContent = `${i + 1}/${files.length} · ${files[i].name.slice(0,12).toUpperCase()}`;
      await uploadSingleXhr(files[i], i, files.length);
    }
    setDropRing(1, true);
    stEl.textContent = `DELIVERED (${files.length})`;
    hudToast('DELIVERED');
    pollState();
    setTimeout(() => { setDropRing(0, false); stEl.textContent = 'HEIC · PHOTO · FILE'; }, 1600);
  } catch {
    setDropRing(0, false);
    stEl.textContent = 'TRANSFER FAILED';
    hudToast('DROP ERR');
  }
}

/* Sheets & Actions */
function captureShot() {
  hudToast('CAPTURE');
  const url = '/api/screenshot?' + tokQS() + '&t=' + Date.now();
  document.getElementById('shotImg').src = url;
  document.getElementById('shotDl').href = url;
  document.getElementById('shotModal').classList.add('open');
}
function triggerSnapFlash() {
  const b = document.getElementById('snapFlashBtn');
  if (b) { b.classList.add('flash'); setTimeout(() => b.classList.remove('flash'), 220); }
  captureShot();
}
async function copyShotImg() {
  try {
    const img = document.getElementById('shotImg');
    const r = await fetch(img.src);
    const blob = await r.blob();
    if (navigator.clipboard && window.ClipboardItem) {
      await navigator.clipboard.write([new ClipboardItem({ [blob.type || 'image/png']: blob })]);
      hudToast('COPIED');
      return;
    }
  } catch {}
  hudToast('SAVE PHOTO');
}
function openAudioSheet() { document.getElementById('audioSheet').classList.add('open'); }
function openWinSheet() { document.getElementById('winSheet').classList.add('open'); }
function closeWinSheet() { document.getElementById('winSheet').classList.remove('open'); }
function openConnSheet() { document.getElementById('connSheet').classList.add('open'); }
async function selectAudioDev(id) {
  await api('/api/audio/select?id=' + encodeURIComponent(id));
  document.getElementById('audioSheet').classList.remove('open');
  hudToast('AUDIO SW');
  pollState();
}
async function setMixer(pid, proc, vol) {
  await api('/api/mixer/set?pid=' + pid + '&proc=' + encodeURIComponent(proc) + '&vol=' + vol);
}
async function muteMixer(pid, proc) {
  await api('/api/mixer/set?pid=' + pid + '&proc=' + encodeURIComponent(proc) + '&act=mute');
  pollState();
}
let timerMode = 'sleep';
let _sheetAction = null;
function toggleTimerMode() {
  timerMode = timerMode === 'sleep' ? 'shutdown' : 'sleep';
  document.getElementById('timerModeBtn').textContent = timerMode === 'shutdown' ? 'SHUTDOWN' : 'SLEEP';
}
async function pwrCmd(cmd) {
  await api('/api/power/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
  hudToast(cmd.replace('_', ' '));
  setTimeout(pollState, 350);
}
function openPowerSheet(cmd, title, sub, isOrange) {
  document.getElementById('sheetTitle').textContent = title;
  document.getElementById('sheetSub').textContent = sub;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = title.replace('?', '');
  btn.className = isOrange ? 'sheet-confirm orange' : 'sheet-confirm';
  _sheetAction = () => pwrCmd(cmd);
  document.getElementById('confirmSheet').classList.add('open');
}
function openWinCloseSheet() {
  const title = (st && st.activeWindow && st.activeWindow.title) ? st.activeWindow.title : 'Active Window';
  document.getElementById('sheetTitle').textContent = 'Close Active App?';
  document.getElementById('sheetSub').textContent = `Sends close signal to "${title}".`;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = 'Close App';
  btn.className = 'sheet-confirm';
  _sheetAction = () => winAct('close');
  document.getElementById('confirmSheet').classList.add('open');
}
function closeSheet() { _sheetAction = null; document.getElementById('confirmSheet').classList.remove('open'); }
function runSheetAction() { const fn = _sheetAction; closeSheet(); if (fn) fn(); }
async function setPwrTimer(minutes) {
  await api(`/api/power/timer?minutes=${minutes}&mode=${encodeURIComponent(timerMode)}`, { method: 'POST' });
  hudToast(minutes > 0 ? `${timerMode === 'shutdown' ? 'OFF' : 'SLEEP'} ${minutes}M` : 'TIMER OFF');
  pollState();
}
async function toggleDnd() { await api('/api/system/dnd', { method: 'POST' }); pollState(); }
async function mediaRemote(cmd) { await api('/api/media/remote?cmd=' + encodeURIComponent(cmd), { method: 'POST' }); }
async function winAct(cmd) { await api('/api/window/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' }); setTimeout(pollState, 240); }
function fmtClockSec(sec) {
  sec = Math.max(0, Math.floor(sec || 0));
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return h > 0 ? `${h}:${String(m).padStart(2,'0')}:${String(s).padStart(2,'0')}` : `${m}:${String(s).padStart(2,'0')}`;
}

function renderSegMeter(id, pct, hotAt) {
  const el = document.getElementById(id);
  if (!el) return;
  const filled = Math.max(0, Math.min(8, Math.round((pct / 100) * 8)));
  const isHot = pct >= (hotAt || 82);
  let html = '';
  for (let i = 0; i < 8; ++i) {
    html += `<span class="seg-bar${i < filled ? (isHot ? ' hot' : ' on') : ''}"></span>`;
  }
  el.innerHTML = html;
}

function renderState(data) {
  st = data;
  if (data.pcName) {
    const hn = String(data.pcName).trim().toUpperCase().slice(0, 16);
    if (hn) document.getElementById('hostTag').textContent = hn;
  }

  const m = data.media || {};
  const titleStr = m.hasSession && m.title ? m.title : 'Nothing Playing';
  curWaveformSeed = titleStr + (m.artist || '');
  document.getElementById('npTitle').textContent = titleStr;
  document.getElementById('npArtist').textContent = m.hasSession && m.artist ? m.artist : 'Standby';
  document.getElementById('npLyric').textContent = m.lyricLine || '';
  document.getElementById('npApp').textContent = (m.app || 'AUDIO').toUpperCase();
  document.getElementById('oledPlayState').textContent = m.isPlaying ? 'PAUSE' : (m.hasSession ? 'PLAY' : 'IDLE');
  document.getElementById('playBtn').innerHTML = m.isPlaying ? SVG_PAUSE : SVG_PLAY;

  curDurSec = Math.max(0, Number(m.durSec || 0));
  const pos = Math.max(0, Number(m.posSec || 0));
  document.getElementById('posTxt').textContent = fmtClockSec(pos);
  document.getElementById('durTxt').textContent = fmtClockSec(curDurSec);
  curScrubPct = curDurSec > 0 ? Math.min(1, pos / curDurSec) : 0;
  drawRuler();

  const glow = document.getElementById('npGlow');
  if (m.albumArtB64) {
    document.getElementById('npArt').innerHTML = `<img src="data:image/jpeg;base64,${m.albumArtB64}">`;
    glow.style.backgroundImage = `url("data:image/jpeg;base64,${m.albumArtB64}")`;
    glow.style.opacity = '0.12';
  } else {
    document.getElementById('npArt').innerHTML = SVG_VINYL;
    glow.style.backgroundImage = 'none';
    glow.style.opacity = '0';
  }

  document.getElementById('muteOutLed').classList.toggle('orange', !!data.muted);
  document.getElementById('ccVolPill').classList.toggle('muted', !!data.muted);
  document.getElementById('volFaderIco').innerHTML = data.muted ? SVG_VOL_MUTE : SVG_VOL_ON;

  const micMuted = !!data.micMuted;
  const micPin = document.querySelector('#deckMicTile .led-pin');
  micPin.classList.toggle('green', !micMuted);
  micPin.classList.toggle('orange', micMuted);
  document.getElementById('deckMicLbl').textContent = micMuted ? 'MIC MUTED' : 'MIC LIVE';

  if (!draggingVol) {
    curVol = Math.max(0, Math.min(100, Math.round(data.volume || 0)));
    document.getElementById('ctrlVolSlider').value = curVol;
    const vt = document.getElementById('ctrlVolNum');
    vt.textContent = curVol + '%';
    positionFader(document.getElementById('ccVolFill'), vt, curVol);
  }
  if (!draggingBright) {
    const bs = document.getElementById('brightSlider');
    const br = Math.max(0, Math.min(100, Math.round(data.brightness ?? 80)));
    bs.value = br;
    bs.disabled = data.brightnessSupported === false;
    document.getElementById('ccBrightPill').classList.toggle('disabled', data.brightnessSupported === false);
    const bt = document.getElementById('brightNum');
    bt.textContent = data.brightnessSupported === false ? '--' : (br + '%');
    positionFader(document.getElementById('ccBrightFill'), bt, data.brightnessSupported === false ? 0 : br);
  }

  const cpuV = Math.max(0, Math.min(100, data.cpu || 0));
  const gpuV = Math.max(0, Math.min(100, data.gpu || 0));
  const ramV = Math.max(0, Math.min(100, data.ram || 0));
  const batV = Math.max(0, Math.min(100, data.bat || 0));
  document.getElementById('ledCpuTxt').textContent = cpuV + '%';
  document.getElementById('ledGpuTxt').textContent = gpuV + '%';
  document.getElementById('ledRamTxt').textContent = ramV + '%';
  document.getElementById('ledBatTxt').textContent = data.bat ? (batV + '%' + (data.batChg ? '+' : '')) : '--';
  renderSegMeter('segCpu', cpuV, 85);
  renderSegMeter('segGpu', gpuV, 85);
  renderSegMeter('segRam', ramV, 85);
  renderSegMeter('segBat', data.bat ? batV : 0, 101);

  document.getElementById('ctrlMicLed').className = 'led-pin ' + (micMuted ? 'orange' : 'green');
  const micSub = document.getElementById('ctrlMicSub');
  micSub.textContent = micMuted ? 'MUTED' : 'LIVE';
  micSub.className = 'mech-cap-sub ' + (micMuted ? 'hot' : 'live');

  document.getElementById('dndLed').className = 'led-pin' + (data.dndOn ? ' green' : '');
  const dndSub = document.getElementById('dndSub');
  dndSub.textContent = data.dndOn ? 'ON' : 'OFF';
  dndSub.className = 'mech-cap-sub' + (data.dndOn ? ' live' : '');

  document.getElementById('awakeLed').className = 'led-pin' + (data.awakeOn ? ' green' : '');
  const awSub = document.getElementById('awakeSub');
  awSub.textContent = data.awakeOn ? 'ON' : 'OFF';
  awSub.className = 'mech-cap-sub' + (data.awakeOn ? ' live' : '');

  document.getElementById('nightLed').className = 'led-pin' + (data.nightOn ? ' orange' : '');

  const activeOut = (data.audioDevices || []).find(d => d.active);
  const outName = activeOut ? activeOut.name : 'DEFAULT';
  document.getElementById('outDevPill').textContent = outName.toUpperCase();
  document.getElementById('ctrlOutName').textContent = outName.toUpperCase();
  document.getElementById('audioSheetList').innerHTML = (data.audioDevices || []).map(d =>
    `<button class="hw-btn quick-cap" style="width:100%;justify-content:space-between;padding:10px 12px;border-color:${d.active ? 'rgba(255,85,0,0.55)' : 'rgba(255,255,255,0.06)'};" onclick="selectAudioDev('${esc(d.id)}')">
      <span style="overflow:hidden;text-overflow:ellipsis;">${esc(d.name)}</span>
      <span class="led-pin ${d.active ? 'orange' : ''}"></span>
    </button>`
  ).join('') || `<div class="engraved">NO AUDIO DEVICES</div>`;

  const pt = data.powerTimer || {};
  const ptLive = document.getElementById('pwrTimerLive');
  if (pt.active) {
    ptLive.style.display = 'inline';
    ptLive.textContent = (pt.mode === 'shutdown' ? 'OFF ' : 'SLP ') + fmtClockSec(pt.remainingSec);
  } else {
    ptLive.style.display = 'none';
    if (!draggingTimer) setTimerThumbStop(0);
  }

  const aw = data.activeWindow || {};
  const winTitle = aw.title || 'Desktop';
  document.getElementById('fgWinTitle').textContent = winTitle.toUpperCase();
  document.getElementById('winSheetTitle').textContent = winTitle;

  const clipArr = (data.clipboard || []).slice(0, 14);
  const shelfArr = data.shelf || [];
  document.getElementById('clipCountChip').textContent = String(clipArr.length).padStart(2, '0');
  document.getElementById('shelfCountChip').textContent = String(shelfArr.length).padStart(2, '0');

  document.getElementById('clipList').innerHTML = clipArr.map((c, idx) => {
    const rawT = c.text || '';
    const isUrl = isLikelyUrl(rawT);
    const hasTrack = isUrl && /[?&](utm_|fbclid|gclid|si=|igshid=)/i.test(rawT);
    return `<div class="feed-row">
      <div class="feed-thumb">
        ${c.imageB64 ? `<img src="data:image/jpeg;base64,${c.imageB64}">` : `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="var(--titanium)" stroke-width="1.6" stroke-linecap="round"><path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/></svg>`}
      </div>
      <div class="feed-main">
        <div class="feed-title">${esc((rawT || c.preview || 'Image').slice(0, 90))}</div>
        <div class="feed-sub">${esc(c.source || 'CLIP')}</div>
      </div>
      <div style="display:flex;gap:3px;flex:0 0 auto;">
        ${isUrl ? `<button class="feed-act" style="color:var(--orange);" onclick="openPcClipUrl(${idx})">&#8599;</button>` : ''}
        ${hasTrack ? `<button class="feed-act" onclick="cleanClipLink(${idx})">CLN</button>` : ''}
        <button class="feed-act" onclick="copyPcClip(${idx})">Copy</button>
      </div>
    </div>`;
  }).join('') || `<div class="empty-reticle">
    <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="rgba(136,142,155,0.45)" stroke-width="1.3"><circle cx="12" cy="12" r="9" stroke-dasharray="2 3"/><line x1="12" y1="2" x2="12" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/></svg>
    <span class="engraved" style="color:var(--ink);">WAITING FOR SIGNAL</span>
    <span class="engraved" style="font-size:8px;">COPY ON PC OR DROP FILES TO BRIDGE</span>
  </div>`;

  document.getElementById('shelfList').innerHTML = shelfArr.map(s =>
    `<div class="feed-row">
      <div class="feed-thumb">
        ${s.thumbB64 ? `<img src="data:image/jpeg;base64,${s.thumbB64}">` : `<span class="mono" style="font-size:8.5px;font-weight:700;color:var(--orange);">${esc((s.ext || 'FILE').toUpperCase().slice(0,4))}</span>`}
      </div>
      <div class="feed-main">
        <div class="feed-title">${esc(s.name)} &middot; <span style="color:var(--titanium);">${esc(s.size)}</span></div>
        <div class="feed-sub">${esc((s.origin || 'SHELF').toUpperCase())}</div>
      </div>
      <a class="feed-act" href="/api/shelf/download?idx=${s.index}&${tokQS()}" download="${esc(s.name)}">&#10003; Save</a>
    </div>`
  ).join('') || `<div class="empty-reticle">
    <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="rgba(136,142,155,0.45)" stroke-width="1.3"><circle cx="12" cy="12" r="9" stroke-dasharray="2 3"/><line x1="12" y1="2" x2="12" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/></svg>
    <span class="engraved" style="color:var(--ink);">WAITING FOR SIGNAL</span>
    <span class="engraved" style="font-size:8px;">COPY ON PC OR DROP FILES TO BRIDGE</span>
  </div>`;

  document.getElementById('mixerList').innerHTML = (data.mixerApps || []).map(a =>
    `<div style="display:flex;flex-direction:column;gap:5px;padding:6px 0;border-bottom:1px solid rgba(255,255,255,0.05);">
      <div style="display:flex;align-items:center;justify-content:space-between;">
        <span style="font-size:12px;font-weight:550;">${esc(a.name)}</span>
        <button class="pill-key" onclick="muteMixer(${a.pid},'${esc(a.proc)}')">${a.muted ? 'UNMUTE' : 'MUTE'}</button>
      </div>
      <div style="display:flex;align-items:center;gap:8px;">
        <input class="studio-range" type="range" min="0" max="100" value="${a.vol}" oninput="setMixer(${a.pid},'${esc(a.proc)}',this.value)">
        <span class="mono" style="width:32px;text-align:right;font-size:10px;color:var(--titanium);">${a.vol}%</span>
      </div>
    </div>`
  ).join('') || `<div class="engraved">NO ACTIVE AUDIO STREAMS</div>`;
}

function showRelinkCard(msg) {
  authFailed = true;
  wsConnected = false;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) { try { ws.onclose = null; ws.close(); } catch {} ws = null; }
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (pill) { pill.classList.remove('live'); pill.classList.add('warn'); }
  if (txt) txt.textContent = 'PAIR';
  const sub = document.getElementById('connSheetSub');
  if (sub) sub.textContent = msg || 'Enter 6-digit PIN shown in Notch Phone tab';
  document.getElementById('connSheet').classList.add('open');
}

async function submitRelinkPin() {
  const pin = (document.getElementById('pinInput').value || '').trim();
  const errEl = document.getElementById('pinErr');
  errEl.style.display = 'none';
  if (!/^\d{6}$/.test(pin)) {
    errEl.textContent = 'ENTER 6-DIGIT PIN FROM NOTCH';
    errEl.style.display = 'block';
    return;
  }
  try {
    const r = await fetch('/ios/api/pair?pin=' + encodeURIComponent(pin));
    const res = await r.json().catch(() => ({}));
    if (r.ok && res.token) {
      persistToken(res.token);
      authFailed = false;
      retryDelayMs = 0;
      document.getElementById('connSheet').classList.remove('open');
      document.getElementById('pinInput').value = '';
      hudToast('PAIRED');
      forceReconnectNow();
      pollState();
    } else {
      errEl.textContent = (res.error || 'INVALID PIN').toUpperCase();
      errEl.style.display = 'block';
    }
  } catch {
    errEl.textContent = 'PC UNREACHABLE';
    errEl.style.display = 'block';
  }
}

async function pollState() {
  if (authFailed) return;
  try {
    const r = await api('/ios/api/state');
    if (r.status === 401) { showRelinkCard('Re-link required'); return; }
    if (r.ok) renderState(await r.json());
  } catch {}
}

function updateConnPill() {
  if (authFailed) return;
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (wsConnected) {
    pill.classList.remove('warn');
    pill.classList.add('live');
    txt.textContent = latencyMs > 0 ? `${latencyMs}ms` : 'LIVE';
  } else {
    pill.classList.remove('live');
    pill.classList.add('warn');
    txt.textContent = 'SYNC';
  }
}

let wsTimer = 0, pongTimer = 0, retryDelayMs = 0;
function forceReconnectNow() {
  if (authFailed) return;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) { try { ws.onclose = null; ws.onerror = null; ws.close(); } catch {} ws = null; }
  wsConnected = false;
  retryDelayMs = 0;
  updateConnPill();
  connectWs();
}

function connectWs() {
  if (authFailed) return;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  try {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const sock = new WebSocket(`${proto}//${location.host}/ws?${tokQS()}`);
    ws = sock;
    sock.onopen = () => {
      if (ws !== sock) return;
      wsConnected = true;
      retryDelayMs = 0;
      updateConnPill();
      try { window.dispatchEvent(new Event('meniq-ws-reconnect')); } catch {}
      try { sock.send(JSON.stringify({ type: 'ping', ts: Date.now() })); } catch {}
      pushPhoneBattery(sock);
    };
    sock.onmessage = ev => {
      if (ws !== sock) return;
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'pong') {
          clearTimeout(pongTimer);
          if (msg.ts) latencyMs = Math.max(1, Date.now() - msg.ts);
          updateConnPill();
        } else if (msg.type === 'sync' && msg.state) {
          renderState(msg.state);
        }
      } catch {}
    };
    sock.onclose = ev => {
      if (ws !== sock) return;
      clearTimeout(pongTimer);
      wsConnected = false;
      if (ev && ev.code === 4001) { showRelinkCard('Re-link required'); return; }
      updateConnPill();
      retryDelayMs = retryDelayMs ? Math.min(3500, Math.round(retryDelayMs * 1.5)) : 400;
      wsTimer = setTimeout(connectWs, retryDelayMs);
    };
  } catch {
    retryDelayMs = retryDelayMs ? Math.min(3500, retryDelayMs * 1.5) : 700;
    wsTimer = setTimeout(connectWs, retryDelayMs);
  }
}

['visibilitychange', 'pageshow', 'focus', 'online'].forEach(evName => {
  window.addEventListener(evName, () => {
    if (!document.hidden && !authFailed) {
      forceReconnectNow();
      pollState();
    }
  });
});

let batMonitorAttached = false;
function pushPhoneBattery(targetWs) {
  if (!navigator.getBattery) return;
  navigator.getBattery().then(b => {
    const emit = () => {
      const s = targetWs && targetWs.readyState === WebSocket.OPEN ? targetWs : ws;
      if (!s || s.readyState !== WebSocket.OPEN) return;
      try {
        s.send(JSON.stringify({
          type: 'phone_battery',
          level: Math.round((b.level || 0) * 100),
          charging: !!b.charging,
          device: /iPhone|iPad/i.test(navigator.userAgent || '') ? 'iPhone' : 'Mobile'
        }));
      } catch {}
    };
    emit();
    if (!batMonitorAttached) {
      batMonitorAttached = true;
      try { b.addEventListener('levelchange', emit); } catch {}
      try { b.addEventListener('chargingchange', emit); } catch {}
    }
  }).catch(() => {});
}

updatePrefPills();
renderSegMeter('segCpu', 0, 85);
renderSegMeter('segGpu', 0, 85);
renderSegMeter('segRam', 0, 85);
renderSegMeter('segBat', 0, 101);
setTimerThumbStop(0);
const initTab = URL_PARAMS.get('tab');
if (initTab && document.getElementById('tab-' + initTab)) {
  const idxMap = { deck: 0, pad: 1, clip: 2, ctrl: 3 };
  const idx = idxMap[initTab] ?? 0;
  switchTab(initTab, idx, document.querySelectorAll('.dock-detent')[idx]);
}
if (authFailed) { showRelinkCard('Enter 6-digit PIN to pair'); }
else {
  pollState();
  connectWs();
}
setInterval(() => { if (!wsConnected && !authFailed) pollState(); }, 2500);
setInterval(() => {
  if (authFailed || document.hidden) return;
  if (ws && ws.readyState === WebSocket.OPEN) {
    try {
      clearTimeout(pongTimer);
      ws.send(JSON.stringify({ type: 'ping', ts: Date.now() }));
      pongTimer = setTimeout(() => {
        if (!authFailed && !document.hidden) forceReconnectNow();
      }, 3000);
    } catch { forceReconnectNow(); }
  }
}, 4000);
</script>
</body>
</html>
""";
        }
    }
}
