using System.Drawing.Printing;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public interface IPrinterCatalog
{
    IReadOnlyList<string> GetInstalled();
    string? GetDefault();
}

public sealed class WindowsPrinterCatalog : IPrinterCatalog
{
    public IReadOnlyList<string> GetInstalled() =>
        PrinterSettings.InstalledPrinters.Cast<string>().ToList();

    public string? GetDefault()
    {
        var settings = new PrinterSettings();
        return settings.IsDefaultPrinter && settings.IsValid ? settings.PrinterName : null;
    }
}

public sealed class PrinterService(
    IPrinterCatalog catalog,
    IOptions<PrintingOptions> options,
    ILogger<PrinterService> logger)
{
    public PrinterInfo GetPrinters()
    {
        var printers = catalog.GetInstalled();
        if (printers.Count == 0)
        {
            logger.LogWarning("Nenhuma impressora instalada");
            return new PrinterInfo(false, null, null, printers, "Nenhuma impressora instalada no servidor.");
        }

        var windowsDefault = catalog.GetDefault();
        var selected = Match(printers, options.Value.DefaultPrinter) ?? windowsDefault ?? printers[0];
        logger.LogInformation("Impressoras detectadas: {Count} (padrão do Windows: {Default})",
            printers.Count, windowsDefault ?? "nenhuma");
        return new PrinterInfo(true, windowsDefault, selected, printers);
    }

    // Abrem janelas no computador servidor: não servem como destino automático.
    private static readonly string[] Interactive = ["Print to PDF", "OneNote", "Fax", "XPS"];

    /// <summary>Destino de quem não escolhe impressora: a configurada, a padrão do Windows ou a primeira física.</summary>
    public string? DefaultTarget()
    {
        var installed = catalog.GetInstalled();
        bool Physical(string name) => !Interactive.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        var windows = catalog.GetDefault();
        return Match(installed, options.Value.DefaultPrinter)
            ?? (windows is not null && Physical(windows) ? windows : installed.FirstOrDefault(Physical));
    }

    /// <summary>Retorna o nome exatamente como o Windows o registra, ou null.</summary>
    public string? Resolve(string? name) => Match(catalog.GetInstalled(), name);

    private static string? Match(IReadOnlyList<string> printers, string? name) =>
        printers.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
}
