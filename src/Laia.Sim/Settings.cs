using System.Text.Json;

namespace Laia.Sim;

/// <summary>How the push-to-talk button is bound: a keyboard/mouse key or a joystick button.</summary>
public sealed record PttBinding(string Kind, int Code, int Device = 0)
{
    public string Describe() => Kind switch
    {
        "joy" => $"Controller {Device + 1}, button {Code + 1}",
        _ => KeyName(Code),
    };

    private static string KeyName(int vk) => vk switch
    {
        0x04 => "Middle mouse button",
        0x05 => "Mouse button 4",
        0x06 => "Mouse button 5",
        0xA0 => "Left Shift", 0xA1 => "Right Shift",
        0xA2 => "Left Ctrl", 0xA3 => "Right Ctrl",
        0xA4 => "Left Alt", 0xA5 => "Right Alt",
        0x20 => "Space bar",
        0xC0 => "` (tilde key)",
        _ => ((Keys)vk).ToString(),
    };
}

public sealed class SimSettings
{
    public PttBinding? Ptt { get; set; }
    public string? PreferredServer { get; set; }
    /// <summary>"local" (the ATC PC on this network, found automatically) or "cloud" (the shared LAIA Server on the NAS).</summary>
    public string ServerMode { get; set; } = Laia.Common.ServerChoice.Local;
    /// <summary>Where the cloud server is: a name, name:port or http(s) address.</summary>
    public string CloudAddress { get; set; } = Laia.Common.ServerChoice.DefaultCloudAddress;
    /// <summary>LAIA World only (user, 24 Dec: "Drop [Local], just LAIA World"): always the address below.</summary>
    public bool UseCloud => true;
    public bool ShowTranscript { get; set; } = true;
    public bool FirstRunDone { get; set; }
    public string? MicDeviceId { get; set; }
    public string? SpeakerDeviceId { get; set; }
    public int Volume { get; set; } = 90;
    public bool RadioClicks { get; set; } = true;
    /// <summary>Smart traffic notices window (M8), and whether new warnings are spoken.</summary>
    public bool ShowNotices { get; set; } = true;
    public bool SpeakNotices { get; set; }
    /// <summary>Release D: this LAIA Sim's own ID (made once and kept), so LAIA World tells pilots apart.</summary>
    public string PilotId { get; set; } = "";
    /// <summary>Release D: this pilot's SimBrief username or Pilot ID — their own, kept on this PC (it used to be LAIA
    /// World's one setting for everyone).</summary>
    public string? SimBriefUser { get; set; }
    /// <summary>Release D: VATSIM mode — LAIA draws no traffic in this sim and shows no notices.</summary>
    public bool VatsimMode { get; set; }
    /// <summary>Release D: this pilot's gate choices (empty: let LAIA choose), for the plan in GatesFor ("callsign|from|to").</summary>
    public string DepGate { get; set; } = "";
    public string ArrGate { get; set; } = "";
    public string GatesFor { get; set; } = "";

    private static string PathOnDisk => System.IO.Path.Combine(Log.Dir, "sim-settings.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static SimSettings Load()
    {
        try
        {
            if (File.Exists(PathOnDisk))
                return WithId(JsonSerializer.Deserialize<SimSettings>(File.ReadAllText(PathOnDisk), Opts) ?? new SimSettings());
        }
        catch (Exception ex) { Log.Write("Settings unreadable: " + ex.Message); }
        return WithId(new SimSettings());
    }

    private static SimSettings WithId(SimSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.PilotId)) { s.PilotId = Guid.NewGuid().ToString("N"); s.Save(); }
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(this, Opts));
        }
        catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
    }
}
