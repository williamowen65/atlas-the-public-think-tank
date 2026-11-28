using Atlas.Contracts.Observability;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Discovery;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;

namespace Atlas.Persistence.Discovery;

/// <summary>
/// Keeps bounded, process-local caches for ranked pages and public display cards.
/// Pages depend on filters and ordering; cards depend only on identity and display data.
/// Database revision checks, rather than expiration alone, prevent reuse after writes.
/// </summary>
public sealed class DiscoveryCache : IDisposable
{
    private readonly MemoryCache _pages;
    private readonly MemoryCache _details;
    private readonly TimeSpan _expiration;
    private readonly long _detailBudget;
    private readonly long _pageBudget;
    private string? _database;
    private string? _externalNamespace;
    internal RedisDiscoveryCache? External { get; }

    internal string ExternalKey(string key) => $"atlas:discovery:v2:{_externalNamespace}:{key}";

    private readonly object _cacheState = new();
    private readonly Dictionary<(string Key, long Revision), PageRebuild> _pageRebuilds = new();
    private long _pageHits, _pageMisses, _detailHits, _detailMisses, _rejectedEntries;
    public long PageHits => Interlocked.Read(ref _pageHits);
    public long PageMisses => Interlocked.Read(ref _pageMisses);
    public long DetailHits => Interlocked.Read(ref _detailHits);
    public long DetailMisses => Interlocked.Read(ref _detailMisses);
    public long RejectedEntries => Interlocked.Read(ref _rejectedEntries);

    internal IDisposable CoordinatePageRebuild(string key, long revision)
    {
        var identity = (key, revision);
        PageRebuild rebuild;
        lock (_cacheState)
        {
            if (!_pageRebuilds.TryGetValue(identity, out rebuild!))
                _pageRebuilds.Add(identity, rebuild = new(this, identity));
            rebuild.Users++;
        }

        Monitor.Enter(rebuild);
        return rebuild;
    }

    private sealed class PageRebuild(DiscoveryCache owner, (string Key, long Revision) identity) : IDisposable
    {
        internal int Users { get; set; }

        public void Dispose()
        {
            Monitor.Exit(this);
            lock (owner._cacheState)
            {
                if (--Users == 0) owner._pageRebuilds.Remove(identity);
            }
        }
    }

    /// <summary>Creates independent memory budgets and a fixed lifetime for each entry.</summary>
    public DiscoveryCache(
        long pageBudgetBytes = 1024 * 1024,
        long detailBudgetBytes = 8 * 1024 * 1024,
        TimeSpan? expiration = null,
        RedisDiscoveryCache? external = null)
    {
        if (pageBudgetBytes < 1024 || detailBudgetBytes < 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(pageBudgetBytes));
        }

