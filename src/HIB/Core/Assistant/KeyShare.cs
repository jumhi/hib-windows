// H.I.B: one AI key for all of the user's devices (docs/SPACE.md §24). The key typed in here is copied to the others over their encrypted
// links and taken back when it's removed or switched off; a copy from another device is used here, never passed on.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Link;
using HIB.Core.Space;
using HIB.Features.Abstractions;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Assistant;

public enum KeyHas { None, Own, Shared }
public enum KeyStep { Nothing, Give, Take }

/// <summary>What a device has for one provider. From and Mark only when it is a copy.</summary>
public readonly record struct KeyHeld(KeyHas Has, string From = "", string Mark = "");

/// <summary>What a device says about its keys. Never a key.</summary>
public sealed record KeyShareState(bool Managed, IReadOnlyDictionary<string, KeyHeld> Keys, bool Ask = false)
{
    public static readonly string[] Providers = ["gemini", "claude"];
    public KeyHeld Of(string provider) => Keys.GetValueOrDefault(provider);

    public static KeyShareState? Parse(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object || (d.Int("v") ?? 0) < 1 || !d.TryGetProperty("keys", out var all) || all.ValueKind != JsonValueKind.Object) return null;
        var keys = new Dictionary<string, KeyHeld>(StringComparer.Ordinal);
        foreach (var p in Providers)
        {
            var k = all.TryGetProperty(p, out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
            keys[p] = (k.ValueKind == JsonValueKind.Object ? k.Str("has") : null) switch
            {
                "own" => new(KeyHas.Own),
                "shared" => new(KeyHas.Shared, k.Str("from") ?? "", k.Str("mark") ?? ""),
                _ => default,
            };
        }
        // Whoever doesn't say counts as managed: then nothing goes there by itself.
        return new(d.Bool("managed") ?? true, keys, d.Bool("ask") ?? false);
    }

    public JsonObject ToWire()
    {
        var all = new JsonObject();
        foreach (var p in Providers)
            all[p] = Of(p) switch
            {
                { Has: KeyHas.Own } => new JsonObject { ["has"] = "own" },
                { Has: KeyHas.Shared } k => new JsonObject { ["has"] = "shared", ["from"] = k.From, ["mark"] = k.Mark },
                _ => new JsonObject { ["has"] = "none" },
            };
        return new JsonObject { ["v"] = 1, ["managed"] = Managed, ["ask"] = Ask, ["keys"] = all };
    }
}

public static class KeyShareRules
{
    /// <summary>Tells two keys apart without saying either.</summary>
    public static string Mark(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("hib-ai-key|" + key)))[..12];

    /// <param name="mine">The mark of the key typed in here; null when there is none.</param>
    public static KeyStep Step(string me, string? mine, bool on, KeyHeld theirs) => theirs.Has switch
    {
        KeyHas.None => on && mine is not null ? KeyStep.Give : KeyStep.Nothing,
        KeyHas.Shared when theirs.From == me => !on || mine is null ? KeyStep.Take : theirs.Mark == mine ? KeyStep.Nothing : KeyStep.Give,
        _ => KeyStep.Nothing,
    };

    /// <summary>Whether a key that arrives is taken: never over an own one, nor over another giver's.</summary>
    public static bool Accepts(string from, KeyHeld has) => from.Length > 0 && (has.Has == KeyHas.None || has.Has == KeyHas.Shared && has.From == from);

    /// <param name="choice">What the user switched for this device by hand, if anything.</param>
    public static bool On(bool all, bool? choice, bool managed) => all && (choice ?? !managed);

    /// <summary>A key is one line of plain characters; anything else isn't one.</summary>
    public static bool Plausible(string key) => key.Length is >= 20 and <= 400 && key.All(c => c is > ' ' and < (char)127);
}

public sealed class KeyShare : IDisposable
{
    const string AllKey = "hib.ai.share.all", ChoiceKey = "hib.ai.share.choice", FromKey = "hib.ai.keyFrom.";
    readonly LinkBus _bus;
    readonly Func<string> _own;
    readonly ApiKeyStore _keys;
    readonly ISettingsStore _settings;
    readonly Lazy<bool> _managed;
    readonly ConcurrentDictionary<string, KeyShareState> _states = new();
    readonly ConcurrentDictionary<string, DateTime> _gave = new();
    readonly object _gate = new();

    public KeyShare(LinkBus bus, Func<string> own, ApiKeyStore keys, ISettingsStore settings, Func<bool> managed)
    {
        (_bus, _own, _keys, _settings) = (bus, own, keys, settings);
        _managed = new(managed);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        foreach (var (id, _) in bus.Devices) OnLinked(id, true);
    }

    /// <summary>A key here came or went, or a device said what it has. Any thread.</summary>
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>The assistant here can be asked from the phone (§24.3): it has a key for the AI it uses.</summary>
    public Func<bool> TakesRequests { get; set; } = () => false;
    /// <summary>The user chose another AI: whether it can be asked may have changed.</summary>
    public void Tell() { var now = State().ToWire(); _bus.SendAll("aiKeyState", _ => now.DeepClone()); }

