using System;
using System.Globalization;
using System.Text.Json;

namespace HIB.Core.Link;

/// <summary>
/// A phone link that lets the phone sleep (SPACE.md §17). The phone says <c>{"type":"phonePower","data":{"idle":bool}}</c>;
/// while its link is idle the computer pings every 60 s (not 4.5 s) and drops the link only after 150 s of silence.
/// Awake (and on a new link, or when no <c>phonePower</c> ever came) everything is as before. Pure rules, no clock of its own.
/// What the computer says by itself waits too: <see cref="ILinkSession.SendStateAsync"/>.
/// </summary>
public static class PhonePower
{
    public const string MessageType = "phonePower";
    public static readonly TimeSpan IdlePingInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleActivityTimeout = TimeSpan.FromSeconds(150);

    /// <summary>The <c>idle</c> flag of a phonePower message, or null when it has none (ignored).</summary>
    public static bool? ParseIdle(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("idle", out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(v.GetString(), out var b) => b,
            _ => null,
        };
    }

    /// <summary>
    /// Whether a keep-alive tick pings the link now. Awake: every tick (the awake interval). Idle: only once
    /// <paramref name="idleInterval"/> has passed since the last ping (or if it was never pinged).
    /// </summary>
    public static bool ShouldPing(bool idle, DateTime? lastPing, DateTime now, TimeSpan idleInterval)
        => !idle || lastPing is null || now - lastPing.Value >= idleInterval;

    /// <summary>How long the link may stay silent before it is dropped: the awake timeout, or the idle one while idle.</summary>
    public static TimeSpan InactivityLimit(bool idle, TimeSpan awakeTimeout, TimeSpan idleTimeout)
        => idle && idleTimeout > awakeTimeout ? idleTimeout : awakeTimeout;

    /// <summary>True when the link has been silent longer than its limit.</summary>
    public static bool IsSilent(bool idle, DateTime lastActivity, DateTime now, TimeSpan awakeTimeout, TimeSpan idleTimeout)
        => now - lastActivity > InactivityLimit(idle, awakeTimeout, idleTimeout);

    /// <summary>The log line for a change: <c>[phone] idle: pings every 60 s</c> / <c>[phone] awake: pings every 4.5 s</c>.</summary>
    public static string LogLine(bool idle, TimeSpan awakeInterval, TimeSpan idleInterval)
        => idle ? $"[phone] idle: pings every {Seconds(idleInterval)} s" : $"[phone] awake: pings every {Seconds(awakeInterval)} s";

    /// <summary>The computers' beacon while the phone sleeps: a broadcast reaches the phone's Wi-Fi too (SPACE.md §17).</summary>
    public static readonly TimeSpan IdleBeaconInterval = TimeSpan.FromMinutes(5);

    /// <summary>How often a broadcast that isn't for the phone goes out: as usual, or rarely while the phone is idle.</summary>
    public static TimeSpan BeaconInterval(bool idle, TimeSpan usual) => idle && IdleBeaconInterval > usual ? IdleBeaconInterval : usual;

    static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
