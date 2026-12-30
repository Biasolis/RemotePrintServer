using System.Net;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Middleware;

/// <summary>Recusa endereços fora da rede local e requisições vindas de outros sites.</summary>
public sealed class LocalNetworkMiddleware
{
    private static readonly string[] PrivateNetworks =
    [
        "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16",
        "::1/128", "fc00::/7", "fe80::/10"
    ];

    private readonly RequestDelegate _next;
    private readonly IPNetwork[] _allowed;

    public LocalNetworkMiddleware(RequestDelegate next, IOptions<SecurityOptions> options)
    {
        _next = next;
        _allowed = PrivateNetworks.Concat(options.Value.AllowedNetworks).Select(IPNetwork.Parse).ToArray();
    }

    public static bool IsAllowed(IPAddress? address, IEnumerable<IPNetwork> networks)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return networks.Any(n => n.BaseAddress.AddressFamily == address.AddressFamily && n.Contains(address));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsAllowed(context.Connection.RemoteIpAddress, _allowed))
        {
            await RejectAsync(context, "Acesso permitido apenas pela rede local.");
            return;
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"{context.Request.Scheme}://{context.Request.Host}", StringComparison.OrdinalIgnoreCase))
        {
            await RejectAsync(context, "Origem não autorizada.");
            return;
        }

        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: blob:; frame-src blob:; object-src 'none'; frame-ancestors 'none'; base-uri 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        await _next(context);
    }

    private static Task RejectAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsJsonAsync(new PrintResult(false, message));
    }
}
