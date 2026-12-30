using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public sealed class ImagePrintService(IOptions<PrintingOptions> options) : IDocumentPrinter
{
    private const int ExifOrientation = 0x0112;

    public bool CanPrint(DocumentKind kind) => kind is DocumentKind.Png or DocumentKind.Jpeg;

    /// <summary>Ajuste extra do documento; os testes usam para imprimir em arquivo.</summary>
    public Action<PrintDocument>? Configure { get; init; }

    public async Task PrintAsync(PrintRequest request, CancellationToken ct)
    {
        // Carrega tudo em memória: o arquivo temporário fica livre mesmo se o driver travar.
        var bytes = await File.ReadAllBytesAsync(request.FilePath, ct);

        // PrintDocument.Print é síncrono e não aceita cancelamento; WaitAsync libera a fila no timeout.
        await Task.Run(() => Print(bytes, request), CancellationToken.None).WaitAsync(ct);
    }

    private void Print(byte[] bytes, PrintRequest request)
    {
        using var stream = new MemoryStream(bytes);
        using var image = LoadImage(stream);
        ApplyOrientation(image);

        using var document = new PrintDocument
        {
            DocumentName = request.DocumentName.Length > 0 ? request.DocumentName : "RemotePrint",
            PrintController = new StandardPrintController() // sem janela de progresso
        };
        document.PrinterSettings.PrinterName = request.PrinterName;
        if (!document.PrinterSettings.IsValid)
            throw new PrintException("A impressora selecionada não está disponível.");

        Configure?.Invoke(document);
        document.DefaultPageSettings.Landscape = image.Width > image.Height;
        // Cópias são geradas como páginas: nem todo driver respeita PrinterSettings.Copies.
        var remaining = request.Copies;

        document.PrintPage += (_, e) =>
        {
            var graphics = e.Graphics ?? throw new PrintException("O driver não forneceu uma superfície de impressão.");
            var area = e.PageSettings.PrintableArea;
            var printable = e.PageSettings.Landscape
                ? new SizeF(area.Height, area.Width)
                : new SizeF(area.Width, area.Height);
            // A origem do Graphics já é o canto da área imprimível (OriginAtMargins = false).
            graphics.DrawImage(image, Fit(image.Size, new RectangleF(PointF.Empty, printable)));
            e.HasMorePages = --remaining > 0;
        };

        try
        {
            document.Print();
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception
                                      or System.Runtime.InteropServices.ExternalException)
        {
            throw new PrintException("O Windows recusou o trabalho de impressão. Verifique a impressora e o driver.", ex);
        }
    }

    private Image LoadImage(Stream stream)
    {
        try
        {
            // Lê só o cabeçalho primeiro, para barrar imagens que explodiriam a memória.
            using (var probe = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false))
            {
                if ((long)probe.Width * probe.Height > options.Value.MaxImageMegapixels * 1_000_000L)
                    throw new PrintException("A imagem tem resolução grande demais.");
            }
            stream.Position = 0;
            return Image.FromStream(stream);
        }
        catch (ArgumentException ex)
        {
            throw new PrintException("A imagem está corrompida ou não é suportada.", ex);
        }
    }

    /// <summary>Fotos de celular costumam vir deitadas, com a rotação indicada no EXIF.</summary>
    public static void ApplyOrientation(Image image)
    {
        if (!image.PropertyIdList.Contains(ExifOrientation)) return;

        var value = image.GetPropertyItem(ExifOrientation)?.Value;
        if (value is null || value.Length < 2) return;

        var flip = BitConverter.ToUInt16(value, 0) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        image.RotateFlip(flip);
        image.RemovePropertyItem(ExifOrientation);
    }

    /// <summary>Maior retângulo com a mesma proporção da imagem, centralizado na área.</summary>
    public static RectangleF Fit(Size image, RectangleF area)
    {
        var scale = Math.Min(area.Width / image.Width, area.Height / image.Height);
        var width = image.Width * scale;
        var height = image.Height * scale;
        return new RectangleF(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }
}
