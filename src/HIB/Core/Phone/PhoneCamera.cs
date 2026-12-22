// H.I.B "Take a picture" (docs/SPACE.md §19): this computer asks the phone to open its camera; every picture taken there
// comes back as an ordinary Flick and also goes on the clipboard, so it can be pasted at once. The computer never takes
// the picture itself: only a finger on the phone's shutter does.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Phone;

public enum PhoneCameraState
{
    Idle,
    /// <summary>Asked; the phone hasn't answered yet.</summary>
    Asking,
    /// <summary>A notification waits on the phone: tapping it opens the camera.</summary>
    Tap,
    /// <summary>The viewfinder is on the phone's screen.</summary>
    Open,
}

/// <summary>Something to say once: a picture couldn't be taken or sent, or the phone needs a tap.</summary>
public sealed record PhoneCameraNotice(string Title, string Body);

public sealed class PhoneCamera
{
    /// <summary>The long side of the picture put on the clipboard (the file in the folder keeps its full size).</summary>
    public const int ClipboardMaxSide = 3072;
    const int RememberedIds = 32;

    public const string NoPhoneText = "No phone linked";
    public const string AskingText = "Opening your phone's camera…";
    public const string OpenText = "Your phone's camera is open";
    public const string TapText = "Tap the notification on your phone to open the camera";

    readonly ILinkSession _link;
    readonly Func<string> _ownId;
    readonly Func<ClipboardSync?> _clipboard;
    readonly object _gate = new();
    /// <summary>Requests of this session, newest last: a picture may still arrive after the camera closed.</summary>
    readonly LinkedList<string> _own = new();
    /// <summary>flickId → cameraId, from flickStart (the file's own cameraId wins).</summary>
    readonly ConcurrentDictionary<string, string> _flicks = new();
    Task _clipWrites = Task.CompletedTask;
    string? _id;
    int _generation;

    public PhoneCamera(ILinkSession link, FileReceiver files, PhoneHub hub, Func<string> ownId, Func<ClipboardSync?> clipboard)
    {
        _link = link;
        _ownId = ownId;
        _clipboard = clipboard;
        link.MessageReceived += (_, e) => { if (e.Type == "cameraState") OnState(e.Data); };
        link.ConnectionChanged += (_, connected) =>
        {
            if (!connected) Set(PhoneCameraState.Idle, null);
            Changed?.Invoke(); // CanTake follows the link
        };
        hub.FlickStarted += f => { if (f.CameraId is { } cam && IsOwn(cam)) _flicks[f.Id] = cam; };
        files.Received += OnReceived;
    }

    public PhoneCameraState State { get; private set; }
    /// <summary>Pictures that arrived since the camera was opened, as the phone counts them.</summary>
    public int Count { get; private set; }
    public bool IsWaiting => State != PhoneCameraState.Idle;
    public bool CanTake => _link.IsConnected;
    /// <summary>Why "Take a picture" is greyed, or null.</summary>
    public string? Unavailable => CanTake ? null : NoPhoneText;

    /// <summary>What to show while waiting, or null.</summary>
    public string? Status => State switch
    {
        PhoneCameraState.Asking => AskingText,
        PhoneCameraState.Tap => TapText,
        PhoneCameraState.Open => Count > 0 ? $"{OpenText} · {Count} {(Count == 1 ? "picture" : "pictures")}" : OpenText,
        _ => null,
    };

    /// <summary>How long the phone may stay silent before this says that its app is too old.</summary>
    public TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public event Action? Changed;
    public event Action<PhoneCameraNotice>? Notice;
    /// <summary>One of this computer's pictures is on the clipboard.</summary>
    public event Action? Copied;
    public event Action<string>? Log;

    /// <summary>Opens the phone's camera for this computer. False when no phone is linked.</summary>
    public async Task<bool> TakePictureAsync()
    {
        if (!CanTake) return false;
        var id = Guid.NewGuid().ToString();
        int generation;
        lock (_gate)
        {
            _own.AddLast(id);
            while (_own.Count > RememberedIds) _own.RemoveFirst();
        }
        generation = Set(PhoneCameraState.Asking, id);
        if (!await _link.SendAsync("cameraRequest", new { id, from = _ownId() }).ConfigureAwait(false))
        {
            Fail(id, "Couldn't reach your phone", "Check that it's linked, then try again.");
            return false;
        }
        Log?.Invoke("[camera] asked the phone");
        _ = Task.Run(async () =>
        {
            await Task.Delay(AnswerTimeout).ConfigureAwait(false);
            bool silent;
            lock (_gate) silent = _generation == generation && State == PhoneCameraState.Asking;
            if (silent) Fail(id, "Your phone didn't answer", "Update H.I.B on your phone to take pictures from here.");
        });
        return true;
    }

