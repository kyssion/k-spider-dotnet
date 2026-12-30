using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly string[] InvalidJobFilters = ["id=0", "page=-1", "pageSize=101", "kind=other", "status=active"];

    /// <summary>同一意图并发与回执丢失后的重试均不得创建第二条或重置已提交进度。</summary>
    [TestMethod]
    public Task ReplayRetriesKeepOneJobWithoutResettingProgress() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        var request = new ReplayRequest(2, 9, Guid.NewGuid());
        async Task<long> SubmitAsync(ReplayRequest body)
        {
            using var response = await client.PostAsJsonAsync("/api/article-jobs", body, ct);
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<Dictionary<string, long>>(ct);
            return result!["id"];
        }

        var ids = await Task.WhenAll(SubmitAsync(request), SubmitAsync(request));
        Assert.AreEqual(ids[0], ids[1]);
        await using var progress = new NpgsqlCommand("UPDATE sys_article_job SET last_id=5,status='paused'", db);
        Assert.AreEqual(1, await progress.ExecuteNonQueryAsync(ct));
        Assert.AreEqual(ids[0], await SubmitAsync(request));
        using var conflict = await client.PostAsJsonAsync("/api/article-jobs", request with { ToId = 10 }, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        using var empty = await client.PostAsJsonAsync("/api/article-jobs", request with { RequestId = Guid.Empty }, ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, empty.StatusCode);
        var saved = (await client.GetFromJsonAsync<ArticleJobView[]>("/api/article-jobs", ct))!.Single();
        Assert.AreEqual(5L, saved.LastId);
        Assert.AreEqual("paused", saved.Status);
        Assert.AreNotEqual(ids[0], await SubmitAsync(request with { RequestId = Guid.NewGuid() }));
        var legacy = request with { RequestId = null };
        Assert.AreNotEqual(await SubmitAsync(legacy), await SubmitAsync(legacy));
    });

    /// <summary>高频心跳不挤出重放，恢复仅允许一个请求推进且不得丢失上批计数。</summary>
    [TestMethod]
    public Task ReplayHistoryAndAtomicResume() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id,succeeded,skipped,storage_failures,last_error)
                VALUES ('replay','paused',5,20,8,3,1,5,'重放存储失败'),('replay','completed',1,2,2,2,0,0,NULL);
            INSERT INTO sys_article_job(kind,status,from_id,to_id,create_time,next_attempt_at,storage_failures)
                VALUES ('replay','queued',21,22,now()-interval '1 hour',now()+interval '1 minute',1);
            INSERT INTO sys_article_job(kind,status,pending_count) SELECT 'incremental','completed',0 FROM generate_series(1,101);
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        const string history = "/api/article-jobs/history?";
        var second = await client.GetFromJsonAsync<PageResponse<ArticleJobView>>(history + "kind=replay&pageSize=2&page=2", ct);
        Assert.AreEqual(3L, second!.Total);
        Assert.AreEqual(1L, second.Items.Single().Id);
        var data = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.AreEqual(1L, data!.PausedJobs);
        Assert.AreEqual(1L, data.RetryingJobs);
        Assert.IsNotNull(data.OldestQueuedAt);
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("已暂停", StringComparison.Ordinal)));
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("等待重试", StringComparison.Ordinal)));
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("长时间未完成", StringComparison.Ordinal)));
        foreach (var invalid in InvalidJobFilters)
        {
            using var response = await client.GetAsync(history + invalid, ct);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var absent = await client.PostAsync("/api/article-jobs/999/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NotFound, absent.StatusCode);
        var responses = await Task.WhenAll(client.PostAsync("/api/article-jobs/1/resume", null, ct),
            client.PostAsync("/api/article-jobs/1/resume", null, ct));
        using var success = responses.Single(r => r.StatusCode == HttpStatusCode.NoContent);
        using var conflict = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        var result = await client.GetFromJsonAsync<PageResponse<ArticleJobView>>(history + "kind=replay&status=queued&id=1", ct);
        var job = result!.Items.Single();
        Assert.AreEqual((8L, 3L, 1L, 0), (job.LastId, job.Succeeded, job.Skipped!.Value, job.StorageFailures));
        Assert.IsNull(job.LastError);
        Assert.IsNull(job.NextAttemptAt);
    });
}
