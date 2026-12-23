// H.I.B Space: every linked device in one place, the phone and the computers alike: send one of them a message, hear all of them. For parts
// that treat a phone and a computer the same (the guard, waking). Ids are SpaceIds.Phone or a computer's id.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Space;

public sealed class LinkBus : IDisposable
{
    readonly LinkServer _phone;
    readonly SpaceEngine _space;

    public LinkBus(LinkServer phone, SpaceEngine space)
    {
        (_phone, _space) = (phone, space);
        phone.MessageReceived += OnPhone;
        phone.ConnectionChanged += OnPhoneLink;
        space.Network.LinkUp += OnUp;
        space.Network.LinkDown += OnDown;
    }

    /// <summary>Something came from a device. Its link's thread: be quick.</summary>
    public event Action<string, string, JsonElement>? Heard;
    /// <summary>A device is linked now (true) or not any more.</summary>
    public event Action<string, bool>? Linked;

    public IReadOnlyList<(string Id, string Name)> Devices
    {
        get
        {
            var all = _space.Network.Links.Select(l => (l.PeerId, l.PeerName)).ToList();
            if (_phone.IsConnected) all.Insert(0, (SpaceIds.Phone, _phone.Device?.Name is { Length: > 0 } n ? n : "Phone"));
            return all;
        }
    }

    public bool Has(string id) => id == SpaceIds.Phone ? _phone.IsConnected : _space.Network.Get(id) is not null;

    public Task<bool> SendAsync(string id, string type, object data)
        => id == SpaceIds.Phone ? _phone.SendAsync(type, data) : _space.Network.Get(id) is { } link ? link.SendAsync(type, data) : Task.FromResult(false);

    public void SendAll(string type, Func<string, object?> data, string? except = null)
    {
        foreach (var (id, _) in Devices)
            if (id != except && data(id) is { } d) _ = SendAsync(id, type, d);
    }

    void OnPhone(object? s, LinkMessageEventArgs e) => Heard?.Invoke(SpaceIds.Phone, e.Type, e.Data);
    void OnPhoneLink(object? s, bool on) => Linked?.Invoke(SpaceIds.Phone, on);
    void OnPeer(object? s, LinkMessageEventArgs e) { if (s is PeerLink l) Heard?.Invoke(l.PeerId, e.Type, e.Data); }
    void OnUp(PeerLink l) { l.MessageReceived += OnPeer; Linked?.Invoke(l.PeerId, true); }
    void OnDown(PeerLink l) { l.MessageReceived -= OnPeer; Linked?.Invoke(l.PeerId, false); }

    public void Dispose()
    {
        _phone.MessageReceived -= OnPhone;
        _phone.ConnectionChanged -= OnPhoneLink;
        _space.Network.LinkUp -= OnUp;
        _space.Network.LinkDown -= OnDown;
    }
}
