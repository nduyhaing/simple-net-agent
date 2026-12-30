using System.IO.Compression;
using System.Text;
using SimpleNetAgent.Knowledge;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SimpleNetAgent.Tests;

public class DocumentReaderTests
{
    [Fact]
    public void Reads_pdf_text()
    {
        var pdf = Pdf("Holiday policy: 21 days per year");
        Assert.Equal("Holiday policy: 21 days per year", DocumentReader.Read("a.PDF", pdf));
    }

    [Fact]
    public void Reads_word_paragraphs()
    {
        var word = Word("""<w:p><w:r><w:t xml:space="preserve">Nghỉ </w:t></w:r><w:r><w:t>phép</w:t></w:r></w:p><w:p><w:r><w:t>21</w:t><w:tab/><w:t>ngày</w:t></w:r></w:p>""");
        Assert.Equal("Nghỉ phép\n21\tngày", DocumentReader.Read("a.docx", word));
    }

    [Fact]
    public void Reads_text_with_and_without_a_byte_order_mark()
    {
        Assert.Equal("xin chào", DocumentReader.Read("a.txt", Encoding.UTF8.GetBytes("xin chào")));
        Assert.Equal("xin chào", DocumentReader.Read("a.txt", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("xin chào")]));
        Assert.Equal("xin chào", DocumentReader.Read("a.txt", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("xin chào")]));
    }

    [Fact]
    public void Html_loses_its_tags() =>
        Assert.Equal("One\nTwo", DocumentReader.Read("a.html", "<p>One</p><p>Two</p>"u8.ToArray()));

    public static TheoryData<string, byte[]> Unreadable => new()
    {
        { "photo.png", [0x89, 0x50, 0x4E, 0x47, 0, 0xFF] },
        { "broken.pdf", "not a pdf"u8.ToArray() },
        { "broken.docx", "not a zip"u8.ToArray() },
        { "entity.docx", Word("&x;", "<!DOCTYPE x [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>") },
        { "empty.txt", "  \n"u8.ToArray() },
        { "scan.pdf", Pdf(null) },
        { "long.txt", new byte[DocumentReader.MaxCharacters + 1].Select(_ => (byte)'a').ToArray() },
    };

    [Theory]
    [MemberData(nameof(Unreadable), DisableDiscoveryEnumeration = true)]
    public void Explains_why_a_file_cannot_be_read(string name, byte[] content) =>
        Assert.NotEmpty(Assert.Throws<FormatException>(() => DocumentReader.Read(name, content)).Message);

    private static byte[] Pdf(string? text)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        if (text is not null) page.AddText(text, 12, new PdfPoint(50, 700), font);
        return builder.Build();
    }

    private static byte[] Word(string body, string doctype = "")
    {
        using var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
            writer.Write($"""<?xml version="1.0"?>{doctype}<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>""");
        return file.ToArray();
    }
}
