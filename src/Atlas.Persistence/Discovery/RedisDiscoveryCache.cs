using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Atlas.Contracts.Observability;
using StackExchange.Redis;

namespace Atlas.Persistence.Discovery;

/// <summary>Optional shared cache for revision-keyed public Discovery projections.</summary>
public sealed class RedisDiscoveryCache : IDisposable
{
    private const int MaxEntryBytes = 128 * 1024;
    internal sealed record Entry<T>(long Revision, T Value);
    // Compare the persisted decimal revision as a string to retain bigint precision in Lua.
    private const string Publish = """
        local current = redis.call('GET', KEYS[1])
        local revision = current and string.match(current, '^{"Revision":(%d+),')
        local incoming = ARGV[1]
        if revision and (#revision > #incoming or (#revision == #incoming and revision > incoming)) then
            return 0
        end
        redis.call('SET', KEYS[1], ARGV[2])
        return 1
        """;
    private readonly ConfigurationOptions _options;
    private readonly object _connect = new();
    private ConnectionMultiplexer? _connection;
    private long _unavailableSince;

    public RedisDiscoveryCache(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectRetry = 0;
        options.ConnectTimeout = 500;
        options.SyncTimeout = 500;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        _options = options;
    }

    internal T?[] Read<T>(string[] keys, long revision) where T : class
        => ReadEntries<T>(keys).Select(entry => entry?.Revision == revision ? entry.Value : null).ToArray();

    internal Entry<T>?[] ReadEntries<T>(string[] keys) where T : class
    {
        var results = new Entry<T>?[keys.Length];
        if (keys.Length == 0) return results;
        Measure(DiscoveryPhase.ExternalRead, () =>
        {
            var database = Database();
            var values = keys.Length == 1
                ? new[] { database.StringGet(keys[0]) }
                : database.StringGet(keys.Select(key => (RedisKey)key).ToArray());
            for (var i = 0; i < values.Length; i++)
            {
                var bytes = (byte[]?)values[i];
                if (bytes is { Length: > 0 and <= MaxEntryBytes })
                    results[i] = JsonSerializer.Deserialize<Entry<T>>(bytes);
            }
            return results.All(value => value is not null)
                ? DiscoveryMeasurementOutcome.Hit
                : DiscoveryMeasurementOutcome.Miss;
        });
        return results;
    }

    internal void Write<T>(string key, long revision, T value)
    {
        Measure(DiscoveryPhase.ExternalWrite, () =>
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Entry<T>(revision, value));
            if (bytes.Length > MaxEntryBytes) return DiscoveryMeasurementOutcome.Skipped;
            var published = (long)Database().ScriptEvaluate(Publish, [key],
                [revision.ToString(CultureInfo.InvariantCulture), bytes]);
            return published == 1 ? DiscoveryMeasurementOutcome.Completed : DiscoveryMeasurementOutcome.Skipped;
        });
    }

    private IDatabase Database()
    {
        var connection = Volatile.Read(ref _connection);
        if (connection is null)
        {
            lock (_connect)
            {
                connection = _connection;
                if (connection is null)
                {
                    connection = ConnectionMultiplexer.Connect(_options);
                    Volatile.Write(ref _connection, connection);
                }
            }
        }
        if (!connection.IsConnected) throw new TimeoutException("Discovery Redis is unavailable.");
        return connection.GetDatabase();
    }

    private void Measure(DiscoveryPhase phase, Func<DiscoveryMeasurementOutcome> operation)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = DiscoveryMeasurementOutcome.Skipped;
        try
        {
            var unavailableSince = Interlocked.Read(ref _unavailableSince);
            if (unavailableSince != 0 && Stopwatch.GetElapsedTime(unavailableSince) < TimeSpan.FromSeconds(15))
                return;
            outcome = operation();
        }
        catch (JsonException)
        {
            outcome = DiscoveryMeasurementOutcome.Failed;
        }
        catch (Exception error) when (error is RedisException or TimeoutException or ObjectDisposedException)
        {
            Interlocked.Exchange(ref _unavailableSince, Stopwatch.GetTimestamp());
            outcome = DiscoveryMeasurementOutcome.Failed;
        }
        finally
        {
            Telemetry.MeasureDiscovery(phase, outcome, started);
        }
    }

    public void Dispose() => _connection?.Dispose();
}
