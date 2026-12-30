using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RemotePrintServer.Ipp;
using RemotePrintServer.Models;
using RemotePrintServer.Services;
using Xunit;

namespace RemotePrintServer.Tests;

public sealed class IppTests : IDisposable
{
    private const string Token = "token-somente-para-testes";
    private static readonly string Key =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("ipp:" + Token)))[..20].ToLowerInvariant();

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "rps-ipp-" + Guid.NewGuid().ToString("N"));
    private readonly FakePrinter _printer = new();
    private readonly WebApplicationFactory<Program> _factory;

    public IppTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:AccessToken", Token);
            builder.UseSetting("Storage:TempFolder", _temp);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IPrinterCatalog>(new FakeCatalog());
                services.RemoveAll<IDocumentPrinter>();
                services.AddSingleton<IDocumentPrinter>(_printer);
                services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse("192.168.1.9")));
            });
        });
    }

    private async Task<(HttpStatusCode Http, IppMessage? Ipp)> Send(short operation, byte[]? document = null,
        Action<IppGroup>? extra = null, string? key = null)
    {
        var request = new IppMessage { Code = operation, RequestId = 7 };
        var group = request.Group(Tag.Operation)
            .Add(Tag.Charset, "attributes-charset", "utf-8")
            .Add(Tag.Language, "attributes-natural-language", "en");
        extra?.Invoke(group);

        var content = new ByteArrayContent([.. request.Encode(), .. document ?? []]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        var response = await _factory.CreateClient().PostAsync($"/ipp/{key ?? Key}/Impressora%20de%20Teste", content);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, null);
        return (response.StatusCode, await IppMessage.ReadAsync(await response.Content.ReadAsStreamAsync(), default));
    }

    [Fact]
    public async Task Descreve_a_impressora_para_os_drivers()
    {
        var (_, reply) = await Send(0x000B);
        Assert.Equal(0, reply!.Code);
        Assert.Equal(7, reply.RequestId);
        var names = reply.Groups.SelectMany(g => g.Attributes).Select(a => a.Name).ToList();
        Assert.Contains("document-format-supported", names);
        Assert.Contains("media-col-database", names);
    }

    [Fact]
    public async Task Chave_errada_nao_revela_nada()
    {
        var (status, _) = await Send(0x000B, key: "00000000000000000000");
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task Imprime_pdf_com_copias_e_informa_conclusao()
    {
        var (_, reply) = await Send(0x0002, "%PDF-1.7 teste"u8.ToArray(),
            g => g.Add(Tag.Name, "job-name", "contrato").Add(Tag.Integer, "copies", 3));
        var id = reply!.GetInt("job-id")!.Value;

        var state = 0;
        for (var i = 0; i < 50 && state != 9; i++)
        {
            await Task.Delay(50);
            state = (await Send(0x0009, extra: g => g.Add(Tag.Integer, "job-id", id))).Ipp!.GetInt("job-state")!.Value;
        }
        Assert.Equal(9, state);
        var printed = Assert.Single(_printer.Printed);
        Assert.Equal((3, "contrato", DocumentKind.Pdf), (printed.Copies, printed.DocumentName, printed.Kind));
    }

    [Fact]
    public async Task Create_job_seguido_de_send_document_com_raster()
    {
        var (_, created) = await Send(0x0005);
        var id = created!.GetInt("job-id")!.Value;
        var (_, sent) = await Send(0x0006, Raster(), g => g.Add(Tag.Integer, "job-id", id));

        Assert.Equal(0, sent!.Code);
        for (var i = 0; i < 50 && _printer.Printed.Count == 0; i++) await Task.Delay(50);
        Assert.Equal(DocumentKind.Pdf, Assert.Single(_printer.Printed).Kind);
    }

    [Fact]
    public async Task Recusa_formato_desconhecido()
    {
        var (_, reply) = await Send(0x0002, "texto qualquer"u8.ToArray());
        Assert.Equal(0x040A, reply!.Code);
        Assert.Empty(_printer.Printed);
    }

    /// <summary>Página 4x3 em tons de cinza: três linhas iguais de um único pixel repetido.</summary>
    private static byte[] Raster()
    {
        var header = new byte[1796];
        void Field(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(offset), value);
        Field(276, 300);
        Field(280, 300);
        Field(372, 4);
        Field(376, 3);
        Field(384, 8);
        Field(388, 8);
        Field(392, 4);
        Field(400, 18);
        return [.. "RaS2"u8.ToArray(), .. header, 2, 3, 0x80];
    }

    [Fact]
    public void Raster_vira_pdf_de_uma_pagina()
    {
        var output = new MemoryStream();
        PwgRaster.ToPdf(new MemoryStream(Raster()), output);
        var text = Encoding.Latin1.GetString(output.ToArray());
        Assert.StartsWith("%PDF-", text);
        Assert.Contains("/Count 1", text);
        Assert.Contains("/Width 4/Height 3", text);
    }

    [Fact]
    public void Raster_truncado_e_recusado() =>
        Assert.Throws<PrintException>(() => PwgRaster.ToPdf(new MemoryStream(Raster()[..^2]), new MemoryStream()));

    [Fact]
    public async Task Apple_raster_vira_pdf_e_preenche_a_linha_em_branco()
    {
        var page = new byte[32];
        page[0] = 24;
        page[1] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(page.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32BigEndian(page.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt32BigEndian(page.AsSpan(20), 300);
        byte[] document = [.. "UNIRAST\0"u8.ToArray(), 0, 0, 0, 1, .. page, 1, 0x80];

        var output = new MemoryStream();
        PwgRaster.ToPdf(new MemoryStream(document), output);
        Assert.Contains("/Width 4/Height 2", Encoding.Latin1.GetString(output.ToArray()));

        var (_, reply) = await Send(0x0002, document);
        Assert.Equal(0, reply!.Code);
    }

    [Theory]
    [InlineData(false, "/ipp/print", HttpStatusCode.NotFound)]
    [InlineData(true, "/ipp/print", HttpStatusCode.OK)]
    [InlineData(true, "/", HttpStatusCode.OK)]
    [InlineData(true, "/ipp/print/Outra", HttpStatusCode.OK)]
    public async Task Ipp_sem_chave_so_quando_habilitado(bool open, string path, HttpStatusCode expected)
    {
        var factory = _factory.WithWebHostBuilder(b => b.UseSetting("Printing:OpenIpp", open.ToString()));
        var request = new IppMessage { Code = 0x000B, RequestId = 1 };
        request.Group(Tag.Operation).Add(Tag.Charset, "attributes-charset", "utf-8");
        var content = new ByteArrayContent(request.Encode());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");

        var response = await factory.CreateClient().PostAsync(path, content);
        Assert.Equal(expected, response.StatusCode);
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true);
    }
}
