// H.I.B Guard: unlocking with the phone's fingerprint (SPACE.md §23.5). The guard keeps the Windows password (sealed, only the system can
// read it) and the phone's public key, makes the nonce and checks the signature itself. Kept out:
// - A program on this PC: everything here comes over the sealed line of a device the person allowed. It can't put a key of its own in
//   place of the phone's, and asking for an unlock needs the phone's private key, which only a finger or the phone's code releases.
// - A stolen signature: each nonce is good for one try within 30 s, and only for the device that asked.
// - Guessing: one request in 5 s, and after three wrong passwords the guard forgets the password.
using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIB.Core.Guard;

public sealed class GuardUnlock(IGuardVault vault, Func<DateTime>? clock = null)
{
    public static readonly TimeSpan EnrolWithin = TimeSpan.FromMinutes(2), NonceLives = TimeSpan.FromSeconds(30), Between = TimeSpan.FromSeconds(5);
    public const int MostWrong = 3;
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);
    readonly object _gate = new();
    (string Device, string Computer, string User, char[] Password, DateTime Until)? _waiting;
    (string Device, string Nonce, DateTime Until)? _asked;
    DateTime _lastAsk = DateTime.MinValue;
    bool _busy;
    Kept? _kept = Load(vault);

    sealed record Kept(string Device, string Computer, string User, byte[] PublicKey, int Wrong);

    /// <summary>Set up, changed or forgotten. Any thread.</summary>
    public event Action? Changed;

    public bool IsReady { get { lock (_gate) return _kept is not null; } }
    /// <summary>The device whose finger unlocks, or null.</summary>
    public string? Device { get { lock (_gate) return _kept?.Device; } }
    public bool IsWaiting { get { lock (_gate) return _waiting is { } w && _clock() <= w.Until; } }

    static Kept? Load(IGuardVault vault)
    {
        try
        {
            if (vault.Read("unlock") is not { } b || JsonNode.Parse(b) is not JsonObject o) return null;
            return new(o["device"]!.GetValue<string>(), o["computer"]!.GetValue<string>(), o["user"]!.GetValue<string>(), Convert.FromBase64String(o["key"]!.GetValue<string>()), o["wrong"]?.GetValue<int>() ?? 0);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NullReferenceException or CryptographicException) { return null; }
    }

    void Save(Kept k) => vault.Write("unlock", JsonSerializer.SerializeToUtf8Bytes(new JsonObject
    {
        ["device"] = k.Device, ["computer"] = k.Computer, ["user"] = k.User, ["key"] = Convert.ToBase64String(k.PublicKey), ["wrong"] = k.Wrong,
    }));

    /// <summary>The password was right: now this device has two minutes to send its key. Takes over the array.</summary>
    public void Expect(string device, string computer, string user, char[] password)
    {
        lock (_gate)
        {
            if (_waiting is { } old) Wipe(old.Password);
            _waiting = (device, computer, user, password, _clock() + EnrolWithin);
        }
        // Not longer in memory than it may be used.
        _ = System.Threading.Tasks.Task.Delay(EnrolWithin).ContinueWith(_ =>
        {
            lock (_gate) if (_waiting is { } w && ReferenceEquals(w.Password, password)) { Wipe(password); _waiting = null; }
        }, System.Threading.Tasks.TaskScheduler.Default);
    }

    /// <summary>The device's public key (X.509 SPKI, P-256).</summary>
    public bool Enrol(string device, string publicKey)
    {
        lock (_gate)
        {
            if (_waiting is not { } w || w.Device != device) return false;
            if (_clock() > w.Until) { Wipe(w.Password); _waiting = null; return false; }
            byte[] key;
            try
            {
                key = Convert.FromBase64String(publicKey);
                using var check = ECDsa.Create();
                check.ImportSubjectPublicKeyInfo(key, out var read);
                if (read != key.Length || check.KeySize != 256 || check.ExportParameters(false).Curve.Oid is not { } curve || curve.Value != "1.2.840.10045.3.1.7" && curve.FriendlyName is not ("nistP256" or "ECDSA_P256")) return false;
            }
            catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
            var bytes = Encoding.UTF8.GetBytes(w.Password);
            try { vault.Write("password", bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); Wipe(w.Password); }
            var kept = new Kept(device, w.Computer, w.User, key, 0);
            Save(kept);
            (_kept, _waiting) = (kept, null);
        }
        Changed?.Invoke();
        return true;
    }

    public void Forget()
    {
        lock (_gate)
        {
            if (_waiting is { } w) Wipe(w.Password);
            (_waiting, _asked) = (null, null);
            if (_kept is null) return;
            _kept = null;
            vault.Delete("password");
            vault.Delete("unlock");
        }
        Changed?.Invoke();
    }

    /// <summary>A nonce for this device, or why not.</summary>
    public (string? Nonce, string? Error) Ask(string device, GuardState now)
    {
        lock (_gate)
        {
            if (_kept is null || _kept.Device != device) return (null, "notSetUp");
            if (now.Desk is not (GuardState.AtLock or GuardState.AtSignIn)) return (null, "notLocked");
            if (_busy || _clock() - _lastAsk < Between) return (null, "busy");
            _lastAsk = _clock();
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            _asked = (device, nonce, _clock() + NonceLives);
            return (nonce, null);
        }
    }

    /// <summary>Checks the finger's signature. The password to type (the caller wipes it, then calls <see cref="Done"/>), or why not.</summary>
    public (char[]? Password, string? Error) Approve(string device, string nonce, string signature, GuardState now)
    {
        lock (_gate)
        {
            if (_kept is not { } k || k.Device != device) return (null, "notSetUp");
            var asked = _asked;
            _asked = null; // one try, whatever comes of it
            if (_busy) return (null, "busy");
            if (asked is not { } a || a.Device != device || a.Nonce != nonce || _clock() > a.Until) return (null, "expired");
            if (now.Desk is not (GuardState.AtLock or GuardState.AtSignIn)) return (null, "notLocked");
            try
            {
                using var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(k.PublicKey, out _);
                if (!key.VerifyData(Encoding.UTF8.GetBytes($"hib-unlock-v1|{k.Computer}|{nonce}"), Convert.FromBase64String(signature), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return (null, "badSignature");
            }
            catch (Exception e) when (e is FormatException or CryptographicException) { return (null, "badSignature"); }
            // Someone else sits at the lock screen: this password isn't theirs. (At sign-in nobody is named yet.)
            if (now.User.Length > 0 && !string.Equals(now.User, k.User, StringComparison.OrdinalIgnoreCase)) return (null, "failed");
            if (vault.Read("password") is not { } bytes) return (null, "notSetUp");
            try { _busy = true; return (Encoding.UTF8.GetChars(bytes), null); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    /// <summary>It was typed. True: the PC is open. False: it wasn't taken; the third time in a row it is forgotten.</summary>
    public void Done(bool opened)
    {
        var forget = false;
        lock (_gate)
        {
            _busy = false;
            if (_kept is not { } k) return;
            var wrong = opened ? 0 : k.Wrong + 1;
            forget = wrong >= MostWrong;
            if (!forget && wrong != k.Wrong) Save(_kept = k with { Wrong = wrong });
        }
        if (forget) Forget();
    }

    public static void Wipe(char[] text) => CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()));
}
