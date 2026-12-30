using System.Data.Common;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     PostgreSQL 仓储公共连接与异常处理。
/// </summary>
/// <remarks>
///     每次操作创建独立连接并在结束时释放；取消异常原样透传，其余数据库异常统一包成
///     <see cref="KDbException" />，让上层能区分数据库故障与业务失败。
/// </remarks>
internal abstract class PostgresRepositoryBase
{
    private readonly IAdminDbConnectionFactory _connectionFactory;

    /// <summary>
    ///     注入连接工厂。
    /// </summary>
    /// <param name="connectionFactory">连接工厂。</param>
    protected PostgresRepositoryBase(IAdminDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <summary>
    ///     在独立连接上执行数据库操作。
    /// </summary>
    /// <typeparam name="T">返回值类型。</typeparam>
    /// <param name="action">数据库操作。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    protected async Task<T> ExecuteAsync<T>(
        Func<DataConnection, Task<T>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = _connectionFactory.Create();
            return await action(connection);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ChannelUnavailableException or NodeFullException)
        {
            throw;
        }
        catch (KDbException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new KDbException("数据库操作失败", exception);
        }
    }

    /// <summary>业务失败显式回滚。提交阶段服务端可能已结束事务，交给驱动释放，保留原始拒写或失联异常。</summary>
    protected static async Task<T> InTransactionAsync<T>(DataConnection db, Func<DataConnection, Task<T>> action,
        CancellationToken ct, System.Data.IsolationLevel? isolation = null)
    {
        await using var transaction = isolation.HasValue
            ? await db.BeginTransactionAsync(isolation.Value, ct)
            : await db.BeginTransactionAsync(ct);
        T result;
        try
        {
            result = await action(db);
        }
        catch (Exception error)
        {
            await transaction.RollbackAfterFailureAsync(error);
            throw;
        }

        await transaction.CommitAsync(ct);
        return result;
    }

    /// <summary>
    ///     执行不返回值的数据库操作。
    /// </summary>
    /// <param name="action">数据库操作。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    protected async Task<int> ExecuteAsync(
        Func<DataConnection, Task<int>> action,
        CancellationToken cancellationToken)
    {
        return await ExecuteAsync<int>(action, cancellationToken);
    }

    /// <summary>
    ///     创建命名参数；SQL 中统一使用 <c>@name</c> 引用。
    /// </summary>
    protected static DataParameter Parameter(string name, object? value)
    {
        return new DataParameter(name, value);
    }

    /// <summary>总数与当页必须在同一条语句内读取。排序只用投影中的唯一列名，筛选值全部参数化。</summary>
    protected Task<PageResult<T>> QueryPageAsync<T>(
        PageWindow window, string columns, string fromAndWhere, string orderBy,
        Func<DbDataReader, T> read, IReadOnlyList<DataParameter> filters, CancellationToken ct) where T : class
    {
        // 计数与有序取页各自选索引。页外层再次排序只涉及本页，不能依赖连接保留子查询的顺序。
        var sql = $"""
            SELECT page.*, totals.total FROM (SELECT count(*) AS total FROM {fromAndWhere}) totals
            LEFT JOIN (
                SELECT {columns} FROM {fromAndWhere}
                ORDER BY {orderBy}
                LIMIT @limit::int OFFSET @offset::bigint
            ) page ON true
            ORDER BY {orderBy}
            """;
        return ExecuteAsync(db => ReadPageResultAsync(db, window, read, sql,
            [.. filters, Parameter("limit", window.PageSize), Parameter("offset", window.Offset)], ct), ct);
    }

    /// <summary>首列为非空主键，末列为总数。越界时左连接只保留一行计数，不把空主键交给业务映射。</summary>
    protected static async Task<PageResult<T>> ReadPageResultAsync<T>(DataConnection db, PageWindow window,
        Func<DbDataReader, T> read, string sql, DataParameter[] parameters, CancellationToken ct) where T : class
    {
        var rows = await db.QueryToListAsync(r => (Item: r.IsDBNull(0) ? null : read(r), Total: r.GetInt64(r.FieldCount - 1)),
            sql, ct, parameters);
        return new PageResult<T>(rows.Select(r => r.Item).OfType<T>().ToList(), window.Page, window.PageSize, rows[0].Total);
    }

    /// <summary>
    ///     读取可空文本列。
    /// </summary>
    protected static string? GetNullableString(DbDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    /// <summary>
    ///     读取可空 int 列。
    /// </summary>
    protected static int? GetNullableInt32(DbDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    /// <summary>
    ///     读取 timestamptz 列。
    /// </summary>
    protected static DateTime GetDateTime(DbDataReader reader, int ordinal)
    {
        return reader.GetFieldValue<DateTime>(ordinal);
    }
}
