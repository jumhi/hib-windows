// H.I.B Space (docs/SPACE.md §21): what this PC is — laptop or desktop, maker, model, wallpaper. Its monitors come from
// the screens the app already describes (§10.1). Best effort: whatever Windows won't say is left out.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HIB.Core.Space;

namespace HIB.Core.Platform;

/// <summary>Where this computer's own look comes from (called on a background thread).</summary>
public interface ILookSource
{
    /// <summary>Cheap: another value when <see cref="Read"/> would give another look.</summary>
    string Stamp();

    /// <summary>This computer without its monitors, or null when there is nothing to tell.</summary>
    DeviceLook? Read();
}

public sealed class NullLookSource : ILookSource
{
    public string Stamp() => "";
    public DeviceLook? Read() => null;
}

/// <summary>The rules, without Windows.</summary>
public static class ComputerLook
{
    static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
    {
        "To be filled by O.E.M.", "System manufacturer", "System Product Name", "System Version", "Default string", "O.E.M.", "OEM",
        "Not Applicable", "Not Available", "Not Specified", "None", "N/A", "Unknown", "Undefined", "INVALID", "Type1ProductConfigId",
        "Type1Family", "Standard", "All Series", "0", "1.0", "x.x",
    };

    public static ILookSource CreateDefault() => OperatingSystem.IsWindows() ? new WindowsLookSource() : new NullLookSource();

    /// <summary>A firmware string, or null when the maker of the PC never filled it in.</summary>
    public static string? Clean(string? s)
    {
        s = s?.Trim();
        return string.IsNullOrEmpty(s) || Filler.Contains(s) || s.All(c => !char.IsLetterOrDigit(c)) ? null : s;
    }

    /// <summary>The kind for the SMBIOS chassis types (System Enclosure, §7.4.1): the first one that says anything.</summary>
    public static string? KindFor(IEnumerable<int> chassisTypes) => chassisTypes.Select(t => t switch
    {
        3 or 4 or 5 or 6 or 7 or 15 or 17 or 23 or 24 => "desktop",
        8 or 9 or 10 or 14 or 31 or 32 => "laptop",
        30 => "tablet",
        13 => "allinone",
        16 or 33 or 34 or 35 or 36 => "mini",
        _ => null, // other, unknown (virtual machines), hand held, docking station, blades
    }).FirstOrDefault(k => k is not null);

    /// <summary>The chassis types in a raw SMBIOS table (type 3 structures).</summary>
    public static IReadOnlyList<int> ChassisTypes(ReadOnlySpan<byte> table)
    {
        var result = new List<int>();
        var at = 0;
        while (at + 4 <= table.Length)
        {
            var type = table[at];
            var length = table[at + 1];
            if (length < 4 || at + length > table.Length || type == 127) break;
            if (type == 3 && length > 5) result.Add(table[at + 5] & 0x7F); // the top bit is "has a lock"
            // The strings follow, closed by two zeros.
            var end = table[(at + length)..].IndexOf("\0\0"u8);
            if (end < 0) break;
            at += length + end + 2;
        }
        return result;
    }

    /// <summary>
    /// Maker, model and market name from SMBIOS type 1. Lenovo keeps a type code in the product name ("21HM002DUS") and the
    /// name people know in the version ("ThinkPad X1 Carbon Gen 11").
    /// </summary>
    public static DeviceLook Identity(string? kind, string? manufacturer, string? product, string? version)
    {
        var maker = Clean(manufacturer);
        return new DeviceLook
        {
            Kind = kind,
            Maker = maker,
            Model = Clean(product),
            Name = string.Equals(maker, "LENOVO", StringComparison.OrdinalIgnoreCase)
                   && Clean(version) is { } v && !string.Equals(v, maker, StringComparison.OrdinalIgnoreCase) ? v : null,
        };
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsLookSource : ILookSource
{
    const uint SPI_GETDESKWALLPAPER = 0x0073;
    const uint RSMB = 0x52534D42; // 'RSMB', the raw SMBIOS table
    const int SmbiosHeader = 8;   // RawSMBIOSData before the table

    DeviceLook? _identity; // fixed while the PC runs

    public string Stamp()
    {
        var file = WallpaperFile();
        return file is null ? "" : $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
    }

    public DeviceLook? Read()
    {
        _identity ??= ReadIdentity();
        // Windows' own copy also covers a picture format we can't read.
        var wall = WallpaperFile() is { } file ? Jpeg(file.FullName) ?? Jpeg(WindowsCopy) : null;
        return _identity with { Wall = wall };
    }

    static byte[]? Jpeg(string path) => FlickThumbnail.TryMakeJpeg(path, DeviceLook.WallMaxBytes, DeviceLook.WallMaxWidth);

    static string WindowsCopy => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");

    static DeviceLook ReadIdentity()
    {
        string? maker = null, product = null, version = null, kind = null;
        try
        {
            using var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            maker = bios?.GetValue("SystemManufacturer") as string;
            product = bios?.GetValue("SystemProductName") as string;
            version = bios?.GetValue("SystemVersion") as string;
        }
        catch { }
        try
        {
            var size = GetSystemFirmwareTable(RSMB, 0, null, 0);
            var raw = new byte[size];
            if (size > SmbiosHeader && GetSystemFirmwareTable(RSMB, 0, raw, size) == size)
                kind = ComputerLook.KindFor(ComputerLook.ChassisTypes(raw.AsSpan(SmbiosHeader)));
        }
        catch { }
        return ComputerLook.Identity(kind, maker, product, version);
    }

    /// <summary>The wallpaper on screen; null for a plain colour. Windows' own copy stands in for a file that moved away.</summary>
    static FileInfo? WallpaperFile()
    {
        try
        {
            var buffer = new char[1024];
            if (!SystemParametersInfoW(SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0)) return null;
            var path = new string(buffer).Split('\0')[0];
            if (path.Length == 0) return null;
            var file = new FileInfo(path);
            if (!file.Exists) file = new FileInfo(WindowsCopy);
            return file.Exists ? file : null;
        }
        catch { return null; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SystemParametersInfoW(uint action, uint param, [Out] char[] buffer, uint winIni);
}
