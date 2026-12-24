using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Phone;

/// <summary>
/// Phone → desktop file transfer (fileTransferInit / fileChunk / fileTransferComplete / fileTransferCancel),
/// used by Flick and Phone Search fetch. Every chunk is acked, even for unknown ids.
/// </summary>
public interface IExternalTransferSink
{
    bool Owns(string id);
    void Progress(string id, long received, long total);
    /// <summary>Returns true if the sink took the file (it moved/deleted tempPath).</summary>
    bool Complete(string id, string tempPath);
    void Fail(string id);
}

public sealed class FileReceiver
{
    readonly ILinkSession _link;
    readonly Func<string> _downloadsDir;
    readonly string _tempDir;
    readonly ConcurrentDictionary<string, Incoming> _incoming = new();

    sealed class Incoming
    {
        public required string Id;
        public required string Name;
        public long Size;
        public int ChunkSize;
        public string? Checksum;
        public string? FlickId;
        public string? SearchFetchId;
        public string? RelayFrom;
        public string? CameraId;
        public string? FilesId, FileId;
        /// <summary>For the log: a file from another device's folders is never named there.</summary>
        public string Said => FilesId is null ? Name : "A file from another device's folders";
        /// <summary>The session the file arrives on (the phone, or a peer link): acks go back there.</summary>
        public required ILinkSession Link;
        public required string TempPath;
        public required FileStream Stream;
        public long Received;
        public readonly object Gate = new();
    }

    public FileReceiver(ILinkSession link, Func<string> downloadsDir, string tempDir)
    {
        _link = link;
        _downloadsDir = downloadsDir;
        _tempDir = tempDir;
        Directory.CreateDirectory(tempDir);
        link.MessageReceived += OnMessage;
        link.ConnectionChanged += (_, connected) => { if (!connected) CancelAll(link); };
    }

    /// <summary>
    /// Also receives files on another session (a direct peer link, SPACE.md §3.3), exactly like a
    /// relayed Flick: chunks are acked and transferVerified/flickLanded answered on that session.
    /// </summary>
    public void Attach(ILinkSession session)
    {
        if (ReferenceEquals(session, _link)) return;
        session.MessageReceived += OnMessage;
        session.ConnectionChanged += OnAttachedConnectionChanged;
    }

    public void Detach(ILinkSession session)
    {
        if (ReferenceEquals(session, _link)) return;
        session.MessageReceived -= OnMessage;
        session.ConnectionChanged -= OnAttachedConnectionChanged;
        CancelAll(session);
    }

    void OnAttachedConnectionChanged(object? sender, bool connected)
    {
        if (!connected && sender is ILinkSession s) CancelAll(s);
    }

    /// <summary>
    /// Optional external owner of some transfers (Phone Search fetches tracked by HIB.Features'
    /// PhoneFetchRegistry). When it claims an id, progress/complete/fail go to it instead of Downloads.
    /// </summary>
    public IExternalTransferSink? ExternalSink { get; set; }

    public event Action<TransferProgress>? Progress;
    public event Action<ReceivedFile>? Received;
    /// <summary>SPACE.md §9.5.1: where a file of a Roam drop goes (full path, already unique), or null for the usual
    /// Downloads. Asked once per finished file, with its flick id and name, on the receiving thread.</summary>
    public Func<string, string, string?>? DestinationFor { get; set; }
    /// <summary>SPACE.md §35.5: was this fetch asked for on that link, and is it still going on? A file that says it belongs to one nobody asked for isn't taken.</summary>
    public Func<string, ILinkSession, bool>? Asked { get; set; }
    public event Action<string, string>? Failed; // id, reason
    public event Action<string>? Log;

    void OnMessage(object? sender, LinkMessageEventArgs e)
    {
        var link = sender as ILinkSession ?? _link;
        switch (e.Type)
        {
            case "fileTransferInit": OnInit(e.Data, link); break;
            case "fileChunk": OnChunk(e.Data, link); break;
            case "fileTransferComplete": OnComplete(e.Data); break;
            case "fileTransferCancel": OnCancel(e.Data); break;
        }
    }

    static string SafeName(string name)
    {
        name = name.Replace('/', '_').Replace('\\', '_');
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(name) ? "file" : name;
    }

