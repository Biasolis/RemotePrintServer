namespace RemotePrintServer.Models;

/// <summary>Trabalho já validado, pronto para a fila.</summary>
public sealed record PrintRequest(string FilePath, DocumentKind Kind, string PrinterName, int Copies, string DocumentName = "");

public enum DocumentKind
{
    Pdf,
    Png,
    Jpeg,
    Doc,
    Docx
}
