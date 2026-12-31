using System.Text;
using System.Text.Json;
using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Exceptions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>
///     admin PostgreSQL 仓储真实读写测试。
/// </summary>
/// <remarks>
///     默认门禁排除 <c>TestCategory=Live</c>；运行前注入 <c>K_SPIDER_LIVE_DB</c>（Npgsql 连接串），
///     并准备 DDL 与 <c>test-site</c> 联调夹具。测试会短暂暂停/恢复测试渠道，并清理自己插入的任务。
///     重派/放弃回归用例只依赖 sys_task 表（task_detail 无外键），不需要渠道夹具。
/// </remarks>
[TestClass]
[TestCategory("Live")]
public sealed class PostgresRepositoryLiveTests
{
    private const string FixtureRecordKey = "test-site:sha256:web-fixture-1";

    /// <summary>
    ///     校验总览与原始数据仓储能读取真实 PostgreSQL，并区分列表不读 raw、详情读取 raw。
    /// </summary>
    [TestMethod]
    public async Task OverviewAndRawDataRepositoriesReadPostgres()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync(
            "channel_category", "channel", "sys_task", "sys_node", "data_source", "data_detail");
        await using var provider = BuildProvider(connectionString);

        var fixture = await RepositoryFixture.RequireChannelAsync(provider.GetRequiredService<IChannelRepository>());
        var overview = await provider.GetRequiredService<IOverviewRepository>()
            .GetAsync(CancellationToken.None);
        Assert.IsTrue(overview.Channels.Total >= 1, "Live 库需要至少一个渠道夹具");

        var rawData = provider.GetRequiredService<IRawDataRepository>();
        var sources = await rawData.QuerySourcesAsync(
            new RawDataSourceQuery(1, 100, fixture.Id, RecordKey: FixtureRecordKey),
            CancellationToken.None);
        var source = sources.Items.SingleOrDefault(item => item.RecordKey == FixtureRecordKey);
        Assert.IsNotNull(source, $"Live 库缺少 {FixtureRecordKey} 夹具");
        Assert.AreEqual(fixture.Id, source.ChannelId);
        Assert.IsNull(source.Raw, "source 列表查询不应读取 raw");

        // 保留无筛选列表的投影检查，联调资源本身可能已不在首页。
        var firstPage = await rawData.QuerySourcesAsync(new RawDataSourceQuery(1, 100), CancellationToken.None);
        Assert.IsTrue(firstPage.Items.Count > 0);
        Assert.IsTrue(firstPage.Items.All(row => row.Raw is null), "无筛选列表不应读取 raw");

        var sourceDetail = await rawData.GetSourceAsync(source.Id, CancellationToken.None);
        Assert.IsNotNull(sourceDetail);
        Assert.IsNotNull(sourceDetail.Raw);
        Assert.AreEqual("hello from k-spider real postgres", Encoding.UTF8.GetString(sourceDetail.Raw));

