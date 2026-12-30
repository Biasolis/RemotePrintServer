using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public sealed class PrintJob(PrintRequest request)
{
    public Guid Id { get; } = Guid.NewGuid();
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public PrintRequest Request { get; } = request;

    private readonly TaskCompletionSource<PrintResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile string _status = JobStates.Queued;

    public string Status => _status;
    public DateTime? FinishedAt { get; private set; }
    public Task<PrintResult> Completion => _completion.Task;

    public void Start() => _status = JobStates.Processing;

    public void Finish(bool success, string message)
    {
        FinishedAt = DateTime.UtcNow;
        _status = success ? JobStates.Submitted : JobStates.Failed;
        _completion.TrySetResult(new PrintResult(success, message, Id, _status));
    }

    public PrintResult Snapshot() => _completion.Task.IsCompleted
        ? _completion.Task.Result
        : new PrintResult(true, Status == JobStates.Queued
            ? "Documento aguardando na fila."
            : "Documento sendo enviado ao spooler.", Id, Status);
}

/// <summary>Fila com um único consumidor: os trabalhos vão ao spooler um de cada vez.</summary>
public sealed class PrintJobService : BackgroundService
{
    private readonly Channel<PrintJob> _queue;
    private readonly ConcurrentDictionary<Guid, PrintJob> _jobs = new();
    private readonly IEnumerable<IDocumentPrinter> _printers;
    private readonly TempFileStore _store;
    private readonly PrintingOptions _options;
    private readonly ILogger<PrintJobService> _logger;

    public PrintJobService(
        IEnumerable<IDocumentPrinter> printers,
        TempFileStore store,
        IOptions<PrintingOptions> options,
        ILogger<PrintJobService> logger)
    {
        _printers = printers;
        _store = store;
        _options = options.Value;
        _logger = logger;
        _queue = Channel.CreateBounded<PrintJob>(new BoundedChannelOptions(Math.Max(1, _options.QueueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });
    }

    /// <summary>Retorna null quando a fila está cheia. O serviço passa a ser dono do arquivo.</summary>
    public PrintJob? TryEnqueue(PrintRequest request)
    {
        var job = new PrintJob(request);
        _jobs[job.Id] = job;
        if (_queue.Writer.TryWrite(job)) return job;

        _jobs.TryRemove(job.Id, out _);
        return null;
    }

    public PrintJob? Find(Guid id) => _jobs.GetValueOrDefault(id);

    /// <summary>Trabalhos recentes deste servidor, do mais novo para o mais antigo.</summary>
    public IReadOnlyList<PrintJob> Recent(int count) =>
        _jobs.Values.OrderByDescending(j => j.CreatedAt).Take(count).ToList();

    public void Prune(TimeSpan retention)
    {
        var limit = DateTime.UtcNow - retention;
        foreach (var (id, job) in _jobs)
            if (job.FinishedAt < limit)
                _jobs.TryRemove(id, out _);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
                await ProcessAsync(job, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
        finally
        {
            _queue.Writer.TryComplete();
            while (_queue.Reader.TryRead(out var pending))
            {
                _store.Delete(pending.Request.FilePath);
                pending.Finish(false, "Servidor encerrado antes do envio.");
            }
        }
    }

    private async Task ProcessAsync(PrintJob job, CancellationToken stoppingToken)
    {
        job.Start();
        var success = false;
        var message = "Não foi possível enviar o documento para impressão.";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));
        try
        {
            var printer = _printers.First(p => p.CanPrint(job.Request.Kind));
            await printer.PrintAsync(job.Request, limit.Token);
            success = true;
            message = "Documento enviado para a impressora com sucesso!";
            _logger.LogInformation("Trabalho {JobId} entregue ao spooler ({Copies} cópia(s))", job.Id, job.Request.Copies);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            message = "Tempo limite excedido. Confira a fila de impressão do Windows antes de reenviar.";
            _logger.LogWarning("Trabalho {JobId} excedeu o tempo limite", job.Id);
        }
        catch (PrintException ex)
        {
            message = ex.Message;
            _logger.LogError("Trabalho {JobId} falhou: {Message} ({Cause})", job.Id, ex.Message, ex.InnerException is System.ComponentModel.Win32Exception native
                ? $"Win32 {native.NativeErrorCode}: {native.Message}"
                : ex.InnerException?.GetType().Name);
        }
        catch (Exception ex)
        {
            // Um trabalho com erro nunca derruba a fila.
            _logger.LogError("Trabalho {JobId} falhou: {Error}", job.Id, ex.GetType().Name);
        }
        finally
        {
            _store.Delete(job.Request.FilePath);
            job.Finish(success, message);
        }
    }
}
