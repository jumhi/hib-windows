// H.I.B Desk: how a body moves for what happens at its device (docs/SPACE.md §32.6), on top of wherever it stands. Springs, not
// timetables: the same again in the middle of it is another push. Only buzz is to the frame what it always was. Only numbers.
using System;

namespace HIB.Desk;

/// <summary>Something that swings back to where it belongs.</summary>
public struct DeskSpring(float quick, float soft = 1)
{
    public float At, Speed, Home;
    public readonly bool Still => MathF.Abs(At - Home) < 0.0004f && MathF.Abs(Speed) < 0.004f;

    public void Step(float dt)
    {
        if (Still) { (At, Speed) = (Home, 0); return; }
        for (var left = MathF.Min(dt, 0.1f); left > 0;)
        {
            var h = MathF.Min(left, 1 / 960f);
            left -= h;
            Speed += (quick * quick * (Home - At) - 2 * soft * quick * Speed) * h;
            At += Speed * h;
        }
    }

    /// <summary>A push that carries it this far before it comes back. Many at once don't throw it over.</summary>
    public void Push(float far)
    {
        var kick = soft >= 1 ? far * quick * MathF.E : far * quick * MathF.Exp(soft * 1.35f);
        Speed = kick > 0 ? MathF.Min(Speed + kick, kick * 1.35f) : MathF.Max(Speed + kick, kick * 1.35f);
    }
}

/// <summary>What lasts: it plays, its battery is low, it rings. It goes with the clock of the landscape and keeps no desk awake.</summary>
public enum DeskMood { None, Breathe, Dim, Glow }

public sealed class DeskMotion
{
    public const float BuzzFor = 0.9f, Shows = 2.6f;
    DeskSpring _lean = new(9), _roll = new(MathF.PI * 10, 0.14f), _light = new(5.2f), _note = new(9, 0.8f), _arrived = new(9);
    float _up, _fall, _g, _buzz = 1, _noteFor, _arrivedFor;
    bool _bounced = true;

    /// <summary>Radians: a nod forward around its foot; a shake around its own middle.</summary>
    public float Lean => _lean.At;
    public float Roll => _roll.At + (_buzz < 1 ? MathF.Sin(_buzz * MathF.PI * 7) * 0.05f * (1 - _buzz) : 0);
    /// <summary>How far it is off the desk.</summary>
    public float Up => _up + (_buzz < 1 ? MathF.Abs(MathF.Sin(_buzz * MathF.PI * 2)) * (1 - _buzz) * 0.22f : 0);
    /// <summary>What a push adds to its light, and how much its pool on the desk swells.</summary>
    public float Light => _light.At;
    public float Swell => _buzz < 1 ? 0.5f * MathF.Sin(_buzz * MathF.PI) : 0;
    /// <summary>How far the small card of light has come out of its screen; how much of what arrived is on it.</summary>
    public float Note => _note.At;
    public float Arrived => Math.Clamp(_arrived.At, 0, 1);

    public bool Still => _lean.Still && _roll.Still && _light.Still && _up == 0 && _fall == 0 && _buzz >= 1 && _noteFor <= 0 && _note.Still && _arrivedFor <= 0 && _arrived.Still;

    /// <param name="calm">Less motion: whatever moves is one soft swell of light.</param>
    public void Act(string how, float tall, bool calm)
    {
        if (how is "none" or "forward" or "still") return;
        if (calm)
        {
            if (how == "catch") (_arrivedFor, _arrived.Home) = (Shows, 1);
            _light.Push(0.6f);
            return;
        }
        switch (how)
        {
            // Once it has begun it is finished, as it always was.
            case "buzz" or "ring": if (_buzz >= 1) _buzz = 0; break;
            case "glow": _light.Push(0.6f); break;
            case "nod": _lean.Push(6 * MathF.PI / 180); break;
            case "shake": _roll.Push(3.5f * MathF.PI / 180); break;
            case "note": (_noteFor, _note.Home) = (Shows, 1); break;
            case "catch":
                _lean.Push(6 * MathF.PI / 180);
                _light.Push(0.6f);
                (_arrivedFor, _arrived.Home) = (Shows, 1);
                break;
            case "hop":
                // Up by a tenth of its height; 0.38 s in the air and a small bounce make 0.55 s.
                _g = 8 * tall * 0.1f / (0.38f * 0.38f);
                _fall = MathF.Max(_fall, _g * 0.19f);
                if (_up == 0) _up = 0.0001f;
                _bounced = false;
                break;
        }
    }

    public void Step(float dt)
    {
        dt = MathF.Min(dt, 0.1f);
        _lean.Step(dt); _roll.Step(dt); _light.Step(dt); _note.Step(dt); _arrived.Step(dt);
        if (_buzz < 1) _buzz = MathF.Min(1, _buzz + dt / BuzzFor);
        if (_noteFor > 0 && (_noteFor -= dt) <= 0) _note.Home = 0;
        if (_arrivedFor > 0 && (_arrivedFor -= dt) <= 0) _arrived.Home = 0;
        for (var left = dt; left > 0 && (_up > 0 || _fall != 0);)
        {
            var h = MathF.Min(left, 1 / 240f);
            left -= h;
            _fall -= _g * h;
            _up += _fall * h;
            if (_up > 0) continue;
            if (_bounced) { (_up, _fall) = (0, 0); break; }
            (_bounced, _up, _fall) = (true, 0.0001f, -_fall * 0.42f);
        }
    }

    /// <summary>How bright it is, 1 as always.</summary>
    /// <param name="time">Seconds of the landscape's clock.</param>
    /// <param name="alive">0 at rest: then it has its middle light.</param>
    public static float Mood(DeskMood mood, double time, float alive) => mood switch
    {
        DeskMood.Breathe => 1 + 0.10f * alive * (float)Math.Sin(time * Math.Tau / 4),
        DeskMood.Dim => 0.625f + 0.075f * alive * (float)Math.Sin(time * Math.Tau / 5),
        DeskMood.Glow => 1.18f,
        _ => 1,
    };
}
