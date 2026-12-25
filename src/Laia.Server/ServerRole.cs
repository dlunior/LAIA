namespace Laia.Server;

/// <summary>
/// What this LAIA Server is for (LAIA World, user 24 Dec: three boxes, named Hub, World and Learning):
/// - "hub": the shared server pilots connect to — the NAS today, the NUC later (Hub and World together until they're
///   split). It learns nothing itself and runs no scoreboard: airports, models and the scoreboard's decisions come from
///   Learning. Default in the container image.
/// - "learning": the 2080 Ti PC (LAIA Learning Setup). Learning only: airports learned from the Collector, the models
///   trained on the graphics card, the scoreboard; no pilots, no speech engine. Hands its results to the Hub.
/// - "full": the old all-in-one Windows LAIA Server (LAIA Server Setup), unchanged until it is retired.
/// Set with "--role learning" on the command line (the Learning service is registered that way) or LAIA_ROLE.
/// </summary>
public static class ServerRole
{
    public const string Full = "full", Hub = "hub", Learn = "learning", World = "world";

    public static string Name { get; private set; } = Default();

    public static bool IsHub => Name == Hub;
    public static bool IsLearning => Name == Learn;
    public static bool IsFull => Name == Full;
    /// <summary>World (the NUC, Release B): the live sky pilots fly in; its data comes from the Hub.</summary>
    public static bool IsWorld => Name == World;

    /// <summary>What it's called on the control page and in the log.</summary>
    public static string Title => Name switch { Hub => "LAIA Hub", Learn => "LAIA Learning", World => "LAIA World", _ => "LAIA Server" };

    private static string Default() =>
        Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ? Hub : Full;

    public static void Init(string[] args)
    {
        string? v = null;
        var i = Array.FindIndex(args, a => a.Equals("--role", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length) v = args[i + 1];
        v ??= Environment.GetEnvironmentVariable("LAIA_ROLE");
        v = (v ?? "").Trim().ToLowerInvariant();
        if (v is Full or Hub or Learn or World) Name = v;
    }
}
