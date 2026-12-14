using System.Net;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>
///     安全边界 HTTP 行为测试：匿名访问、安全头与 SPA/API 边界。
/// </summary>
/// <remarks>
///     用户系统已按 ADR 0014 移除：业务 API 与静态资源匿名可访问；
///     安全响应头与「/api 未命中返回 404 而非 SPA」的边界仍然有效。
/// </remarks>
[TestClass]
public sealed class SecurityApiTests
{
    [TestMethod]
    public async Task BusinessApiIsAnonymous()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        var channels = await harness.Client.GetAsync("/api/channels");
        var overview = await harness.Client.GetAsync("/api/overview");

        Assert.AreEqual(HttpStatusCode.OK, channels.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, overview.StatusCode);
    }

    [TestMethod]
    public async Task UnknownApiPathReturns404NotSpa()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        var response = await harness.Client.GetAsync("/api/no-such-endpoint");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        using var body = await AdminApiHarness.ReadJsonAsync(response);
        Assert.AreEqual("not_found", body.RootElement.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task AllResponsesCarrySecurityHeaders()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        // 成功响应与错误响应都必须带安全头。
        var ok = await harness.Client.GetAsync("/api/channels");
        var notFound = await harness.Client.GetAsync("/api/no-such-endpoint");

        foreach (var response in new[] { ok, notFound })
        {
            Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.AreEqual("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.AreEqual("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        }
    }

    [TestMethod]
    public async Task StaticAssetsAreAnonymous()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        var response = await harness.Client.GetAsync("/index.html");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [TestMethod]
    public async Task SpaRouteServesIndexAnonymously()
    {
        await using var harness = await AdminApiHarness.StartAsync();

        // 用户系统移除后，前端路由由 SPA 匿名承载（ADR 0014）。
        var response = await harness.Client.GetAsync("/channels");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
