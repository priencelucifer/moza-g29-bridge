namespace MozaG29Bridge.Gui;

/// <summary>Turns the bridge's technical errors into something a non-technical user can act on.</summary>
static class Friendly
{
    public static string Error(string? raw, int exitCode)
    {
        var e = raw ?? "";
        if (OperatingSystem.IsLinux() && exitCode == 126)
            return "The password prompt was closed, so the bridge didn't start. Press Start and enter your password to try again.";
        if (OperatingSystem.IsLinux() && exitCode == 127 && e.Length == 0)
            return "Linux didn't accept the password. Press Start to try again.";
        if (Has(e, "No MOZA wheel base found"))
            return "Your MOZA wheel wasn't found. Plug it in, switch it on, wait a few seconds and press Start again.";
        if (Has(e, "Profile 'logitech-g29-usbip' not found"))
            return "The G29 profile file is missing. Open Setup to download it.";
        if (Has(e, "must run as Administrator"))
            return "The app needs Administrator rights. Close it, open it again and click Yes when Windows asks.";
        if (Has(e, "vhci") || Has(e, "USB/IP"))
            return "Linux's virtual USB support isn't ready. Open Setup and press \"Set it up\".";
        if (Has(e, "permission denied") || Has(e, "Permission denied"))
            return "The app isn't allowed to read the wheel yet. Open Setup and press \"Set it up\", then unplug the wheel and plug it back in.";
        if (Has(e, "didn't create a HID device"))
            return "Linux didn't accept the virtual wheel. Restart the computer and try again.";
        if (Has(e, "Wheel unplugged") || Has(e, "dropped the virtual G29"))
            return "The wheel was unplugged. Plug it back in and press Start.";
        if (e.Length == 0)
            return exitCode == 0 ? "The bridge stopped." : $"The bridge stopped unexpectedly (code {exitCode}). The details below show what happened.";
        return $"The bridge stopped: {e}";
    }

    /// <summary>The Linux setup step ("Set it up"), which runs through pkexec.</summary>
    public static string SetupError(string? raw, int exitCode)
    {
        var e = raw ?? "";
        if (exitCode == 126)
            return "The password prompt was closed, so setup didn't finish. Press \"Set it up\" to try again.";
        if (exitCode == 127 && e.Length == 0)
            return "Linux didn't accept the password. Press \"Set it up\" to try again.";
        if (Has(e, "linux-modules-extra") || Has(e, "vhci-hcd"))
            return "Linux couldn't load its virtual USB driver (vhci-hcd). On Ubuntu, install the \"linux-modules-extra\" package for your kernel, restart, then press \"Set it up\" again.";
        return e.Length == 0
            ? $"Setup didn't finish (code {exitCode}). The details below show what happened."
            : $"Setup didn't finish: {e}";
    }

    static bool Has(string s, string part) => s.Contains(part, StringComparison.OrdinalIgnoreCase);
}
