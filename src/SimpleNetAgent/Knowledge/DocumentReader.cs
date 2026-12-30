using System.IO.Compression;
using System.Text;
using System.Xml;
using SimpleNetAgent.Agents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace SimpleNetAgent.Knowledge;

/// <summary>Turns an uploaded file into text. Throws <see cref="FormatException"/>, with a message for people, when it cannot.</summary>
public static class DocumentReader
{
    public const int MaxCharacters = 1_000_000;

    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static string Read(string name, byte[] content)
    {
        var text = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => ReadPdf(content),
            ".docx" => ReadWord(content),
            ".html" or ".htm" => WebTools.PageToText(ReadText(content)),
            _ => ReadText(content),
        };
        return Clean(text, "No text was found in this file. Scanned pages are pictures and cannot be read.");
    }

    /// <summary>Checks text from any source before it is stored.</summary>
    public static string Clean(string text, string emptyMessage)
    {
        text = text.Replace("\0", "").Trim(); // PostgreSQL cannot store the null character.
        if (text.Length == 0) throw new FormatException(emptyMessage);
        return text.Length <= MaxCharacters ? text : throw TooLong();
    }

    private static string ReadText(byte[] content)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, throwOnInvalidBytes: true));
            var text = reader.ReadToEnd();
            if (!text.Contains('\0')) return text;
        }
        catch (DecoderFallbackException)
        {
            // Handled below, like any other binary file.
        }
        throw new FormatException("This type of file is not supported. Use PDF, Word (.docx) or text saved as UTF-8.");
    }

    private static string ReadPdf(byte[] content)
    {
        try
        {
            using var pdf = PdfDocument.Open(content);
            var text = new StringBuilder();
            foreach (var page in pdf.GetPages())
            {
                text.Append(ContentOrderTextExtractor.GetText(page)).Append("\n\n");
                if (text.Length > MaxCharacters) throw TooLong();
            }
            return text.ToString();
        }
        catch (Exception ex) when (ex is not FormatException)
        {
            throw new FormatException("This PDF could not be read. It may be damaged or protected by a password.", ex);
        }
    }

    /// <summary>A .docx file is a zip archive; its text sits in the w:t elements of word/document.xml.</summary>
    private static string ReadWord(byte[] content)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("word/document.xml is missing.");
            // The limit also stops small archives that unpack to something enormous.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 100_000_000 };
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, settings);
            var text = new StringBuilder();
            var insideText = false;
            while (xml.Read())
            {
                if (xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                {
                    if (insideText) text.Append(xml.Value);
                    if (text.Length > MaxCharacters) throw TooLong();
                    continue;
                }
                if (xml.NamespaceURI != WordNamespace) continue;
                if (xml.LocalName == "t") insideText = xml.NodeType == XmlNodeType.Element && !xml.IsEmptyElement;
                else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "tab") text.Append('\t');
                else if (xml.NodeType == XmlNodeType.Element && xml.LocalName is "br" or "cr") text.Append('\n');
                else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "p") text.Append('\n');
            }
            return text.ToString();
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            throw new FormatException("This Word file could not be read. It may be damaged or protected by a password.", ex);
        }
    }

    private static FormatException TooLong() => new($"A document can have at most {MaxCharacters:N0} characters.");
}
