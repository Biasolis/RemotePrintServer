using System.Drawing;
using System.Net;
using RemotePrintServer.Middleware;
using RemotePrintServer.Models;
using RemotePrintServer.Services;
using Xunit;

namespace RemotePrintServer.Tests;

public class UnitTests
{
    [Theory]
    [InlineData("a.pdf", "255044462D312E37", DocumentKind.Pdf)]
    [InlineData("A.PNG", "89504E470D0A1A0A", DocumentKind.Png)]
    [InlineData("foto.jpeg", "FFD8FFE000104A46", DocumentKind.Jpeg)]
    [InlineData("a.docx", "504B030414000600", DocumentKind.Docx)]
    [InlineData("a.doc", "D0CF11E0A1B11AE1", DocumentKind.Doc)]
    public void Detecta_tipos_validos(string name, string hex, DocumentKind expected) =>
        Assert.Equal(expected, FileValidator.Detect(name, Convert.FromHexString(hex)));

    [Theory]
    [InlineData("virus.pdf", "4D5A900003000000")]
    [InlineData("foto.png", "FFD8FFE000104A46")]
    [InlineData("script.exe", "255044462D312E37")]
    [InlineData("vazio.pdf", "")]
    public void Rejeita_assinatura_ou_extensao_erradas(string name, string hex) =>
        Assert.Null(FileValidator.Detect(name, Convert.FromHexString(hex)));

    [Fact]
    public void Imagem_e_centralizada_sem_distorcer()
    {
        var result = ImagePrintService.Fit(new Size(2000, 1000), new RectangleF(0, 0, 800, 1000));
        Assert.Equal(new RectangleF(0, 300, 800, 400), result);
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("::ffff:172.16.3.4", true)]
    [InlineData("::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    public void Restringe_a_rede_local(string address, bool expected)
    {
        var networks = new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1/128" }
            .Select(IPNetwork.Parse);
        Assert.Equal(expected, LocalNetworkMiddleware.IsAllowed(IPAddress.Parse(address), networks));
    }

    [Theory]
    [InlineData(0, "Na fila")]
    [InlineData(0x10, "Imprimindo")]
    [InlineData(0x10 | 0x40, "Sem papel")]
    public void Traduz_o_estado_da_fila_do_Windows(int status, string expected) =>
        Assert.Equal(expected, WindowsSpoolerQueue.Describe(status));

    [Fact]
    public void Le_a_fila_real_de_uma_impressora_instalada()
    {
        var printer = System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().FirstOrDefault();
        if (printer is null) return;
        Assert.NotNull(new WindowsSpoolerQueue().List(printer));
    }

    [Fact]
    public void Argumentos_do_Sumatra_ficam_separados()
    {
        var request = new PrintRequest(@"C:\pasta com espaço\a.pdf", DocumentKind.Pdf, "EPSON \"L3210\" & calc", 3);
        var info = PdfPrintService.BuildStartInfo("SumatraPDF.exe", request);

        Assert.False(info.UseShellExecute);
        Assert.Equal(
            ["-print-to", request.PrinterName, "-print-settings", "3x,fit", "-silent", request.FilePath],
            info.ArgumentList);
    }
}
