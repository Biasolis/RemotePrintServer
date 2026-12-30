using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RemotePrintServer.Models;
using RemotePrintServer.Services;
using Xunit;

namespace RemotePrintServer.Tests;

internal sealed class FakeCatalog : IPrinterCatalog
{
    public IReadOnlyList<string> Printers { get; set; } = ["Impressora de Teste", "Outra"];
    public IReadOnlyList<string> GetInstalled() => Printers;
    public string? GetDefault() => Printers.FirstOrDefault();
}

internal sealed class FakePrinter : IDocumentPrinter
{
    public List<PrintRequest> Printed { get; } = [];
    public Exception? Failure { get; set; }
    public TimeSpan Delay { get; set; }

    public bool CanPrint(DocumentKind kind) => true;

    public async Task PrintAsync(PrintRequest request, CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        if (Failure is not null) throw Failure;
        Printed.Add(request);
    }
}

/// <summary>TestServer não tem IP de origem; este filtro simula um.</summary>
internal sealed class RemoteAddressFilter(IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            context.Connection.RemoteIpAddress = address;
            return following(context);
        });
        next(app);
    };
}

public sealed class ApiTests : IDisposable
{
    private const string Token = "token-somente-para-testes";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "rps-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeCatalog _catalog = new();
    private readonly FakePrinter _printer = new();
    private readonly List<IDisposable> _factories = [];

    private HttpClient Client(string? token = Token, string ip = "192.168.1.50", params (string Key, string Value)[] settings)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Security:AccessToken", Token);
            builder.UseSetting("Storage:TempFolder", _temp);
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IPrinterCatalog>(_catalog);
                services.RemoveAll<IDocumentPrinter>();
                services.AddSingleton<IDocumentPrinter>(_printer);
                services.AddSingleton<IDocumentPrinter>(sp => ActivatorUtilities.CreateInstance<PdfPrintService>(sp));
                services.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse(ip)));
            });
        });
        _factories.Add(factory);
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add("X-Access-Token", token);
        return client;
    }

    private static MultipartFormDataContent Form(string name = "doc.pdf", byte[]? bytes = null,
        string printer = "Impressora de Teste", string copies = "2")
    {
        var file = new ByteArrayContent(bytes ?? "%PDF-1.7 teste"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { file, "file", name },
            { new StringContent(printer), "printerName" },
            { new StringContent(copies), "copies" }
        };
    }

    private static Task<PrintResult?> Read(HttpResponseMessage response) =>
        response.Content.ReadFromJsonAsync<PrintResult>();

    [Fact]
    public async Task Lista_impressoras_e_identifica_a_padrao()
    {
        var info = await Client().GetFromJsonAsync<PrinterInfo>("/api/printers");
        Assert.True(info!.Success);
        Assert.Equal("Impressora de Teste", info.DefaultPrinter);
        Assert.Equal(2, info.Printers.Count);
    }

    [Fact]
    public async Task Sem_impressoras_retorna_erro()
    {
        _catalog.Printers = [];
        var response = await Client().GetAsync("/api/printers");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("errado")]
    public async Task Exige_token(string? token)
    {
        var response = await Client(token).PostAsync("/api/print", Form());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_printer.Printed);
    }

    [Fact]
    public async Task Bloqueia_endereco_publico()
    {
        var response = await Client(ip: "8.8.8.8").GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Bloqueia_requisicao_de_outro_site()
    {
        var client = Client();
        client.DefaultRequestHeaders.Add("Origin", "http://site-malicioso.example");
        var response = await client.PostAsync("/api/print", Form());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Envia_respeitando_copias_e_apaga_o_temporario()
    {
        var response = await Client().PostAsync("/api/print", Form(name: @"..\..\fora.pdf"));
        var result = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JobStates.Submitted, result!.Status);
        var job = Assert.Single(_printer.Printed);
        Assert.Equal(2, job.Copies);
        Assert.Equal(_temp, Path.GetDirectoryName(job.FilePath));
        Assert.Empty(Directory.GetFiles(_temp));
    }

    [Theory]
    [InlineData("doc.pdf", "Impressora de Teste", "0")]
    [InlineData("doc.pdf", "Impressora de Teste", "11")]
    [InlineData("doc.pdf", "Impressora de Teste", "abc")]
    [InlineData("doc.pdf", "Inexistente", "1")]
    [InlineData("doc.txt", "Impressora de Teste", "1")]
    public async Task Recusa_dados_invalidos(string name, string printer, string copies)
    {
        var response = await Client().PostAsync("/api/print", Form(name, printer: printer, copies: copies));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_printer.Printed);
    }

    [Fact]
    public async Task Recusa_arquivo_grande()
    {
        var bytes = new byte[2 * 1024 * 1024];
        "%PDF-"u8.CopyTo(bytes);
        var client = Client(settings: ("Server:MaxUploadSizeMB", "1"));
        var response = await client.PostAsync("/api/print", Form(bytes: bytes));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Falha_de_impressao_e_informada_e_limpa_o_temporario()
    {
        _printer.Failure = new PrintException("Impressora desligada.");
        var response = await Client().PostAsync("/api/print", Form());
        var result = await Read(response);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("Impressora desligada.", result!.Message);
        Assert.Empty(Directory.GetFiles(_temp));
    }

    [Fact]
    public async Task Trabalho_demorado_e_acompanhado_pela_fila()
    {
        _printer.Delay = TimeSpan.FromSeconds(1);
        var client = Client(settings: ("Printing:ResponseWaitSeconds", "0"));

        var response = await client.PostAsync("/api/print", Form());
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await Read(response);

        for (var i = 0; i < 50 && result!.Status != JobStates.Submitted; i++)
        {
            await Task.Delay(100);
            result = await client.GetFromJsonAsync<PrintResult>($"/api/jobs/{result.JobId}");
        }
        Assert.Equal(JobStates.Submitted, result!.Status);
    }

    [Fact]
    public async Task Timeout_marca_o_trabalho_como_falho()
    {
        _printer.Delay = TimeSpan.FromSeconds(30);
        var client = Client(settings: ("Printing:TimeoutSeconds", "1"));
        var result = await Read(await client.PostAsync("/api/print", Form()));

        Assert.Equal(JobStates.Failed, result!.Status);
        Assert.Contains("Tempo limite", result.Message);
    }

    [Fact]
    public async Task Limita_requisicoes_por_ip()
    {
        var client = Client("errado", settings: ("RateLimit:RequestsPerMinute", "3"));
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++) codes.Add((await client.GetAsync("/api/printers")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
    }

    [Fact]
    public async Task Fila_mostra_o_nome_original_sem_pastas()
    {
        var client = Client();
        await client.PostAsync("/api/print", Form(name: @"C:\segredo\relatorio.pdf"));
        var json = await client.GetStringAsync("/api/queue?printer=Inexistente");

        Assert.Contains("\"name\":\"relatorio.pdf\"", json);
        Assert.Contains("\"status\":\"submitted\"", json);
        Assert.DoesNotContain("segredo", json);
    }

    [Fact]
    public async Task Fila_exige_token() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(null).GetAsync("/api/queue")).StatusCode);

    [Fact]
    public async Task Pasta_de_dados_nao_e_exposta()
    {
        var response = await Client().GetAsync("/App_Data/access-token.txt");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public void Dispose()
    {
        foreach (var factory in _factories) factory.Dispose();
        if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true);
    }
}
