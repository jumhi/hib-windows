// H.I.B (docs/SPACE.md §33): the living landscapes behind the desk. What they are drawn from: light, sun, wind and dice. Pure functions, the same
// in all three apps; docs/landscapes.json has the colours and the values they are tested with. The drawing itself is docs/landscapes.frag.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace HIB.Core.Look;

/// <summary>Six colours (top, middle and low sky, far and near land, the light) and how much of the stars is out.</summary>
public sealed record LandLight(float[] Tone, float Stars)
{
    public LandLight Toward(LandLight o, float k) => new(Tone.Zip(o.Tone, (a, b) => a + (b - a) * k).ToArray(), Stars + (o.Stars - Stars) * k);
    /// <summary>Hardly to be told apart: no new picture is worth it.</summary>
    public bool Near(LandLight o) => Tone.Zip(o.Tone).All(p => MathF.Abs(p.First - p.Second) < 0.6f / 255) && MathF.Abs(Stars - o.Stars) < 0.004f;
}

/// <summary>Where the sun or the moon stands, from the middle of the horizon, and how much of it is there.</summary>
public readonly record struct SunAt(float X, float Y, float Amount, float Moon);

public static class Landscapes
{
    public const string Blue = "blue";
    /// <summary>In the order of their numbers in the drawing.</summary>
    public static readonly IReadOnlyList<string> Ids = [Blue, "meadow", "peaks", "shore", "dunes", "aurora"];
    public static readonly IReadOnlyList<string> Names = ["Blue", "Meadow", "Mountains", "Sea", "Dunes", "Northern lights"];
    public static readonly IReadOnlyList<string> Times = ["auto", "dawn", "day", "dusk", "night"];
    public static readonly IReadOnlyList<string> TimeNames = ["Now", "Morning", "Day", "Evening", "Night"];
    public static int Number(string id) => Math.Max(0, Ids.ToList().IndexOf(id));

    /// <summary>A file of the shared drawing (docs/), as it is.</summary>
    public static Stream File(string name) => typeof(Landscapes).Assembly.GetManifestResourceStream("HIB." + name) ?? throw new FileNotFoundException(name);
    public static string Text(string name) { using var r = new StreamReader(File(name), Encoding.UTF8); return r.ReadToEnd(); }

    sealed record Table(IReadOnlyList<(double Hour, string Name)> Hours, IReadOnlyDictionary<string, double> Fixed, IReadOnlyDictionary<(string, string), LandLight> Lights);
    static readonly Lazy<Table> All = new(() =>
    {
        using var doc = JsonDocument.Parse(Text("landscapes.json"));
        var root = doc.RootElement;
        var lights = new Dictionary<(string, string), LandLight>();
        foreach (var scene in root.GetProperty("scenes").EnumerateObject())
            foreach (var time in scene.Value.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
                lights[(scene.Name, time.Name)] = new(time.Value.GetProperty("tone").EnumerateArray().SelectMany(t => Rgb(t.GetString()!)).ToArray(), time.Value.GetProperty("stars").GetSingle() / 100);
        return new(root.GetProperty("hours").EnumerateArray().Select(h => (h[0].GetDouble(), h[1].GetString()!)).ToList(),
            root.GetProperty("fixed").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetDouble()), lights);
    });

    static float[] Rgb(string hex) => [Convert.ToInt32(hex[1..3], 16) / 255f, Convert.ToInt32(hex[3..5], 16) / 255f, Convert.ToInt32(hex[5..7], 16) / 255f];

    public static double Smooth(double a, double b, double x)
    {
        var k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    /// <summary>The hour to show: the device's own, or that of a chosen time of day.</summary>
    public static double Hour(string time, DateTime local) => All.Value.Fixed.TryGetValue(time, out var h) ? h : local.TimeOfDay.TotalHours;

    static readonly LandLight None = new(new float[18], 0);
    public static LandLight Light(string scene, double hour)
    {
        var t = All.Value;
        if (!t.Lights.ContainsKey((scene, "day"))) return None;
        for (var i = 1; i < t.Hours.Count; i++)
        {
            if (hour > t.Hours[i].Hour) continue;
            var (a, b) = (t.Hours[i - 1], t.Hours[i]);
            return t.Lights[(scene, a.Name)].Toward(t.Lights[(scene, b.Name)], (float)Smooth(a.Hour, b.Hour, hour));
        }
        return t.Lights[(scene, t.Hours[^1].Name)];
    }

    public static double Zoom(double wide) => Math.Clamp(wide / 1.2, 0.52, 1);
    /// <summary>Higher than the true one of a camera that looks down: so there is a sky.</summary>
    public static double Horizon(double edge, double wide) => Math.Min(0.86, edge + 0.13 * Math.Max(0.65, Zoom(wide)));

    public static SunAt Sun(string scene, double h, double wide)
    {
        if (scene is Blue or "aurora") return default;
        var w = wide / Zoom(wide);
        if (h is >= 5.6 and <= 18.9)
        {
            var u = (h - 6) / 12.5;
            var y = 0.52 * Math.Sin(Math.PI * u) + 0.012;
            return new((float)((u - 0.5) * 0.62 * w), (float)y, (float)Smooth(-0.05, 0, y), 0);
        }
        var m = (h - 18.9 + 24) % 24 / 10.7;
        var up = 0.36 * Math.Sin(Math.PI * m);
        return new((float)(-(m - 0.5) * 0.62 * w), (float)up, (float)Smooth(0.02, 0.12, up), 1);
    }

    static uint Mix(uint v)
    {
        v ^= v >> 16; v *= 0x7FEB352D; v ^= v >> 15; v *= 0x846CA68B;
        return v ^ (v >> 16);
    }
    public static byte Dice(int x, int y) => (byte)(Mix((((uint)x & 255) * 0x9E3779B1) ^ Mix(((uint)y & 255) + 0x632BE5AB)) >> 24);

    /// <summary>256 × 256 dice, each with its three neighbours: one look in the drawing instead of four.</summary>
    public static byte[] Grain()
    {
        var b = new byte[256 * 256 * 4];
        for (var y = 0; y < 256; y++)
            for (var x = 0; x < 256; x++)
                (b[(y * 256 + x) * 4], b[(y * 256 + x) * 4 + 1], b[(y * 256 + x) * 4 + 2], b[(y * 256 + x) * 4 + 3]) = (Dice(x, y), Dice(x + 1, y), Dice(x, y + 1), Dice(x + 1, y + 1));
        return b;
    }
}

/// <summary>How the land moves (§33.4, §33.6): time and wind that never jump, a change of scene or hour that runs through, and rest that comes slowly.</summary>
public sealed class LandClock
{
    public const double Slows = 1.2, Changes = 0.9, Hours = 1.6, Turns = 36000;

