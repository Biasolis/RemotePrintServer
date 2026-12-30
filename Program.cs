using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using RemotePrintServer.Ipp;
using RemotePrintServer.Middleware;
using RemotePrintServer.Models;
using RemotePrintServer.Services;

// Publicado, o wwwroot fica ao lado do .exe; com "dotnet run", na pasta do projeto.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"))
        ? AppContext.BaseDirectory
        : null
});

// Porta e senha escolhidas no instalador; fica em App_Data, que tem acesso restrito.
foreach (var file in new[] { "local-settings.json", "secret-settings.json" })
    builder.Configuration.AddJsonFile(
        Path.Combine(builder.Environment.ContentRootPath, "App_Data", file), optional: true, reloadOnChange: false);

var server = builder.Configuration.GetSection("Server").Get<ServerOptions>() ?? new ServerOptions();
// Margem para os demais campos do multipart.
var maxRequestBytes = server.MaxUploadBytes + 64 * 1024;

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(server.Port);
    options.Limits.MaxRequestBodySize = maxRequestBytes;
    options.AddServerHeader = false;
});

// Sem efeito fora do Gerenciador de Servicos; como servico, registra avisos no Log de Eventos.
builder.Services.AddWindowsService(o => o.ServiceName = "RemotePrintServer");
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxRequestBytes);
builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection("Server"));
builder.Services.Configure<PrintingOptions>(builder.Configuration.GetSection("Printing"));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection("Security"));
builder.Services.Configure<RateLimitOptions>(builder.Configuration.GetSection("RateLimit"));

builder.Services.AddSingleton<IPrinterCatalog, WindowsPrinterCatalog>();
builder.Services.AddSingleton<PrinterService>();
builder.Services.AddSingleton<ISpoolerQueue, WindowsSpoolerQueue>();
builder.Services.AddSingleton<PdfPrintService>();
builder.Services.AddSingleton<IDocumentPrinter>(sp => sp.GetRequiredService<PdfPrintService>());
builder.Services.AddSingleton<IOfficeConverter, LibreOfficeConverter>();
builder.Services.AddSingleton<IDocumentPrinter, OfficePrintService>();
builder.Services.AddSingleton<IDocumentPrinter, ImagePrintService>();
builder.Services.AddSingleton<TempFileStore>();
builder.Services.AddSingleton<AccessTokenProvider>();
builder.Services.AddSingleton<PrintJobService>();
builder.Services.AddSingleton<IppService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PrintJobService>());
builder.Services.AddHostedService<TempCleanupService>();

builder.Services.AddRateLimiter(_ => { });
builder.Services.AddOptions<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>()
    .Configure<IOptions<RateLimitOptions>>((limiter, limits) =>
    {
        limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            // Os drivers consultam a impressora várias vezes por trabalho: limite próprio.
            if (context.Request.Path.StartsWithSegments("/ipp")
                || context.Request.ContentType?.StartsWith("application/ipp", StringComparison.OrdinalIgnoreCase) == true)
                return RateLimitPartition.GetFixedWindowLimiter($"ipp:{context.Connection.RemoteIpAddress}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

            if (!context.Request.Path.StartsWithSegments("/api"))
                return RateLimitPartition.GetNoLimiter("static");

            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "?";
            var printing = HttpMethods.IsPost(context.Request.Method);
            var permits = printing ? limits.Value.PrintRequestsPerMinute : limits.Value.RequestsPerMinute;
            return RateLimitPartition.GetFixedWindowLimiter($"{ip}:{printing}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, permits),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
        });
        limiter.OnRejected = async (context, ct) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.HttpContext.Response.WriteAsJsonAsync(
                new PrintResult(false, "Muitas requisições. Aguarde um minuto."), ct);
        };
    });

var app = builder.Build();

app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseMiddleware<LocalNetworkMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter(); // antes da autenticação, para também frear tentativas de adivinhar o token
app.UseMiddleware<TokenAuthMiddleware>();

app.MapIpp();

