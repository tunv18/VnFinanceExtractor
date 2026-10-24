namespace VnFinanceExtractor.Infrastructure.Network;

/// <summary>
/// Bộ điều phối tần suất gửi request (Token Bucket Rate Limiter) chống chặn IP / HTTP 429
/// </summary>
public class RateLimiter
{
    private readonly SemaphoreSlim _semaphore;
    private readonly int _maxRequestsPerSecond;
    private DateTime _lastRequestTime = DateTime.MinValue;
    private readonly object _lock = new();

    public RateLimiter(int maxRequestsPerSecond = 10)
    {
        _maxRequestsPerSecond = Math.Max(1, maxRequestsPerSecond);
        _semaphore = new SemaphoreSlim(1, 1);
    }

    public async Task WaitForSlotAsync(CancellationToken cancellationToken = default)
    {
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            var now = DateTime.UtcNow;
            var minInterval = TimeSpan.FromMilliseconds(1000.0 / _maxRequestsPerSecond);
            var elapsed = now - _lastRequestTime;

            if (elapsed < minInterval)
            {
                var delay = minInterval - elapsed;
                await Task.Delay(delay, cancellationToken);
            }

            _lastRequestTime = DateTime.UtcNow;
        }
        finally
        {
            _semaphore.Release();
        }
    }
}
