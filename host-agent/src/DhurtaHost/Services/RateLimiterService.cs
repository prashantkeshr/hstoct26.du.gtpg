using System.Collections.Concurrent;

namespace DhurtaHost.Services;

public sealed class RateLimiterService : IDisposable
{
    private sealed record BucketKey(string Ip, string Action);

    private sealed class Bucket
    {
        public int Failures;
        public DateTime LockedUntil = DateTime.MinValue;
        public DateTime WindowStart = DateTime.UtcNow;
        public int RequestCount;
    }

    private readonly ConcurrentDictionary<BucketKey, Bucket> _buckets = new();
    private readonly System.Threading.Timer _cleanupTimer;

    private readonly Queue<DateTime> _failures = new();
    private DateTime _allLockedUntil = DateTime.MinValue;

    /// <summary>True after 20 failures from any addresses within 15 minutes.</summary>
    public bool IsSignInLocked
    {
        get { lock (_failures) return DateTime.UtcNow < _allLockedUntil; }
    }

    public RateLimiterService()
    {
        _cleanupTimer = new System.Threading.Timer(_ => Cleanup(), null,
            TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    // Returns true if the request is allowed.
    public bool Allow(string ip, string action)
    {
        var key = new BucketKey(ip, action);
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket());

        lock (bucket)
        {
            if (DateTime.UtcNow < bucket.LockedUntil)
                return false;

            // Slide the window every minute for general rate limiting
            if ((DateTime.UtcNow - bucket.WindowStart).TotalMinutes >= 1)
            {
                bucket.WindowStart = DateTime.UtcNow;
                bucket.RequestCount = 0;
            }

            bucket.RequestCount++;

            // 60 requests/minute per IP per action; large files arrive as many chunks
            return bucket.RequestCount <= (action == "files" ? 600 : 60);
        }
    }

    // Call after a failed auth attempt; returns false (deny) after 5 failures
    public bool RecordAuthFailure(string ip)
    {
        lock (_failures)
        {
            _failures.Enqueue(DateTime.UtcNow);
            while (_failures.Peek() < DateTime.UtcNow.AddMinutes(-15)) _failures.Dequeue();
            if (_failures.Count >= 20)
            {
                _allLockedUntil = DateTime.UtcNow.AddMinutes(15);
                _failures.Clear();
            }
        }

        var key = new BucketKey(ip, "auth");
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket());
        lock (bucket)
        {
            if (DateTime.UtcNow < bucket.LockedUntil)
                return false;

            bucket.Failures++;
            if (bucket.Failures >= 5)
            {
                bucket.LockedUntil = DateTime.UtcNow.AddMinutes(15);
                bucket.Failures = 0;
            }
            return true;
        }
    }

    public bool IsAuthLocked(string ip)
    {
        var key = new BucketKey(ip, "auth");
        if (!_buckets.TryGetValue(key, out var bucket)) return false;
        lock (bucket) return DateTime.UtcNow < bucket.LockedUntil;
    }

    private void Cleanup()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-30);
        foreach (var kv in _buckets)
        {
            lock (kv.Value)
            {
                if (kv.Value.WindowStart < cutoff && kv.Value.LockedUntil < DateTime.UtcNow)
                    _buckets.TryRemove(kv.Key, out _);
            }
        }
    }

    /// <summary>True while wrong passwords have some or all sign-ins paused.</summary>
    public bool Blocking => IsSignInLocked || _buckets.Values.Any(b => DateTime.UtcNow < b.LockedUntil);

    /// <summary>Forgets wrong passwords and lifts every pause. Only the person at the PC can ask for this.</summary>
    public void Clear()
    {
        lock (_failures)
        {
            _failures.Clear();
            _allLockedUntil = DateTime.MinValue;
        }
        _buckets.Clear();
    }

    public void Dispose() => _cleanupTimer.Dispose();
}
