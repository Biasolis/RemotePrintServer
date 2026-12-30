using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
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
        app.MapPost("/ipp/{key}/{printer}", async (string key, string printer, HttpContext context,
            IppService ipp, PrinterService printers, AccessTokenProvider tokens, CancellationToken ct) =>
        {
            if (!tokens.IsIppKey(key) || printers.Resolve(printer) is not { } installed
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

            var uri = $"ipp://{context.Request.Host}/ipp/{key}/{Uri.EscapeDataString(installed)}";
            var response = await ipp.HandleAsync(request, context.Request.Body, installed, uri, ct);
            return Results.Bytes(response.Encode(), "application/ipp");
        });

        // Endereços para mostrar no painel (exige a senha, como todo /api).
        app.MapGet("/api/ipp", (HttpRequest request, PrinterService printers, AccessTokenProvider tokens) =>
        {
            var host = request.Host.Host;
            if (host is "localhost" or "127.0.0.1" or "[::1]") host = LanAddress() ?? host;
            var port = request.Host.Port ?? 80;
            return Results.Ok(printers.GetPrinters().Printers.Select(name => new
            {
                name,
                url = $"http://{host}:{port}/ipp/{tokens.IppKey}/{Uri.EscapeDataString(name)}"
            }));
        });
    }

    /// <summary>IPv4 da placa que tem gateway (ignora adaptadores virtuais).</summary>
    private static string? LanAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))?.ToString();
}