app.MapGet("/api/health", (IOptions<ServerOptions> s, IOptions<PrintingOptions> p, AccessTokenProvider tokens, IOfficeConverter office) =>
    Results.Ok(new
    {
        status = "online",
        authRequired = tokens.Required,
        maxUploadSizeMB = s.Value.MaxUploadSizeMB,
        maxCopies = p.Value.MaxCopies,
        wordSupported = office.IsAvailable
    }));

app.MapGet("/api/printers", (PrinterService printers) =>
{
    var info = printers.GetPrinters();
    return info.Success ? Results.Ok(info) : Results.Json(info, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/api/jobs/{id:guid}", (Guid id, PrintJobService jobs) =>
    jobs.Find(id) is { } job
        ? Results.Ok(job.Snapshot())
        : Results.NotFound(new PrintResult(false, "Trabalho não encontrado.")));

app.MapGet("/api/queue", (string? printer, PrintJobService jobs, PrinterService printers, ISpoolerQueue spooler, ILogger<Program> logger) =>
{
    var recent = jobs.Recent(30);
    var entries = recent.Select(j =>
    {
        var state = j.Snapshot();
        return new QueueEntry(j.Id, j.Request.DocumentName, j.Request.PrinterName, j.Request.Copies,
            state.Status!, state.Message, j.CreatedAt);
    });

    IReadOnlyList<SpoolerJob> windows = [];
    string? error = null;
    if (printers.Resolve(printer) is { } installed)
    {
        try
        {
            // O SumatraPDF registra o nome temporário; troca pelo nome que o usuário conhece.
            var names = recent.ToDictionary(j => Path.GetFileNameWithoutExtension(j.Request.FilePath), j => j.Request.DocumentName);
            windows = spooler.List(installed).Select(s =>
                names.FirstOrDefault(n => s.Document.Contains(n.Key, StringComparison.OrdinalIgnoreCase)) is { Value: { Length: > 0 } name }
                    ? s with { Document = name }
                    : s).ToList();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            logger.LogWarning("Não foi possível ler a fila do Windows (erro {Code})", ex.NativeErrorCode);
            error = "Não foi possível ler a fila do Windows.";
        }
    }
    return Results.Ok(new { jobs = entries, spooler = windows, spoolerError = error });
});

app.MapPost("/api/print", async (
    HttpRequest request,
    PrinterService printers,
    TempFileStore store,
    PrintJobService jobs,
    IOptions<ServerOptions> serverOptions,
    IOptions<PrintingOptions> printing,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    static IResult Fail(string message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new PrintResult(false, message), statusCode: status);

    if (!request.HasFormContentType) return Fail("Envie os dados como multipart/form-data.");

    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0) return Fail("Nenhum arquivo enviado.");
    if (file.Length > serverOptions.Value.MaxUploadBytes)
        return Fail($"O arquivo excede {serverOptions.Value.MaxUploadSizeMB} MB.", StatusCodes.Status413PayloadTooLarge);

    if (await DetectAsync(file, ct) is not { } kind)
        return Fail("Arquivo não suportado. Envie um PDF, PNG, JPEG, DOC ou DOCX válido.");

    if (printers.Resolve(form["printerName"]) is not { } printer)
        return Fail("A impressora selecionada não está instalada.");

    var maxCopies = printing.Value.MaxCopies;
    if (!int.TryParse(form["copies"], out var copies) || copies < 1 || copies > maxCopies)
        return Fail($"A quantidade de cópias deve estar entre 1 e {maxCopies}.");

    logger.LogInformation("Arquivo recebido: {Kind}, {Size} bytes", kind, file.Length);

    string path;
    await using (var content = file.OpenReadStream())
        path = await store.SaveAsync(content, kind, ct);

    // Só para exibição na fila: sem pastas, sem caracteres de controle e com tamanho limitado.
    var name = new string(Path.GetFileName(file.FileName).Where(c => !char.IsControl(c)).Take(120).ToArray());
    var job = jobs.TryEnqueue(new PrintRequest(path, kind, printer, copies, name));
    if (job is null)
    {
        store.Delete(path);
        return Fail("Fila de impressão cheia. Tente novamente em instantes.", StatusCodes.Status503ServiceUnavailable);
    }

    // Espera um pouco pelo resultado; depois disso o navegador acompanha por /api/jobs/{id}.
    try
    {
        var result = await job.Completion.WaitAsync(TimeSpan.FromSeconds(Math.Max(0, printing.Value.ResponseWaitSeconds)), ct);
        return Results.Json(result, statusCode: result.Success ? StatusCodes.Status200OK : StatusCodes.Status502BadGateway);
    }
    catch (TimeoutException)
    {
        return Results.Accepted($"/api/jobs/{job.Id}", job.Snapshot());
    }
});

// O navegador não exibe Word: a pré-visualização é o PDF convertido no servidor.
app.MapPost("/api/preview", async (
    HttpRequest request,
    HttpResponse response,
    TempFileStore store,
    IOfficeConverter office,
    IOptions<ServerOptions> serverOptions,
    IOptions<PrintingOptions> printing,
    CancellationToken ct) =>
{
    static IResult Fail(string message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new PrintResult(false, message), statusCode: status);

    if (!request.HasFormContentType) return Fail("Envie os dados como multipart/form-data.");
    var file = (await request.ReadFormAsync(ct)).Files.GetFile("file");
    if (file is null || file.Length == 0) return Fail("Nenhum arquivo enviado.");
    if (file.Length > serverOptions.Value.MaxUploadBytes)
        return Fail($"O arquivo excede {serverOptions.Value.MaxUploadSizeMB} MB.", StatusCodes.Status413PayloadTooLarge);
    if (await DetectAsync(file, ct) is not (DocumentKind.Doc or DocumentKind.Docx) || !office.IsAvailable)
        return Fail("Pré-visualização indisponível para este arquivo.");

    var kind = file.FileName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) ? DocumentKind.Docx : DocumentKind.Doc;
    string path;
    await using (var content = file.OpenReadStream())
        path = await store.SaveAsync(content, kind, ct);
    var folder = store.CreateWorkFolder();
    try
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, printing.Value.TimeoutSeconds)));
        var pdf = await office.ToPdfAsync(path, folder, limit.Token);
        response.Headers.CacheControl = "no-store";
        return Results.Bytes(await File.ReadAllBytesAsync(pdf, ct), "application/pdf");
    }
    catch (PrintException ex)
    {
        return Fail(ex.Message, StatusCodes.Status422UnprocessableEntity);
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
        return Fail("A conversão demorou demais.", StatusCodes.Status422UnprocessableEntity);
    }
    finally
    {
        store.DeleteWorkFolder(folder);
        store.Delete(path);
    }
});

