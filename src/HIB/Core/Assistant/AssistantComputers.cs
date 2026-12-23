// H.I.B assistant, both ends of the peer link (docs/SPACE.md §20.1): agentDo from a linked computer goes to AssistantHost and
// its answer back as agentDid; the assistant here asks this computer directly and the other one over the link.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Assistant;

/// <summary>A computer the assistant could use: this one, or a linked one. <see cref="Problem"/> says why it can't now.</summary>
public sealed record AssistantComputer(string Id, string Name, string Platform, bool IsThis, string? Problem);

public sealed class AssistantComputers : IDisposable
{
    readonly SpaceEngine _space;
    readonly TimeSpan _replyTimeout, _giveTimeout;
    readonly ConcurrentDictionary<(string Peer, string Run, int N), (PeerLink Link, TaskCompletionSource<JsonObject> Done)> _waiting = new();
    /// <summary>Goes when the link does: whatever was asked over it needs no answer any more.</summary>
    readonly ConcurrentDictionary<PeerLink, CancellationTokenSource> _links = new();
    int _n;

    public AssistantComputers(SpaceEngine space, AssistantHost host, AssistantOptions options)
    {
        _space = space;
        Host = host;
        (_replyTimeout, _giveTimeout) = (options.ReplyTimeout, options.GiveTimeout);
        if (host.Files is { } files) files.Send = SendAsync;
        host.OwnerLinked = owner => owner == AssistantHost.Here || space.Network.Get(owner) is not null;
        space.Network.LinkUp += OnUp;
        space.Network.LinkDown += OnDown;
    }

    public AssistantHost Host { get; }

    // ---------------- being asked ----------------

    void OnUp(PeerLink link)
    {
        _links.TryAdd(link, new CancellationTokenSource());
        link.MessageReceived += OnMessage;
    }

    void OnDown(PeerLink link)
    {
        link.MessageReceived -= OnMessage;
        if (_links.TryRemove(link, out var gone)) _ = gone.CancelAsync(); // a `give` for it ends
        foreach (var (key, w) in _waiting)
            if (ReferenceEquals(w.Link, link) && _waiting.TryRemove(key, out _)) w.Done.TrySetResult(No(AssistantError.Away));
    }

    void OnMessage(object? sender, LinkMessageEventArgs e)
    {
        // Only a link that finished its hello is "up", and only its messages come here.
        if (sender is not PeerLink link) return;
        switch (e.Type)
        {
            case "agentDo":
                if (e.Data.Str("run") is not { Length: > 0 } run || e.Data.Str("op") is not { Length: > 0 } op) return;
                var d = e.Data.Clone();
                if (!_links.TryGetValue(link, out var up)) return; // it has just gone
                var gone = op == "give" ? up.Token : CancellationToken.None;
                _ = Task.Run(async () =>
                {
                    var reply = await Host.DoAsync(link.PeerId, run, op, d, gone).ConfigureAwait(false);
                    reply["run"] = run;
                    reply["n"] = d.Int("n") ?? 0;
                    await link.SendAsync("agentDid", reply).ConfigureAwait(false);
                });
                break;
            case "agentDid":
                if (e.Data.Str("run") is { } r && e.Data.Int("n") is { } n && _waiting.TryRemove((link.PeerId, r, n), out var w))
                    w.Done.TrySetResult(JsonObject.Create(e.Data.Clone()) ?? No(AssistantError.Failed));
                break;
        }
    }

    // ---------------- asking ----------------

    /// <summary>This computer, then every other computer the user has.</summary>
    public IReadOnlyList<AssistantComputer> All()
    {
        var list = new List<AssistantComputer> { new(AssistantHost.Here, _space.ThisDeviceName, SpaceIds.ThisPlatform, true, null) };
        foreach (var d in _space.Devices.Where(d => !d.IsPhone))
            list.Add(new AssistantComputer(d.Id, d.Name, d.Kind == SpaceDeviceKind.Windows ? "windows" : "mac", false, Problem(d.Id)));
        return list;
    }

