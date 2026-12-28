using System.Net.Http;
using System.Diagnostics;
using Laia.Common;

namespace Laia.Sim;

/// <summary>
/// The whole sim-side app: a radio icon in the system tray. It finds the LAIA Server on its own,
/// records while push-to-talk is held, sends the call to the server and plays the controller's reply.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private enum Light { Searching, WarmingUp, Ready, Talking, Problem }

    private readonly NotifyIcon _tray;
    private readonly SimSettings _settings = SimSettings.Load();
    private readonly PttMonitor _ptt = new();
    private readonly Recorder _recorder = new();
    private readonly ServerLink _link = new();
    private readonly RadioLogForm _radioLog = new();
    private readonly NoticesForm _notices = new();
    private ToolStripMenuItem _noticesItem = null!, _speakItem = null!, _vatsimItem = null!;
    private readonly HashSet<string> _spoken = new();
    private System.Speech.Synthesis.SpeechSynthesizer? _voice;
    private readonly SimLink _sim = new();
    private readonly ToolStripMenuItem _simItem = new("Waiting for MSFS") { Enabled = false };
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pttItem;
    private readonly ToolStripMenuItem _logItem;
    private readonly ToolStripMenuItem _updateItem;
    private readonly Updater _updates;
    private readonly System.Windows.Forms.Timer _heartbeat = new() { Interval = 5000 };
    private readonly Dictionary<Light, Icon> _icons;
    private ServerInfo? _server;
    private bool _busy;
    private int _misses;
    private bool _searching;
    private string _lastSpeech = "";

    public TrayApp(bool forcePttSetup)
    {
        _icons = new()
        {
            [Light.Searching] = Theme.StatusIcon(Theme.Muted),
            [Light.WarmingUp] = Theme.StatusIcon(Theme.Warn),
            [Light.Ready] = Theme.StatusIcon(Theme.Ok),
            [Light.Talking] = Theme.StatusIcon(Theme.Accent),
            [Light.Problem] = Theme.StatusIcon(Theme.Bad),
        };

        _statusItem = new ToolStripMenuItem("Looking for LAIA Server…") { Enabled = false };
        _pttItem = new ToolStripMenuItem("Settings…", null, async (_, _) => await OpenSettingsAsync()) { Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        _logItem = new ToolStripMenuItem("Show radio transcript", null, (_, _) => ToggleLog()) { Checked = _settings.ShowTranscript };
        _updates = new Updater(() => _server) { IsCloud = () => _settings.UseCloud };
        _updateItem = new ToolStripMenuItem("Check for updates", null, async (_, _) => await UpdateClickedAsync());
        var menu = new ContextMenuStrip { ShowImageMargin = false, Font = new Font("Segoe UI", 10f) };
        menu.Items.Add(_statusItem);
        menu.Items.Add(_simItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pttItem);
        menu.Items.Add(_logItem);
        _noticesItem = new ToolStripMenuItem("Show traffic notices", null, (_, _) => ToggleNotices()) { Checked = _settings.ShowNotices };
        _speakItem = new ToolStripMenuItem("Speak traffic notices", null, (_, _) => { _settings.SpeakNotices = !_settings.SpeakNotices; _speakItem.Checked = _settings.SpeakNotices; _settings.Save(); }) { Checked = _settings.SpeakNotices };
        menu.Items.Add(_noticesItem);
        menu.Items.Add(_speakItem);
        // VATSIM mode (Release D, user 26 Dec: "The ability to turn off LAIA world injection into the SIM aka VATSIM mode").
        _vatsimItem = new ToolStripMenuItem("VATSIM mode (no LAIA traffic or notices)", null, (_, _) => ToggleVatsim()) { Checked = _settings.VatsimMode };
        menu.Items.Add(_vatsimItem);
        // LAIA World (25 Dec): pilots get the live map; restarting and updating the servers is the admin's, on the Hub's control page.
        menu.Items.Add(new ToolStripMenuItem("Open the live map", null, (_, _) => OpenControlPage()));
        menu.Items.Add(_updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit LAIA Sim", null, (_, _) => ExitThread()));

        _tray = new NotifyIcon
        {
            Icon = _icons[Light.Searching],
            Text = "LAIA Sim - looking for server",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ToggleLog(forceShow: true);

        ApplyAudioSettings();
        _ptt.Binding = _settings.Ptt;
        _ptt.Pressed += OnPttPressed;
        _ptt.Released += OnPttReleased;
        UpdatePttMenu();

        _sim.Server = () => _server;
        _sim.Pilot = () => (_settings.PilotId, _settings.SimBriefUser ?? "", _settings.VatsimMode);
        _sim.Gates = () => (_settings.DepGate, _settings.ArrGate, _settings.GatesFor);
        var ui = SynchronizationContext.Current;
        _sim.StatusChanged += st => ui?.Post(_ => _simItem.Text = st, null);
        _ = _notices.Handle;   // so notices can be posted to it before it's first shown
        _notices.ResumeClicked += () => _sim.RequestResume();
        _sim.NoticesChanged += OnNotices;
        _sim.NoModels += () => ui?.Post(_ => _tray.ShowBalloonTip(10000, "LAIA Sim — no traffic models found", "Traffic will be plain default aircraft. Open Settings > Traffic data to see how to get the free FSLTL models.", ToolTipIcon.Warning), null);
        _sim.VatsimBecauseChanged += why => ui?.Post(_ =>
        {
            if (why is not null) _tray.ShowBalloonTip(10000, "LAIA Sim — VATSIM mode", why, ToolTipIcon.Warning);
            else _tray.ShowBalloonTip(5000, "LAIA Sim", "Your new callsign is clear — LAIA traffic and notices are back on.", ToolTipIcon.Info);
        }, null);
        _sim.Start();

        _updates.Changed += () => ui?.Post(_ => RefreshUpdateItem(), null);
        _updates.ExitRequested += () => ui?.Post(_ => ExitThread(), null);
        _updates.Notify += (title, text) => ui?.Post(_ => _tray.ShowBalloonTip(6000, title, text, ToolTipIcon.Info), null);
        _heartbeat.Tick += async (_, _) =>
        {
            await HeartbeatAsync();
            try { await _updates.TickAsync(); RefreshUpdateItem(); } catch { }
        };
        _heartbeat.Start();

        // Kick off once the message loop is running.
        var kick = new System.Windows.Forms.Timer { Interval = 300 };
        kick.Tick += async (_, _) =>
        {
            kick.Stop();
            kick.Dispose();
            if (_settings.Ptt is null || forcePttSetup) SetupPtt();
            await DiscoverAsync();
        };
        kick.Start();
    }

    // ------------------------------------------------------------------ updates

    private void RefreshUpdateItem()
    {
        _updateItem.Text = _updates.Available ? _updates.MenuText : "Check for updates";
        _updateItem.Font = new Font("Segoe UI", 10f, _updates.Available ? FontStyle.Bold : FontStyle.Regular);
    }

    private async Task UpdateClickedAsync()
    {
        if (!_updates.Available)
        {
            await _updates.CheckAsync();
            RefreshUpdateItem();
            if (!_updates.Available) { _tray.ShowBalloonTip(4000, "LAIA", $"LAIA is up to date ({Updater.Current}).", ToolTipIcon.Info); return; }
        }
        var answer = MessageBox.Show($"{_updates.MenuText}?\n\nLAIA Sim closes while its installer runs and starts again when it's done.",
            "LAIA update", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.OK) await _updates.RunAsync();
    }

    // ------------------------------------------------------------------ server connection

    private async Task DiscoverAsync()
    {
        if (_searching) return;
        _searching = true;
        try
        {
            await ConnectCloudAsync(); return;
            SetState(Light.Searching, "Looking for LAIA Server on your network…");
            // Local means the ATC PC: the cloud server on the NAS answers on the network too, so leave it out here.
            var cloudHost = ServerChoice.HostOf(_settings.CloudAddress);
            var found = (await Discovery.FindServersAsync(TimeSpan.FromSeconds(2)))
                .Where(s => !string.Equals(s.Machine, cloudHost, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                SetState(Light.Searching, "LAIA Server not found yet - is the ATC PC on?");
                return;
            }
            var pick = found.FirstOrDefault(s => string.Equals(s.Machine, _settings.PreferredServer, StringComparison.OrdinalIgnoreCase))
                       ?? found.OrderBy(s => s.Machine).First();
            var isNew = _server?.Machine != pick.Machine;
            _server = pick;
            _misses = 0;
            if (_settings.PreferredServer != pick.Machine) { _settings.PreferredServer = pick.Machine; _settings.Save(); }
            Log.Write($"Paired with {pick.Machine} at {pick.Address}:{pick.Port} (v{pick.Version}); {found.Count} server(s) found");
            if (isNew && found.Count > 1)
                _tray.ShowBalloonTip(5000, "LAIA", $"Found {found.Count} LAIA servers. Using {pick.Machine}.", ToolTipIcon.Info);
            await HeartbeatAsync();
        }
        catch (Exception ex)
        {
            Log.Write("Discovery error: " + ex.Message);
            SetState(Light.Problem, "Network problem while looking for the server");
        }
        finally { _searching = false; }
    }

    /// <summary>
    /// Cloud: the shared LAIA Server on the NAS. Tries its address first; at home the name may not resolve
    /// (the NAS container's name isn't in DNS), so it also listens for it answering on the network.
    /// </summary>
    private async Task ConnectCloudAsync()
    {
        var address = string.IsNullOrWhiteSpace(_settings.CloudAddress) ? ServerChoice.DefaultCloudAddress : _settings.CloudAddress.Trim();
        SetState(Light.Searching, $"Looking for the cloud LAIA Server ({address})…");
        var pick = await ServerChoice.ProbeAsync(address, TimeSpan.FromSeconds(4));
        if (pick is null)
        {
            var host = ServerChoice.HostOf(address);
            var found = await Discovery.FindServersAsync(TimeSpan.FromSeconds(2));
            pick = found.FirstOrDefault(s => string.Equals(s.Machine, host, StringComparison.OrdinalIgnoreCase));
        }
        if (pick is null)
        {
            SetState(Light.Searching, $"Cloud LAIA Server ({address}) not reachable yet");
            return;
        }
        _hub = pick;
        var world = await AskWorldAsync(pick);
        _server = world ?? pick;
        _misses = 0;
        _worldCheckedAt = DateTime.UtcNow;
        Log.Write(world is null
            ? $"Using LAIA World at {pick.Machine} ({pick.BaseUrl}, v{pick.Version})"
            : $"LAIA World: {pick.Machine} says World is on {world.Machine} — flying with it at {world.BaseUrl} (v{world.Version})");
        await HeartbeatAsync();
    }

    // Release B (user, 25 Dec): one address — the Hub. It says where World runs (the NUC, or the Hub itself as its
    // backup); LAIA Sim flies with that box, asks again every 15 s and follows it at once (decided: immediate handback).
    private ServerInfo? _hub;
    private DateTime _worldCheckedAt = DateTime.MinValue;

    /// <summary>Where the Hub says World is; null for "the Hub itself" (or an older server without the question).</summary>
    private static async Task<ServerInfo?> AskWorldAsync(ServerInfo hub)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var resp = await http.GetAsync(hub.BaseUrl.TrimEnd('/') + "/api/world?from=sim");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            if (r.TryGetProperty("self", out var self) && self.GetBoolean()) return null;
            string S(string k) => r.TryGetProperty(k, out var v) ? v.ToString() : "";
            var port = r.TryGetProperty("port", out var p) && p.TryGetInt32(out var pi) ? pi : LaiaPorts.Http;
            var scheme = S("scheme").Length > 0 ? S("scheme") : "http";
            return new ServerInfo($"LAIA World on {S("machine")}", S("machine"), S("address"), port, S("version"), scheme, S("role"));
        }
        catch { return null; }
    }

    /// <summary>Every 15 s: has World moved (the NUC down, or back)? Then fly with the box the Hub names now.</summary>
    private async Task FollowWorldAsync()
    {
        if (_hub is null || _server is null || DateTime.UtcNow - _worldCheckedAt < TimeSpan.FromSeconds(15)) return;
        _worldCheckedAt = DateTime.UtcNow;
        var world = await AskWorldAsync(_hub);
        var target = world ?? _hub;
        if (string.Equals(target.BaseUrl, _server.BaseUrl, StringComparison.OrdinalIgnoreCase)) return;
        Log.Write(world is null
            ? $"LAIA World: World isn't answering — flying with the Hub {_hub.Machine} until it's back"
            : $"LAIA World: World is on {world.Machine} again — flying with it");
        _server = target;
        _misses = 0;
    }

    private async Task HeartbeatAsync()
    {
        if (_busy) return;
        if (_server is null) { await DiscoverAsync(); return; }
        var (ok, speech, detail) = await _link.StatusAsync(_server);
        if (!ok)
        {
            // World stopped answering: ask the Hub again (it names itself while World is down).
            if (++_misses >= 2) { _server = null; await DiscoverAsync(); }
            return;
        }
        await FollowWorldAsync();
        if (_server is null) return;
        _misses = 0;
        if (speech != _lastSpeech) Log.Write($"Server speech status: {speech} {detail}");
        var wasReady = _lastSpeech == "ready";
        _lastSpeech = speech;
        switch (speech)
        {
            case "off":
                // LAIA World runs traffic only for now (no speech engine).
                SetState(Light.Ready, $"Connected to LAIA World ({_server.Machine})");
                break;
            case "ready":
                SetState(Light.Ready, _settings.Ptt is null
                    ? $"Connected to {_server.Machine} - set a push-to-talk button"
                    : $"Connected to {_server.Machine} - hold {_settings.Ptt.Describe()} to talk");
                if (!wasReady && !_settings.FirstRunDone && _settings.Ptt is not null)
                {
                    _settings.FirstRunDone = true;
                    _settings.Save();
                    _tray.ShowBalloonTip(6000, "LAIA is ready", $"Hold {_settings.Ptt.Describe()} and call the controller, e.g. \"LaGuardia Ground, Delta 123, radio check.\"", ToolTipIcon.Info);
                    if (_settings.ShowTranscript) ToggleLog(forceShow: true);
                }
                break;
            case "error":
                SetState(Light.Problem, $"{_server.Machine}: {detail ?? "speech engine problem"}");
                break;
            default:
                SetState(Light.WarmingUp, $"{_server.Machine} is warming up its speech engine…");
                break;
        }
    }

    // ------------------------------------------------------------------ push-to-talk

    private void OnPttPressed()
    {
        if (_busy) return;
        if (_server is null || _lastSpeech != "ready")
        {
            _tray.ShowBalloonTip(3000, "LAIA", _server is null ? "Not connected to LAIA World yet." : _lastSpeech == "off" ? "Voice ATC isn't part of LAIA World yet — traffic only for now." : "The server is still warming up.", ToolTipIcon.Warning);
            return;
        }
        try
        {
            if (_settings.RadioClicks) _ = Player.PlayAsync(Player.Click(false));
            _recorder.Start();
            SetState(Light.Talking, "Transmitting…");
        }
        catch (Exception ex)
        {
            Log.Write("Microphone error: " + ex);
            SetState(Light.Problem, "Couldn't open the microphone. Check Windows sound settings.");
        }
    }

    private async void OnPttReleased()
    {
        if (!_recorder.IsRecording || _server is null) return;
        _busy = true;
        try
        {
            var (wav, length) = await _recorder.StopAsync();
            if (_settings.RadioClicks) _ = Player.PlayAsync(Player.Click(true));
            if (length < TimeSpan.FromMilliseconds(350)) { await HeartbeatAsync(); return; }
            SetState(Light.Talking, "Waiting for ATC…");
            var result = await _link.TransmitAsync(_server, wav);
            if (result is null) { Log.Write("Server heard nothing real; no reply"); return; }
            _radioLog.Add("YOU", string.IsNullOrWhiteSpace(result.Heard) ? "(nothing heard)" : result.Heard, Theme.Text);
            Log.Write($"Radio: you \"{result.Heard}\" -> {(result.Audio.Length == 0 ? "no reply (" + result.Note + ")" : "ATC \"" + result.Reply + "\"")}");
            if (result.Audio.Length == 0)
            {
                _radioLog.Add("NO REPLY", result.Note, Theme.Muted);
                return;
            }
            _radioLog.Add("ATC", result.Reply, Theme.Accent);
            await Player.PlayAsync(result.Audio);
        }
        catch (RadioException ex)
        {
            Log.Write("Radio error: " + ex.Message);
            _tray.ShowBalloonTip(4000, "LAIA", ex.Message, ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Log.Write("Transmit failed: " + ex);
            _tray.ShowBalloonTip(4000, "LAIA", "Lost contact with the LAIA Server.", ToolTipIcon.Warning);
            _misses++;
        }
        finally
        {
            _busy = false;
            await HeartbeatAsync();
        }
    }

    private void SetupPtt()
    {
        _ptt.Suspended = true;
        try
        {
            using var f = new PttSetupForm(_settings.Ptt);
            if (f.ShowDialog() == DialogResult.OK && f.Result is not null)
            {
                _settings.Ptt = f.Result;
                _settings.Save();
                _ptt.Binding = f.Result;
                Log.Write("Push-to-talk set to " + f.Result.Describe());
            }
        }
        finally { _ptt.Suspended = false; }
        UpdatePttMenu();
        _ = HeartbeatAsync();
    }

    private void UpdatePttMenu() { }

    private void ApplyAudioSettings()
    {
        _recorder.DeviceId = _settings.MicDeviceId;
        Player.DeviceId = _settings.SpeakerDeviceId;
        Player.Volume = Math.Clamp(_settings.Volume, 0, 100) / 100f;
    }

    private bool _settingsOpen;

    private async Task OpenSettingsAsync()
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        _ptt.Suspended = true;
        try
        {
            var (mode, address) = (_settings.ServerMode, _settings.CloudAddress);
            using var f = new SettingsForm(_settings, _server, _link, async () => { _server = null; await DiscoverAsync(); }, _lastSpeech);
            if (f.ShowDialog() == DialogResult.OK)
            {
                ApplyAudioSettings();
                _ptt.Binding = _settings.Ptt;
                Log.Write("Settings saved");
                if (mode != _settings.ServerMode || address != _settings.CloudAddress)
                {
                    Log.Write($"Server choice: {_settings.ServerMode}{(_settings.UseCloud ? " (" + _settings.CloudAddress + ")" : "")}");
                    _server = null;
                    await DiscoverAsync();
                }
            }
        }
        finally { _ptt.Suspended = false; _settingsOpen = false; }
        await HeartbeatAsync();
    }

    // ------------------------------------------------------------------ misc UI

    private void ToggleLog(bool forceShow = false)
    {
        if (forceShow || !_radioLog.Visible)
        {
            _radioLog.Show();
            _settings.ShowTranscript = true;
        }
        else
        {
            _radioLog.Hide();
            _settings.ShowTranscript = false;
        }
        _logItem.Checked = _settings.ShowTranscript;
        _settings.Save();
    }

    private void ToggleVatsim()
    {
        _settings.VatsimMode = !_settings.VatsimMode;
        _vatsimItem.Checked = _settings.VatsimMode;
        _settings.Save();
        Log.Write(_settings.VatsimMode ? "VATSIM mode on: no LAIA traffic or notices in this sim" : "VATSIM mode off: LAIA traffic and notices back on");
        _tray.ShowBalloonTip(4000, "LAIA Sim", _settings.VatsimMode ? "VATSIM mode on — LAIA draws no traffic in your sim and sends no notices. Friends still see you." : "VATSIM mode off — LAIA traffic and notices are back on.", ToolTipIcon.Info);
    }

    private void ToggleNotices()
    {
        _settings.ShowNotices = !_settings.ShowNotices;
        if (_settings.ShowNotices) _notices.Show(); else _notices.Hide();
        _noticesItem.Checked = _settings.ShowNotices;
        _settings.Save();
    }

    /// <summary>New notices from the server: shown in the notices window; new warnings and sequence changes spoken
    /// (Windows' built-in voice) when that's on. Each notice is spoken once while it lasts.</summary>
    private void OnNotices(List<Laia.Common.SimConnect.NoticeDto> list)
    {
        try
        {
            _notices.BeginInvoke(() =>
            {
                // The "Ready to resume" button is shown even with notices turned off (paused in the air, user 24 Dec).
                if ((_settings.ShowNotices && list.Count > 0 || list.Any(n => n.Action == "resume")) && !_notices.Visible) _notices.Show();
                _notices.Show(list);
                if (_settings.SpeakNotices)
                {
                    foreach (var n in list)
                    {
                        // A sequence notice is spoken again only when its text changes (a new number or new neighbours).
                        var key = n.Id.EndsWith(":seq") ? n.Id + n.Text : n.Id;
                        if (!_spoken.Add(key)) continue;
                        if (!n.Warning && !n.Id.EndsWith(":seq")) continue;
                        try { (_voice ??= new System.Speech.Synthesis.SpeechSynthesizer()).SpeakAsync(n.Text.Replace(" — ", ". ")); } catch { }
                    }
                    _spoken.RemoveWhere(k => !list.Any(n => k.StartsWith(n.Id)));
                }
            });
        }
        catch { }
    }

    /// <summary>Asks the server to restart its service (user, 24 Nov: restart it without going to the other PC).</summary>
    private async Task RestartServerAsync()
    {
        if (_server is null) { _tray.ShowBalloonTip(3000, "LAIA", "Not connected to LAIA Server yet.", ToolTipIcon.Info); return; }
        if (MessageBox.Show("Restart LAIA Server? Traffic stops for about 20 seconds.", "LAIA", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var r = await http.PostAsync(_server.BaseUrl.TrimEnd('/') + "/api/restart", null);
            _tray.ShowBalloonTip(4000, "LAIA", r.IsSuccessStatusCode ? "LAIA Server is restarting — back in about 20 seconds." : $"The server answered {(int)r.StatusCode}.", ToolTipIcon.Info);
            Log.Write("Restart LAIA Server asked for: " + (int)r.StatusCode);
        }
        catch (Exception ex) { _tray.ShowBalloonTip(4000, "LAIA", "Couldn't reach LAIA Server: " + ex.Message, ToolTipIcon.Warning); }
    }

    private void OpenControlPage()
    {
        if (_server is null) { _tray.ShowBalloonTip(3000, "LAIA", "Not connected to LAIA Server yet.", ToolTipIcon.Info); return; }
        try { Process.Start(new ProcessStartInfo(_server.BaseUrl.TrimEnd('/') + "/map") { UseShellExecute = true }); } catch { }
    }

    private void SetState(Light light, string text)
    {
        if (_exiting) return;
        try { _tray.Icon = _icons[light]; } catch (Exception ex) { Log.Write("Tray icon update failed: " + ex.Message); }
        _statusItem.Text = text;
        var tip = "LAIA Sim - " + text;
        try { _tray.Text = tip.Length > 63 ? tip[..62] + "…" : tip; } catch { }
    }

    private bool _exiting;

    protected override void ExitThreadCore()
    {
        _exiting = true;
        _tray.Visible = false;
        _tray.Dispose();
        _ptt.Dispose();
        _heartbeat.Dispose();
        _radioLog.Dispose();
        _sim.Dispose();
        base.ExitThreadCore();
    }
}