static async Task<DocumentKind?> DetectAsync(IFormFile file, CancellationToken ct)
{
    var header = new byte[FileValidator.HeaderLength];
    await using var content = file.OpenReadStream();
    var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
    var kind = FileValidator.Detect(file.FileName, header.AsSpan(0, read));
    if (kind != DocumentKind.Docx) return kind;

    content.Position = 0;
    return LibreOfficeConverter.IsWordPackage(content) ? kind : null;
}

app.Lifetime.ApplicationStarted.Register(() =>
{
    var log = app.Logger;
    var port = server.Port;
    log.LogInformation("RemotePrint Server iniciado em http://localhost:{Port}", port);
    foreach (var address in NetworkInterface.GetAllNetworkInterfaces()
                 .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                 .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                 .Select(a => a.Address)
                 .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)))
        log.LogInformation("Na rede local: http://{Address}:{Port}", address, port);

    var tokens = app.Services.GetRequiredService<AccessTokenProvider>();
    if (tokens.TokenFile is not null)
        log.LogInformation("Token de acesso gravado em {File}", tokens.TokenFile);

    var printers = app.Services.GetRequiredService<PrinterService>();
    try { printers.GetPrinters(); }
    catch (Exception ex) { log.LogError(ex, "Não foi possível listar as impressoras. O serviço Spooler está ativo?"); }

    if (app.Services.GetRequiredService<PdfPrintService>().FindExecutable() is null)
        log.LogWarning("SumatraPDF não encontrado: a impressão de PDF e Word vai falhar (imagens funcionam)");
    if (!app.Services.GetRequiredService<IOfficeConverter>().IsAvailable)
        log.LogWarning("LibreOffice não encontrado: arquivos .doc e .docx não serão aceitos");
});

app.Run();

public partial class Program;
