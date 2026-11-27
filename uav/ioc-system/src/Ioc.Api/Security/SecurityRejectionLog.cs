using System.Threading.RateLimiting;

namespace Ioc.Api.Security;

// One global budget: varying addresses and paths cannot create more log entries.
public sealed class SecurityRejectionLog(ILogger<SecurityRejectionLog> logger) : IDisposable
{
    private readonly FixedWindowRateLimiter _budget = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = 1, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
    });
    private long _unauthorized, _forbidden, _rateLimited, _other;

    public void Record(int status)
    {
        switch (status)
        {
            case 401: Interlocked.Increment(ref _unauthorized); break;
            case 403: Interlocked.Increment(ref _forbidden); break;
            case 429: Interlocked.Increment(ref _rateLimited); break;
            default: Interlocked.Increment(ref _other); break;
        }
        using var lease = _budget.AttemptAcquire();
        if (!lease.IsAcquired) return;
        logger.LogWarning("Rejected requests since previous security summary: 401={Unauthorized}, 403={Forbidden}, 429={RateLimited}, other={Other}",
            Interlocked.Exchange(ref _unauthorized, 0), Interlocked.Exchange(ref _forbidden, 0),
            Interlocked.Exchange(ref _rateLimited, 0), Interlocked.Exchange(ref _other, 0));
    }

    public void Dispose() => _budget.Dispose();
}
