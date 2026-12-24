// H.I.B (docs/SPACE.md §34.2): the picture of a song, small enough to send, and the fingerprint it is asked for by.
using System;
using System.Security.Cryptography;
using SkiaSharp;

namespace HIB.Core.Music;

public static class MusicPicture
{
    public const int Side = 320, MostBytes = 60 * 1024;

    public static string Mark(byte[] picture) => Convert.ToHexString(SHA256.HashData(picture))[..16].ToLowerInvariant();

    /// <summary>A square JPEG, at most 320 points and 60 KB; null: it isn't a picture.</summary>
    public static byte[]? Small(byte[] picture)
    {
        try
        {
            if (picture.Length > 30_000_000) return null;
            using var codec = SKCodec.Create(new SKMemoryStream(picture));
            if (codec is null || codec.Info.Width is < 1 or > 8000 || codec.Info.Height is < 1 or > 8000) return null;
            using var from = SKBitmap.Decode(codec);
            if (from is null) return null;
            var side = Math.Min(from.Width, from.Height);
            var to = Math.Min(Side, side);
            using var small = new SKBitmap(new SKImageInfo(to, to, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(small))
            using (var image = SKImage.FromBitmap(from))
                canvas.DrawImage(image, SKRect.Create((from.Width - side) / 2f, (from.Height - side) / 2f, side, side), SKRect.Create(to, to), new SKSamplingOptions(SKCubicResampler.Mitchell));
            foreach (var quality in new[] { 85, 70, 50, 30 })
            {
                using var data = small.Encode(SKEncodedImageFormat.Jpeg, quality);
                if (data.Size <= MostBytes) return data.ToArray();
            }
            return null;
        }
        catch { return null; }
    }
}
