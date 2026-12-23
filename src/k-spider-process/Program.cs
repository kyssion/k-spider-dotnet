using KSpider.Process;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

if (!BatchOptions.TryParse(args, out var batch))
{
    Console.Error.WriteLine("用法：k-spider-process [--limit 1..1000] [--replay 起始详情ID 结束详情ID]");
    return 1;
}

// 不将重放范围混入宿主参数，也不使用开发库的隐式连接串。
var config = Host.CreateApplicationBuilder().Configuration.AddEnvironmentVariables("K_SPIDER__").Build();
var connection = config["Database:ConnectionString"];
if (string.IsNullOrWhiteSpace(connection))
{
    Console.Error.WriteLine("请配置 Database:ConnectionString");
    return 1;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
try
{
    var result = await new ArticleRepository(connection).RunAsync(batch, stop.Token);
    Console.WriteLine($"文章加工成功 {result.Succeeded} 条，失败 {result.Failed} 条，末条详情 ID {result.LastId}");
    return result.Failed == 0 ? 0 : 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("加工已取消");
    return 1;
}
catch (Exception ex)
{
    // 配置和数据库异常可能携带连接信息，不输出原始异常。
    Console.Error.WriteLine($"加工未完成（{ex.GetType().Name}）");
    return 1;
}
