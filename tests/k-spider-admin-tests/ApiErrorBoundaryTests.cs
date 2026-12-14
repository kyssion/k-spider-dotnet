using System.Net;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>
///     API 异常边界 HTTP 行为测试：数据库异常与未处理异常都返回稳定 JSON，不泄露内部细节。
/// </summary>
[TestClass]
public sealed class ApiErrorBoundaryTests
{
    [TestMethod]
    public async Task DatabaseExceptionReturnsStableJsonWithoutDetails()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        harness.Channels.QueryException = new KDbException(
            "database unreachable", new InvalidOperationException("secret-internal-detail"));

        var response = await harness.Client.GetAsync("/api/channels");

        Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var error = System.Text.Json.JsonDocument.Parse(body);
        Assert.AreEqual("database_error", error.RootElement.GetProperty("error").GetString());
        Assert.IsFalse(body.Contains("secret-internal-detail", StringComparison.Ordinal), "不得泄露内部异常消息");
        Assert.IsFalse(body.Contains("StackTrace", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task UnhandledExceptionReturnsInternalErrorWithoutDetails()
    {
        await using var harness = await AdminApiHarness.StartAsync();
        harness.Channels.QueryException = new InvalidOperationException("secret-internal-detail");

        var response = await harness.Client.GetAsync("/api/channels");

        Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var error = System.Text.Json.JsonDocument.Parse(body);
        Assert.AreEqual("internal_error", error.RootElement.GetProperty("error").GetString());
        Assert.IsFalse(body.Contains("secret-internal-detail", StringComparison.Ordinal), "不得泄露内部异常消息");
    }
}
