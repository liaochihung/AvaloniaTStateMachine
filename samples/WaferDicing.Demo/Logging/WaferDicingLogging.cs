using System.IO;
using Avalonia.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using StateMachine.Core;
using StateMachine.Supervisory;
using AvaloniaLogEventLevel = Avalonia.Logging.LogEventLevel;
using AvaloniaLogger = Avalonia.Logging.Logger;
using SerilogLogEventLevel = Serilog.Events.LogEventLevel;
using SerilogLogger = Serilog.Core.Logger;

namespace WaferDicing.Demo.Logging;

public static class WaferDicingLogging
{
    public static string DefaultLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AvaloniaTStateMachine",
        "WaferDicing.Demo",
        "logs");

    public static SerilogLogger CreateFileLogger(string? logDirectory = null)
    {
        var directory = string.IsNullOrWhiteSpace(logDirectory) ? DefaultLogDirectory : logDirectory;
        Directory.CreateDirectory(directory);

        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.Async(a => a.File(
                Path.Combine(directory, "wafer-dicing-.log"),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}"))
            .CreateLogger();
    }

    private static int _configured;

    public static void ConfigureAppLogger(string? logDirectory = null)
    {
        var logger = CreateFileLogger(logDirectory);
        Log.Logger = logger;
        Volatile.Write(ref _configured, 1);
        InstallAvaloniaSink();
    }

    public static void InstallAvaloniaSink()
    {
        if (Volatile.Read(ref _configured) == 1)
            AvaloniaLogger.Sink = new AvaloniaSerilogSink(Log.Logger);
    }

    public static void FlushAndClose()
    {
        Volatile.Write(ref _configured, 0);
        Log.CloseAndFlush();
    }

    public static IDisposable AttachSupervisoryAudit(SupervisoryHost host, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);

        var audit = logger.ForContext("SourceContext", "SupervisoryAudit");
        return host.Subscribe(evt => LogSupervisoryEvent(audit, evt));
    }

    private static void LogSupervisoryEvent(ILogger audit, SupervisoryEvent evt)
    {
        switch (evt)
        {
            case SupervisoryEvent.SystemStateChanged e:
                audit.Information(
                    "SystemStateChanged {PreviousState} -> {CurrentState} ({Reason})",
                    e.PreviousState,
                    e.CurrentState,
                    e.Reason ?? "-");
                break;

            case SupervisoryEvent.SystemModeChanged e:
                audit.Information(
                    "SystemModeChanged {PreviousMode} -> {CurrentMode}",
                    e.PreviousMode,
                    e.CurrentMode);
                break;

            case SupervisoryEvent.StationStateChanged e:
                if (e.CurrentState is MachineRunState.Faulted or MachineRunState.Aborted)
                {
                    audit.Warning(
                        "StationStateChanged {StationName}: {PreviousState} -> {CurrentState} [{FaultCode}: {FaultMessage}]",
                        e.StationName,
                        e.PreviousState,
                        e.CurrentState,
                        e.FaultCode ?? "-",
                        e.FaultMessage ?? "-");
                }
                else
                {
                    audit.Information(
                        "StationStateChanged {StationName}: {PreviousState} -> {CurrentState}",
                        e.StationName,
                        e.PreviousState,
                        e.CurrentState);
                }
                break;

            case SupervisoryEvent.AlarmChanged e:
                var level = e.Alarm.Severity switch
                {
                    AlarmSeverity.Critical or AlarmSeverity.Error => SerilogLogEventLevel.Error,
                    AlarmSeverity.Warning => SerilogLogEventLevel.Warning,
                    _ => SerilogLogEventLevel.Information,
                };
                audit.Write(
                    level,
                    "AlarmChanged [{State}] {Source}/{Code}: {Message} (AlarmId={AlarmId})",
                    e.Alarm.State,
                    e.Alarm.Source,
                    e.Alarm.Code,
                    e.Alarm.Message,
                    e.Alarm.AlarmId);
                break;

            case SupervisoryEvent.CustomTelemetryEvent e:
                audit.Information(
                    "CustomTelemetryEvent {Source}/{EventName}: {Payload}",
                    e.Source,
                    e.EventName,
                    e.Payload);
                break;
        }
    }

    private sealed class AvaloniaSerilogSink(ILogger logger) : ILogSink
    {
        public bool IsEnabled(AvaloniaLogEventLevel level, string area) =>
            level >= AvaloniaLogEventLevel.Warning && logger.IsEnabled(MapLevel(level));

        public void Log(AvaloniaLogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (!IsEnabled(level, area))
                return;

            logger.ForContext("SourceContext", $"Avalonia.{area}")
                .Write(MapLevel(level), "{Message}", messageTemplate);
        }

        public void Log(
            AvaloniaLogEventLevel level,
            string area,
            object? source,
            string messageTemplate,
            params object?[] propertyValues)
        {
            if (!IsEnabled(level, area))
                return;

            var scoped = logger.ForContext("SourceContext", $"Avalonia.{area}");
            if (propertyValues.Length == 0)
                scoped.Write(MapLevel(level), "{Message}", messageTemplate);
            else
                scoped.Write(MapLevel(level), messageTemplate, propertyValues);
        }

        private static SerilogLogEventLevel MapLevel(AvaloniaLogEventLevel level) => level switch
        {
            AvaloniaLogEventLevel.Verbose => SerilogLogEventLevel.Verbose,
            AvaloniaLogEventLevel.Debug => SerilogLogEventLevel.Debug,
            AvaloniaLogEventLevel.Information => SerilogLogEventLevel.Information,
            AvaloniaLogEventLevel.Warning => SerilogLogEventLevel.Warning,
            AvaloniaLogEventLevel.Error => SerilogLogEventLevel.Error,
            AvaloniaLogEventLevel.Fatal => SerilogLogEventLevel.Fatal,
            _ => SerilogLogEventLevel.Information,
        };
    }
}
