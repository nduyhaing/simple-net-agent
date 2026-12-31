using PDFtoImage;
using SimpleNetAgent.Agents;
using SkiaSharp;

namespace SimpleNetAgent.Knowledge;

/// <summary>Turns a page of a PDF, or a picture somebody added, into a JPEG picture of a size that models read well.</summary>
public static class PagePictures
{
    /// <summary>Larger pictures take a model much longer without being read better.</summary>
    internal const int LongSide = 1280;
    private const long MaxPixels = 60_000_000; // Unpacked, a pixel takes 4 bytes, however small the file is.

    /// <param name="page">Counted from 0. A picture has only page 0.</param>
    public static byte[] Render(byte[] file, int page)
    {
        using var picture = Attachments.PictureType(file) is null ? DrawPage(file, page) : ReadPicture(file);
        return picture.Encode(SKEncodedImageFormat.Jpeg, 85).ToArray();
    }

    /// <summary>Throws <see cref="FormatException"/>, with a message for people, when a picture cannot be used.</summary>
    public static void Check(byte[] file) => Open(file).Dispose();

#pragma warning disable CA1416 // The app runs on Linux and Windows, which PDFtoImage both supports.
    private static SKBitmap DrawPage(byte[] pdf, int page)
    {
        var size = Conversion.GetPageSize(pdf, page: page);
        var options = size.Height >= size.Width
            ? new RenderOptions(Height: LongSide, WithAspectRatio: true)
            : new RenderOptions(Width: LongSide, WithAspectRatio: true);
        return Conversion.ToImage(pdf, page: page, options: options);
    }
#pragma warning restore CA1416

    private static SKCodec Open(byte[] file)
    {
        var codec = SKCodec.Create(new SKMemoryStream(file)) ?? throw new FormatException("This picture could not be read. It may be damaged.");
        if ((long)codec.Info.Width * codec.Info.Height <= MaxPixels) return codec;
        codec.Dispose();
        throw new FormatException($"A picture can have at most {MaxPixels / 1_000_000} megapixels.");
    }

    private static SKBitmap ReadPicture(byte[] file)
    {
        using var codec = Open(file);
        using var full = SKBitmap.Decode(codec) ?? throw new FormatException("This picture could not be read. It may be damaged.");
        var scale = Math.Min(1f, (float)LongSide / Math.Max(full.Width, full.Height));
        var (width, height) = (Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));

        // Phones store photos as the sensor saw them and note how to turn them.
        var (turn, mirror) = codec.EncodedOrigin switch
        {
            SKEncodedOrigin.TopRight => (0, true),
            SKEncodedOrigin.BottomRight => (180, false),
            SKEncodedOrigin.BottomLeft => (180, true),
            SKEncodedOrigin.LeftTop => (270, true),
            SKEncodedOrigin.RightTop => (90, false),
            SKEncodedOrigin.RightBottom => (90, true),
            SKEncodedOrigin.LeftBottom => (270, false),
            _ => (0, false),
        };
        var result = turn % 180 == 0 ? new SKBitmap(width, height) : new SKBitmap(height, width);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.White); // Behind transparent pictures.
        canvas.Translate(result.Width / 2f, result.Height / 2f);
        canvas.RotateDegrees(turn);
        if (mirror) canvas.Scale(-1, 1);
        using var image = SKImage.FromBitmap(full);
        canvas.DrawImage(image, SKRect.Create(-width / 2f, -height / 2f, width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return result;
    }
}
