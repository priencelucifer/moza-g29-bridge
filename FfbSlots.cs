namespace MozaG29Bridge;

/// <summary>What the slot logic needs from a force-feedback device. MozaWheel implements it with DirectInput; the simulation uses a fake.</summary>
interface IFfbDevice<T> where T : class
{
    T Create(FfbCommand c);          // download an effect of c.Kind (ConstantForce, Damper or Spring), do not start
    void Update(T effect, FfbCommand c);
    void Start(T effect);
    void Stop(T effect);
    void Release(T effect);
}

/// <summary>
/// Maps the Logitech wheel's 4 effect slots + autocentre spring onto device effects.
/// Effects are created once per slot and then only updated, so a constant-force stream
/// (~200 reports/s from GeForce NOW) never recreates or restarts an effect.
/// </summary>
sealed class FfbSlots<T>(IFfbDevice<T> device) where T : class
{
    readonly T?[] _slots = new T?[4];
    readonly FfbKind[] _kinds = new FfbKind[4];
    readonly bool[] _playing = new bool[4];
    T? _autocenter;
    bool _autocenterPlaying;
    int _autocenterStrength;

    public void Apply(FfbCommand c)
    {
        switch (c.Kind)
        {
            case FfbKind.ConstantForce:
            case FfbKind.Damper:
            case FfbKind.Spring:
                foreach (var i in Slots(c.SlotMask)) SetSlot(i, c);
                break;
            case FfbKind.Play:
                foreach (var i in Slots(c.SlotMask))
                    if (_slots[i] is { } e && !_playing[i]) { device.Start(e); _playing[i] = true; }
                break;
            case FfbKind.Stop:
                foreach (var i in Slots(c.SlotMask))
                    if (_slots[i] is { } e && _playing[i]) { device.Stop(e); _playing[i] = false; }
                break;
            case FfbKind.AutocenterStrength:
                _autocenterStrength = c.Strength;
                if (_autocenter != null) device.Update(_autocenter, AutocenterSpring());
                break;
            case FfbKind.AutocenterOn:
                _autocenter ??= device.Create(AutocenterSpring());
                if (!_autocenterPlaying) { device.Start(_autocenter); _autocenterPlaying = true; }
                break;
            case FfbKind.AutocenterOff:
                if (_autocenter != null && _autocenterPlaying) { device.Stop(_autocenter); _autocenterPlaying = false; }
                break;
        }
    }

    void SetSlot(int i, FfbCommand c)
    {
        if (_slots[i] is { } existing && _kinds[i] == c.Kind)
        {
            device.Update(existing, c);
        }
        else
        {
            if (_slots[i] is { } old) device.Release(old);
            _slots[i] = device.Create(c);
            _kinds[i] = c.Kind;
            _playing[i] = false;
        }
        if (c.StartNow && !_playing[i]) { device.Start(_slots[i]!); _playing[i] = true; }
    }

    FfbCommand AutocenterSpring() =>
        new() { Kind = FfbKind.Spring, CoeffLeft = _autocenterStrength, CoeffRight = _autocenterStrength };

    /// <summary>Forget every effect (device lost or shutting down).</summary>
    public void Clear()
    {
        for (var i = 0; i < 4; i++)
        {
            if (_slots[i] is { } e) device.Release(e);
            _slots[i] = null;
            _playing[i] = false;
        }
        if (_autocenter != null) device.Release(_autocenter);
        _autocenter = null;
        _autocenterPlaying = false;
    }

    static IEnumerable<int> Slots(int mask) => Enumerable.Range(0, 4).Where(i => (mask & (1 << i)) != 0);
}
