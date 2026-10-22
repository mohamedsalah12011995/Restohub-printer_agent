using System;
using Microsoft.Extensions.Logging;

namespace PrintingAgent
{
    /// <summary>
    /// Routes SignalR client warnings and errors to the agent's Log window. The
    /// default HubConnectionBuilder has no visible logger, so protocol/binding
    /// failures would otherwise be silent.
    /// </summary>
    internal sealed class SignalRLoggerProvider : ILoggerProvider
    {
        private readonly Action<LogLevel, string, string> _write;

        public SignalRLoggerProvider(Action<LogLevel, string, string> write)
        {
            _write = write ?? throw new ArgumentNullException(nameof(write));
        }

        public ILogger CreateLogger(string categoryName)
        {
            return new SignalRLogger(this, categoryName);
        }

        public void Dispose()
        {
        }

        private sealed class SignalRLogger : ILogger
        {
            private readonly SignalRLoggerProvider _provider;
            private readonly string _category;

            public SignalRLogger(SignalRLoggerProvider provider, string category)
            {
                _provider = provider;
                _category = category;
            }

            public IDisposable BeginScope<TState>(TState state)
            {
                return NullScope.Instance;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return logLevel >= LogLevel.Warning;
            }

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter)
            {
                if (!IsEnabled(logLevel))
                    return;

                var message = formatter == null ? null : formatter(state, exception);
                if (string.IsNullOrWhiteSpace(message) && exception != null)
                    message = exception.Message;

                _provider._write(logLevel, _category, message ?? string.Empty);
            }
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new NullScope();

            public void Dispose()
            {
            }
        }
    }
}
