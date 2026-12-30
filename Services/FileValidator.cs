using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public static class FileValidator
{
    private static readonly byte[] Pdf = "%PDF-"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];

    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] Ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public const int HeaderLength = 8;

    /// <summary>Só aceita o arquivo quando a extensão e a assinatura binária concordam.</summary>
    public static DocumentKind? Detect(string? fileName, ReadOnlySpan<byte> header)
    {
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        return extension switch
        {
            ".pdf" when header.StartsWith(Pdf) => DocumentKind.Pdf,
            ".png" when header.StartsWith(Png) => DocumentKind.Png,
            ".jpg" or ".jpeg" when header.StartsWith(Jpeg) => DocumentKind.Jpeg,
            // .docx ainda passa por LibreOfficeConverter.IsWordPackage (qualquer ZIP tem esta assinatura).
            ".docx" when header.StartsWith(Zip) => DocumentKind.Docx,
            ".doc" when header.StartsWith(Ole) => DocumentKind.Doc,
            _ => null
        };
    }

    public static string ExtensionFor(DocumentKind kind) => kind switch
    {
        DocumentKind.Pdf => ".pdf",
        DocumentKind.Png => ".png",
        DocumentKind.Jpeg => ".jpg",
        DocumentKind.Doc => ".doc",
        DocumentKind.Docx => ".docx",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
