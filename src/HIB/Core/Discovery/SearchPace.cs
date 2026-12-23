using System;
using HIB.Core.Link;

namespace HIB.Core.Discovery;

/// <summary>
/// How often this computer calls out for a device that isn't there (SPACE.md §17): every 10 s at first, every minute after three minutes,
/// every 5 minutes after a quarter of an hour. Something that makes finding it likely (another network, waking up, someone opening H.I.B,
/// the device having just left) starts it over. No clock of its own.
/// </summary>
public sealed class SearchPace(DateTime now)
{
    public static readonly TimeSpan Quick = TimeSpan.FromSeconds(10), Calm = TimeSpan.FromMinutes(1), Rare = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan QuickFor = TimeSpan.FromMinutes(3), CalmUntil = TimeSpan.FromMinutes(15);
    /// <summary>A computer not seen for this long isn't looked for at all; it's back as soon as it calls itself.</summary>
    public static readonly TimeSpan Forgotten = TimeSpan.FromDays(21);

    readonly object _gate = new();
    DateTime _since = now;
    DateTime? _sent;

    public void Quicken(DateTime now) { lock (_gate) _since = now; }

    /// <summary>The gap that holds now. While a linked phone sleeps it's never shorter than <see cref="PhonePower.IdleBeaconInterval"/>.</summary>
    public TimeSpan Gap(DateTime now, bool phoneIdle = false)
    {
        TimeSpan waited;
        lock (_gate) waited = now - _since;
        return PhonePower.BeaconInterval(phoneIdle, waited < QuickFor ? Quick : waited < CalmUntil ? Calm : Rare);
    }

    /// <summary>True when it's time to call again (and counts as called).</summary>
    public bool Due(DateTime now, bool phoneIdle = false)
    {
        var gap = Gap(now, phoneIdle);
        lock (_gate)
        {
            if (_sent is { } last && now >= last && now - last < gap) return false;
            _sent = now;
            return true;
        }
    }

    /// <summary>It was called just now for another reason.</summary>
    public void Called(DateTime now) { lock (_gate) _sent = now; }

    public static bool IsForgotten(DateTimeOffset lastSeen, DateTimeOffset now) => lastSeen != default && now - lastSeen >= Forgotten;
}