        var details = await rawData.QueryDetailsAsync(source.Id, 1, 100, CancellationToken.None);
        Assert.HasCount(1, details.Items, $"仓储 Live 的 {FixtureRecordKey} 夹具需要一条详情。");
        var detail = details.Items.Single();
        Assert.IsNull(detail.Raw, "detail 列表查询不应读取 raw");
        Assert.AreEqual(details.Total, source.DetailCount);
        Assert.AreEqual(source.DetailCount, sourceDetail.DetailCount);
        var channel = await provider.GetRequiredService<IChannelRepository>().GetAsync(source.ChannelId, CancellationToken.None);
        Assert.IsNotNull(channel);
        var query = new RawDataSourceQuery(1, 20, source.ChannelId, CategoryId: channel.CategoryId,
            RecordKey: source.RecordKey, Adapter: source.Adapter, HasDetail: true);
        var matching = await rawData.QuerySourcesAsync(query, CancellationToken.None);
        Assert.AreEqual(source.Id, matching.Items.Single().Id);
        var empty = await rawData.QuerySourcesAsync(query with { HasDetail = false }, CancellationToken.None);
        Assert.AreEqual(0L, empty.Total);
        var detailDetail = await rawData.GetDetailAsync(detail.Id, CancellationToken.None);
        Assert.IsNotNull(detailDetail);
        Assert.IsNotNull(detailDetail.Raw);
        Assert.AreEqual("hello detail from real postgres", Encoding.UTF8.GetString(detailDetail.Raw));
    }

    /// <summary>使用独立的分类和渠道验证子树更新、删除保护与调度过期快照。</summary>
    [TestMethod]
    public async Task ConfigurationWritesProtectDescendantsAndTaskHistory()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("channel_category", "channel", "sys_task", "data_source");
        await using var provider = BuildProvider(connectionString);
        var channels = provider.GetRequiredService<IChannelRepository>();
        var tasks = provider.GetRequiredService<ITaskRepository>();
        var ct = CancellationToken.None;
        var category = new CategoryInput(null, $"live-{Guid.NewGuid():N}", 0, "active");
        var root = (await channels.SaveCategoryAsync(null, category, ct)).Id!.Value;
        long? child = null;
        long? channel = null;
        long? task = null;
        try
        {
            child = (await channels.SaveCategoryAsync(null, category with { ParentId = root, Name = "快讯" }, ct)).Id!.Value;
            Assert.AreEqual(WriteStatus.Conflict, (await channels.SaveCategoryAsync(root, category with { ParentId = child }, ct)).Status);
            Assert.AreEqual(WriteStatus.Conflict, (await channels.DeleteCategoryAsync(root, ct)).Status);
            var renamed = category with { Name = category.Name + "-new" };
            Assert.AreEqual(WriteStatus.Applied, (await channels.SaveCategoryAsync(root, renamed, ct)).Status);
            var tree = await channels.ListCategoriesAsync(ct);
            Assert.AreEqual(renamed.Name + "/快讯", tree.Single(item => item.Id == child).Path);

            var input = new ChannelInput(child.Value, "临时", "feed", "feed", "skip", null, "active", "{}", "{}");
            channel = (await channels.SaveChannelAsync(null, input, ct)).Id!.Value;
            Assert.AreEqual(WriteStatus.Conflict, (await channels.SaveChannelAsync(null, input, ct)).Status);
            var insert = new SysTaskInsert(Guid.NewGuid(), "channel_round",
                JsonSerializer.Serialize(new { channel_id = channel.Value }), "success", "{}", channel);
            var active = await channels.GetAsync(channel.Value, ct);
            Assert.IsNotNull(active);
            await Assert.ThrowsExactlyAsync<ChannelUnavailableException>(() =>
                tasks.InsertAsync(insert with { RequiredChannelUpdateTime = active.UpdateTime.AddSeconds(-1) }, ct));
            task = (await tasks.InsertAsync(insert with { RequiredChannelUpdateTime = active.UpdateTime }, ct)).Id;
            // 编辑窗口仍持有启用版本。暂停后旧表单不得改名，也不能导致调度重新建单。
            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Value, "paused", ct));
            var stale = input with { ExpectedUpdateTime = active.UpdateTime, ChannelName = "旧窗口" };
            Assert.AreEqual(WriteStatus.Conflict, (await channels.SaveChannelAsync(channel, stale, ct)).Status);
            var paused = await channels.GetAsync(channel.Value, ct);
            Assert.IsNotNull(paused);
            Assert.AreEqual("paused", paused.Status);
            Assert.AreEqual(input.ChannelName, paused.ChannelName);
            await Assert.ThrowsExactlyAsync<ChannelUnavailableException>(() => tasks.InsertAsync(insert, ct));
            var current = stale with { ExpectedUpdateTime = paused.UpdateTime, Status = "paused" };
            Assert.AreEqual(WriteStatus.Applied, (await channels.SaveChannelAsync(channel, current, ct)).Status);
            Assert.AreEqual(WriteStatus.Conflict, (await channels.SaveChannelAsync(channel, current, ct)).Status);
            Assert.AreEqual(WriteStatus.Conflict, (await channels.DeleteChannelAsync(channel.Value, ct)).Status);
            Assert.AreEqual(WriteStatus.Applied, (await channels.SaveChannelAsync(channel, input with { Status = "retired" }, ct)).Status);
            Assert.IsFalse(await channels.UpdateStatusAsync(channel.Value, "active", ct));
            await Assert.ThrowsExactlyAsync<ChannelUnavailableException>(() => tasks.InsertAsync(insert, ct));
            await DeleteTaskAsync(connectionString, task.Value);
            task = null;
            Assert.AreEqual(WriteStatus.Applied, (await channels.DeleteChannelAsync(channel.Value, ct)).Status);
            channel = null;
            await Assert.ThrowsExactlyAsync<ChannelUnavailableException>(() => tasks.InsertAsync(insert, ct));
        }
        finally
        {
            if (task.HasValue) await DeleteTaskAsync(connectionString, task.Value);
            if (channel.HasValue) await channels.DeleteChannelAsync(channel.Value, ct);
            if (child.HasValue) await channels.DeleteCategoryAsync(child.Value, ct);
            await channels.DeleteCategoryAsync(root, ct);
        }
    }

    /// <summary>
    ///     校验渠道状态条件更新的真实写入；结束时恢复原状态，避免污染后续 Live 用例。
    /// </summary>
    [TestMethod]
    public async Task ChannelRepositoryPausesAndResumes()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("channel_category", "channel");
        await using var provider = BuildProvider(connectionString);

        var channels = provider.GetRequiredService<IChannelRepository>();
        var channel = await RepositoryFixture.RequireChannelAsync(channels);
        var original = channel.Status;
        Assert.IsTrue(original is "active" or "paused", "仅允许暂停或恢复可还原的测试渠道。");
        try
        {
            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Id, "paused", CancellationToken.None));
            Assert.AreEqual("paused", (await channels.GetAsync(channel.Id, CancellationToken.None))?.Status);

            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Id, "active", CancellationToken.None));
            Assert.AreEqual("active", (await channels.GetAsync(channel.Id, CancellationToken.None))?.Status);
        }
        finally
        {
            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Id, original, CancellationToken.None), "未能恢复测试渠道状态。");
        }
    }

    /// <summary>
    ///     校验任务条件更新：pushing → pushed → cancelled，并验证已取消任务不能再次取消。
    /// </summary>
    [TestMethod]
    public async Task TaskRepositoryCancelsOnlyFromNonTerminalState()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("channel_category", "channel", "sys_task");
        await using var provider = BuildProvider(connectionString);

        var channels = provider.GetRequiredService<IChannelRepository>();
        var channel = await RepositoryFixture.RequireChannelAsync(channels);

        var tasks = provider.GetRequiredService<ITaskRepository>();
        var token = $"live-{Guid.NewGuid():N}";
        var inserted = await tasks.InsertAsync(
            new SysTaskInsert(
                Guid.NewGuid(),
                "channel_round",
                $$"""{"channel_id":{{channel.Id}},"round_type":"list","batch_limit":1}""",
                "pushing",
                $$"""{"dispatch_token":"{{token}}","fail_count":0}"""),
            CancellationToken.None);

        try
        {
            Assert.AreEqual("pushing", (await tasks.GetAsync(inserted.Id, CancellationToken.None))?.Status);
            Assert.IsTrue(await tasks.TryMarkPushedAsync(inserted.Id, token, CancellationToken.None));
            Assert.AreEqual("pushed", (await tasks.GetAsync(inserted.Id, CancellationToken.None))?.Status);

            Assert.IsTrue(await tasks.TryCancelAsync(inserted.Id, "live cancel", CancellationToken.None));
            Assert.AreEqual("cancelled", (await tasks.GetAsync(inserted.Id, CancellationToken.None))?.Status);
            Assert.IsFalse(await tasks.TryCancelAsync(inserted.Id, "again", CancellationToken.None));
        }
        finally
        {
            await DeleteTaskAsync(connectionString, inserted.Id);
        }
    }

    /// <summary>
    ///     校验 running 任务的条件重派：新 token 生效、fail_count 加一、未知键保留，
    ///     旧 token 的迟到写入被拒绝（issue-tracker S 的回归用例）。
    /// </summary>
    [TestMethod]
    public async Task TaskRepositoryRedispatchesRunningTaskWithNewToken()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("sys_task");
        await using var provider = BuildProvider(connectionString);
        var tasks = provider.GetRequiredService<ITaskRepository>();

        var oldNodeId = Guid.NewGuid();
        var newNodeId = Guid.NewGuid();
        var oldToken = $"live-{Guid.NewGuid():N}";
        var newToken = $"live-{Guid.NewGuid():N}";
        // task_detail 无外键，channel_id 只是 JSON 内容；本用例不依赖渠道夹具。
        var inserted = await tasks.InsertAsync(
            new SysTaskInsert(
                oldNodeId,
                "channel_round",
                """{"channel_id":999999,"round_type":"list","batch_limit":1}""",
                "running",
                $$"""{"dispatch_token":"{{oldToken}}","fail_count":1,"last_error":"stale","test_keep":"node-value"}"""),
            CancellationToken.None);

        try
        {
            // 重派只轮换归属和代次，不能把其他批次的参数写进当前任务。
            Assert.IsFalse(await tasks.TryRedispatchAsync(inserted with
            {
                TaskDetailJson = """{"channel_id":999999,"round_type":"list","batch_limit":2}""",
            }, newNodeId, newToken, CancellationToken.None));
            Assert.IsTrue(await tasks.TryRedispatchAsync(
                inserted,
                newNodeId,
                newToken,
                CancellationToken.None));

            var updated = await tasks.GetAsync(inserted.Id, CancellationToken.None);
            Assert.IsNotNull(updated);
            Assert.AreEqual("pushing", updated.Status);
            Assert.AreEqual(newNodeId, updated.NodeId);
            using var extra = JsonDocument.Parse(updated.ExtraJson);
            Assert.AreEqual(newToken, extra.RootElement.GetProperty("dispatch_token").GetString());
            Assert.AreEqual(2, extra.RootElement.GetProperty("fail_count").GetInt32());
            Assert.IsFalse(extra.RootElement.TryGetProperty("last_error", out _), "重派应清除 last_error");
            Assert.AreEqual("node-value", extra.RootElement.GetProperty("test_keep").GetString());

            // 旧 token 的迟到写入必须被拒绝：状态停留在 pushing，不被旧代次推进。
            Assert.IsFalse(await tasks.TryMarkPushedAsync(inserted.Id, oldToken, CancellationToken.None));
            Assert.AreEqual("pushing", (await tasks.GetAsync(inserted.Id, CancellationToken.None))!.Status);
        }
        finally
        {
            await DeleteTaskAsync(connectionString, inserted.Id);
        }
    }

    /// <summary>
    ///     校验 running 任务达失败上限可收敛为 abandoned；终态任务拒绝放弃与重派且状态不变。
    /// </summary>
    [TestMethod]
    public async Task TaskRepositoryAbandonsRunningTaskAndRejectsTerminal()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("sys_task");
        await using var provider = BuildProvider(connectionString);
        var tasks = provider.GetRequiredService<ITaskRepository>();

        var running = await tasks.InsertAsync(
            new SysTaskInsert(
                Guid.NewGuid(),
                "channel_round",
                """{"channel_id":999999,"round_type":"list","batch_limit":1}""",
                "running",
                $$"""{"dispatch_token":"live-{{Guid.NewGuid():N}}","fail_count":3}"""),
            CancellationToken.None);
        // 第二次插入或后续断言失败时，仍需清理已成功创建的任务。
        long? succeededId = null;
        try
        {
            var succeeded = await tasks.InsertAsync(
                new SysTaskInsert(
                    Guid.NewGuid(),
                    "channel_round",
                    """{"channel_id":999999,"round_type":"list","batch_limit":1}""",
                    "success",
                    $$"""{"dispatch_token":"live-{{Guid.NewGuid():N}}","fail_count":0}"""),
                CancellationToken.None);
            succeededId = succeeded.Id;

            Assert.IsTrue(await tasks.TryAbandonAsync(running, "fail limit", CancellationToken.None));
            Assert.AreEqual("abandoned", (await tasks.GetAsync(running.Id, CancellationToken.None))!.Status);

            // 终态不再是对账对象：放弃与重派都必须拒绝，且不改变状态。
            Assert.IsFalse(await tasks.TryAbandonAsync(succeeded, "again", CancellationToken.None));
            Assert.IsFalse(await tasks.TryRedispatchAsync(
                succeeded,
                Guid.NewGuid(),
                $"live-{Guid.NewGuid():N}",
                CancellationToken.None));
            Assert.AreEqual("success", (await tasks.GetAsync(succeeded.Id, CancellationToken.None))!.Status);
        }
        finally
        {
            await DeleteTaskAsync(connectionString, running.Id);
            if (succeededId.HasValue) await DeleteTaskAsync(connectionString, succeededId.Value);
        }
    }

    /// <summary>真实库内竞争同一失败任务。渠道停用、渠道冲突和过期代次都不能改写原任务。</summary>
    [TestMethod]
    public async Task ManualRetryClaimsOnlyOneAttemptAndProtectsTheNextFailure()
    {
        var connectionString = await RepositoryFixture.RequireTablesAsync("channel_category", "channel", "sys_task", "data_source");
        await using var provider = BuildProvider(connectionString);
        var channels = provider.GetRequiredService<IChannelRepository>();
        var tasks = provider.GetRequiredService<ITaskRepository>();
        var ct = CancellationToken.None;
        var category = new CategoryInput(null, $"retry-{Guid.NewGuid():N}", 0, "active");
        var root = (await channels.SaveCategoryAsync(null, category, ct)).Id!.Value;
        long? channel = null;
        var ids = new List<long>();
        try
        {
            var input = new ChannelInput(root, "重试", "feed", "feed", "skip", null, "active", "{}", "{}");
            channel = (await channels.SaveChannelAsync(null, input, ct)).Id!.Value;
            var insert = new SysTaskInsert(Guid.NewGuid(), "channel_round",
                JsonSerializer.Serialize(new { channel_id = channel.Value, round_type = "list", batch_limit = 2 }),
                "push_failed", """{"dispatch_token":"old","fail_count":3,"last_error":"断开","retained":true}""", channel);
            var before = await tasks.GetDatabaseUtcNowAsync(ct);
            var failed = await tasks.InsertAsync(insert, ct);
            ids.Add(failed.Id);
            var after = await tasks.GetDatabaseUtcNowAsync(ct);
            Assert.AreEqual(DateTimeKind.Utc, after.Kind);
            Assert.IsTrue(before <= failed.CreateTime && failed.CreateTime <= after);
            Assert.IsFalse((await tasks.FindStaleAsync(failed.UpdateTime, 100, ct)).Any(t => t.Id == failed.Id));
            var node = failed.NodeId;
            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Value, "paused", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(failed, node, "paused", ct, manual: true));
            Assert.IsTrue(await channels.UpdateStatusAsync(channel.Value, "active", ct));
            await Assert.ThrowsExactlyAsync<ChannelUnavailableException>(() =>
                tasks.InsertAsync(insert with { Status = "running" }, ct));
            // 新版禁止重复建单。直接模拟升级前已存在的冲突，重派仍须保护同渠道在途任务。
            await using var legacy = new NpgsqlConnection(connectionString);
            await legacy.OpenAsync(ct);
            await using var seed = new NpgsqlCommand("""
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                SELECT node_id,task_type,task_detail,'running',extra FROM sys_task WHERE id=@failed RETURNING id
                """, legacy);
            seed.Parameters.AddWithValue("failed", failed.Id);
            var otherId = (long)(await seed.ExecuteScalarAsync(ct))!;
            ids.Add(otherId);
            var other = await tasks.GetAsync(otherId, ct);
            Assert.IsNotNull(other);
            Assert.IsFalse(await tasks.TryRedispatchAsync(failed, node, "busy", ct, manual: true));
            Assert.IsFalse(await tasks.TryRedispatchAsync(failed, node, "auto", ct));
            Assert.AreEqual(failed.ExtraJson, (await tasks.GetAsync(failed.Id, ct))!.ExtraJson);
            Assert.IsTrue(await tasks.TryCancelAsync(other.Id, "释放测试渠道", ct));

            var claims = await Task.WhenAll(
                tasks.TryRedispatchAsync(failed, node, "first", ct, manual: true),
                tasks.TryRedispatchAsync(failed, node, "second", ct, manual: true));
            Assert.AreEqual(1, claims.Count(applied => applied));
            var token = claims[0] ? "first" : "second";
            var current = await tasks.GetAsync(failed.Id, ct);
            Assert.IsNotNull(current);
            Assert.AreEqual("pushing", current.Status);
            Assert.AreEqual(failed.TaskDetailJson, current.TaskDetailJson);
            Assert.AreEqual(failed.CreateTime, current.CreateTime);
            using var extra = JsonDocument.Parse(current.ExtraJson);
            Assert.AreEqual(token, extra.RootElement.GetProperty("dispatch_token").GetString());
            Assert.AreEqual(3, extra.RootElement.GetProperty("fail_count").GetInt32());
            Assert.IsTrue(extra.RootElement.GetProperty("retained").GetBoolean());
            Assert.IsFalse(extra.RootElement.TryGetProperty("last_error", out _));
            Assert.IsFalse(await tasks.TryMarkPushedAsync(failed.Id, "old", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(current, node, "running", ct, manual: true));

            // 即使又回到相同失败状态，旧扫描也不能放弃或重派新的代次。
            Assert.IsTrue(await tasks.TryMarkPushFailedAsync(failed.Id, token, "再次失败", ct));
            Assert.IsFalse(await tasks.TryAbandonAsync(failed, "过期扫描", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(failed, node, "late", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(failed, node, "duplicate", ct, manual: true));
            var next = await tasks.GetAsync(failed.Id, ct);
            Assert.IsNotNull(next);
            Assert.AreEqual("push_failed", next.Status);
            Assert.IsTrue(await tasks.TryRedispatchAsync(next, node, "next", ct, manual: true));
        }
        finally
        {
            foreach (var id in ids) await DeleteTaskAsync(connectionString, id);
            if (channel.HasValue) await channels.DeleteChannelAsync(channel.Value, ct);
            await channels.DeleteCategoryAsync(root, ct);
        }
    }

    /// <summary>只构建 DI 容器，不启动 hosted service，避免调度循环访问真实库。</summary>
    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminServices(configuration);
        return services.BuildServiceProvider();
    }

    /// <summary>清理 Live 测试插入的任务，避免 sys_task 持续增长。</summary>
    private static async Task DeleteTaskAsync(string connectionString, long taskId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("DELETE FROM sys_task WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", taskId);
        await command.ExecuteNonQueryAsync();
    }
}
