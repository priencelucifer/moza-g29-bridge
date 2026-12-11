namespace MozaG29Bridge.Gui;

enum CheckState { Ok, Warning, Problem }

enum CheckFix { None, DownloadProfile, LinuxSetup, Restart }

/// <summary>One line on the "Check your computer" screen.</summary>
sealed record CheckItem(string Title, string Detail, CheckState State, CheckFix Fix = CheckFix.None)
{
    public bool IsOk => State == CheckState.Ok;
    public bool IsWarning => State == CheckState.Warning;
    public bool IsProblem => State == CheckState.Problem;
    public bool HasFix => Fix != CheckFix.None;
    public string FixLabel => Fix switch
    {
        CheckFix.DownloadProfile => "Download it",
        CheckFix.LinuxSetup => "Set it up",
        _ => "",
    };
}

/// <summary>What this computer needs before the bridge can run, in plain words.</summary>
static class SystemChecks
{
    public const string ProfileFile = "logitech-g29-usbip.json";
    public const string ProfileUrl = "https://raw.githubusercontent.com/hicwic/g25-w11-driver/main/virtual-g29/profiles/logitech-g29-usbip.json";

    public static string ProfilesFolder => Path.Combine(AppContext.BaseDirectory, "profiles");
    public static bool ProfilePresent => File.Exists(Path.Combine(ProfilesFolder, ProfileFile));

    public static List<CheckItem> Run(AppSettings settings)
    {
        var list = new List<CheckItem>();
#if LINUX
        var vhci = File.Exists("/sys/devices/platform/vhci_hcd.0/attach");
        var rule = File.Exists("/etc/udev/rules.d/70-moza-g29-bridge.rules");
        list.Add(vhci
            ? new CheckItem("Virtual USB support", "Linux can plug in the pretend Logitech wheel.", CheckState.Ok)
            : new CheckItem("Virtual USB support", "Linux's USB/IP driver (vhci-hcd) isn't loaded yet. Set it up once; it asks for your password.", CheckState.Problem, CheckFix.LinuxSetup));
        list.Add(rule
            ? new CheckItem("Permission to read the wheel", "The app can read your MOZA wheel.", CheckState.Ok)
            : new CheckItem("Permission to read the wheel", "Linux needs a small rule so the app can read your MOZA wheel.", CheckState.Problem, CheckFix.LinuxSetup));
        list.Add(File.Exists("/usr/bin/pkexec") || File.Exists("/bin/pkexec")
            ? new CheckItem("Password prompt", "Starting the bridge asks for your password, because it adds a USB device.", CheckState.Ok)
            : new CheckItem("Password prompt", "pkexec (polkit) isn't installed, so the app can't ask for your password. Install the polkit package.", CheckState.Problem));
        var kernel = KernelVersion();
        list.Add(kernel >= new Version(6, 15)
            ? new CheckItem("Force feedback", $"Your Linux ({kernel}) supports MOZA force feedback.", CheckState.Ok)
            : new CheckItem("Force feedback", $"Your Linux ({kernel?.ToString() ?? "unknown"}) is older than 6.15, so the wheel won't push back. Steering and pedals still work.", CheckState.Warning));
#else
        list.Add(ProfilePresent
            ? new CheckItem("Wheel profile", "The Logitech G29 profile is in place.", CheckState.Ok)
            : new CheckItem("Wheel profile", "The app needs the G29 profile file from the g25-w11-driver project on GitHub. It's one small file.", CheckState.Problem, CheckFix.DownloadProfile));
        list.Add(IsAdministrator()
            ? new CheckItem("Administrator", "The app can create the virtual wheel.", CheckState.Ok)
            : new CheckItem("Administrator", "Close the app and open it again, then click Yes when Windows asks for permission.", CheckState.Problem, CheckFix.Restart));
        list.Add(settings.DriverInstalled
            ? new CheckItem("Virtual wheel driver", "Installed.", CheckState.Ok)
            : new CheckItem("Virtual wheel driver", "Installed for you the first time you press Start. Windows may ask you to allow it.", CheckState.Warning));
#endif
        return list;
    }

#if LINUX
    static Version? KernelVersion()
    {
        try
        {
            var s = File.ReadAllText("/proc/sys/kernel/osrelease").Trim();
            var digits = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
            return Version.TryParse(digits.Count(c => c == '.') == 0 ? digits + ".0" : digits, out var v) ? v : null;
        }
        catch (IOException) { return null; }
    }
#else
    static bool IsAdministrator() =>
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
#endif

    /// <summary>Downloads the G29 profile into the app's profiles folder.</summary>
    public static async Task DownloadProfile(CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var json = await http.GetStringAsync(ProfileUrl, token);
        // Make sure it's the profile and not an error page before saving it.
        using (var doc = System.Text.Json.JsonDocument.Parse(json))
            if (!doc.RootElement.TryGetProperty("id", out var id) || id.GetString() != "logitech-g29-usbip")
                throw new InvalidDataException("The downloaded file isn't the G29 profile.");
        Directory.CreateDirectory(ProfilesFolder);
        await File.WriteAllTextAsync(Path.Combine(ProfilesFolder, ProfileFile), json, token);
    }
}
