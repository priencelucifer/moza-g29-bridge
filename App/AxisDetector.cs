namespace MozaG29Bridge.Gui;

/// <summary>
/// Finds which axis the user is moving during a setup step, so nobody has to read raw numbers.
/// The first sample is the rest position. An axis counts once it has moved far enough from rest
/// (most of its travel for a pedal, a fair turn for the wheel), and the step finishes once it has
/// come back near rest, so the next step starts from a released pedal. A pedal that rests near
/// 65535 reads backwards, which is what <see cref="Inverted"/> reports.
/// </summary>
sealed class AxisDetector
{
    readonly double _needed;
    readonly bool _waitForRelease;
    readonly HashSet<string> _ignore;
    Dictionary<string, int>? _rest;
    readonly Dictionary<string, int> _furthest = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="needed">How far, as a share of 0..65535, the axis must move (0.6 for a pedal).</param>
    /// <param name="ignore">Axes already taken by an earlier step.</param>
    /// <param name="waitForRelease">Finish only once the axis is back near rest (pedals); otherwise as soon as it's found.</param>
    public AxisDetector(double needed, IEnumerable<string> ignore, bool waitForRelease = true)
    {
        _needed = needed;
        _waitForRelease = waitForRelease;
        _ignore = new HashSet<string>(ignore, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The axis found so far, or null.</summary>
    public string? Found { get; private set; }

    /// <summary>True once the found axis has been let go again.</summary>
    public bool Done { get; private set; }

    /// <summary>The found axis rests near 65535 (pressing it lowers the value).</summary>
    public bool Inverted { get; private set; }

    /// <summary>How far the found axis (or the one moved most so far) is from rest now, 0..1.</summary>
    public double Progress { get; private set; }

    public void Add(IReadOnlyDictionary<string, int> axes)
    {
        if (Done) return;
        if (_rest == null)
        {
            _rest = new Dictionary<string, int>(axes, StringComparer.OrdinalIgnoreCase);
            return;
        }

        var best = 0.0;
        foreach (var (name, value) in axes)
        {
            if (_ignore.Contains(name) || !_rest.TryGetValue(name, out var rest)) continue;
            var moved = Math.Abs(value - rest) / 65535.0;
            if (Found == null)
            {
                best = Math.Max(best, moved);
                if (moved >= _needed)
                {
                    Found = name;
                    Inverted = rest > 32767;
                    if (!_waitForRelease) Done = true;
                }
            }
            else if (name.Equals(Found, StringComparison.OrdinalIgnoreCase))
            {
                best = moved;
                if (moved < 0.1) Done = true;
            }
        }
        Progress = Math.Min(1, best / _needed);
        if (Done) Progress = 1;
    }
}
