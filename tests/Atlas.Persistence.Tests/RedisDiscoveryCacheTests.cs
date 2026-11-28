using System.Data.Common;
using System.Text.Json;
using Atlas.Discovery;
using Atlas.Persistence.Discovery;
using StackExchange.Redis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Atlas.Persistence.Tests;

[TestClass]
public sealed class RedisDiscoveryCacheTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void Redis_entries_persist_without_expiration_and_only_match_the_requested_revision()
    {
        var connection = ConnectionString();
        var key = $"atlas:test:{Guid.NewGuid():N}";
        using (var writer = new RedisDiscoveryCache(connection))
            writer.Write(key, 1, "test value");

        using var reader = new RedisDiscoveryCache(connection);
        Assert.AreEqual("test value", reader.Read<string>([key], 1).Single());
        using var inspection = ConnectionMultiplexer.Connect(connection);
        var database = inspection.GetDatabase();
        Assert.IsNull(database.KeyTimeToLive(key));
        Assert.IsNull(reader.Read<string>([key], 2).Single());
        reader.Write(key, 2, "updated value");
        Assert.IsNull(reader.Read<string>([key], 1).Single());
        Assert.AreEqual("updated value", reader.Read<string>([key], 2).Single());
        database.KeyDelete(key);
        Assert.IsNull(reader.Read<string>([key], 1).Single());
    }

    [TestMethod]
    public void Redis_rejects_an_older_publish_from_another_reader()
    {
        var connection = ConnectionString();
        var key = $"atlas:test:{Guid.NewGuid():N}";
        using var olderReader = new RedisDiscoveryCache(connection);
        using var newerReader = new RedisDiscoveryCache(connection);
        using var inspection = ConnectionMultiplexer.Connect(connection);
        var database = inspection.GetDatabase();

        try
        {
            // Adjacent bigint values beyond Lua's exact floating-point integer range.
            const long older = 9_007_199_254_740_992L;
            newerReader.Write(key, older + 1, "newer snapshot");
            olderReader.Write(key, older, "late older snapshot");

            Assert.AreEqual("newer snapshot", newerReader.Read<string>([key], older + 1).Single());
            Assert.IsNull(olderReader.Read<string>([key], older).Single());
            Assert.IsNull(database.KeyTimeToLive(key));
        }
        finally
        {
            database.KeyDelete(key);
        }
    }

    [TestMethod]
    public void Restart_reuses_filtered_page_and_cards_until_a_committed_revision_changes()
    {
        var connection = ConnectionString();
        using var fixture = SqlTestDatabase.Create(useCurrentModel: true, installFullText: false);
        using (var db = fixture.Open())
            db.Database.ExecuteSqlRaw("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON");
        var candidate = new DiscoveryCandidate(Guid.NewGuid(), "Before edit", "evidence",
            Guid.NewGuid(), Guid.NewGuid(), false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, 8, [], []);
        DiscoverySqlFixture.Seed(fixture, candidate);
        var query = new DiscoveryQuery(NodeId: candidate.NodeId);
        var commands = new SqlReads();
        AtlasDataContext Open() => fixture.OpenWithInterceptor(commands);
        DiscoveryCache OpenCache() => new(external: new RedisDiscoveryCache(connection));

        using (var original = OpenCache())
        {
            var card = new SqlDiscoveryReadQuery(Open, original).DiscoverPage(query).Items.Single().Card!;
            Assert.AreEqual(candidate.SearchableContent, card.PreviewBlocks.Single().Content.Markdown);
            Assert.AreEqual(1, commands.RevisionChecks);
            Assert.IsGreaterThan(0, commands.OtherReads);
            RecordReads("Cold", commands);
        }

        using (var restarted = OpenCache())
        {
            commands.Reset();
            var card = new SqlDiscoveryReadQuery(Open, restarted).DiscoverPage(query).Items.Single().Card!;
            Assert.AreEqual("Before edit", card.Title);
            Assert.AreEqual(candidate.SearchableContent, card.PreviewBlocks.Single().Content.Markdown);
            Assert.AreEqual(1, commands.RevisionChecks);
            Assert.AreEqual(0, commands.OtherReads);
            RecordReads("Restart hit", commands);
        }

        using (var db = fixture.Open())
        using (var transaction = db.Database.BeginTransaction())
        {
            db.NodeRows.Single().Title = "Rolled back";
            db.SaveChanges();
            transaction.Rollback();
        }
        using (var afterRollback = OpenCache())
        {
            commands.Reset();
            Assert.AreEqual("Before edit", new SqlDiscoveryReadQuery(Open, afterRollback)
                .DiscoverPage(query).Items.Single().Card!.Title);
            Assert.AreEqual(1, commands.RevisionChecks);
            Assert.AreEqual(0, commands.OtherReads);
        }

        using (var db = fixture.Open())
        {
            db.VoteRows.Single().Value = 6;
            db.SaveChanges();
        }
        using (var afterVote = OpenCache())
        {
            commands.Reset();
            Assert.AreEqual("Before edit", new SqlDiscoveryReadQuery(Open, afterVote)
                .DiscoverPage(query).Items.Single().Card!.Title);
            Assert.AreEqual(1, commands.RevisionChecks);
            Assert.AreEqual(2, commands.OtherReads, "A vote must rebuild ranking while reusing public cards.");
            RecordReads("After vote", commands);
        }

        using (var db = fixture.Open())
        {
            db.NodeRows.Single().Title = "Committed edit";
            db.SaveChanges();
        }
        using (var afterEdit = OpenCache())
        {
            commands.Reset();
            Assert.AreEqual("Committed edit", new SqlDiscoveryReadQuery(Open, afterEdit)
                .DiscoverPage(query).Items.Single().Card!.Title);
            Assert.IsGreaterThan(2, commands.OtherReads);
            RecordReads("After committed edit", commands);
        }

        Guid editedId;
        var siblingId = Guid.NewGuid();
        using (var db = fixture.Open())
        {
            editedId = db.BlockRows.Single().Id;
            var document = db.DocumentRows.Include(row => row.Blocks).Single();
            db.BlockRows.Add(new BlockRow
            {
                Id = siblingId, Kind = "markdown", Markdown = "Second block",
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            document.Blocks.Add(new DocumentBlockRow
            {
                DocumentId = document.Id, BlockId = siblingId, Position = 1
            });
            db.SaveChanges();
        }
        using (var afterLayoutEdit = OpenCache())
        {
            commands.Reset();
            var card = new SqlDiscoveryReadQuery(Open, afterLayoutEdit).DiscoverPage(query).Items.Single().Card!;
            CollectionAssert.AreEqual(new[] { editedId, siblingId }, card.PreviewBlocks.Select(block => block.Id).ToArray());
            CollectionAssert.AreEqual(new[] { siblingId }, commands.BlockPayloadIds);
        }

        using (var db = fixture.Open())
        {
            db.BlockRows.Single(row => row.Id == editedId).Markdown = "Changed block only";
            db.SaveChanges();
        }
        using (var afterBlockEdit = OpenCache())
        {
            commands.Reset();
            var card = new SqlDiscoveryReadQuery(Open, afterBlockEdit).DiscoverPage(query).Items.Single().Card!;
            Assert.AreEqual("Committed edit", card.Title);
            Assert.AreEqual("Changed block only\n\nSecond block", card.Description);
            Assert.AreEqual("Changed block only", card.PreviewBlocks[0].Content.Markdown);
            Assert.AreEqual(1, commands.RevisionChecks);
            Assert.AreEqual(0, commands.TitlePayloadReads);
            CollectionAssert.AreEqual(new[] { editedId }, commands.BlockPayloadIds);
        }

        using var offline = new DiscoveryCache(external: new RedisDiscoveryCache("127.0.0.1:1"));
        commands.Reset();
        Assert.AreEqual("Committed edit", new SqlDiscoveryReadQuery(Open, offline)
            .DiscoverPage(query).Items.Single().Card!.Title);
        Assert.AreEqual(1, commands.RevisionChecks);
        Assert.IsGreaterThan(2, commands.OtherReads);

        using (var db = fixture.Open())
        {
            db.ModerationCaseRows.Add(new ModerationCaseRow
            {
                Id = Guid.NewGuid(), NodeId = candidate.NodeId, ReporterId = candidate.AuthorParticipantId,
                ReportedTitle = "Committed edit", Reason = "Spam", Status = 2, PublicReason = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.SaveChanges();
        }
        using var afterHide = OpenCache();
        Assert.IsEmpty(new SqlDiscoveryReadQuery(Open, afterHide).DiscoverPage(query).Items);
    }

    [TestMethod]
    public void Warm_public_feed_skips_sql_until_the_observed_revision_changes_or_expires()
    {
        var redis = ConnectionString();
        using var fixture = SqlTestDatabase.Create(useCurrentModel: true, installFullText: false);
        using (var db = fixture.Open())
            db.Database.ExecuteSqlRaw("ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON");
        var candidate = new DiscoveryCandidate(Guid.NewGuid(), "Original title", "evidence",
            Guid.NewGuid(), Guid.NewGuid(), false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, 8, [], []);
        DiscoverySqlFixture.Seed(fixture, candidate);

        var clock = new RevisionClock();
        var lease = new DiscoveryRevisionLease(clock);
        void Refresh()
        {
            using var db = fixture.Open();
            lease.Observe(db.Set<DiscoveryRevisionRow>().Single().PageVersion, clock.GetTimestamp());
        }

        using var cache = new DiscoveryCache(external: new RedisDiscoveryCache(redis));
        var commands = new SqlReads();
        var query = new SqlDiscoveryReadQuery(() => fixture.OpenWithInterceptor(commands), cache, lease);
        Refresh();
        Assert.AreEqual("Original title", query.DiscoverPage(new()).Items.Single().Card!.Title);
        commands.Reset();
        var warm = query.DiscoverPage(new()).Items.Single().Card!;
        Assert.AreEqual("Original title", warm.Title);
        Assert.AreEqual(candidate.SearchableContent, warm.PreviewBlocks.Single().Content.Markdown);
        Assert.AreEqual(0, commands.RevisionChecks + commands.OtherReads);

        using (var db = fixture.Open())
        {
            db.NodeRows.Single().Title = "Committed edit";
            db.SaveChanges();
        }
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.AreEqual("Committed edit", query.DiscoverPage(new()).Items.Single().Card!.Title);
        Assert.AreEqual(1, commands.RevisionChecks);

        Refresh();
        using (var db = fixture.Open())
        {
            db.ModerationCaseRows.Add(new ModerationCaseRow
            {
                Id = Guid.NewGuid(), NodeId = candidate.NodeId, ReporterId = candidate.AuthorParticipantId,
                ReportedTitle = "Committed edit", Reason = "Spam", Status = 2, PublicReason = 1,
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.SaveChanges();
        }
        Refresh();
        Assert.IsEmpty(query.DiscoverPage(new()).Items);
    }

    private sealed class RevisionClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }

    private void RecordReads(string phase, SqlReads commands) =>
        TestContext.WriteLine($"{phase}: {commands.RevisionChecks} revision reads ({commands.RevisionMs:F2} ms), " +
            $"{commands.OtherReads} rebuild reads ({commands.RebuildMs:F2} ms).");

    private static string ConnectionString()
    {
        var connection = Environment.GetEnvironmentVariable("ATLAS_DISCOVERY_REDIS_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("Set ATLAS_DISCOVERY_REDIS_TEST_CONNECTION to run Redis cache tests.");
        return connection!;
    }

    private sealed class SqlReads : DbCommandInterceptor
    {
        public int RevisionChecks { get; private set; }
        public int OtherReads { get; private set; }
        public int TitlePayloadReads { get; private set; }
        public List<Guid> BlockPayloadIds { get; } = [];
        public double RevisionMs { get; private set; }
        public double RebuildMs { get; private set; }

        public override DbDataReader ReaderExecuted(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            if (command.CommandText.Contains("Discovery revision check", StringComparison.Ordinal))
            {
                RevisionChecks++;
                RevisionMs += eventData.Duration.TotalMilliseconds;
            }
            else
            {
                OtherReads++;
                if (command.CommandText.Contains("Discovery missing titles", StringComparison.Ordinal))
                    TitlePayloadReads++;
                if (command.CommandText.Contains("Discovery missing blocks", StringComparison.Ordinal))
                    BlockPayloadIds.AddRange(JsonSerializer.Deserialize<Guid[]>((string)command.Parameters["@ids"].Value!)!);
                RebuildMs += eventData.Duration.TotalMilliseconds;
            }
            return result;
        }

        public void Reset()
        {
            (RevisionChecks, OtherReads, TitlePayloadReads, RevisionMs, RebuildMs) = (0, 0, 0, 0, 0);
            BlockPayloadIds.Clear();
        }
    }
}
