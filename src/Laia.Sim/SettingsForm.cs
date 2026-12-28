using System.Drawing.Drawing2D;
using System.Text.Json;
using Laia.Common;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Laia.Sim;

/// <summary>
/// LAIA Sim settings. Audio and push-to-talk are saved on this PC. Flight plan, Navigraph and
/// traffic-data keys are sent to LAIA Server and stored (encrypted) on the ATC PC, which uses them.
/// </summary>
internal sealed class SettingsForm : Form
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly SimSettings _s;
    private readonly ServerInfo? _server;
    private readonly ServerLink? _link;
    private readonly Func<Task>? _rediscover;
    private readonly string _speech;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(32, 24, 32, 12) };
    private readonly FlowLayoutPanel _nav = new() { Dock = DockStyle.Left, Width = 210, BackColor = Color.FromArgb(9, 13, 24), Padding = new Padding(10, 18, 10, 12), FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Dictionary<string, Control> _pages = new();
    private readonly Dictionary<string, NavItem> _navItems = new();
    private readonly MicMonitor _mic = new();
    private readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = 50 };

    // Audio
    private DarkCombo _micBox = null!, _spkBox = null!;
    private LevelMeter _meter = null!;
    private Slider _volume = null!;
    private CheckBox _clicks = null!, _autostart = null!;
    // Connection
    private TextBox _cloudAddress = null!;
    // Push-to-talk
    private PttBinding? _ptt;
    private Label _pttLabel = null!;
    // Server-side
    private TextBox _simbrief = null!, _airlabs = null!, _aeroapi = null!;
    private RadioButton _srcAig = null!, _srcAirlabs = null!;
    private Label _airlabsHint = null!, _aeroapiHint = null!, _serverBanner = null!;
    private bool _airlabsRemove, _aeroapiRemove;
    private string _loadedSimbrief = "", _loadedSource = "aig";
    private readonly List<Control> _serverControls = new();

    public SettingsForm(SimSettings settings, ServerInfo? server, ServerLink? link, Func<Task>? rediscover, string speechStatus, JsonDocument? demoServerSettings = null)
    {
        _s = settings;
        _server = server;
        _link = link;
        _rediscover = rediscover;
        _speech = speechStatus;
        _ptt = settings.Ptt;

        Theme.Apply(this);
        Text = "LAIA Sim - Settings";
        Icon = Theme.AppIcon(32);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 600);
        MinimumSize = new Size(720, 480);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Theme.Bg };
        footer.Paint += (_, e) => { using var p = new Pen(Theme.Line); e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        var save = Theme.PrimaryButton("Save");
        var cancel = Theme.SecondaryButton("Cancel");
        save.Anchor = cancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);
        footer.Resize += (_, _) =>
        {
            save.Location = new Point(footer.Width - save.Width - 28, 16);
            cancel.Location = new Point(save.Left - cancel.Width - 10, 16);
        };
        save.Click += async (_, _) => await SaveAsync();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = save;
        CancelButton = cancel;

        BuildNav();
        Controls.Add(_content);
        Controls.Add(footer);
        Controls.Add(_nav);

        AddPage("Audio", "", BuildAudio());
        AddPage("Push-to-talk", "", BuildPtt());
        AddPage("Flight plan", "", BuildFlightPlan());
        AddPage("Navigraph", "", BuildNavigraph());
        AddPage("Traffic data", "", BuildTraffic());
        AddPage("Connection", "", BuildConnection());
        AddPage("About", "", BuildAbout());
        ShowPage("Audio");
        Theme.Done(this);

        _meterTimer.Tick += (_, _) => { _meter.Level = _mic.Level; _meter.Invalidate(); };
        Shown += async (_, _) =>
        {
            _mic.Start(SelectedId(_micBox));
            _meterTimer.Start();
            if (demoServerSettings is not null) ApplyServerSettings(demoServerSettings);
            else await LoadServerSettingsAsync();
        };
        FormClosed += (_, _) => { _meterTimer.Dispose(); _mic.Dispose(); };
    }

    // ------------------------------------------------------------------ layout helpers

    private void BuildNav()
    {
        var title = new Label { Text = "Settings", Font = new Font("Segoe UI Semibold", 15f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(8, 0, 0, 22) };
        _nav.Controls.Add(title);
    }

    private void AddPage(string name, string glyph, Control page)
    {
        var item = new NavItem(name, glyph) { Width = 190, Height = 40, Margin = new Padding(0, 0, 0, 4) };
        item.Click += (_, _) => ShowPage(name);
        _nav.Controls.Add(item);
        _navItems[name] = item;
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        _content.Controls.Add(page);
        _pages[name] = page;
    }

    public void ShowPage(string name)
    {
        foreach (var (k, p) in _pages) p.Visible = k == name;
        foreach (var (k, n) in _navItems) { n.Selected = k == name; n.Invalidate(); }
    }

    public IEnumerable<string> PageNames => _pages.Keys;

    private static FlowLayoutPanel Page(string title, string subtitle)
    {
        var f = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Bg };
        Theme.DarkScroll(f);
        f.Resize += (_, _) => FitWidths(f);
        f.VisibleChanged += (_, _) => FitWidths(f);
        f.Controls.Add(new Label { Text = title, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        f.Controls.Add(Hint(subtitle, 600, 0, 14));
        return f;
    }

    /// <summary>Keeps text wrapped and fields inside the window at any size, so there is never a sideways scrollbar.</summary>
    private static void FitWidths(FlowLayoutPanel f)
    {
        var avail = f.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - (int)(8 * Theme.Scale(f));
        if (avail < 100) return;
        f.SuspendLayout();
        foreach (Control c in f.Controls)
        {
            if (c is Label { AutoSize: true } l) l.MaximumSize = new Size(avail, 0);
            else if (c.Tag is int want) c.Width = Math.Min((int)(want * Theme.Scale(f)), avail);
            else if (c is FlowLayoutPanel row)
            {
                // A row of buttons wider than the page wraps onto a second line instead of pushing the page sideways
                // (user, 14 Dec: a sideways scrollbar on Connection, "Search again" and "Open control page" side by side).
                var all = row.Controls.Cast<Control>().Sum(x => x.Width + x.Margin.Horizontal);
                row.WrapContents = all > avail;
                row.MaximumSize = new Size(avail, 0);
                var others = row.Controls.Cast<Control>().Where(x => x.Tag is not int).Sum(x => x.Width + x.Margin.Horizontal);
                foreach (Control x in row.Controls)
                    if (x.Tag is int w) x.Width = Math.Max((int)(160 * Theme.Scale(f)), Math.Min((int)(w * Theme.Scale(f)), avail - others - x.Margin.Horizontal));
            }
        }
        f.ResumeLayout(true);
    }

    private static Label Hint(string text, int width = 600, int top = 4, int bottom = 0) => new()
    {
        Text = text, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9.5f), MaximumSize = new Size(width, 0), AutoSize = true,
        Margin = new Padding(0, top, 0, bottom),
    };

    private static Label FieldTitle(string text) => new()
    {
        Text = text, ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 10.5f), AutoSize = true, Margin = new Padding(0, 16, 0, 6),
    };

    private static TextBox Input(bool secret = false) => new()
    {
        Width = 360, Tag = 360, BackColor = Theme.Panel, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 11f),
        UseSystemPasswordChar = secret, Margin = new Padding(0, 0, 10, 0),
    };

    private static CheckBox Check(string text, bool value) => new()
    {
        Text = text, Checked = value, ForeColor = Theme.Text, AutoSize = true, Font = new Font("Segoe UI", 10.5f), Margin = new Padding(0, 16, 0, 0),
        FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderColor = Theme.Muted, CheckedBackColor = Theme.Accent },
    };

    private static RadioButton Radio(string text, bool value) => new()
    {
        Text = text, Checked = value, ForeColor = Theme.Text, AutoSize = true, Font = new Font("Segoe UI", 10.5f), Margin = new Padding(0, 0, 0, 0),
    };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var r = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Bg };
        r.Controls.AddRange(controls);
        return r;
    }

    private static Label Result() => new() { AutoSize = true, MaximumSize = new Size(600, 0), Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 6, 0, 0), ForeColor = Theme.Muted };

    // ------------------------------------------------------------------ pages

    private Control BuildAudio()
    {
        var p = Page("Audio", "Choose the microphone you talk on and where ATC's voice plays.");
        p.Controls.Add(FieldTitle("Microphone"));
        _micBox = new DarkCombo(AudioDevices.List(DataFlow.Capture), _s.MicDeviceId);
        _micBox.SelectedIndexChanged += (_, _) => _mic.Start(SelectedId(_micBox));
        p.Controls.Add(_micBox);
        _micBox.Tag = 420;
        _meter = new LevelMeter { Width = 420, Height = 10, Margin = new Padding(0, 10, 0, 0), Tag = 420 };
        p.Controls.Add(_meter);
        p.Controls.Add(Hint("Talk normally: the bar should reach the middle. If it barely moves, LAIA may not hear you."));

        p.Controls.Add(FieldTitle("ATC voice plays on"));
        _spkBox = new DarkCombo(AudioDevices.List(DataFlow.Render), _s.SpeakerDeviceId) { Tag = 420 };
        var test = Theme.SecondaryButton("Play test");
        test.Margin = new Padding(10, 0, 0, 0);
        test.Click += async (_, _) => await PlayTestAsync();
        p.Controls.Add(Row(_spkBox, test));

        p.Controls.Add(FieldTitle("ATC volume"));
        _volume = new Slider { Width = 420, Height = 28, Value = _s.Volume, Tag = 420 };
        p.Controls.Add(_volume);

        _clicks = Check("Play a radio click when I press and release push-to-talk", _s.RadioClicks);
        p.Controls.Add(_clicks);
        return p;
    }

    private Control BuildPtt()
    {
        var p = Page("Push-to-talk", "Hold this button while you talk to ATC. Keyboard keys, mouse side buttons and joystick or yoke buttons all work.");
        p.Controls.Add(FieldTitle("Current button"));
        _pttLabel = new Label { Text = _ptt?.Describe() ?? "Not set yet", ForeColor = Theme.Accent, Font = new Font("Segoe UI Semibold", 13f), AutoSize = true, Margin = new Padding(0, 0, 16, 0) };
        var change = Theme.SecondaryButton("Change…");
        change.Click += (_, _) =>
        {
            using var f = new PttSetupForm(_ptt);
            if (f.ShowDialog(this) == DialogResult.OK && f.Result is not null) { _ptt = f.Result; _pttLabel.Text = _ptt.Describe(); }
        };
        p.Controls.Add(Row(_pttLabel, change));
        return p;
    }

    private Control BuildFlightPlan()
    {
        var p = Page("Flight plan", "LAIA loads your latest SimBrief flight plan to prepare traffic, routes and runways for your flight.");
        p.Controls.Add(ServerBanner());
        p.Controls.Add(FieldTitle("SimBrief username or Pilot ID"));
        _simbrief = Input();
        var test = Theme.SecondaryButton("Test");
        var result = Result();
        test.Click += async (_, _) => await TestAsync("simbrief", _simbrief.Text, result, test);
        p.Controls.Add(Row(_simbrief, test));
        p.Controls.Add(result);
        p.Controls.Add(Hint("Find your Pilot ID on simbrief.com under Account Settings. Your username works too.", top: 10));
        // Each pilot's own (Release D, user 27 Dec: "their own info such as sim brief ID or username should be there"):
        // kept on this PC and sent with this sim's updates — it used to be LAIA World's one setting for everyone.
        _simbrief.Text = _s.SimBriefUser ?? "";
        p.Controls.Add(Hint("This is yours alone: it's kept on this PC, so friends flying in LAIA World each use their own.", top: 6));
        _serverControls.Add(test);
        // Your gates (Release D, user 27 Dec: gate choices move into LAIA Sim, each pilot's own). LAIA keeps the arrival gate
        // free of its traffic and gives you the taxi route to it; if another pilot parks there first you're told.
        p.Controls.Add(FieldTitle("Your gates"));
        _gatesInfo = Hint("Gates show here once LAIA World has your SimBrief plan.", top: 0);
        p.Controls.Add(_gatesInfo);
        _depGate = GateBox(); _arrGate = GateBox();
        p.Controls.Add(Row(new Label { Text = "Departure gate", AutoSize = false, Width = 130, Height = 30, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, Font = new Font("Segoe UI", 10.5f) }, _depGate));
        p.Controls.Add(Row(new Label { Text = "Arrival gate", AutoSize = false, Width = 130, Height = 30, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text, Font = new Font("Segoe UI", 10.5f) }, _arrGate));
        var refresh = Theme.SecondaryButton("Get my gates");
        refresh.Margin = new Padding(0, 8, 0, 0);
        refresh.Click += async (_, _) => await LoadGatesAsync();
        p.Controls.Add(refresh);
        _serverControls.Add(refresh);
        return p;
    }

    private ComboBox _depGate = null!, _arrGate = null!;
    private Label _gatesInfo = null!;
    private string _gatesFor = "";
    private const string LetLaia = "Let LAIA choose";

    private static ComboBox GateBox()
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Panel, ForeColor = Theme.Text, Font = new Font("Segoe UI", 10.5f), Width = 280, Margin = new Padding(0) };
        c.Items.Add(LetLaia); c.SelectedIndex = 0;
        return c;
    }

    /// <summary>This pilot's gate lists from LAIA World (for their own SimBrief plan), with their saved choice selected.</summary>
    private async Task LoadGatesAsync()
    {
        if (_link is null || _server is null) return;
        using var doc = await _link.GetGatesAsync(_server, _s.PilotId);
        if (doc is null || !doc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            _gatesInfo.Text = doc?.RootElement.TryGetProperty("message", out var m) == true ? m.GetString() ?? "" : "Gates show here once LAIA World has your SimBrief plan (connect your sim with a plan loaded).";
            return;
        }
        var r = doc.RootElement;
        _gatesFor = r.TryGetProperty("gatesFor", out var gf) ? gf.GetString() ?? "" : "";
        var sameFlight = _gatesFor == _s.GatesFor;
        void Fill(ComboBox c, JsonElement side, string saved)
        {
            c.Items.Clear(); c.Items.Add(LetLaia);
            foreach (var o in side.GetProperty("options").EnumerateArray()) c.Items.Add(o.GetString() ?? "");
            var want = sameFlight ? saved : "";
            var i = want.Length > 0 ? c.Items.IndexOf(want) : 0;
            c.SelectedIndex = Math.Max(0, i);
        }
        Fill(_depGate, r.GetProperty("dep"), _s.DepGate);
        Fill(_arrGate, r.GetProperty("arr"), _s.ArrGate);
        string Sug(JsonElement side) => side.TryGetProperty("suggested", out var sg) && sg.ValueKind == JsonValueKind.String ? $"{sg.GetString()} ({side.GetProperty("why").GetString()})" : "none yet";
        _gatesInfo.Text = $"{r.GetProperty("callsign").GetString()} {r.GetProperty("origin").GetString()} to {r.GetProperty("destination").GetString()}. LAIA's choice: departure {Sug(r.GetProperty("dep"))}, arrival {Sug(r.GetProperty("arr"))}.";
    }

    private Control BuildNavigraph()
    {
        var p = Page("Navigraph", "With a Navigraph subscription, LAIA uses current procedures, airspace and frequencies worldwide.");
        var btn = Theme.PrimaryButton("Sign in with Navigraph");
        btn.Enabled = false;
        btn.Margin = new Padding(0, 12, 0, 0);
        p.Controls.Add(btn);
        p.Controls.Add(Hint("Coming soon: this button turns on once Navigraph approves LAIA. You'll sign in on Navigraph's own website, so LAIA never sees your password.", top: 12));
        p.Controls.Add(Hint("Without Navigraph, LAIA uses free FAA data for US procedures.", top: 10));
        return p;
    }

    private Control BuildTraffic()
    {
        var p = Page("Traffic data", "The aircraft models LAIA draws traffic with, and where LAIA gets airline schedules.");
        // What this PC has to draw traffic with (Release D, user 27 Dec: "how do we make it simple?").
        p.Controls.Add(FieldTitle("Traffic models on this PC"));
        p.Controls.Add(Hint(ModelsLine(), top: 0));
        if (AigCatalog.Scanned && AigCatalog.LastAig + AigCatalog.LastFsltl == 0)
        {
            p.Controls.Add(Hint("LAIA needs free airliner models to draw traffic in your airlines' colours — without them, every plane is a plain default one. To get them:", top: 8));
            p.Controls.Add(Hint("1. Download the FlyByWire Installer from flybywiresim.com and open it.\n2. Find FSLTL in its list and install \"FSLTL Traffic Base Models\" (the FSLTL Traffic Injector isn't needed — LAIA does that part).\n3. Restart the sim and LAIA Sim.", top: 4));
            var open = Theme.SecondaryButton("Open flybywiresim.com");
            open.Margin = new Padding(0, 8, 0, 0);
            open.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://flybywiresim.com/") { UseShellExecute = true }); } catch { } };
            p.Controls.Add(open);
        }
        else if (AigCatalog.Scanned && AigCatalog.LastAig == 0)
            p.Controls.Add(Hint("AIG's models aren't installed: adding them (free, from the AIG Manager at alpha-india.net) gives more liveries.", top: 6));
        p.Controls.Add(ServerBanner());
        p.Controls.Add(FieldTitle("Airline schedules come from"));
        _srcAig = new RadioButton { Text = "AIG flight plans (no key needed)", ForeColor = Theme.Text, AutoSize = true, Font = new Font("Segoe UI", 10.5f), Checked = true, Margin = new Padding(0, 0, 0, 4) };
        _srcAirlabs = new RadioButton { Text = "AirLabs live schedules (your key; falls back to AIG automatically)", ForeColor = Theme.Text, AutoSize = true, Font = new Font("Segoe UI", 10.5f) };
        p.Controls.Add(_srcAig);
        p.Controls.Add(_srcAirlabs);

        p.Controls.Add(FieldTitle("AirLabs API key"));
        _airlabs = Input(secret: true);
        var testA = Theme.SecondaryButton("Test");
        var removeA = Theme.SecondaryButton("Remove");
        removeA.Margin = new Padding(8, 0, 0, 0);
        var resA = Result();
        _airlabsHint = Hint("");
        testA.Click += async (_, _) => await TestAsync("airlabs", _airlabs.Text, resA, testA);
        removeA.Click += (_, _) => { _airlabsRemove = true; _airlabs.Text = ""; _airlabsHint.Text = "Will be removed when you save."; };
        p.Controls.Add(Row(_airlabs, testA, removeA));
        p.Controls.Add(_airlabsHint);
        p.Controls.Add(resA);

        p.Controls.Add(FieldTitle("FlightAware AeroAPI key (optional)"));
        _aeroapi = Input(secret: true);
        var testF = Theme.SecondaryButton("Test");
        var removeF = Theme.SecondaryButton("Remove");
        removeF.Margin = new Padding(8, 0, 0, 0);
        var resF = Result();
        _aeroapiHint = Hint("");
        testF.Click += async (_, _) => await TestAsync("aeroapi", _aeroapi.Text, resF, testF);
        removeF.Click += (_, _) => { _aeroapiRemove = true; _aeroapi.Text = ""; _aeroapiHint.Text = "Will be removed when you save."; };
        p.Controls.Add(Row(_aeroapi, testF, removeF));
        p.Controls.Add(_aeroapiHint);
        p.Controls.Add(resF);

        p.Controls.Add(Hint($"Keys are stored encrypted on your LAIA Server PC{(_server is null ? "" : $" ({_server.Machine})")}, not on this PC. Each Test button uses one call on that service.", top: 14));
        _serverControls.AddRange(new Control[] { _srcAig, _srcAirlabs, _airlabs, testA, removeA, _aeroapi, testF, removeF });
        return p;
    }

    private static string ModelsLine()
    {
        if (!AigCatalog.Scanned) return "Looked for when the sim connects.";
        if (AigCatalog.LastAig + AigCatalog.LastFsltl == 0) return $"None found{(AigCatalog.LastFolder is { } f ? $" in your Community folder ({f})" : " — LAIA couldn't find your sim's Community folder")}.";
        var parts = new List<string>();
        if (AigCatalog.LastAig > 0) parts.Add($"{AigCatalog.LastAig:N0} AIG liveries");
        if (AigCatalog.LastFsltl > 0) parts.Add($"{AigCatalog.LastFsltl:N0} FSLTL liveries");
        return $"{string.Join(", ", parts)} found in your Community folder{(AigCatalog.LastFolder is { } f2 ? $" ({f2})" : "")}.";
    }

    private Control BuildConnection()
    {
        var p = Page("Connection", "LAIA Sim flies in LAIA World: the shared server, reached by its address.");
        p.Controls.Add(FieldTitle("LAIA World address"));
        _cloudAddress = Input();
        _cloudAddress.Text = string.IsNullOrWhiteSpace(_s.CloudAddress) ? ServerChoice.DefaultCloudAddress : _s.CloudAddress;
        var test = Theme.SecondaryButton("Test");
        var testResult = Result();
        test.Click += async (_, _) =>
        {
            if (ServerChoice.ParseAddress(_cloudAddress.Text) is null) { testResult.ForeColor = Theme.Bad; testResult.Text = "That isn't an address. Type a name like laia-nas, or name:port."; return; }
            test.Enabled = false;
            testResult.ForeColor = Theme.Muted;
            testResult.Text = "Testing…";
            var found = await ServerChoice.ProbeAsync(_cloudAddress.Text, TimeSpan.FromSeconds(4));
            if (found is null)
            {
                var host = ServerChoice.HostOf(_cloudAddress.Text);
                found = (await Discovery.FindServersAsync(TimeSpan.FromSeconds(2))).FirstOrDefault(s => string.Equals(s.Machine, host, StringComparison.OrdinalIgnoreCase));
            }
            testResult.ForeColor = found is null ? Theme.Bad : Theme.Ok;
            testResult.Text = found is null ? "No LAIA Server answered at that address." : $"Found {found.Machine} at {found.Address}  ·  version {found.Version}";
            test.Enabled = true;
        };
        p.Controls.Add(Row(_cloudAddress, test));
        p.Controls.Add(testResult);
        p.Controls.Add(Hint("laia-nas: the Hub. It sends LAIA Sim to World by itself (and to the Hub when World is down). LAIA World works on your home network for now; reaching it from anywhere comes with sign-in."));

        p.Controls.Add(FieldTitle("Connected to"));
        var status = _server is null
            ? "Not connected. Check that LAIA World's server is on and the address is right."
            : $"{_server.Machine} at {_server.Address}  ·  version {_server.Version}";
        p.Controls.Add(new Label { Text = status, ForeColor = _server is null ? Theme.Warn : Theme.Ok, Font = new Font("Segoe UI", 10.5f), AutoSize = true, MaximumSize = new Size(600, 0) });
        var search = Theme.SecondaryButton("Search again");
        search.Click += async (_, _) => { if (_rediscover is not null) { search.Enabled = false; await _rediscover(); search.Enabled = true; } };
        var page = Theme.SecondaryButton("Open the live map");
        page.Margin = new Padding(10, 0, 0, 0);
        page.Enabled = _server is not null;
        page.Click += (_, _) => { if (_server is not null) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_server.BaseUrl.TrimEnd('/') + "/map") { UseShellExecute = true }); } catch { } };
        var row = Row(search, page);
        row.Margin = new Padding(0, 12, 0, 0);
        p.Controls.Add(row);
        _autostart = Check("Start LAIA Sim when Windows starts", ReadAutostart());
        _autostart.Margin = new Padding(0, 24, 0, 0);
        p.Controls.Add(_autostart);
        return p;
    }

    private Control BuildAbout()
    {
        var p = Page("About", "LAIA - Local AI ATC. AI traffic and air traffic control for your flight simulator.");
        p.Controls.Add(new Label { Text = $"LAIA Sim version {Application.ProductVersion.Split('+')[0]}", ForeColor = Theme.Text, AutoSize = true, Font = new Font("Segoe UI", 10.5f), Margin = new Padding(0, 12, 0, 0) });
        var logs = Theme.SecondaryButton("Open log folder");
        logs.Margin = new Padding(0, 14, 0, 0);
        logs.Click += (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", Log.Dir); } catch { } };
        p.Controls.Add(logs);
        p.Controls.Add(Hint("Airspace data includes VATGlasses (CC BY-NC-SA 4.0) where available.", top: 20));
        return p;
    }

    private Label ServerBanner()
    {
        var l = new Label
        {
            Text = "Connect to LAIA Server to change these settings.", ForeColor = Theme.Warn, AutoSize = true, Font = new Font("Segoe UI", 9.5f),
            Margin = new Padding(0, 0, 0, 4), Visible = false,
        };
        _serverBanner = l;
        return l;
    }

    // ------------------------------------------------------------------ behaviour

    private static string? SelectedId(DarkCombo c) => (c.SelectedItem as AudioDevices.Device)?.Id;

    private async Task PlayTestAsync()
    {
        var prevDev = Player.DeviceId;
        var prevVol = Player.Volume;
        Player.DeviceId = SelectedId(_spkBox);
        Player.Volume = _volume.Value / 100f;
        try
        {
            byte[]? audio = null;
            if (_server is not null && _speech == "ready")
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    using var c = new StringContent("{\"text\":\"Radio check, read you five by five.\",\"radio\":true}", System.Text.Encoding.UTF8, "application/json");
                    using var r = await http.PostAsync(_server.BaseUrl + "/api/say", c);
                    if (r.IsSuccessStatusCode) audio = await r.Content.ReadAsByteArrayAsync();
                }
                catch { }
            }
            await Player.PlayAsync(audio ?? Player.Click(true));
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't play on that device: " + ex.Message, "LAIA Sim"); }
        finally { Player.DeviceId = prevDev; Player.Volume = prevVol; }
    }

    private async Task TestAsync(string service, string typed, Label result, Button btn)
    {
        if (_link is null || _server is null) { result.ForeColor = Theme.Warn; result.Text = "Connect to LAIA Server first."; return; }
        btn.Enabled = false;
        result.ForeColor = Theme.Muted;
        result.Text = "Testing…";
        var (ok, msg) = await _link.TestServiceAsync(_server, service, string.IsNullOrWhiteSpace(typed) ? null : typed.Trim());
        result.ForeColor = ok ? Theme.Ok : Theme.Bad;
        result.Text = msg;
        btn.Enabled = true;
    }

    private async Task LoadServerSettingsAsync()
    {
        if (_link is null || _server is null) { SetServerEnabled(false); return; }
        using var doc = await _link.GetSettingsAsync(_server);
        if (doc is null) { SetServerEnabled(false); return; }
        ApplyServerSettings(doc);
        await LoadGatesAsync();
    }

    private void ApplyServerSettings(JsonDocument doc)
    {
        var r = doc.RootElement;
        _loadedSimbrief = r.TryGetProperty("simbrief_user", out var sb) ? sb.GetString() ?? "" : "";
        _loadedSource = r.TryGetProperty("schedule_source", out var src) ? src.GetString() ?? "aig" : "aig";
        // Moving to per-pilot (Release D): the first time, the username World had for everyone becomes this pilot's.
        if (_s.SimBriefUser is null && _loadedSimbrief.Length > 0 && _simbrief.Text.Length == 0) _simbrief.Text = _loadedSimbrief;
        _srcAirlabs.Checked = _loadedSource == "airlabs";
        _srcAig.Checked = !_srcAirlabs.Checked;
        _airlabsHint.Text = KeyHint(r, "airlabs");
        _aeroapiHint.Text = KeyHint(r, "aeroapi");
        SetServerEnabled(true);
    }

    private static string KeyHint(JsonElement r, string name)
    {
        if (!r.TryGetProperty(name, out var k) || !k.TryGetProperty("set", out var set) || !set.GetBoolean())
            return "No key saved.";
        return $"Saved ({k.GetProperty("hint").GetString()}). Leave blank to keep it, or type a new key to replace it.";
    }

    private void SetServerEnabled(bool on)
    {
        foreach (var c in _serverControls) c.Enabled = on;
        foreach (var page in _pages.Values)
            foreach (Control c in page.Controls)
                if (c is Label l && l.Text.StartsWith("Connect to LAIA Server")) l.Visible = !on;
    }

    private async Task SaveAsync()
    {
        // Local settings
        _s.MicDeviceId = SelectedId(_micBox);
        _s.SpeakerDeviceId = SelectedId(_spkBox);
        _s.Volume = _volume.Value;
        _s.RadioClicks = _clicks.Checked;
        _s.Ptt = _ptt;
        if (ServerChoice.ParseAddress(_cloudAddress.Text) is null)
        {
            ShowPage("Connection");
            MessageBox.Show(this, "The LAIA World address isn't one LAIA Sim can use. Type a name like laia-nas, or name:port.", "LAIA Sim", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _s.SimBriefUser = _simbrief.Text.Trim();
        if (_gatesFor.Length > 0)
        {
            _s.GatesFor = _gatesFor;
            _s.DepGate = _depGate.SelectedItem is string dg && dg != LetLaia ? dg : "";
            _s.ArrGate = _arrGate.SelectedItem is string ag && ag != LetLaia ? ag : "";
        }
        _s.ServerMode = ServerChoice.Cloud;
        _s.CloudAddress = _cloudAddress.Text.Trim();
        _s.Save();
        WriteAutostart(_autostart.Checked);

        // Server settings: only what changed
        if (_link is not null && _server is not null && _srcAig.Enabled)
        {
            var changes = new Dictionary<string, string>();
            var src = _srcAirlabs.Checked ? "airlabs" : "aig";
            if (src != _loadedSource) changes["schedule_source"] = src;
            if (_airlabs.Text.Trim().Length > 0) changes["airlabs_key"] = _airlabs.Text.Trim();
            else if (_airlabsRemove) changes["airlabs_key"] = "";
            if (_aeroapi.Text.Trim().Length > 0) changes["aeroapi_key"] = _aeroapi.Text.Trim();
            else if (_aeroapiRemove) changes["aeroapi_key"] = "";
            if (changes.Count > 0 && !await _link.PutSettingsAsync(_server, changes))
            {
                MessageBox.Show(this, "Your audio settings were saved, but LAIA Server didn't accept the other changes. Check that the ATC PC is on and try again.", "LAIA Sim", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    private static bool ReadAutostart()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("LAIA Sim") is not null; } catch { return false; }
    }

    private static void WriteAutostart(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue("LAIA Sim", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("LAIA Sim", false);
        }
        catch (Exception ex) { Log.Write("Autostart change failed: " + ex.Message); }
    }

    /// <summary>Automated build only: saves a PNG of each page.</summary>
    public void SaveScreenshots(string dir, string prefix)
    {
        Directory.CreateDirectory(dir);
        foreach (var name in PageNames.ToList())
        {
            ShowPage(name);
            Refresh();
            Application.DoEvents();
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(Path.Combine(dir, $"{prefix}-{name.ToLowerInvariant().Replace(' ', '-')}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    // ------------------------------------------------------------------ small custom controls

    private sealed class NavItem : Control
    {
        private readonly string _glyph;
        public bool Selected { get; set; }
        private bool _hover;

        public NavItem(string text, string glyph)
        {
            Text = text;
            _glyph = glyph;
            Height = 38;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            MouseEnter += (_, _) => { _hover = true; Invalidate(); };
            MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var k = Theme.Scale(this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            if (Selected || _hover)
            {
                using var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (int)(8 * k));
                using var b = new SolidBrush(Selected ? Color.FromArgb(28, 40, 66) : Color.FromArgb(18, 26, 44));
                g.FillPath(b, path);
            }
            if (Selected) { using var a = new SolidBrush(Theme.Accent); g.FillRectangle(a, 0, Height / 4, Math.Max(2, (int)(3 * k)), Height / 2); }
            using var icon = new Font("Segoe Fluent Icons", 11f);
            using var iconFallback = new Font("Segoe MDL2 Assets", 11f);
            var f = icon.Name == "Segoe Fluent Icons" ? icon : iconFallback;
            const TextFormatFlags mid = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, _glyph, f, new Rectangle((int)(14 * k), 0, (int)(24 * k), Height), Selected ? Theme.Accent : Theme.Muted, mid | TextFormatFlags.HorizontalCenter);
            using var font = new Font("Segoe UI", 10.5f, Selected ? FontStyle.Bold : FontStyle.Regular);
            TextRenderer.DrawText(g, Text, font, new Rectangle((int)(46 * k), 0, Width - (int)(46 * k), Height), Selected ? Theme.Text : Theme.Muted, mid | TextFormatFlags.EndEllipsis);
        }
    }

    private sealed class DarkCombo : ComboBox
    {
        public DarkCombo(List<AudioDevices.Device> items, string? selectedId)
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 10.5f);
            ItemHeight = TextRenderer.MeasureText("Ag", Font).Height + 8;
            Width = 420;
            Margin = new Padding(0);
            foreach (var i in items) Items.Add(i);
            SelectedIndex = Math.Max(0, items.FindIndex(i => i.Id == selectedId));
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using var b = new SolidBrush(selected ? Color.FromArgb(28, 40, 66) : Theme.Panel);
            e.Graphics.FillRectangle(b, e.Bounds);
            var item = (AudioDevices.Device)Items[e.Index];
            TextRenderer.DrawText(e.Graphics, item.Name, Font, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private sealed class LevelMeter : Control
    {
        public float Level { get; set; }
        public LevelMeter() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            using (var track = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2))
            using (var tb = new SolidBrush(Color.FromArgb(28, 39, 66))) g.FillPath(tb, track);
            // Speech peaks around 0.1-0.5; scale so normal talking lands mid-bar.
            var v = (float)Math.Clamp(Math.Sqrt(Level) * 1.1, 0, 1);
            var w = (int)(v * (Width - 1));
            if (w < Height) return;
            var color = v > 0.9 ? Theme.Bad : v > 0.25 ? Theme.Ok : Theme.Warn;
            using var bar = Rounded(new Rectangle(0, 0, w, Height - 1), Height / 2);
            using var bb = new SolidBrush(color);
            g.FillPath(bb, bar);
        }
    }

    private sealed class Slider : Control
    {
        private int _value;
        public int Value { get => _value; set { _value = Math.Clamp(value, 0, 100); Invalidate(); } }
        public Slider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            MouseDown += (_, e) => Set(e.X);
            MouseMove += (_, e) => { if (e.Button == MouseButtons.Left) Set(e.X); };
        }

        private int Inset => (int)(9 * Theme.Scale(this));
        private int TrackW => Width - (int)(60 * Theme.Scale(this));
        private void Set(int x) => Value = (int)Math.Round((x - Inset) * 100.0 / Math.Max(1, TrackW));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            var k = Theme.Scale(this);
            var trackW = TrackW;
            var y = Height / 2;
            var h = Math.Max(3, (int)(4 * k));
            var r = (int)(8 * k);
            using (var t = new SolidBrush(Color.FromArgb(28, 39, 66))) g.FillRectangle(t, Inset, y - h / 2, trackW, h);
            var x = Inset + trackW * Value / 100;
            using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, Inset, y - h / 2, x - Inset, h);
            using (var th = new SolidBrush(Theme.Text)) g.FillEllipse(th, x - r, y - r, r * 2, r * 2);
            using var vf = new Font("Segoe UI", 10f);
            TextRenderer.DrawText(g, $"{Value}%", vf, new Rectangle(Width - (int)(46 * k), 0, (int)(46 * k), Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        }
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