    void OnInit(JsonElement d, ILinkSession link)
    {
        var id = d.Str("id");
        if (string.IsNullOrEmpty(id)) return;
        if (d.Str("filesId") is { } fetch && Asked?.Invoke(fetch, link) != true)
        {
            Log?.Invoke("A file nobody asked for wasn't taken");
            _ = link.SendAsync("fileTransferCancel", new { id });
            return;
        }
        var name = SafeName(d.Str("name") ?? "file");
        var temp = Path.Combine(_tempDir, $"incoming_{SafeName(id)}_{name}");
        if (_incoming.TryRemove(id, out var old)) Dispose(old, delete: true);
        FileStream fs;
        try { fs = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.Read); }
        catch (Exception ex)
        {
            Log?.Invoke($"Cannot create temp file: {ex.Message}");
            return;
        }
        var inc = new Incoming
        {
            Id = id,
            Name = name,
            Size = d.Long("size") ?? 0,
            ChunkSize = d.Int("chunkSize") is int cs && cs > 0 ? cs : 65536,
            Checksum = d.Str("checksum"),
            FlickId = d.Str("flickId"),
            SearchFetchId = d.Str("searchFetchId"),
            RelayFrom = d.Str("relayFrom"),
            CameraId = d.Str("cameraId"),
            FilesId = d.Str("filesId"),
            FileId = d.Str("file"),
            Link = link,
            TempPath = temp,
            Stream = fs,
        };
        _incoming[id] = inc;
        Log?.Invoke($"Receiving {inc.Said} ({inc.Size} bytes)");
        Progress?.Invoke(new TransferProgress(id, name, inc.Size, 0, false, false, inc.FlickId) { FilesId = inc.FilesId });
    }

    void OnChunk(JsonElement d, ILinkSession link)
    {
        var id = d.Str("id") ?? "";
        var index = d.Int("index") ?? -1;
        if (_incoming.TryGetValue(id, out var inc) && index >= 0)
        {
            var bytes = LenientJson.Base64(d.Str("chunk"));
            if (bytes is not null)
            {
                lock (inc.Gate)
                {
                    try
                    {
                        inc.Stream.Position = (long)index * inc.ChunkSize;
                        inc.Stream.Write(bytes);
                        inc.Received = Math.Max(inc.Received, inc.Stream.Position);
                    }
                    catch (Exception ex) { Log?.Invoke($"Chunk write failed: {ex.Message}"); }
                }
                Progress?.Invoke(new TransferProgress(id, inc.Name, inc.Size, inc.Received, false, false, inc.FlickId) { FilesId = inc.FilesId });
                if (ExternalSink?.Owns(id) == true) ExternalSink.Progress(id, inc.Received, inc.Size);
            }
        }
        // Always ack, even for unknown ids (the sender's window depends on it).
        _ = link.SendAsync("fileChunkAck", new { id, index });
    }

    void OnComplete(JsonElement d)
    {
        var id = d.Str("id") ?? "";
        if (!_incoming.TryRemove(id, out var inc)) return;
        var size = d.Long("size") ?? inc.Size;
        lock (inc.Gate)
        {
            try { inc.Stream.Flush(); } catch { }
            var actual = inc.Stream.Length;
            void Damaged(string log, string why)
            {
                Dispose(inc, delete: true);
                Log?.Invoke($"{inc.Said}: {log}");
                Failed?.Invoke(id, why);
                _ = inc.Link.SendAsync("transferVerified", new { id, verified = false });
                Progress?.Invoke(new TransferProgress(id, inc.Name, size, actual, true, true, inc.FlickId) { FilesId = inc.FilesId });
            }
            if (size > 0 && actual != size) { Damaged($"size mismatch ({actual} != {size})", "Size mismatch"); return; }
            var checksum = d.Str("checksum") ?? inc.Checksum;
            if (!string.IsNullOrEmpty(checksum))
            {
                inc.Stream.Position = 0;
                var hex = Convert.ToHexString(SHA256.HashData(inc.Stream)).ToLowerInvariant();
                var same = hex.Equals(checksum, StringComparison.OrdinalIgnoreCase);
                // Fetched on the Files page it can be fetched again: only what is whole counts as here.
                if (!same && inc.FilesId is not null) { Damaged("checksum mismatch", "It arrived damaged"); return; }
                if (!same)
                    Log?.Invoke($"{inc.Said}: checksum mismatch (kept anyway)");
            }
            inc.Stream.Dispose();
        }

        if (ExternalSink?.Owns(id) == true && ExternalSink.Complete(id, inc.TempPath))
        {
            Log?.Invoke($"{inc.Said}: handed to phone search");
            Progress?.Invoke(new TransferProgress(id, inc.Name, size, size, true, false, inc.FlickId) { FilesId = inc.FilesId });
            return;
        }

        var destDir = inc.SearchFetchId is not null || id.StartsWith("hibfetch-", StringComparison.Ordinal)
            ? Path.Combine(_downloadsDir(), "H.I.B")
            : _downloadsDir();
        string dest;
        string? chosen = null;
        if (inc.FlickId is not null && DestinationFor is { } where)
        {
            try { chosen = where(inc.FlickId, inc.Name); } catch { chosen = null; }
        }
        try
        {
            if (chosen is not null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(chosen)!);
                    File.Move(inc.TempPath, chosen);
                    dest = chosen;
                }
                catch (Exception ex)
                {
                    // That folder can't take it (read-only, gone): Downloads, as always.
                    Log?.Invoke($"{inc.Said}: couldn't save to {Path.GetDirectoryName(chosen)} ({ex.Message}) — saved in Downloads");
                    chosen = null;
                    Directory.CreateDirectory(destDir);
                    dest = UniquePath(destDir, inc.Name);
                    File.Move(inc.TempPath, dest);
                }
            }
            else
            {
                Directory.CreateDirectory(destDir);
                dest = UniquePath(destDir, inc.Name);
                File.Move(inc.TempPath, dest);
            }
        }
        catch (Exception ex)
        {
            try { File.Delete(inc.TempPath); } catch { }
            Failed?.Invoke(id, ex.Message);
            return;
        }
        Log?.Invoke(inc.FilesId is null ? $"Saved {dest}" : "Saved a file from another device's folders");
        Progress?.Invoke(new TransferProgress(id, inc.Name, size, size, true, false, inc.FlickId) { FilesId = inc.FilesId });
        // Lets a sending computer (relayed through the phone) know the file is safely on disk.
        _ = inc.Link.SendAsync("transferVerified", new { id, verified = true });
        Received?.Invoke(new ReceivedFile(id, Path.GetFileName(dest), dest, size, inc.FlickId,
            inc.SearchFetchId is not null, DateTimeOffset.Now) { From = inc.RelayFrom, CameraId = inc.CameraId, FilesId = inc.FilesId, FileId = inc.FileId });
        if (inc.FlickId is not null) _ = inc.Link.SendAsync("flickLanded", new { id = inc.FlickId });
    }

    /// <summary>Not wanted here any more: what has come of it goes.</summary>
    public void Cancel(string id)
    {
        if (!_incoming.TryRemove(id, out var inc)) return;
        Dispose(inc, delete: true);
        _ = inc.Link.SendAsync("fileTransferCancel", new { id });
        Progress?.Invoke(new TransferProgress(id, inc.Name, inc.Size, inc.Received, true, true, inc.FlickId) { FilesId = inc.FilesId });
    }

    void OnCancel(JsonElement d)
    {
        var id = d.Str("id") ?? "";
        if (!_incoming.TryRemove(id, out var inc))
        {
            // The phone could not read the file at all (no init was sent).
            if (ExternalSink?.Owns(id) == true) ExternalSink.Fail(id);
            return;
        }
        Dispose(inc, delete: true);
        if (ExternalSink?.Owns(id) == true) ExternalSink.Fail(id);
        Failed?.Invoke(id, ReferenceEquals(inc.Link, _link) ? "Cancelled by phone" : "Cancelled by the sender");
        Progress?.Invoke(new TransferProgress(id, inc.Name, inc.Size, inc.Received, true, true, inc.FlickId) { FilesId = inc.FilesId });
    }

    void CancelAll(ILinkSession link)
    {
        foreach (var (id, candidate) in _incoming.ToList())
        {
            if (!ReferenceEquals(candidate.Link, link)) continue;
            if (_incoming.TryRemove(id, out var inc))
            {
                Dispose(inc, delete: true);
                Failed?.Invoke(id, "Disconnected");
            }
        }
    }

    static void Dispose(Incoming inc, bool delete)
    {
        lock (inc.Gate)
        {
            try { inc.Stream.Dispose(); } catch { }
            if (delete) try { File.Delete(inc.TempPath); } catch { }
        }
    }

    public static string UniquePath(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            path = Path.Combine(dir, $"{stem}({i}){ext}");
            if (!File.Exists(path)) return path;
        }
    }
}
