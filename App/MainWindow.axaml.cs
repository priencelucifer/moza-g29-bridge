using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MozaG29Bridge.Gui;

sealed partial class MainWindow : Window
{
    readonly MainViewModel _vm;
    bool _closeConfirmed;

    public MainWindow() : this(new MainViewModel(new DemoEngine(), Path.Combine(Path.GetTempPath(), "moza-g29-bridge-designer.json"))) { }

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        AvaloniaXamlLoader.Load(this);
        var log = this.FindControl<TextBox>("Log");
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.LogText) && log != null) log.CaretIndex = log.Text?.Length ?? 0;
        };
        // Closing while the bridge runs: stop it first, so the virtual wheel is removed, then close.
        vm.ClosedCleanly += () => { _closeConfirmed = true; Close(); };
        Closing += (_, e) =>
        {
            if (_closeConfirmed) return;
            if (!_vm.Close()) e.Cancel = true;
        };
    }
}
