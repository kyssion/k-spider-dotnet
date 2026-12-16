using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;

namespace KSpider.Crawler.Engine;

/// <summary>一轮包含列表发现与有界回填。网络、解析、存储三个阶段均保留取消检查点。</summary>
internal sealed class RoundEngine(ChannelBindings bindings, HttpGateway gateway, RoundRepository repository)
{
    internal async Task RunAsync(Dispatch task, CancellationToken ct)
    {
        var round = await repository.LoadAsync(task, ct);
        var (list, parser) = bindings.List(round);
        var page = await gateway.GetAsync(list.Address, ct);
        ct.ThrowIfCancellationRequested();
        var rows = parser.ReadList(page);
        await repository.SaveListAsync(round, list.KeyPrefix, rows, ct);

        // 存量待办也参与回填，避免列表滚动后丢失上轮中断的资源。
        long afterId = 0;
        var incomplete = false;
        for (var index = 0; index < round.Limit; index++)
        {
            ct.ThrowIfCancellationRequested();
            var source = await repository.TakeAsync(round, ct, afterId);
            if (source is null)
            {
                break;
            }

            // 只向前推进，即使某条记录在长任务中到达重试时间，也留给下一轮。
            afterId = source.Id;
            var (detail, validator) = bindings.Detail(source.Detail);
            try
            {
                var address = detail.GetAddress(source.Raw);
                var raw = await gateway.GetAsync(address, ct);
                ct.ThrowIfCancellationRequested();
                validator.ValidateDetail(raw);
                await repository.SaveDetailAsync(task, source, address, raw, ct);
            }
            catch (InvalidDataException ex)
            {
                // 单条内容异常不阻塞后续稿件，批末仍向调度服务报告本轮未全部完成。
                await repository.FailAsync(task, source, Describe(ex), ct);
                incomplete = true;
            }
            catch (HttpRequestException ex)
            {
                // 主机级错误需要立即停止，不为同批未发出的请求记失败。
                await repository.FailAsync(task, source, Describe(ex), ct);
                throw;
            }
        }
        if (incomplete)
        {
            throw new InvalidDataException("本轮存在未完成的详情");
        }
    }

    /// <summary>对外错误只包含阶段和状态码，避免响应、请求参数或数据库连接信息进入日志。</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => $"来源响应 HTTP {(int)status}",
        HttpRequestException => "来源连接异常、响应超限或冷却中",
        InvalidDataException => "页面缺失或内容无效",
        KDbException => "数据库操作失败",
        InvalidOperationException => "渠道、任务或适配器配置不可用",
        _ => "采集执行异常",
    };
}
