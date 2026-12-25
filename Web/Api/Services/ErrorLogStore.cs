using Microsoft.Extensions.Logging;

namespace Web.Api.Services;

/// <summary>One server-side error log entry (error/critical only).</summary>
public sealed record ErrorLogEntry(
    DateTime At,
    string Level,
    string Category,
    string Message,
    string? ExceptionMessage);

/// <summary>
///     In-memory ring buffer of the latest server error log entries. Only
///     Error and Critical levels are kept — success/info logs are deliberately
///     ignored. Exposed to admins through GET /api/admin/metrics/errors.
/// </summary>
public sealed class ErrorLogStore
{
    public const int Capacity = 500;
    private readonly object _lock = new();
    private readonly Queue<ErrorLogEntry> _entries = new();

    public void Add(ErrorLogEntry entry)
    {
        lock (_lock)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity) _entries.Dequeue();
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<ErrorLogEntry> Snapshot()
    {
        lock (_lock)
        {
            return _entries.Reverse().ToList();
        }
    }
}

/// <summary>Captures Error/Critical log records into the shared store.</summary>
public sealed class ErrorLogLoggerProvider(ErrorLogStore store) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new StoreLogger(store, categoryName);

    public void Dispose() { }

    private sealed class StoreLogger(ErrorLogStore store, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Error) return;
            var message = formatter(state, exception);
            if (string.IsNullOrWhiteSpace(message) && exception is null) return;
            store.Add(new ErrorLogEntry(
                DateTime.UtcNow,
                logLevel.ToString(),
                category,
                message,
                exception?.Message));
        }
    }
}
