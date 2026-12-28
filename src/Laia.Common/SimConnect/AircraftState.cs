namespace Laia.Common.SimConnect;

/// <summary>The user's aircraft as LAIA Sim reads it from MSFS, sent to the server about once a second.</summary>
public sealed class AircraftState
{
    public bool Connected { get; set; }
    public string Simulator { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double AltitudeFt { get; set; }
    /// <summary>Pressure altitude (standard 29.92): what flight levels are. 0 = not sent (older LAIA Sim).</summary>
    public double PressureAltFt { get; set; }
    /// <summary>The altimeter's reading, its setting (inHg) and the outside air temperature — for the log that checks
    /// the traffic's flight levels against the user's (27 Nov: traffic at FL360 shown +14 on the user's TCAS at FL360).</summary>
    public double IndicatedAltFt { get; set; }
    public double AltimeterInHg { get; set; }
    public double OutsideTempC { get; set; }
    public double AglFt { get; set; }
    public double HeadingTrue { get; set; }
    public double HeadingMag { get; set; }
    public double Ias { get; set; }
    public double GroundSpeed { get; set; }
    public double VerticalSpeed { get; set; }
    public bool OnGround { get; set; }
    public double Com1Active { get; set; }
    public double Com1Standby { get; set; }
    public double Com2Active { get; set; }
    public double Com2Standby { get; set; }
    public bool Com1Transmit { get; set; }
    public bool Com2Transmit { get; set; }
    public string Squawk { get; set; } = "";
    public string Title { get; set; } = "";
    public string AtcId { get; set; } = "";
    public string AtcAirline { get; set; } = "";
    public string AtcFlightNumber { get; set; } = "";
    public double WindDirection { get; set; }   // true, wind from
    public double WindSpeed { get; set; }       // knots
    /// <summary>The simulator's UTC time as minutes into the week (Monday 00:00 = 0); -1 if unknown.</summary>
    public double ZuluWeekMinute { get; set; } = -1;
    /// <summary>When the pilot last pressed "Ready to resume" in LAIA Sim (Unix ms; 0: never) — paused in the air, LAIA
    /// gets the traffic ready for them before they unpause (user, 24 Dec).</summary>
    public long ResumeRequestMs { get; set; }

    /// <summary>Release D: which LAIA Sim this is (made once on that PC and kept), so World tells pilots apart by their
    /// LAIA Sim, not their callsign.</summary>
    public string PilotId { get; set; } = "";
    /// <summary>Release D: this pilot's own SimBrief username or Pilot ID (from LAIA Sim's Flight plan page).</summary>
    public string SimBriefUser { get; set; } = "";
    /// <summary>Release D: VATSIM mode — LAIA draws nothing in this pilot's sim and sends no notices.</summary>
    public bool VatsimMode { get; set; }
    /// <summary>Release D: this pilot's own gate choices from LAIA Sim (empty: let LAIA choose), and the plan they're for.</summary>
    public string DepGate { get; set; } = "";
    public string ArrGate { get; set; } = "";
    public string GatesFor { get; set; } = "";
    /// <summary>LAIA Sim's version (for "Who's flying" and the admin page).</summary>
    public string SimVersion { get; set; } = "";
    public AircraftState Clone() => (AircraftState)MemberwiseClone();

    /// <summary>The radio the pilot is transmitting on (COM2 only when COM2 is selected to transmit).</summary>
    public double TransmitFrequency => Com2Transmit && !Com1Transmit ? Com2Active : Com1Active;
}