    public IReadOnlyList<(string Id, string Name)> Devices => _bus.Devices;
    public KeyShareState? Of(string id) => _states.GetValueOrDefault(id);

    /// <summary>Who the key here came from; null for one that was typed in.</summary>
    public string? From(PhoneAgentProvider p) => _settings.Get<string>(FromKey + p.Raw()) is { Length: > 0 } f ? f : null;
    public string Name(string id) => _bus.Devices.FirstOrDefault(d => d.Id == id).Name ?? (id == SpaceIds.Phone ? "your phone" : id);

    public bool All
    {
        get => _settings.Get<bool?>(AllKey) ?? false;
        set => Again(() => _settings.Set(AllKey, value));
    }

    Dictionary<string, bool> Choices => _settings.Get<Dictionary<string, bool>>(ChoiceKey) ?? [];
    public bool IsOn(string id) => KeyShareRules.On(All, Choices.TryGetValue(id, out var c) ? c : null, Of(id)?.Managed ?? false);
    public void Set(string id, bool on)
        => Again(() => { var c = Choices; c[id] = on; _settings.Set(ChoiceKey, c); });

    /// <summary>The user typed a key in, or removed one.</summary>
    public void Typed(PhoneAgentProvider p)
    {
        Again(() => _settings.Set(FromKey + p.Raw(), ""));
        Tell();
    }

    // The change and what follows from it in one go: a device that says what it has in between would get the key twice.
    void Again(Action change) { lock (_gate) { change(); _gave.Clear(); foreach (var id in _states.Keys) Decide(id); } Changed?.Invoke(); }

    KeyHeld Held(PhoneAgentProvider p) => _keys.Load(p) is not { } key ? default : From(p) is { } from ? new(KeyHas.Shared, from, KeyShareRules.Mark(key)) : new(KeyHas.Own);
    KeyShareState State() => new(_managed.Value, Enum.GetValues<PhoneAgentProvider>().ToDictionary(p => p.Raw(), Held), TakesRequests());
    static PhoneAgentProvider? Provider(JsonElement d) => d.Str("provider") switch { "gemini" => PhoneAgentProvider.Gemini, "claude" => PhoneAgentProvider.Claude, _ => null };

    void OnLinked(string id, bool on) { if (on) _ = _bus.SendAsync(id, "aiKeyState", State().ToWire()); }

    // Whose link it came over decides who speaks: nobody does for another device.
    void OnHeard(string from, string type, JsonElement d)
    {
        switch (type)
        {
            case "aiKeyState":
                if (KeyShareState.Parse(d) is not { } s) return;
                lock (_gate) { _states[from] = s; Decide(from); }
                Changed?.Invoke();
                break;
            case "aiKeyGive":
                if (d.ValueKind != JsonValueKind.Object || Provider(d) is not { } p || d.Str("key") is not { } key || !KeyShareRules.Plausible(key)) return;
                lock (_gate)
                    if (KeyShareRules.Accepts(from, Held(p)) && _keys.Save(key, p))
                    {
                        _settings.Set(FromKey + p.Raw(), from);
                        Log?.Invoke($"[key] {p.Raw()} came from {Name(from)}");
                    }
                Answer(from);
                break;
            case "aiKeyTake":
                if (d.ValueKind != JsonValueKind.Object || Provider(d) is not { } q) return;
                lock (_gate)
                {
                    if (From(q) != from) return;
                    _keys.Delete(q);
                    _settings.Set(FromKey + q.Raw(), "");
                    Log?.Invoke($"[key] {q.Raw()} was taken back by {Name(from)}");
                }
                Answer(from);
                break;
        }
    }

    void Answer(string id) { _ = _bus.SendAsync(id, "aiKeyState", State().ToWire()); Changed?.Invoke(); }

    // One decision at a time (_gate): a give and a take must never cross.
    void Decide(string id)
    {
        if (Of(id) is not { } theirs) return;
        foreach (var p in Enum.GetValues<PhoneAgentProvider>())
        {
            var key = From(p) is null ? _keys.Load(p) : null;
            switch (KeyShareRules.Step(_own(), key is null ? null : KeyShareRules.Mark(key), IsOn(id), theirs.Of(p.Raw())))
            {
                case KeyStep.Take:
                    _ = _bus.SendAsync(id, "aiKeyTake", new { provider = p.Raw() });
                    break;
                // Once in a while at most, should a device not manage to keep it.
                case KeyStep.Give when KeyShareRules.Plausible(key!) && (!_gave.TryGetValue(id + "|" + p, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(1)):
                    _gave[id + "|" + p] = DateTime.UtcNow;
                    _ = _bus.SendAsync(id, "aiKeyGive", new { provider = p.Raw(), key, from = _own() });
                    Log?.Invoke($"[key] {p.Raw()} given to {Name(id)}");
                    break;
            }
        }
    }

    public void Dispose() { _bus.Heard -= OnHeard; _bus.Linked -= OnLinked; }
}
