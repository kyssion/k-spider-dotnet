using System.Net;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>
///     渠道启停 HTTP 行为测试：暂停/恢复的状态码、幂等、退役冲突与调度可见性。
/// </summary>
/// <remarks>
///     对应规格 0003 的验收标准；用户系统移除后请求匿名发送（ADR 0014）。
///     页面二次确认与展示由 web E2E 覆盖，本类只测服务端行为。
/// </remarks>
[TestClass]
public sealed class ChannelApiTests
{
    [TestMethod]
    public async Task PauseActiveChannelStopsScheduling()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        var channel = SeedChannel(harness, "active");

        var response = await harness.PostJsonAsync($"/api/channels/{channel.Id}/pause");

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        Assert.AreEqual("paused", (await harness.Channels.GetAsync(channel.Id, default))!.Status);
        // 暂停后调度读取不再包含该渠道：不再派发新任务。
        var schedulable = await harness.Channels.ListActiveForSchedulingAsync(default);
        Assert.IsFalse(schedulable.Any(item => item.Id == channel.Id));
    }

    [TestMethod]
    public async Task PauseIsIdempotent()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        var channel = SeedChannel(harness, "active");

        var first = await harness.PostJsonAsync($"/api/channels/{channel.Id}/pause");
        var second = await harness.PostJsonAsync($"/api/channels/{channel.Id}/pause");

        Assert.AreEqual(HttpStatusCode.NoContent, first.StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, second.StatusCode);
        Assert.AreEqual("paused", (await harness.Channels.GetAsync(channel.Id, default))!.Status);
    }

    [TestMethod]
    public async Task ResumeRestoresActive()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        var channel = SeedChannel(harness, "paused");

        var response = await harness.PostJsonAsync($"/api/channels/{channel.Id}/resume");

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        Assert.AreEqual("active", (await harness.Channels.GetAsync(channel.Id, default))!.Status);
        var schedulable = await harness.Channels.ListActiveForSchedulingAsync(default);
        Assert.IsTrue(schedulable.Any(item => item.Id == channel.Id));
    }

    [TestMethod]
    public async Task PauseUnknownChannelReturns404()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        var response = await harness.PostJsonAsync("/api/channels/999/pause");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        using var body = await AdminApiHarness.ReadJsonAsync(response);
        Assert.AreEqual("not_found", body.RootElement.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task PauseRetiredChannelReturns409()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        var channel = SeedChannel(harness, "retired");

        var response = await harness.PostJsonAsync($"/api/channels/{channel.Id}/pause");

        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        using var body = await AdminApiHarness.ReadJsonAsync(response);
        Assert.AreEqual("conflict", body.RootElement.GetProperty("error").GetString());
        Assert.AreEqual("retired", (await harness.Channels.GetAsync(channel.Id, default))!.Status);
    }

    private static ChannelRecord SeedChannel(AdminApiHarness harness, string status)
    {
        var now = DateTime.UtcNow;
        var channel = new ChannelRecord(
            1,
            1,
            "channel-1",
            "test.source",
            "test.detail",
            "overwrite",
            null,
            """{"enabled":true,"interval_seconds":60}""",
            status,
            "{}",
            now,
            now);
        harness.Channels.Seed(channel);
        return channel;
    }
}
