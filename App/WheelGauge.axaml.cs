using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MozaG29Bridge.Gui;

sealed partial class WheelGauge : UserControl
{
    public WheelGauge() => AvaloniaXamlLoader.Load(this);
}
