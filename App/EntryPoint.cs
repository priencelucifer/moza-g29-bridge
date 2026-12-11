using Avalonia;

namespace MozaG29Bridge.Gui;

static class EntryPoint
{
    /// <summary>
    /// <c>--engine &lt;command&gt; ...</c> runs the bridge's command line (the window starts this
    /// program that way to run the bridge); anything else opens the window. <c>--demo</c> opens it
    /// with a pretend wheel, to try the app without hardware.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--engine") return Program.Run(args[1..]);
        Demo = args.Contains("--demo");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static bool Demo { get; private set; }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<GuiApp>().UsePlatformDetect().WithInterFont().LogToTrace();
}
