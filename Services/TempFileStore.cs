using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public sealed class TempFileStore
{
    private readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<TempFileStore> _logger;

    public string Folder { get; }

    public TempFileStore(IOptions<StorageOptions> options, IWebHostEnvironment environment, ILogger<TempFileStore> logger)
    {
        _logger = logger;
        var root = environment.ContentRootPath;
        Folder = Path.GetFullPath(options.Value.TempFolder, root);

        var webRoot = Path.GetFullPath(Path.Combine(root, "wwwroot")) + Path.DirectorySeparatorChar;
        if ((Folder + Path.DirectorySeparatorChar).StartsWith(webRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A pasta temporária não pode ficar dentro de wwwroot.");

        Directory.CreateDirectory(Folder);
    }

    /// <summary>Grava com nome gerado pelo servidor; o nome enviado pelo cliente nunca é usado.</summary>
    public async Task<string> SaveAsync(Stream content, DocumentKind kind, CancellationToken ct)
    {
        var path = Path.Combine(Folder, $"{Guid.NewGuid():N}{FileValidator.ExtensionFor(kind)}");
        _active[path] = 0;
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await content.CopyToAsync(file, ct);
            return path;
        }
        catch
        {
            Delete(path);
            throw;
        }
    }

    /// <summary>Subpasta para arquivos intermediários (conversão de Word).</summary>
    public string CreateWorkFolder()
    {
        var folder = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        _active[folder] = 0;
        Directory.CreateDirectory(folder);
        return folder;
    }

    public void DeleteWorkFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Não foi possível excluir uma pasta temporária: {Error}", ex.GetType().Name);
        }
        finally
        {
            _active.TryRemove(folder, out _);
        }
    }

    public void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fica para a limpeza periódica.
            _logger.LogWarning("Não foi possível excluir um arquivo temporário: {Error}", ex.GetType().Name);
        }
        finally
        {
            _active.TryRemove(path, out _);
        }
    }

    /// <summary>Remove arquivos antigos criados por este servidor e que não estão em uso.</summary>
    public int Cleanup(TimeSpan maxAge)
    {
        var removed = 0;
        var limit = DateTime.UtcNow - maxAge;
        foreach (var path in Directory.EnumerateFiles(Folder))
        {
            if (_active.ContainsKey(path)
                || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)
                || File.GetLastWriteTimeUtc(path) > limit)
                continue;

            try
            {
                File.Delete(path);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug("Arquivo temporário ainda em uso");
            }
        }
        foreach (var folder in Directory.EnumerateDirectories(Folder))
        {
            if (_active.ContainsKey(folder)
                || !Guid.TryParseExact(Path.GetFileName(folder), "N", out _)
                || Directory.GetLastWriteTimeUtc(folder) > limit)
                continue;
            DeleteWorkFolder(folder);
            removed++;
        }
        return removed;
    }
}
