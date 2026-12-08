using Point = System.Windows.Point;

namespace OpsDock.App.Services;

/// <summary>Interaction state for the small cached glass reflection.</summary>
internal sealed class ConsumerGlowState
{
    private Point _wanted;
    private bool _inside;
    private double _entryMilliseconds;
    private double _entryOpacity;
    internal Point Position { get; private set; }
    internal double Opacity { get; private set; }

    internal void MoveTo(Point target)
    {
        if (!_inside)
        {
            if (Opacity == 0) Position = target;
            _entryMilliseconds = 0;
            _entryOpacity = Opacity;
        }
        _inside = true;
        _wanted = target;
    }

    internal void Leave()
    {
        _inside = false;
        _wanted = Position; // Fade where the light was displayed, not at a fixed rest point.
    }

    internal void Reset()
    {
        Leave();
        Opacity = 0;
    }

    internal bool Advance(double milliseconds)
    {
        double dt = Math.Clamp(milliseconds, 0, 50);
        var delta = _wanted - Position;
        if (delta.LengthSquared <= .09) Position = _wanted;
        else Position += delta * (1 - Math.Exp(-dt / 67));

        double targetOpacity = _inside ? 1 : 0;
        if (_inside)
        {
            _entryMilliseconds = Math.Min(330, _entryMilliseconds + dt);
            double progress = .5 - .5 * Math.Cos(Math.PI * _entryMilliseconds / 330);
            Opacity = _entryOpacity + (1 - _entryOpacity) * progress;
        }
        else
        {
            if (Opacity < .014) Opacity = 0;
            else Opacity *= Math.Exp(-dt / 102);
        }

        return Position != _wanted || Opacity != targetOpacity;
    }
}