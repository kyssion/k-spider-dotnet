using KSpider.Admin.Repository.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>用独立库表复现同名渠道与跨页夹具，不能为验证前置检查而改动外部联调数据。</summary>
    [TestMethod]
    public Task RepositoryFixtureRejectsUnrelatedChannelsAndFindsLaterPages() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var channels = services.GetRequiredService<IChannelRepository>();
        var missing = await Assert.ThrowsExactlyAsync<AssertFailedException>(() => RepositoryFixture.RequireChannelAsync(channels));
        StringAssert.Contains(missing.Message, "test-site");

        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('其他','other'), ('联调','test-site');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            VALUES (1,'测试渠道','other.list','other.detail');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            SELECT 2, '占位' || i, 'test.list', 'test.detail' FROM generate_series(1,100) i;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var unrelated = await Assert.ThrowsExactlyAsync<AssertFailedException>(() => RepositoryFixture.RequireChannelAsync(channels));
        StringAssert.Contains(unrelated.Message, "测试渠道");

        await using var insert = new NpgsqlCommand("""
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            VALUES (2,'测试渠道','test.list','test.detail') RETURNING id
            """, db);
        var id = (long)(await insert.ExecuteScalarAsync(ct))!;
        var fixture = await RepositoryFixture.RequireChannelAsync(channels);
        Assert.AreEqual(id, fixture.Id);
        Assert.AreEqual(2L, fixture.CategoryId);
    });
}
