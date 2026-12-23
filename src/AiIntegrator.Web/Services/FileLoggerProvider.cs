using System.Collections.Concurrent;
using System.Text;

namespace AiIntegrator.Web.Services;

/// <summary>
/// Grava o log em logs\portal-AAAAMMDD.log, um arquivo por dia, e apaga os com mais de <see cref="KeepDays"/> dias.
/// Mesmo conteúdo do console, com data completa, para consultar um erro depois que a janela foi fechada.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int KeepDays = 14;

    private readonly string _directory;
    private readonly LogLevel _minimum;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    private StreamWriter? _writer;
    private DateOnly _day;

    public FileLoggerProvider(string directory, LogLevel minimum = LogLevel.Information)
    {
        _directory = directory;
        _minimum = minimum;
        Directory.CreateDirectory(directory);
        DeleteOldFiles();
    }

    public string CurrentFile => Path.Combine(_directory, $"portal-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, name => new FileLogger(this, name));

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
            .Append(Label(level)).Append(' ')
            .Append(ShortCategory(category)).Append(": ")
            .Append(message);
        if (exception is not null) line.AppendLine().Append(exception);

        lock (_sync)
        {
            try
            {
                var today = DateOnly.FromDateTime(now);
                if (_writer is null || today != _day)
                {
                    _writer?.Dispose();
                    _day = today;
                    var stream = new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                }
                _writer.WriteLine(line.ToString());
            }
            catch (IOException)
            {
                // Log não pode derrubar o portal (disco cheio, arquivo bloqueado).
            }
        }
    }

    private void DeleteOldFiles()
    {
        var limit = DateTime.Now.AddDays(-KeepDays);
        foreach (var file in Directory.EnumerateFiles(_directory, "portal-*.log"))
        {
            try
            {
                if (File.GetLastWriteTime(file) < limit) File.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Label(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO ",
        LogLevel.Warning => "AVISO",
        LogLevel.Error => "ERRO ",
        LogLevel.Critical => "CRIT ",
        _ => "     "
    };

    // "AiIntegrator.Web.Services.ChatManager" vira "ChatManager"; categorias do ASP.NET ficam inteiras.
    private static string ShortCategory(string category) =>
        category.StartsWith("AiIntegrator.", StringComparison.Ordinal) ? category[(category.LastIndexOf('.') + 1)..] : category;

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= provider._minimum && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
