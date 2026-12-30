namespace RemotePrintServer.Models;

public static class JobStates
{
    public const string Queued = "queued";
    public const string Processing = "processing";
    /// <summary>Entregue ao spooler do Windows. Não garante que o papel saiu.</summary>
    public const string Submitted = "submitted";
    public const string Failed = "failed";
}

public sealed record PrintResult(bool Success, string Message, Guid? JobId = null, string? Status = null);

public sealed record QueueEntry(Guid JobId, string Name, string Printer, int Copies, string Status, string Message, DateTime CreatedAt);

/// <summary>Erro cuja mensagem pode ser mostrada ao usuário.</summary>
public sealed class PrintException(string message, Exception? inner = null) : Exception(message, inner);
