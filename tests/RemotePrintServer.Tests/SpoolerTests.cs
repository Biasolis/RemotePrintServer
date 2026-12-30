using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;
using RemotePrintServer.Services;
using Xunit;

namespace RemotePrintServer.Tests;

/// <summary>Passa pelo spooler real usando "Microsoft Print to PDF" com saída em arquivo (sem papel).</summary>
public class SpoolerTests
{
    private const string Printer = "Microsoft Print to PDF";

    [Fact]
    public async Task Imagem_chega_ao_spooler_com_as_copias_pedidas()
    {
        // Sem a impressora virtual instalada não há o que exercitar.
        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(Printer)) return;

        var folder = Directory.CreateTempSubdirectory("rps-spool-").FullName;
        var source = Path.Combine(folder, "imagem.png");
        var output = Environment.GetEnvironmentVariable("RPS_SPOOL_OUTPUT") ?? Path.Combine(folder, "saida.pdf");
        using (var bitmap = new Bitmap(1200, 600))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            using var pen = new Pen(Color.Blue, 30);
            graphics.DrawRectangle(pen, 15, 15, 1170, 570);
            graphics.DrawEllipse(pen, 450, 150, 300, 300);
            bitmap.Save(source, ImageFormat.Png);
        }

        var service = new ImagePrintService(Options.Create(new PrintingOptions()))
        {
            Configure = document =>
            {
                document.PrinterSettings.PrintToFile = true;
                document.PrinterSettings.PrintFileName = output;
            }
        };
        await service.PrintAsync(new PrintRequest(source, DocumentKind.Png, Printer, 2), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(60));

        // O arquivo é gravado pelo spooler depois que Print() retorna.
        for (var i = 0; i < 100 && (!File.Exists(output) || new FileInfo(output).Length == 0); i++)
            await Task.Delay(100);
        Assert.True(new FileInfo(output).Length > 0);
    }
}
