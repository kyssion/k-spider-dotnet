using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Guards;

[TestClass]
public class DdlContractTests
{
    private static readonly string Root = RepoRoot.Find();

    private static readonly (string File, string[] Tables)[] ExpectedTables =
    [
        ("001_business_tables.sql", ["crawler_adapter", "channel_category", "channel", "data_source", "data_detail", "processed_article"]),
        ("002_sys_tables.sql", ["sys_node", "sys_task", "sys_channel_schedule", "sys_article_job", "sys_article_fault", "sys_detail_fault", "sys_host_cooldown", "sys_monitor_sample"]),
        ("003_auth_tables.sql", ["sys_user"]),
    ];

    [TestMethod]
    public void DdlFilesExistAndAreIdempotent()
    {
        foreach (var (file, _) in ExpectedTables)
        {
            var sql = ReadDdl(file);
            Assert.IsFalse(
                Regex.IsMatch(sql, @"CREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS)", RegexOptions.IgnoreCase),
                $"{file} 存在非幂等的 CREATE TABLE");
            Assert.IsFalse(
                Regex.IsMatch(sql, @"CREATE\s+(?:UNIQUE\s+)?INDEX\s+(?!IF\s+NOT\s+EXISTS)", RegexOptions.IgnoreCase),
                $"{file} 存在非幂等的 CREATE INDEX");
        }
    }

    [TestMethod]
    public void DdlContainsExpectedTablesAndComments()
    {
        foreach (var (file, tables) in ExpectedTables)
        {
            var sql = ReadDdl(file);
            foreach (var table in tables)
            {
                Assert.IsTrue(
                    Regex.IsMatch(
                        sql,
                        $@"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+{Regex.Escape(table)}\b",
                        RegexOptions.IgnoreCase),
                    $"{file} 缺少表 {table}");
                Assert.IsTrue(
                    Regex.IsMatch(
                        sql,
                        $@"COMMENT\s+ON\s+TABLE\s+{Regex.Escape(table)}\s+IS\s+'",
                        RegexOptions.IgnoreCase),
                    $"{file} 缺少表 {table} 的 COMMENT ON TABLE");
            }
        }
    }

    /// <summary>反向核对每份基线，防止新增表未登记而绕过表级注释检查。</summary>
    [TestMethod]
    public void DdlTableInventoryMatchesBaseline()
    {
        foreach (var (file, tables) in ExpectedTables)
        {
            var actual = ReadTableNames(file);
            CollectionAssert.AreEquivalent(tables, actual, $"{file} 建表与守卫清单不一致，实际表为 {string.Join(", ", actual)}");
        }
    }

    /// <summary>直接比对业务基线和模型表格，新增或移除实体时两侧必须同时更新。</summary>
    [TestMethod]
    public void BusinessTablesMatchDocumentedModel()
    {
        var tables = ReadTableNames("001_business_tables.sql");
        var document = File.ReadAllText(Path.Combine(Root, "docs/10-architecture/data-model.md"));
        var section = Regex.Match(document, @"(?ms)^### 模型\s+(.*?)(?=^##)").Groups[1].Value;
        var documented = Regex.Matches(section, @"(?m)^\|\s*`(\w+)`\s*\|")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.IsNotEmpty(tables);
        CollectionAssert.AreEquivalent(tables, documented, "业务基线与数据模型表清单不一致");
    }

    // 三份基线使用独立一行开头的建表语句，避免把行注释中的示例当成实体。
    private static string[] ReadTableNames(string file) =>
        Regex.Matches(ReadDdl(file), @"(?im)^[ \t]*CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+(\w+)")
            .Select(match => match.Groups[1].Value).ToArray();

    private static string ReadDdl(string file)
    {
        return File.ReadAllText(Path.Combine(Root, "db", file));
    }
}
