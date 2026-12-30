using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;
using RemotePrintServer.Services;

namespace RemotePrintServer.Ipp;

public static class IppEndpoints
{
    // Raster é bem maior que o PDF de origem.
    private const long MaxDocumentBytes = 300L * 1024 * 1024;

    public static void MapIpp(this WebApplication app)
    {
        // Os drivers do sistema não enviam a senha: o endereço leva uma chave derivada dela.
        app.MapPost("/ipp/{key}/{printer}", (string key, string printer, HttpContext context,
            IppService ipp, PrinterService printers, AccessTokenProvider tokens, CancellationToken ct) =>
            tokens.IsIppKey(key)
                ? ServeAsync(context, ipp, printers.Resolve(printer), $"/ipp/{key}/", true, ct)
                : Task.FromResult(Results.NotFound()));

        // Sem chave (opcional): é o que a tela "Adicionar impressora > IP" do macOS consegue usar.
        foreach (var path in new[] { "/", "/ipp", "/ipp/print" })
            app.MapPost(path, (HttpContext context, IppService ipp, PrinterService printers,
                IOptions<PrintingOptions> options, CancellationToken ct) =>
                options.Value.OpenIpp
                    ? ServeAsync(context, ipp, printers.DefaultTarget(), path, false, ct)
                    : Task.FromResult(Results.NotFound()));

        app.MapPost("/ipp/print/{printer}", (string printer, HttpContext context, IppService ipp,
            PrinterService printers, IOptions<PrintingOptions> options, CancellationToken ct) =>
            options.Value.OpenIpp
                ? ServeAsync(context, ipp, printers.Resolve(printer), "/ipp/print/", true, ct)
                : Task.FromResult(Results.NotFound()));

        // Endereços para mostrar no painel (exige a senha, como todo /api).
        app.MapGet("/api/ipp", (HttpRequest request, PrinterService printers, AccessTokenProvider tokens,
            IOptions<PrintingOptions> options) =>
        {
            var host = request.Host.Host;
            if (host is "localhost" or "127.0.0.1" or "[::1]") host = LanAddress() ?? host;
            var port = request.Host.Port ?? 80;
            return Results.Ok(new
            {
                openAddress = options.Value.OpenIpp ? $"{host}:{port}" : null,
                openPrinter = options.Value.OpenIpp ? printers.DefaultTarget() : null,
                printers = printers.GetPrinters().Printers.Select(name => new
                {
                    name,
                    url = $"http://{host}:{port}/ipp/{tokens.IppKey}/{Uri.EscapeDataString(name)}"
                })
            });
        });
    }

    /// <summary>IPv4 da placa que tem gateway (ignora adaptadores virtuais).</summary>
    private static string? LanAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))?.ToString();

    private static async Task<IResult> ServeAsync(HttpContext context, IppService ipp, string? printer,
        string path, bool appendName, CancellationToken ct)
    {
        // O tipo application/ipp também impede que páginas de outros sites enviem impressões.
        if (printer is null
            || context.Request.ContentType?.StartsWith("application/ipp", StringComparison.OrdinalIgnoreCase) != true)
            return Results.NotFound();

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxDocumentBytes;

        IppMessage request;
        try
        {
            request = await IppMessage.ReadAsync(context.Request.Body, ct);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
        {
            return Results.BadRequest();
        }

        var uri = $"ipp://{context.Request.Host}{path}{(appendName ? Uri.EscapeDataString(printer) : "")}";
        var response = await ipp.HandleAsync(request, context.Request.Body, printer, uri, ct);
        return Results.Bytes(response.Encode(), "application/ipp");
    }
}