    string? Problem(string id) => _space.Network.Get(id) is not { Hello: { } hello } ? AssistantError.Away : hello.Agent >= 1 ? null : AssistantError.Update;

    /// <summary>One op on a computer; the answer is agentDid's data (<c>ok</c>, <c>error</c>…). Never throws except when cancelled.</summary>
    public async Task<JsonObject> DoAsync(string id, string run, string op, JsonObject fields, CancellationToken ct = default)
    {
        // "This PC" has no name of its own here, but the other computer needs one to send to.
        if (op == "give" && fields["to"]?.GetValue<string>() == AssistantHost.Here) (fields = (JsonObject)fields.DeepClone())["to"] = _space.ThisDevice.Id;
        if (id == AssistantHost.Here)
            return await Host.DoAsync(AssistantHost.Here, run, op, JsonSerializer.SerializeToElement(fields), ct).WaitAsync(ct).ConfigureAwait(false); // cancelled: `end` stops what still goes on
        if (Problem(id) is { } problem || _space.Network.Get(id) is not { } link) return No(Problem(id) ?? AssistantError.Away);
        var data = (JsonObject)fields.DeepClone();
        var n = Interlocked.Increment(ref _n);
        data["run"] = run;
        data["n"] = n;
        data["op"] = op;
        var key = (link.PeerId, run, n);
        var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[key] = (link, done);
        try
        {
            if (!await link.SendAsync("agentDo", data, ct).ConfigureAwait(false)) return No(AssistantError.Away);
            return await done.Task.WaitAsync(op == "give" ? _giveTimeout : _replyTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            if (op == "give") _ = End(link, run);
            return No(AssistantError.Away);
        }
        catch (OperationCanceledException) when (op == "give")
        {
            // Stop here: the file on its way there stops too.
            _ = End(link, run);
            throw;
        }
        finally { _waiting.TryRemove(key, out _); }
    }

    async Task End(PeerLink link, string run)
    {
        try { await link.SendAsync("agentDo", new JsonObject { ["run"] = run, ["n"] = Interlocked.Increment(ref _n), ["op"] = "end" }).ConfigureAwait(false); }
        catch { /* the link is gone, and with it the file */ }
    }

    /// <summary>A file from here to any device of the user's, the way a dropped one goes. Null: it arrived; else why not.</summary>
    public async Task<string?> SendAsync(string path, string to, CancellationToken ct)
    {
        if (string.Equals(to, _space.ThisDevice.Id, StringComparison.OrdinalIgnoreCase)) return AssistantFiles.AlreadyHere;
        // The asker's name for a device is this computer's too; one it only knows by another id goes by its name.
        var device = _space.Find(to) ?? _space.Devices.FirstOrDefault(d => string.Equals(d.Name, to, StringComparison.OrdinalIgnoreCase));
        var zip = Directory.Exists(path) ? await Task.Run(() => _space.ZipFolder(path), ct).ConfigureAwait(false) : null;
        if (zip is null && Directory.Exists(path)) return AssistantFiles.DidNotPack;
        HIB.Core.Phone.SendResult? r;
        try
        {
            ct.ThrowIfCancellationRequested();
            r = (await _space.SendFilesAsync(device?.Id ?? to, [zip ?? path], ct).ConfigureAwait(false)).FirstOrDefault();
        }
        finally { if (zip is not null) try { Directory.Delete(Path.GetDirectoryName(zip)!, true); } catch { } }
        return r is { Ok: true } ? null : r?.Error ?? AssistantFiles.DidNotArrive;
    }

    static JsonObject No(string error) => new() { ["ok"] = false, ["error"] = error };

    public void Dispose()
    {
        _space.Network.LinkUp -= OnUp;
        _space.Network.LinkDown -= OnDown;
        Host.Dispose();
    }
}
