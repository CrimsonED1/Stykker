using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Stykker.Shared.Logging;

/// <summary>Einstellungen des Datei-Protokolls.</summary>
public sealed class FileLogOptions
{
    /// <summary>Ordner der Protokolldateien (wird angelegt). Pflicht.</summary>
    public string Directory { get; set; } = "";

    /// <summary>Anfang des Dateinamens: <c>&lt;Prefix&gt;-JJJJMMTT.log</c>.</summary>
    public string FilePrefix { get; set; } = "stykker";

    /// <summary>Dateien, die länger nicht beschrieben wurden, werden gelöscht (beim Start und bei jedem Tageswechsel).</summary>
    public int RetentionDays { get; set; } = 14;

    /// <summary>Ab diesem Level wird protokolliert (für Kategorien ohne <see cref="OwnCategoryPrefix"/>-Treffer).</summary>
    public LogLevel MinimumLevel { get; set; } = LogLevel.Warning;

    /// <summary>
    /// Kategorien, die mit diesem Text beginnen, gelten als „eigene“ und werden schon ab <see cref="OwnMinimumLevel"/>
    /// protokolliert; alles andere (Kestrel, EF …) erst ab <see cref="MinimumLevel"/>. <c>null</c>: keine Ausnahme.
    /// </summary>
    public string? OwnCategoryPrefix { get; set; }

    public LogLevel OwnMinimumLevel { get; set; } = LogLevel.Information;

    /// <summary>Uhr (Ortszeit); nur für Tests austauschen.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;
}

/// <summary>
/// Schlichtes Datei-Protokoll: eine Datei pro Tag, ein eigener Schreib-Thread mit Warteschlange (das Protokollieren
/// blockiert nie), alte Dateien werden gelöscht. Fehler beim Schreiben stören die Anwendung nicht.
/// Zeile: <c>HH:mm:ss LEVL Kategorie: Text | Ausnahmetyp: Meldung</c>.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLogOptions _o;
    private readonly BlockingCollection<string> _queue = new(10_000);
    private readonly Thread _writer;

    public FileLoggerProvider(FileLogOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Directory)) throw new ArgumentException("FileLogOptions.Directory is required.", nameof(options));
        _o = options;
        Directory.CreateDirectory(_o.Directory);
        DeleteOld();
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "FileLogger" };
        _writer.Start();
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    /// <summary>Der Dateiname für einen Tag.</summary>
    public static string FileNameFor(string prefix, DateTime day) => $"{prefix}-{day:yyyyMMdd}.log";

    private DateTime Now => _o.Time.GetLocalNow().DateTime;

    internal bool IsEnabled(string category, LogLevel level) =>
        level != LogLevel.None &&
        (level >= _o.MinimumLevel ||
         (_o.OwnCategoryPrefix is { } own && level >= _o.OwnMinimumLevel && category.StartsWith(own, StringComparison.Ordinal)));

    internal void Enqueue(string line) => _queue.TryAdd(line);

    // Protokolle löschen, die länger als die Aufbewahrungszeit nicht beschrieben wurden
    private void DeleteOld()
    {
        var limit = Now.AddDays(-_o.RetentionDays);
        foreach (var old in Directory.GetFiles(_o.Directory, _o.FilePrefix + "-*.log").Where(f => File.GetLastWriteTime(f) < limit))
            try { File.Delete(old); } catch (IOException) { }
    }

    private void WriteLoop()
    {
        var day = Now.Date;
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            var now = Now;
            if (now.Date != day) { day = now.Date; try { DeleteOld(); } catch (Exception) { } }
            try { File.AppendAllText(Path.Combine(_o.Directory, FileNameFor(_o.FilePrefix, now)), line, Encoding.UTF8); }
            catch (IOException) { /* Protokoll darf die App nie stören */ }
        }
    }

    /// <summary>Schreibt, was noch in der Warteschlange liegt (wartet bis zu zwei Sekunden), und beendet den Schreib-Thread.</summary>
    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public bool IsEnabled(LogLevel level) => provider.IsEnabled(category, level);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            var cat = category[(category.LastIndexOf('.') + 1)..];
            var line = $"{provider.Now:HH:mm:ss} {level.ToString()[..4].ToUpperInvariant()} {cat}: {formatter(state, ex)}";
            if (ex is not null) line += " | " + ex.GetType().Name + ": " + ex.Message;
            provider.Enqueue(line + Environment.NewLine);
        }
    }
}

public static class FileLogExtensions
{
    /// <summary>
    /// Hängt das Datei-Protokoll an. Beispiel: <c>builder.Logging.AddStykkerFileLog(o =&gt; { o.Directory = …; o.FilePrefix = "mein-tool"; })</c>.
    /// Der Anbieter gehört dem Dienstcontainer und schreibt beim Beenden die Warteschlange leer.
    /// </summary>
    public static ILoggingBuilder AddStykkerFileLog(this ILoggingBuilder builder, Action<FileLogOptions> configure)
    {
        var options = new FileLogOptions();
        configure(options);
        builder.Services.AddSingleton<ILoggerProvider>(_ => new FileLoggerProvider(options));
        return builder;
    }
}