        External = external;
        _detailBudget = detailBudgetBytes;
        _pageBudget = pageBudgetBytes;
        _expiration = expiration ?? TimeSpan.FromSeconds(30);
        if (_expiration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(expiration));
        }

        _pages = new MemoryCache(new MemoryCacheOptions { SizeLimit = pageBudgetBytes });
        _details = new MemoryCache(new MemoryCacheOptions { SizeLimit = detailBudgetBytes });
    }

    /// <summary>Prevents identical IDs or revision numbers from mixing different databases.</summary>
    internal void BindDatabase(string connectionString)
    {
        lock (_cacheState)
        {
            if (_database is not null && _database != connectionString)
            {
                throw new InvalidOperationException("A Discovery cache cannot be shared across different databases.");
            }

            if (_database is null && External is not null)
            {
                var sql = new SqlConnectionStringBuilder(connectionString);
                var identity = JsonSerializer.Serialize(new[] { sql.DataSource, sql.InitialCatalog });
                _externalNamespace = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            }
            _database = connectionString;
        }
    }

    /// <summary>
    /// Identifies one requested page: its filters, authored scope, visibility policy,
    /// page number, page size, and ordering policy.
    /// This is a cache lookup key, not a SQL paging cursor or an authorization token.
    /// </summary>
    internal static string PageKey(
        DiscoveryQuery query,
        IReadOnlyCollection<Guid>? scope,
        bool includeHidden)
    {
        // Set-like inputs are sorted and deduplicated so their input order cannot
        // create different keys. Read() has already trimmed the search text.
        // Preserve text case/accents here: SQL owns linguistic comparison rules.
        var request = new
        {
            query.NodeId,
            query.ParentNodeId,
            query.SearchText,
            query.CommunityId,
            query.NodeTypeId,
            query.AuthorParticipantId,
            query.IsArchived,
            Reactions = query.ReactionDefinitionIds?.Distinct().Order().ToArray(),
            query.MinimumVoteCount,
            query.MaximumVoteCount,
            query.MinimumAverageVote,
            query.MaximumAverageVote,
            query.CreatedFrom,
            query.CreatedThrough,
            query.IncludeArchived,
            query.HiddenOnly,
            query.Page,
            PageSize = IDiscoveryService.PageSize,
            IncludeHidden = includeHidden,
            Scope = scope?.Distinct().Order().ToArray()
        };

        // Hashing keeps potentially large filter/scope payloads out of cache keys.
        // order-v2 names the ordering contract. Callers handle revision checks.
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        return "order-v2:" + hash;
    }

    internal RedisDiscoveryCache.Entry<DiscoveryPage>? PeekPage(string key) =>
        _pages.Get<RedisDiscoveryCache.Entry<DiscoveryPage>>(key);

    /// <summary>Looks up ranked IDs and totals after checking the SQL page revision.</summary>
    internal DiscoveryPage? FindPage(string key, long revision) =>
        PeekPage(key) is { } entry && entry.Revision == revision ? entry.Value : null;

    internal void RecordPageLookup(bool hit)
    {
        if (hit) Interlocked.Increment(ref _pageHits);
        else Interlocked.Increment(ref _pageMisses);
        Telemetry.CacheLookup(detail: false, hit: hit);
    }

    /// <summary>Stores a completed page with an estimated size charged to its budget.</summary>
    internal void PutPage(string key, long revision, DiscoveryPage page)
    {
        // Estimates cover projection/object overhead, not an exact managed-heap measurement.
        var size = 512 + page.Items.Count * 128;
        if (size > _pageBudget)
        {
            Interlocked.Increment(ref _rejectedEntries);
            return;
        }

        lock (_cacheState)
        {
            // SQL revisions are increasing within the database. A late snapshot
            // can finish its response without replacing the newer cached page.
            if (PeekPage(key) is { } current && current.Revision > revision) return;
            _pages.Set(key, new RedisDiscoveryCache.Entry<DiscoveryPage>(revision, page), new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = _expiration,
                Size = size
            });
        }
    }

    /// <summary>Reuses a display card within its revision and authorized visibility namespace.</summary>
    internal bool TryDetail(long version, Guid id, bool moderatorVisible, out DiscoveryCard card)
    {
        if (_details.TryGetValue((version, id, moderatorVisible), out DiscoveryCard? value))
        {
            Interlocked.Increment(ref _detailHits);
            Telemetry.CacheLookup(detail: true, hit: true);
            card = value!;
            return true;
        }

        Interlocked.Increment(ref _detailMisses);
        Telemetry.CacheLookup(detail: true, hit: false);
        card = null!;
        return false;
    }

    /// <summary>Stores display text scoped to public or moderator visibility, without personal ratings.</summary>
    internal void PutDetail(long version, DiscoveryCard card, bool moderatorVisible)
    {
        // Strings use approximately two bytes per character. Include object/key overhead;
        // oversized content still reaches the caller, but does not occupy the cache.
        var size = 512L + 2L * (
            card.Title.Length +
            card.TypeName.Length +
            card.AuthorName.Length +
            card.Status.Length +
            card.Description.Length +
            card.Breadcrumb.Length +
            card.SubNodes.Length +
            card.Reactions.Length +
            card.Communities.Length);
        // Structured breadcrumb segments are also retained by the cached card.
        size += card.BreadcrumbSegment?.Items.Sum(item => 128L + 2L * item.Label.Length) ?? 0;
        size += card.PreviewBlocks.Sum(block => 192L + 2L * (
            (block.Content.Markdown?.Length ?? 0) + (block.Content.Composition?.Length ?? 0) +
            (block.Content.Url?.Length ?? 0) + (block.Content.AltText?.Length ?? 0) +
            (block.Content.Caption?.Length ?? 0) + (block.Content.Layout?.Length ?? 0) +
            (block.Content.Title?.Length ?? 0) + (block.Content.Description?.Length ?? 0)));
        if (size > Math.Min(128 * 1024, _detailBudget))
        {
            Interlocked.Increment(ref _rejectedEntries);
            return;
        }

        _details.Set((version, card.NodeId, moderatorVisible), card, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = _expiration,
            Size = size
        });
    }

    /// <summary>Releases both caches when the host shuts down.</summary>
    public void Dispose()
    {
        _pages.Dispose();
        _details.Dispose();
        External?.Dispose();
    }
}
