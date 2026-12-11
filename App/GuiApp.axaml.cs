using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace MozaG29Bridge.Gui;

sealed class GuiApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            IEngine engine = EntryPoint.Demo ? new DemoEngine() : new ProcessEngine();
            var path = EntryPoint.Demo
                ? Path.Combine(Path.GetTempPath(), "moza-g29-bridge-demo.json")
                : AppSettings.DefaultPath;
            desktop.MainWindow = new MainWindow(new MainViewModel(engine, path));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
