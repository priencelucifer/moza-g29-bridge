using System.Text.Json;

namespace MozaG29Bridge.Gui;

/// <summary>What setup found and the user chose, kept between runs in the user's settings folder.</summary>
sealed class AppSettings
{
    public bool SetupDone { get; set; }
    public string Steer { get; set; } = "X";
    public string Throttle { get; set; } = "Y";
    public string Brake { get; set; } = "Z";
    public string Clutch { get; set; } = "RZ";
    public bool InvertThrottle { get; set; }
    public bool InvertBrake { get; set; }
    public bool InvertClutch { get; set; }
    public bool ForceFeedback { get; set; } = true;
    public bool ReverseForce { get; set; }
    /// <summary>Force feedback strength in percent (--ffb-gain).</summary>
    public int FfbStrength { get; set; } = 100;
    /// <summary>Linux: hide the MOZA's own input from games while bridging (the bridge's default).</summary>
    public bool HideMoza { get; set; } = true;
    /// <summary>Windows: the HIDMaestro driver was installed by a bridge run that got going.</summary>
    public bool DriverInstalled { get; set; }

    /// <summary>The bridge's command-line options for these settings.</summary>
    public List<string> BridgeArgs()
    {
        var a = new List<string> { "--steer", Steer, "--throttle", Throttle, "--brake", Brake, "--clutch", Clutch };
        if (InvertThrottle) a.Add("--invert-throttle");
        if (InvertBrake) a.Add("--invert-brake");
        if (InvertClutch && !Clutch.Equals("NONE", StringComparison.OrdinalIgnoreCase)) a.Add("--invert-clutch");
        if (!ForceFeedback) a.Add("--no-ffb");
        if (ReverseForce) a.Add("--invert-ffb");
        if (FfbStrength < 100) { a.Add("--ffb-gain"); a.Add(Math.Clamp(FfbStrength, 0, 100).ToString()); }
        if (OperatingSystem.IsLinux() && !HideMoza) a.Add("--no-grab");
        if (OperatingSystem.IsWindows() && !DriverInstalled) a.Add("--install-driver");
        return a;
    }

    /// <summary>Options for the test screen: like the bridge, but force feedback always on and nothing to install.</summary>
    public List<string> TestArgs()
    {
        var a = BridgeArgs();
        a.RemoveAll(x => x is "--no-ffb" or "--install-driver" or "--no-grab");
        return a;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "moza-g29-bridge", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
