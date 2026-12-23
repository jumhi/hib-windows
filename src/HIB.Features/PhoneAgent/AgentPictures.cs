// The assistant: cutting one window out of a picture of the screen.
using SkiaSharp;

namespace HIB.Features.PhoneAgent;

public static class AgentPictures
{
    /// <summary>This part of a picture as a JPEG, or null when nothing of it is in the picture.</summary>
    public static byte[]? Cut(byte[] jpeg, int x, int y, int w, int h)
    {
        using var all = SKBitmap.Decode(jpeg);
        if (all is null) return null;
        var part = SKRectI.Intersect(new SKRectI(x, y, x + w, y + h), new SKRectI(0, 0, all.Width, all.Height));
        if (part.Width < 2 || part.Height < 2) return null;
        using var cut = new SKBitmap(part.Width, part.Height, all.ColorType, all.AlphaType);
        if (!all.ExtractSubset(cut, part)) return null;
        using var image = SKImage.FromBitmap(cut);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data?.ToArray();
    }
}
