using KSpider.Crawler.Adapter;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>目录同步失败属于存储故障，不消耗采集重试次数。</summary>
/// <param name="message">不含连接参数的错误说明。</param>
/// <param name="innerException">底层错误，仅供内部诊断。</param>
public sealed class KDbException(string message, Exception innerException) : Exception(message, innerException)
{
    /// <summary>只有提交前发生错误且回滚已确认，才能把写入失败归到某一页。</summary>
    internal bool RolledBack { get; init; }
}

/// <summary>单次发布已验证的代码清单，返回实际新增或更新的条数。</summary>
public interface IAdapterCatalog
{
    /// <summary>必须保证整批原子提交，不得用本节点的清单清空其他节点的记录。</summary>
    Task<int> SynchronizeAsync(IReadOnlyList<AdapterMetadata> entries, CancellationToken cancellationToken);
}

/// <summary>复用既有业务表，按全局稳定编码做条件更新，不隐式变更历史角色。</summary>
/// <param name="connectionString">部署环境提供的业务库连接，不记录到日志。</param>
public sealed class PostgresAdapterCatalog(string? connectionString) : IAdapterCatalog
{
    private const string Upsert = """
        INSERT INTO crawler_adapter AS current_adapter (code, type, name, parser_code, description)
        VALUES (@code, @type, @name, @parser, @description::text)
        ON CONFLICT (code) DO UPDATE
        SET name=EXCLUDED.name, parser_code=EXCLUDED.parser_code,
            description=EXCLUDED.description, update_time=now()
        WHERE current_adapter.type=EXCLUDED.type
          AND (current_adapter.name, current_adapter.parser_code, current_adapter.description)
              IS DISTINCT FROM (EXCLUDED.name, EXCLUDED.parser_code, EXCLUDED.description)
        """;

    /// <inheritdoc />
    public async Task<int> SynchronizeAsync(IReadOnlyList<AdapterMetadata> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();
        if (entries.Count == 0)
        {
            return 0;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("有适配器需要同步，请配置 Database:ConnectionString");
        }

        try
        {
            await using var db = new DataConnection(new DataOptions().UsePostgreSQL(connectionString));
            await using var transaction = await db.BeginTransactionAsync(cancellationToken);
            var changed = 0;
            try
            {
                foreach (var entry in entries)
                {
                    var affected = await db.ExecuteAsync(Upsert, cancellationToken,
                        new DataParameter("code", entry.Code),
                        new DataParameter("type", entry.Type),
                        new DataParameter("name", entry.Name),
                        new DataParameter("parser", entry.ParserCode),
                        new DataParameter("description", entry.Description));
                    if (affected == 0)
                    {
                        // 条件更新未命中时冲突行仍被锁住，区分无变化与跨版本角色冲突。
                        var role = await db.ExecuteAsync<string>(
                            "SELECT type FROM crawler_adapter WHERE code=@code",
                            cancellationToken, new DataParameter("code", entry.Code));
                        if (role != entry.Type)
                        {
                            throw new AdapterRoleConflictException(entry.Code);
                        }
                    }
                    changed += affected;
                }
            }
            catch (Exception error)
            {
                await transaction.RollbackAfterFailureAsync(error);
                throw;
            }
            // 提交拒写时事务可能已由服务端结束，保留原始错误供启动日志分类。
            await transaction.CommitAsync(cancellationToken);
            return changed;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or AdapterRoleConflictException))
        {
            throw new KDbException("同步适配器目录失败", exception);
        }
    }
}

/// <summary>目录中同码角色冲突属于定义错误，禁止把 source 改成 detail 或反向覆盖。</summary>
/// <param name="code">冲突的适配器编码。</param>
public sealed class AdapterRoleConflictException(string code)
    : InvalidOperationException($"适配器 {code} 的类型与目录冲突，请使用独立编码");
