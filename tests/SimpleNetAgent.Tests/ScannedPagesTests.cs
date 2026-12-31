using SimpleNetAgent.Agents;
using SimpleNetAgent.Knowledge;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SimpleNetAgent.Tests;

public class ScannedPagesTests
{
    private const string LongText = "This page has a real text layer that is long enough to be used as it is, without any model.";

    [Fact]
    public void Finds_the_pages_that_are_only_pictures()
    {
        var pdf = Pdf((LongText, false), (null, true), ("Scanned by an app", true), (null, false), (LongText, true));
        var (text, pages) = DocumentReader.ReadWithScans("a.pdf", pdf);
        Assert.Equal([LongText, null, null, "", LongText], pages!);
        Assert.Equal($"{LongText}\n\n{LongText}", text);
    }

    [Fact]
    public void Documents_with_text_need_no_model()
    {
        Assert.Equal((LongText, null), DocumentReader.ReadWithScans("a.pdf", Pdf((LongText, false))));
        Assert.Equal(("Hello", null), DocumentReader.ReadWithScans("a.txt", "Hello"u8.ToArray()));
        Assert.Throws<FormatException>(() => DocumentReader.ReadWithScans("empty.pdf", Pdf((null, false))));
    }

    [Fact]
    public void A_picture_is_one_page_to_read()
    {
        var (text, pages) = DocumentReader.ReadWithScans("photo.jpg", Jpeg(30, 20));
        Assert.Equal("", text);
        Assert.Null(Assert.Single(pages!));
        Assert.Throws<FormatException>(() => DocumentReader.ReadWithScans("broken.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 1]));
    }

    [Fact]
    public void Too_many_scanned_pages_are_refused() =>
        Assert.Contains("100", Assert.Throws<FormatException>(() => DocumentReader.ReadWithScans("a.pdf",
            Pdf([.. Enumerable.Repeat(((string?)null, true), DocumentReader.MaxScannedPages + 1)]))).Message);

    [Fact]
    public void Pages_become_pictures_of_a_fixed_size()
    {
        using var page = SKBitmap.Decode(PagePictures.Render(Pdf((null, false), (null, true)), 1));
        Assert.Equal(PagePictures.LongSide, page.Height);
        Assert.InRange(page.Width, 900, 910); // A4
        Assert.True(page.GetPixel(page.Width / 4, page.Height / 2).Red > 200);
    }

    [Fact]
    public void Pictures_shrink_but_never_grow()
    {
        using var large = SKBitmap.Decode(PagePictures.Render(Jpeg(3000, 1500), 0));
        Assert.Equal((PagePictures.LongSide, PagePictures.LongSide / 2), (large.Width, large.Height));
        using var small = SKBitmap.Decode(PagePictures.Render(Jpeg(40, 20), 0));
        Assert.Equal((40, 20), (small.Width, small.Height));
    }

    // The sample is red on the left and blue on the right. The value says where people should see the red.
    [Theory]
    [InlineData(1, "left")]
    [InlineData(2, "right")]
    [InlineData(3, "right")]
    [InlineData(4, "left")]
    [InlineData(5, "top")]
    [InlineData(6, "top")]
    [InlineData(7, "bottom")]
    [InlineData(8, "bottom")]
    public void Photos_are_turned_the_way_the_phone_says(byte orientation, string red)
    {
        var jpeg = Jpeg(80, 40);
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0];
        using var picture = SKBitmap.Decode(PagePictures.Render([.. jpeg[..2], .. exif, .. jpeg[2..]], 0));
        var (w, h) = (picture.Width, picture.Height);
        Assert.Equal(red is "left" or "right" ? (80, 40) : (40, 80), (w, h));
        var (x, y) = red switch { "left" => (10, h / 2), "right" => (w - 10, h / 2), "top" => (w / 2, 10), _ => (w / 2, h - 10) };
        Assert.True(picture.GetPixel(x, y).Red > 200);
        Assert.True(picture.GetPixel(w - 1 - x, h - 1 - y).Blue > 200 || red is "top" or "bottom" && picture.GetPixel(x, h - 1 - y).Blue > 200);
    }

    [Theory]
    [InlineData(" Điều 1\n", false, "Điều 1")]
    [InlineData("```text\nĐiều 1\n```", false, "Điều 1")]
    [InlineData("NO TEXT", false, "")]
    [InlineData("**No text.**", false, "")]
    [InlineData("There is NO TEXT here", false, "There is NO TEXT here")]
    [InlineData("Điều 1", true, "Điều 1\n[The rest of this page could not be read.]")]
    public void Replies_are_tidied(string reply, bool cut, string expected) => Assert.Equal(expected, PageReader.CleanReply(reply, cut));

    [Fact]
    public void Scans_attached_to_a_question_become_pictures()
    {
        var files = Attachments.Read([new("a.pdf", Pdf((LongText, false), (null, true)))]);
        Assert.Equal([("a.pdf", null), ("a.pdf, page 2", "image/jpeg")], files.Select(f => (f.Name, f.MediaType)));
        Assert.Contains("a.pdf: ", Assert.Throws<FormatException>(() =>
            Attachments.Read([new("a.pdf", Pdf([.. Enumerable.Repeat(((string?)null, true), 5)]))])).Message);
    }

    private static byte[] Pdf(params (string? Text, bool Scan)[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var picture = Jpeg(60, 80);
        foreach (var (text, scan) in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (scan) page.AddJpeg(picture, new PdfRectangle(0, 0, page.PageSize.Width, page.PageSize.Height));
            if (text is not null) page.AddText(text, 10, new PdfPoint(50, 700), font);
        }
        return builder.Build();
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Blue);
        using var red = new SKPaint { Color = SKColors.Red };
        canvas.DrawRect(0, 0, width / 2f, height, red);
        canvas.Flush();
        return bitmap.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();
    }
}
