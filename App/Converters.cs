using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MozaG29Bridge.Gui;

static class Converters
{
    static readonly IBrush Good = new SolidColorBrush(Color.Parse("#3DD68C"));
    static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#F5B83D"));
    static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#FF5A5F"));
    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9AA4B2"));
    static readonly IBrush Idle = new SolidColorBrush(Color.Parse("#4A5260"));

    public static readonly IValueConverter GoodOrWarn = new FuncValueConverter<bool, IBrush>(b => b ? Good : Warn);
    public static readonly IValueConverter GoodOrIdle = new FuncValueConverter<bool, IBrush>(b => b ? Good : Idle);
    public static readonly IValueConverter BadOrMuted = new FuncValueConverter<bool, IBrush>(b => b ? Bad : Muted);

    /// <summary>1 = good (green), -1 = needs a fix (red), 0 = muted.</summary>
    public static readonly IValueConverter StatusTone = new FuncValueConverter<int, IBrush>(t => t > 0 ? Good : t < 0 ? Bad : Muted);

    public static readonly IValueConverter CheckBrush = new FuncValueConverter<CheckState, IBrush>(s => s switch
    {
        CheckState.Ok => Good,
        CheckState.Warning => Warn,
        _ => Bad,
    });

    public static readonly IValueConverter CheckGlyph = new FuncValueConverter<CheckState, string>(s => s switch
    {
        CheckState.Ok => "✓",
        CheckState.Warning => "!",
        _ => "✕",
    });
}