    double _wind = 0.45, _hour = double.NaN, _hourFrom, _hourTo, _hourAt = 1, _fade = 1;
    string _time = "auto";

    public LandClock(int seed = 0)
    {
        Time = new Random(seed == 0 ? Environment.TickCount : seed).NextDouble() * 600;
        Air = Time / 5;
    }

    public string Scene { get; private set; } = Landscapes.Blue;
    /// <summary>The one that is going, while the new one comes; null when there is only one.</summary>
    public string? Old { get; private set; }
    /// <summary>How far the new one has come.</summary>
    public double Fade => Old is null ? 1 : Landscapes.Smooth(0, 1, _fade);
    public double Time { get; private set; }
    public double Air { get; private set; }
    public double Wind => _wind;
    public double Hour => double.IsNaN(_hour) ? 12 : _hour;
    /// <summary>0: it stands still.</summary>
    public double Speed { get; private set; }
    /// <summary>Still on its way somewhere: a scene or an hour that changes, or slowing down. It isn't at rest yet.</summary>
    public bool Settling => Old is not null || _hourAt < 1 || Speed > 0;
    /// <summary>What §32.6's slow breathing follows: stands still with the land.</summary>
    public double Calm { get; private set; }

    /// <param name="at">The hour to show now, worked out by <see cref="Landscapes.Hour"/>.</param>
    /// <param name="moving">Somebody sees it and nothing asks for rest.</param>
    /// <param name="still">Reduced motion, or saving power: one picture, no way there.</param>
    public void Step(double dt, string scene, string time, double at, int wind, bool moving, bool still)
    {
        dt = Math.Clamp(dt, 0, 0.1);
        if (scene != Scene)
        {
            // Back to the one that is just going: the same way back.
            _fade = scene == Old ? 1 - _fade : 0;
            (Old, Scene) = (Scene, scene);
        }
        if (Old is not null && (_fade += dt / Changes) >= 1) (Old, _fade) = (null, 1);
        if (double.IsNaN(_hour)) (_hour, _time) = (at, time);
        if (time != _time)
        {
            _time = time;
            // Through the hours in between, the shorter way round.
            var way = (at - _hour + 36) % 24 - 12;
            (_hourFrom, _hourTo, _hourAt) = (_hour, _hour + way, still ? 1 : 0);
        }
        if (_hourAt < 1)
        {
            _hourAt = Math.Min(1, _hourAt + dt / Hours);
            _hour = (_hourFrom + (_hourTo - _hourFrom) * Landscapes.Smooth(0, 1, _hourAt) + 24) % 24;
        }
        if (_hourAt >= 1) _hour = at;
        Speed = still ? 0 : Math.Clamp(Speed + (moving ? dt : -dt) / Slows, 0, 1);
        var d = dt * Speed * Speed * (3 - 2 * Speed);
        _wind = still ? wind / 100.0 : _wind + (wind / 100.0 - _wind) * (1 - Math.Exp(-dt / 1.5));
        Air += d * (0.05 + 0.33 * _wind);
        Time += d;
        Calm += d;
        if (Time > Turns) (Time, Air) = (Time - Turns, Air % 1000);
    }
}

/// <summary>§33.6 "Too slow": the land gets smaller, then it is drawn less often. Not back up before the window opens anew.</summary>
public sealed class LandPace
{
    public const double Limit = 6, Long = 2;
    static readonly (double Size, int Rate)[] Steps = [(1, 30), (0.75, 30), (0.56, 30), (0.56, 20)];
    int _step, _count;
    double _sum, _first = double.NaN;

    public double Size => Steps[_step].Size;
    public int Rate => Steps[_step].Rate;

    /// <summary>One picture took so long; true when that made it smaller or rarer.</summary>
    public bool Took(double ms, double now)
    {
        if (double.IsNaN(_first)) _first = now;
        (_sum, _count) = (_sum + ms, _count + 1);
        if (now - _first < Long || _count < 4) return false;
        var slow = _sum / _count > Limit;
        (_sum, _count, _first) = (0, 0, double.NaN);
        if (!slow || _step == Steps.Length - 1) return false;
        _step++;
        return true;
    }

    /// <summary>Its size for a window of so many points.</summary>
    public (int W, int H) Of(double w, double h)
    {
        var k = Math.Min(1, 1280 / Math.Max(1, Math.Max(w, h))) * Size;
        return (Math.Max(16, (int)Math.Round(w * k)), Math.Max(16, (int)Math.Round(h * k)));
    }
}
