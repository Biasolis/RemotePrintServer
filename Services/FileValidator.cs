using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public static class FileValidator
{
    private static readonly byte[] Pdf = "%PDF-"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];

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
            _ => null
        };
    }

    public static string ExtensionFor(DocumentKind kind) => kind switch
    {
        DocumentKind.Pdf => ".pdf",
        DocumentKind.Png => ".png",
        DocumentKind.Jpeg => ".jpg",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
