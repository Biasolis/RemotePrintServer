using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

/// <summary>Usa o token configurado; se não houver, gera um e guarda em disco.</summary>
public sealed class AccessTokenProvider
{
    private readonly byte[] _hash = [];

    public bool Required { get; }
    /// <summary>Arquivo do token gerado; null quando o token veio da configuração.</summary>
    public string? TokenFile { get; }

    public AccessTokenProvider(IOptions<SecurityOptions> options, IWebHostEnvironment environment, ILogger<AccessTokenProvider> logger)
    {
        Required = options.Value.RequireToken;
        if (!Required)
        {
            logger.LogWarning("Autenticação desativada: qualquer aparelho da rede pode imprimir");
            return;
        }

        var token = options.Value.AccessToken.Trim();
        if (token.Length == 0)
        {
            TokenFile = Path.GetFullPath(options.Value.TokenFile, environment.ContentRootPath);
            token = File.Exists(TokenFile) ? File.ReadAllText(TokenFile).Trim() : "";
            if (token.Length == 0)
            {
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
                Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
                File.WriteAllText(TokenFile, token);
            }
        }
        else if (token.Length < 12)
        {
            logger.LogWarning("O token configurado é curto; use pelo menos 12 caracteres");
        }

        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        IppKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("ipp:" + token)))[..20].ToLowerInvariant();
    }

    /// <summary>Chave do endereço IPP; muda quando a senha muda.</summary>
    public string IppKey { get; } = "aberto";

    public bool IsIppKey(string candidate) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(IppKey), Encoding.UTF8.GetBytes(candidate));

    public bool IsValid(string? candidate) =>
        !Required ||
        CryptographicOperations.FixedTimeEquals(_hash, SHA256.HashData(Encoding.UTF8.GetBytes(candidate ?? "")));
}
