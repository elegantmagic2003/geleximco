using Ioc.Api.Security;
using Microsoft.Extensions.Logging;

namespace Ioc.Api.Tests;

public sealed class SecurityRejectionLogTests
{
    [Fact]
    public void A_burst_of_rejected_requests_uses_one_global_log_budget()
    {
        var logger = new CounterLogger();
        using var log = new SecurityRejectionLog(logger);
        Parallel.For(0, 1000, i => log.Record(i % 2 == 0 ? 401 : 403));
        Assert.Equal(1, logger.Count);
    }

    private sealed class CounterLogger : ILogger<SecurityRejectionLog>
    {
        public int Count;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Interlocked.Increment(ref Count);
    }
}