    /// <summary>Closes the phone's camera again.</summary>
    public async Task CancelAsync()
    {
        string? id;
        lock (_gate) id = _id;
        if (id is null) return;
        Set(PhoneCameraState.Idle, null);
        await _link.SendAsync("cameraCancel", new { id }).ConfigureAwait(false);
    }

    void OnState(System.Text.Json.JsonElement d)
    {
        var id = d.Str("id");
        lock (_gate) if (id is null || id != _id) return; // an older request, or another computer's
        switch (d.Str("state"))
        {
            case "opened": Set(PhoneCameraState.Open, id); break;
            case "tap":
                Set(PhoneCameraState.Tap, id);
                Notice?.Invoke(new PhoneCameraNotice("One tap on your phone", TapText + "."));
                break;
            case "sent": Set(PhoneCameraState.Open, id, d.Int("count") ?? Count + 1); break;
            case "closed": Set(PhoneCameraState.Idle, null); break;
            case "failed": OnFailed(id!, d.Str("error"), d.Int("count") ?? 0); break;
        }
    }

    void OnFailed(string id, string? error, int count)
    {
        Log?.Invoke("[camera] failed: " + (error is "noCamera" or "noPermission" or "busy" or "sendFailed" ? error : "other"));
        // One picture didn't make it, the camera is still open on the phone: say so, and keep waiting for its next word.
        if (error == "sendFailed")
        {
            Notice?.Invoke(new PhoneCameraNotice("The picture didn't arrive", "It's saved in your phone's gallery, in Pictures/H.I.B."));
            return;
        }
        var (title, body) = error switch
        {
            "noCamera" => ("No camera", "Your phone says it has no camera to use."),
            "noPermission" => ("Your phone's camera isn't allowed yet", "Open H.I.B on your phone and allow the camera, then try again."),
            "busy" => ("Your phone's camera is busy", "It's already being used. Close it on the phone, then try again."),
            _ => ("Your phone's camera didn't open", "Try again in a moment."),
        };
        Fail(id, title, body);
    }

    void Fail(string id, string title, string body)
    {
        lock (_gate) if (_id != id) return;
        Set(PhoneCameraState.Idle, null);
        Notice?.Invoke(new PhoneCameraNotice(title, body));
    }

    int Set(PhoneCameraState state, string? id, int? count = null)
    {
        int generation;
        lock (_gate)
        {
            if (state == PhoneCameraState.Asking || state == PhoneCameraState.Idle) Count = 0;
            if (count is { } n) Count = Math.Max(0, n);
            _id = id;
            State = state;
            generation = ++_generation;
        }
        Changed?.Invoke();
        return generation;
    }

    bool IsOwn(string cameraId) { lock (_gate) return _own.Contains(cameraId); }

    void OnReceived(ReceivedFile f)
    {
        string? viaFlick = null;
        if (f.FlickId is not null) _flicks.TryRemove(f.FlickId, out viaFlick);
        if ((f.CameraId ?? viaFlick) is not { } cam || !IsOwn(cam)) return; // an ordinary Flick
        // In the order they were taken: the last picture is the one that stays on the clipboard.
        lock (_gate) _clipWrites = _clipWrites.ContinueWith(_ => CopyAsync(f.Path), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    async Task CopyAsync(string path)
    {
        try
        {
            if (_clipboard() is not { } clipboard) return;
            var png = Space.FlickThumbnail.TryMakePng(path, ClipboardMaxSide);
            var ok = png is not null && await clipboard.WriteImageAsync(png).ConfigureAwait(false);
            Log?.Invoke(ok ? "[camera] picture on the clipboard" : "[camera] couldn't copy the picture");
            if (ok) Copied?.Invoke();
        }
        catch (Exception ex) { Log?.Invoke("[camera] couldn't copy the picture: " + ex.GetType().Name); }
    }
}
