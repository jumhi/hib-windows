using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using HIB.Core.Phone;
using HIB.Core.Platform;

namespace HIB.Services;

public static class ImageUtil
{
    public static Bitmap? FromBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch { return null; }
    }

    public static Bitmap? FromFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try { return new Bitmap(path); } catch { return null; }
    }

    public static Bitmap? AppIcon()
    {
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://HIB/Assets/hib-256.png"));
            return new Bitmap(s);
        }
        catch { return null; }
    }

    public static WindowIcon? WindowIcon()
    {
        try { return new WindowIcon(AssetLoader.Open(new Uri("avares://HIB/Assets/hib.ico"))); }
        catch { return null; }
    }
}

public static class Ui
{
    public static void Post(Action a) => Dispatcher.UIThread.Post(a);
}

/// <summary>Desktop clipboard via Avalonia (all calls hop to the UI thread).</summary>
public sealed class AvaloniaClipboardBridge : IClipboardBridge
{
    readonly Func<TopLevel?> _topLevel;

    public AvaloniaClipboardBridge(Func<TopLevel?> topLevel) => _topLevel = topLevel;

    IClipboard? Clipboard => _topLevel()?.Clipboard;

    public uint? ChangeCount => NativeClipboard.SequenceNumber;

    // SPACE.md §16.2: a read or write that fails (OpenClipboard held by another app, no window yet) throws, so the
    // clipboard sync retries it instead of taking "nothing there" for an answer.
    IClipboard RequireClipboard() => Clipboard ?? throw new InvalidOperationException("No window for the clipboard yet");

    public Task<string?> GetTextAsync() => Dispatcher.UIThread.InvokeAsync(async () => await RequireClipboard().TryGetTextAsync());

    public Task<byte[]?> GetImagePngAsync() => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        using var bmp = await RequireClipboard().TryGetBitmapAsync();
        if (bmp is null) return null;
        using var ms = new MemoryStream();
#pragma warning disable CS0618
        bmp.Save(ms);
#pragma warning restore CS0618
        return ms.ToArray();
    });

    public Task SetTextAsync(string text) => Dispatcher.UIThread.InvokeAsync(async () => await RequireClipboard().SetTextAsync(text));

    public Task SetImageAsync(byte[] imageBytes) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var cb = RequireClipboard();
        var bmp = ImageUtil.FromBytes(imageBytes) ?? throw new InvalidOperationException("Not an image");
        await cb.SetBitmapAsync(bmp);
    });

    public Task<bool> SetFilesAsync(System.Collections.Generic.IReadOnlyList<string> paths) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (_topLevel()?.StorageProvider is not { } storage) return false;
        var data = new DataTransfer();
        foreach (var p in paths)
            if ((System.IO.Directory.Exists(p) ? (Avalonia.Platform.Storage.IStorageItem?)await storage.TryGetFolderFromPathAsync(new Uri(p)) : await storage.TryGetFileFromPathAsync(new Uri(p))) is { } f) data.Add(DataTransferItem.CreateFile(f));
        if (data.Items.Count == 0) return false;
        await RequireClipboard().SetDataAsync(data);
        return true;
    });

    // §26. The names are Windows' own; other systems simply don't have them.
    static readonly DataFormat<byte[]> Html = DataFormat.CreateBytesPlatformFormat("HTML Format");
    static readonly DataFormat<byte[]>[] Hidden =
        [DataFormat.CreateBytesPlatformFormat("ExcludeClipboardContentFromMonitorProcessing"), DataFormat.CreateBytesPlatformFormat("CanIncludeInClipboardHistory"), DataFormat.CreateBytesPlatformFormat("CanUploadToCloudClipboard")];

    public Task<(string? Html, bool Secret)> AboutAsync() => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        using var data = await RequireClipboard().TryGetDataAsync();
        if (data is null) return ((string?)null, false);
        var secret = data.Contains(Hidden[0]) || data.Contains(Hidden[1]) && await data.TryGetValueAsync(Hidden[1]) is { Length: >= 4 } v && BitConverter.ToInt32(v) == 0;
        return (secret || !data.Contains(Html) ? null : ClipHtml.Read(await data.TryGetValueAsync(Html)), secret);
    });

    public Task SetRichAsync(string text, string? html, bool secret) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var item = new DataTransferItem();
        item.SetText(text);
        if (html is not null) item.Set(Html, ClipHtml.Write(html));
        if (secret) foreach (var f in Hidden) item.Set(f, BitConverter.GetBytes(0));
        var data = new DataTransfer();
        data.Add(item);
        await RequireClipboard().SetDataAsync(data);
    });

    public Task<System.Collections.Generic.IReadOnlyList<string>?> GetFilesAsync() => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var items = await RequireClipboard().TryGetFilesAsync();
        return (System.Collections.Generic.IReadOnlyList<string>?)items?.Select(i => i.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
    });

    public Task ClearAsync() => Dispatcher.UIThread.InvokeAsync(async () => await RequireClipboard().ClearAsync());
}

/// <summary>Global cursor position (physical pixels) — Windows only; null elsewhere.</summary>
public static partial class GlobalCursor
{
    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT p);

    public static PixelPoint? Position
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            try { return GetCursorPos(out var p) ? new PixelPoint(p.X, p.Y) : null; }
            catch { return null; }
        }
    }
}
