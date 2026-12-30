using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using RemotePrintServer.Models;

namespace RemotePrintServer.Ipp;

/// <summary>Converte PWG Raster (o que os drivers IPP enviam) em PDF, uma página por vez.</summary>
public static class PwgRaster
{
    private const int HeaderSize = 1796, MaxSide = 20_000, MaxPages = 200;
    private const uint SGray = 18, SRgb = 19;

    public static void ToPdf(Stream raster, Stream pdf)
    {
        // Dois formatos com a mesma compressão: PWG ("RaS2") e Apple Raster/AirPrint ("UNIRAST").
        var sync = new byte[4];
        if (raster.ReadAtLeast(sync, 4, false) != 4) throw Invalid();
        var apple = Encoding.ASCII.GetString(sync) == "UNIR";
        if (apple)
        {
            var rest = new byte[8]; // "AST\0" e a quantidade de páginas
            if (raster.ReadAtLeast(rest, 8, false) != 8 || Encoding.ASCII.GetString(rest, 0, 4) != "AST\0") throw Invalid();
        }
        else if (Encoding.ASCII.GetString(sync) != "RaS2") throw Invalid();

        var offsets = new SortedDictionary<int, long>();
        var pages = new List<int>();
        var next = 3; // 1 = catálogo, 2 = árvore de páginas
        void Write(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
        void Begin(int id)
        {
            offsets[id] = pdf.Position;
            Write($"{id} 0 obj\n");
        }
        void Stream(int id, string dictionary, byte[] data)
        {
            Begin(id);
            Write($"<<{dictionary}/Length {data.Length}>>stream\n");
            pdf.Write(data);
            Write("\nendstream\nendobj\n");
        }

        Write("%PDF-1.5\n");
        var header = new byte[apple ? 32 : HeaderSize];
        while (true)
        {
            var read = raster.ReadAtLeast(header, header.Length, false);
            if (read == 0) break;
            if (read != header.Length || pages.Count >= MaxPages) throw Invalid();

            uint Field(int offset) => BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(offset));
            int dpiX, dpiY, width, height, channels;
            uint bits, space;
            long lineBytes;
            if (apple)
            {
                bits = header[0];
                space = header[1] switch { 0 => SGray, 1 => SRgb, _ => 0u };
                (width, height, dpiX) = ((int)Field(12), (int)Field(16), (int)Field(20));
                dpiY = dpiX;
                channels = space == SRgb ? 3 : 1;
                lineBytes = (long)width * channels;
            }
            else
            {
                (dpiX, dpiY, width, height) = ((int)Field(276), (int)Field(280), (int)Field(372), (int)Field(376));
                (bits, lineBytes, space) = (Field(388), Field(392), Field(400));
                channels = space == SRgb ? 3 : 1;
            }
            if (space is not (SGray or SRgb) || bits != 8 * channels
                || width is <= 0 or > MaxSide || height is <= 0 or > MaxSide
                || dpiX is <= 0 or > 2400 || dpiY is <= 0 or > 2400 || lineBytes != (long)width * channels)
                throw Invalid();

            var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                Decode(raster, zlib, (int)lineBytes, height, channels, apple);

            var (image, content, page) = (next++, next++, next++);
            Stream(image, $"/Type/XObject/Subtype/Image/Width {width}/Height {height}/BitsPerComponent 8" +
                $"/ColorSpace/{(channels == 3 ? "DeviceRGB" : "DeviceGray")}/Filter/FlateDecode", compressed.ToArray());

            var points = string.Create(CultureInfo.InvariantCulture, $"{width * 72.0 / dpiX:0.##} {height * 72.0 / dpiY:0.##}");
            var sizes = points.Split(' ');
            Stream(content, "", Encoding.ASCII.GetBytes($"q {sizes[0]} 0 0 {sizes[1]} 0 0 cm /I Do Q"));
            Begin(page);
            Write($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {points}]/Resources<</XObject<</I {image} 0 R>>>>/Contents {content} 0 R>>\nendobj\n");
            pages.Add(page);
        }
        if (pages.Count == 0) throw Invalid();

        Begin(1);
        Write("<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        Begin(2);
        Write($"<</Type/Pages/Kids[{string.Join(' ', pages.Select(p => $"{p} 0 R"))}]/Count {pages.Count}>>\nendobj\n");

        var xref = pdf.Position;
        Write($"xref\n0 {next}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Values) Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<</Size {next}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
    }

    private static void Decode(Stream input, Stream output, int lineBytes, int height, int pixel, bool whiteFill)
    {
        var line = new byte[lineBytes];
        var y = 0;
        while (y < height)
        {
            var repeat = Next(input) + 1;
            var x = 0;
            while (x < lineBytes)
            {
                var control = Next(input);
                // Apple Raster: 128 completa a linha em branco (reservado no PWG).
                if (control == 128)
                {
                    if (!whiteFill) throw Invalid();
                    line.AsSpan(x).Fill(0xFF);
                    break;
                }
                var count = control < 128 ? control + 1 : 257 - control;
                if (x + count * pixel > lineBytes) throw Invalid();

                if (control < 128)
                {
                    input.ReadExactly(line, x, pixel);
                    for (var i = 1; i < count; i++) line.AsSpan(x, pixel).CopyTo(line.AsSpan(x + i * pixel));
                }
                else input.ReadExactly(line, x, count * pixel);
                x += count * pixel;
            }
            for (var i = 0; i < repeat && y < height; i++, y++) output.Write(line);
        }
    }

    private static int Next(Stream input)
    {
        var value = input.ReadByte();
        return value >= 0 ? value : throw Invalid();
    }

    private static PrintException Invalid() => new("Documento PWG Raster inválido ou não suportado.");
}
