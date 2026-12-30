using System.IO.Compression;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;
using RemotePrintServer.Services;
using Xunit;

namespace RemotePrintServer.Tests;

public class WordTests
{
    private static MemoryStream Zip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream Docx(string text) => Zip(
        ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>"),
        ("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>"),
        ("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>" + text + "</w:t></w:r></w:p></w:body></w:document>"));

    [Fact]
    public void Zip_qualquer_nao_passa_por_documento_do_Word()
    {
        Assert.True(LibreOfficeConverter.IsWordPackage(Docx("ola")));
        Assert.False(LibreOfficeConverter.IsWordPackage(Zip(("outro.txt", "x"))));
        Assert.False(LibreOfficeConverter.IsWordPackage(new MemoryStream([1, 2, 3])));
    }

    [Fact]
    public async Task Converte_docx_em_pdf_com_o_LibreOffice()
    {
        var folder = Directory.CreateTempSubdirectory("rps-word-").FullName;
        var environment = new FakeEnvironment { ContentRootPath = folder };
        var converter = new LibreOfficeConverter(Options.Create(new PrintingOptions()), environment,
            NullLogger<LibreOfficeConverter>.Instance);
        // Sem o LibreOffice instalado não há o que exercitar.
        if (!converter.IsAvailable) return;

        var input = Path.Combine(folder, "teste.docx");
        await File.WriteAllBytesAsync(input, Docx("RemotePrint - teste de Word").ToArray());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var pdf = await converter.ToPdfAsync(input, folder, limit.Token);

        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString((await File.ReadAllBytesAsync(pdf))[..5]));
    }

    private sealed class FakeEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "teste";
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Test";
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
