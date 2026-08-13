using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace AskAnythingAI.Core.Documents;

/// <summary>
/// Pulls plain text out of an uploaded resume or job description so it can be
/// dropped into SessionContext. Supports .pdf, .docx, and .txt.
/// </summary>
public static class DocumentTextExtractor
{
    public static string ExtractText(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => ExtractPdfText(filePath),
            ".docx" => ExtractDocxText(filePath),
            ".txt" => File.ReadAllText(filePath),
            _ => throw new NotSupportedException($"Unsupported file type '{ext}'. Use .pdf, .docx, or .txt.")
        };
    }

    private static string ExtractPdfText(string filePath)
    {
        using var document = PdfDocument.Open(filePath);
        var sb = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            sb.AppendLine(page.Text);
        }
        return sb.ToString();
    }

    private static string ExtractDocxText(string filePath)
    {
        // A .docx is just a zip archive; the visible text lives in word/document.xml
        // inside <w:t> nodes. No extra heavyweight dependency needed for this.
        using var archive = ZipFile.OpenRead(filePath);
        var entry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("word/document.xml not found - is this a valid .docx?");

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var sb = new StringBuilder();
        foreach (var paragraph in doc.Descendants(w + "p"))
        {
            foreach (var text in paragraph.Descendants(w + "t"))
            {
                sb.Append(text.Value);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
