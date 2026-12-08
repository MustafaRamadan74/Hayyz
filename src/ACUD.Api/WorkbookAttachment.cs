using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace ACUD.Api;

internal static class WorkbookAttachment
{
    public const string MediaType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string MainType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Workbook = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static bool IsValid(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            SheetFileReader.RequireBoundedWorkbook(archive);
            var manifest = ReadPart(archive, "[Content_Types].xml");
            var book = ReadPart(archive, "xl/workbook.xml");
            return manifest?.Root?.Name == Types + "Types"
                && manifest.Root.Elements(Types + "Override").Any(part =>
                    (string?)part.Attribute("PartName") == "/xl/workbook.xml"
                    && (string?)part.Attribute("ContentType") == MainType)
                && book?.Root?.Name == Workbook + "workbook"
                && book.Root.Element(Workbook + "sheets")?.Elements(Workbook + "sheet").Any() == true
                && archive.Entries.Any(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)
                    && entry.FullName.EndsWith(".xml", StringComparison.Ordinal));
        }
        catch (Exception error) when (error is InvalidDataException or XmlException or IOException)
        {
            return false;
        }
    }

    private static XDocument? ReadPart(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        if (entry is null || entry.Length > 1024 * 1024) return null;
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        return XDocument.Load(reader);
    }
}
