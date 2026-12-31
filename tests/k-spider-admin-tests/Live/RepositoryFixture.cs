using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>直连仓储的用例只检查当前场景所需的表和联调数据，不能替调用方建表或写入种子。</summary>
internal static class RepositoryFixture
{
    /// <summary>按连接串的搜索路径检查依赖。仅测试任务状态迁移的场景无需准备业务表。</summary>
    internal static async Task<string> RequireTablesAsync(params string[] tables)
    {
        var source = LiveDatabase.RequireConnectionString();
        await using var connection = new NpgsqlConnection(source);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT string_agg(name, ', ') FROM unnest(@tables) AS t(name)
            WHERE to_regclass(name) IS NULL
            """, connection);
        command.Parameters.AddWithValue("tables", tables);
        if (await command.ExecuteScalarAsync() is string missing)
        {
            Assert.Fail($"仓储 Live 缺少表 {missing}，请核对测试库搜索路径及 db 下的建表脚本。");
        }
        return source;
    }

    /// <summary>分类路径与分类内名称共同定位联调渠道。同名渠道或首页其他记录均不可替代夹具。</summary>
    internal static async Task<ChannelRecord> RequireChannelAsync(IChannelRepository channels)
    {
        var categories = await channels.ListCategoriesAsync(CancellationToken.None);
        var matches = categories.Where(item => item.Path == "test-site").ToArray();
        Assert.HasCount(1, matches, "仓储 Live 需要唯一的 test-site 分类，请按 scripts/lib/rehearsal.sh 准备联调夹具。");
        var query = new ChannelQuery(1, 100, matches[0].Id);
        const string missing = "仓储 Live 的 test-site 分类下缺少“测试渠道”夹具。";
        while (true)
        {
            var page = await channels.QueryAsync(query, CancellationToken.None);
            Assert.IsTrue(page.Items.Count > 0, missing);
            var channel = page.Items.SingleOrDefault(item => item.CategoryId == query.CategoryId && item.ChannelName == "测试渠道");
            // 其他夹具可能先于测试渠道写入，不能只查第一页。
            if (channel is not null || (long)query.Page * query.PageSize >= page.Total)
            {
                Assert.IsNotNull(channel, missing);
                return channel;
            }
            query = query with { Page = query.Page + 1 };
        }
    }
}
