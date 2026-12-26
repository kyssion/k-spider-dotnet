using System.Globalization;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;
using Npgsql;

namespace KSpider.Admin.Repository.Postgres;

internal sealed partial class PostgresChannelRepository
{
    public Task<IReadOnlyList<AdapterOption>> ListAdaptersAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(async db => (IReadOnlyList<AdapterOption>)await db.QueryToListAsync(
            reader => new AdapterOption(reader.GetString(0), reader.GetString(1), reader.GetString(2), GetNullableString(reader, 3)),
            "SELECT code, name, type, description FROM crawler_adapter ORDER BY type, code", cancellationToken), cancellationToken);

    public Task<IReadOnlyList<AdapterCatalogRow>> ListAdapterCatalogAsync(CancellationToken cancellationToken)
    {
        // 同一渠道的列表、详情同码时只产生一行，两个角色都保留。
        const string sql = """
            SELECT a.code, a.name, a.type, a.parser_code, a.description, a.update_time,
                   c.id, c.channel_name, c.source_adapter=a.code, c.detail_adapter=a.code
            FROM crawler_adapter a
            LEFT JOIN channel c ON a.code IN (c.source_adapter, c.detail_adapter)
            ORDER BY a.type, a.code, c.id
            """;
        return ExecuteAsync(async db => (IReadOnlyList<AdapterCatalogRow>)await db.QueryToListAsync(
            reader => new AdapterCatalogRow(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                GetNullableString(reader, 4), GetDateTime(reader, 5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6), GetNullableString(reader, 7),
                !reader.IsDBNull(8) && reader.GetBoolean(8), !reader.IsDBNull(9) && reader.GetBoolean(9)),
            sql, cancellationToken), cancellationToken);
    }

