namespace RemotePrintServer.Models;

public sealed record PrinterInfo(
    bool Success,
    string? DefaultPrinter,
    string? SelectedPrinter,
    IReadOnlyList<string> Printers,
    string? Message = null);