    public Task<WriteResult> SaveCategoryAsync(long? id, CategoryInput input, CancellationToken cancellationToken) =>
        WriteAsync(async db =>
        {
            // 分类编辑低频。串行化结构写入，防止两个并发移动分别通过父链检查后形成环。
            await db.ExecuteAsync("LOCK TABLE channel_category IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
            var rows = await db.QueryToListAsync(
                reader => new CategoryPath(reader.GetInt64(0),
                    reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.GetString(2), reader.GetString(3)),
                "SELECT id, parent_id, name, path FROM channel_category", cancellationToken);
            var tree = rows.ToDictionary(row => row.Id);
            var current = id.HasValue ? tree.GetValueOrDefault(id.Value) : null;
            if (id.HasValue && current is null)
            {
                return new WriteResult(WriteStatus.NotFound);
            }

            var seen = new HashSet<long>();
            for (var ancestor = input.ParentId; ancestor.HasValue;)
            {
                if (ancestor == id || !seen.Add(ancestor.Value))
                {
                    return WriteResult.Conflict("不能移动到自身或下级分类");
                }

                if (!tree.TryGetValue(ancestor.Value, out var parent))
                {
                    return WriteResult.Conflict("上级分类不存在");
                }

                ancestor = parent.ParentId;
            }

            // 旧库路径段可能使用英文编码。只改变父级时保留本段，后代也沿用各自的路径段。
            var segment = current is not null && current.Name == input.Name
                ? current.Path[(current.Path.LastIndexOf('/') + 1)..]
                : input.Name;
            var path = input.ParentId is long parentId ? tree[parentId].Path + "/" + segment : segment;
            var parameters = new List<DataParameter>
            {
                Parameter("parent", input.ParentId), Parameter("name", input.Name), Parameter("path", path),
                Parameter("sort", input.SortNo), Parameter("status", input.Status),
            };
            if (id is null)
            {
                const string insert = """
                    INSERT INTO channel_category(parent_id, name, path, sort_no, status)
                    VALUES (@parent::bigint, @name, @path, @sort, @status) RETURNING id
                    """;
                var created = await db.ExecuteAsync<long>(insert, cancellationToken, parameters.ToArray());
                return new WriteResult(WriteStatus.Applied, created);
            }

            // 按父子关系重建子树，不能用 LIKE 匹配名称中的 % 或下划线。
            const string update = """
                WITH RECURSIVE subtree(id, new_path) AS (
                    SELECT @id::bigint, @path::text
                    UNION ALL
                    SELECT c.id, s.new_path || '/' || regexp_replace(c.path, '^.*/', '')
                    FROM channel_category c JOIN subtree s ON c.parent_id = s.id
                    WHERE @path <> @oldPath
                )
                UPDATE channel_category c SET path=s.new_path, update_time=now(),
                    parent_id=CASE WHEN c.id=@id THEN @parent::bigint ELSE c.parent_id END,
                    name=CASE WHEN c.id=@id THEN @name ELSE c.name END,
                    sort_no=CASE WHEN c.id=@id THEN @sort ELSE c.sort_no END,
                    status=CASE WHEN c.id=@id THEN @status ELSE c.status END
                FROM subtree s WHERE c.id=s.id
                """;
            parameters.Add(Parameter("id", id.Value));
            parameters.Add(Parameter("oldPath", current!.Path));
            await db.ExecuteAsync(update, cancellationToken, parameters.ToArray());
            return new WriteResult(WriteStatus.Applied, id);
        }, cancellationToken);

    public Task<WriteResult> DeleteCategoryAsync(long id, CancellationToken cancellationToken) =>
        WriteAsync(async db =>
        {
            // 子分类与渠道均有外键，再排除异常的自引用节点。
            var count = await db.ExecuteAsync(
                "DELETE FROM channel_category WHERE id=@id AND parent_id IS DISTINCT FROM id",
                cancellationToken, Parameter("id", id));
            return new WriteResult(count == 0 ? WriteStatus.NotFound : WriteStatus.Applied, id);
        }, cancellationToken);

    public Task<WriteResult> SaveChannelAsync(long? id, ChannelInput input, CancellationToken cancellationToken) =>
        WriteAsync(async db =>
        {
            var parameters = new List<DataParameter>
            {
                Parameter("category", input.CategoryId), Parameter("name", input.ChannelName),
                Parameter("source", input.SourceAdapter), Parameter("detail", input.DetailAdapter),
                Parameter("mode", input.WriteMode), Parameter("days", input.RetentionDays),
                Parameter("status", input.Status), Parameter("schedule", input.ScheduleJson),
                Parameter("extra", input.ExtraJson),
            };
            if (id is null)
            {
                const string insert = """
                    INSERT INTO channel(category_id, channel_name, source_adapter, detail_adapter,
                        write_mode, retention_days, status, schedule, extra)
                    VALUES (@category, @name, @source, @detail, @mode, @days::int, @status,
                        @schedule::jsonb, @extra::jsonb)
                    RETURNING id
                    """;
                var created = await db.ExecuteAsync<long>(insert, cancellationToken, parameters.ToArray());
                return new WriteResult(WriteStatus.Applied, created);
            }

            // 在行锁内核对读版本。时钟回拨或同一微秒连续操作时也要让旧版本失效。
            const string update = """
                UPDATE channel SET category_id=@category, channel_name=@name,
                    source_adapter=@source, detail_adapter=@detail, write_mode=@mode,
                    retention_days=@days::int, status=@status, schedule=@schedule::jsonb,
                    extra=@extra::jsonb, update_time=greatest(clock_timestamp(),update_time+interval '1 microsecond')
                WHERE id=@id AND status <> 'retired' AND (@expected::timestamptz IS NULL OR update_time=@expected::timestamptz)
                """;
            parameters.Add(Parameter("expected", input.ExpectedUpdateTime?.ToString("O", CultureInfo.InvariantCulture)));
            parameters.Add(Parameter("id", id.Value));
            var count = await db.ExecuteAsync(update, cancellationToken, parameters.ToArray());
            return count == 1
                ? new WriteResult(WriteStatus.Applied, id)
                : WriteResult.Conflict("渠道已更改、退役或删除，请保留输入并刷新核对");
        }, cancellationToken);

    public Task<WriteResult> DeleteChannelAsync(long id, CancellationToken cancellationToken) =>
        WriteAsync(async db =>
        {
            // 与调度建单的行锁协调，取得锁后用新快照检查没有外键的 JSONB 任务引用。
            var found = await db.ExecuteAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM channel WHERE id=@id FOR UPDATE)",
                cancellationToken, Parameter("id", id));
            if (!found)
            {
                return new WriteResult(WriteStatus.NotFound);
            }

            const string delete = """
                DELETE FROM channel WHERE id=@id
                AND NOT EXISTS (SELECT 1 FROM data_source WHERE channel_id=@id)
                AND NOT EXISTS (SELECT 1 FROM sys_task WHERE task_detail->>'channel_id'=@id::text)
                """;
            var count = await db.ExecuteAsync(delete, cancellationToken, Parameter("id", id));
            return count == 1
                ? new WriteResult(WriteStatus.Applied, id)
                : WriteResult.Conflict("渠道已有资源或任务，请保留历史并改用退役");
        }, cancellationToken);

    private Task<WriteResult> WriteAsync(Func<DataConnection, Task<WriteResult>> action, CancellationToken cancellationToken)
    {
        return ExecuteAsync(async db =>
        {
            await using var transaction = await db.BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await action(db);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception exception)
            {
                // 业务冲突可由用户纠正，其他数据库异常交给公共 KDbException 边界。
                await transaction.RollbackAsync(CancellationToken.None);
                if (exception is PostgresException error)
                {
                    switch (error.SqlState)
                    {
                        case PostgresErrorCodes.UniqueViolation:
                            return WriteResult.Conflict("分类路径或同分类下的渠道名称已存在");
                        case PostgresErrorCodes.ForeignKeyViolation:
                            return WriteResult.Conflict("所选分类不存在或记录仍有关联，请刷新后检查");
                        case PostgresErrorCodes.UntranslatableCharacter:
                        case PostgresErrorCodes.NumericValueOutOfRange:
                            return new WriteResult(WriteStatus.Invalid, Message: "参数包含数据库无法保存的值");
                    }
                }

                throw;
            }
        }, cancellationToken);
    }

    private sealed record CategoryPath(long Id, long? ParentId, string Name, string Path);
}
