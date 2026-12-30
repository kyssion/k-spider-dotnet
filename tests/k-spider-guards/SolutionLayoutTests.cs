using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Guards;

[TestClass]
public class SolutionLayoutTests
{
    private static readonly string Root = RepoRoot.Find();

    private static readonly string[] ExpectedProjects =
    [
        "src/k-spider-admin/k-spider-admin.csproj",
        "src/k-spider-crawler/k-spider-crawler.csproj",
        "src/k-spider-process/k-spider-process.csproj",
        "src/k-spider-grpc/k-spider-grpc.csproj",
        "tests/k-spider-guards/k-spider-guards.csproj",
        "tests/k-spider-grpc-tests/k-spider-grpc-tests.csproj",
        "tests/k-spider-admin-tests/k-spider-admin-tests.csproj",
        "tests/k-spider-crawler-tests/k-spider-crawler-tests.csproj",
        "tests/k-spider-process-tests/k-spider-process-tests.csproj",
    ];

    private static readonly string[] V2Projects =
    [
        "src/k-spider-admin/k-spider-admin.csproj",
        "src/k-spider-crawler/k-spider-crawler.csproj",
        "src/k-spider-process/k-spider-process.csproj",
    ];

    private static readonly string[] GrpcConsumers =
    [
        "src/k-spider-admin/k-spider-admin.csproj",
        "src/k-spider-crawler/k-spider-crawler.csproj",
    ];

    [TestMethod]
    public void SolutionContainsV2ProjectsAndGuardProject()
    {
        var solution = ReadSolution();
        foreach (var project in ExpectedProjects)
        {
            Assert.IsTrue(
                solution.Contains(project, StringComparison.OrdinalIgnoreCase),
                $"解决方案缺少项目：{project}");
        }
    }

    /// <summary>新增测试项目时同步检查仓库入口与门禁说明，避免读者漏掉整层测试。</summary>
    [TestMethod]
    public void ProjectDirectoriesAreDocumented()
    {
        var layout = File.ReadAllText(Path.Combine(Root, "README.md"));
        var testing = File.ReadAllText(Path.Combine(Root, "docs/30-guides/testing.md"));
        foreach (var project in ExpectedProjects)
        {
            var directory = Path.GetFileNameWithoutExtension(project) + "/";
            Assert.Contains(directory, layout, $"根目录索引遗漏 {project}");
            if (project.StartsWith("tests/", StringComparison.Ordinal))
            {
                Assert.Contains("tests/" + directory, testing, $"测试分层遗漏 {project}");
            }
        }
    }

    [TestMethod]
    public void SolutionDoesNotIncludeV1ArchiveOrTransitionTests()
    {
        var solution = ReadSolution();
        Assert.IsFalse(
            solution.Contains("k-spider-dotnet-old", StringComparison.OrdinalIgnoreCase),
            "v1 归档项目不应加入解决方案");
        Assert.IsFalse(
            solution.Contains("k-spider-test", StringComparison.OrdinalIgnoreCase),
            "v1 过渡测试不应加入解决方案");
    }

    [TestMethod]
    public void V2ProjectsDoNotReferenceEachOtherOrV1Archive()
    {
        foreach (var project in V2Projects)
        {
            var document = XDocument.Load(Path.Combine(Root, project));
            var references = document.Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Select(element => element.Attribute("Include")?.Value ?? string.Empty)
                .ToArray();

            Assert.IsFalse(
                references.Any(reference => reference.Contains("k-spider-dotnet-old", StringComparison.OrdinalIgnoreCase)),
                $"{project} 不应引用 v1 归档项目");

            foreach (var other in V2Projects.Where(other => !string.Equals(other, project, StringComparison.Ordinal)))
            {
                var otherName = Path.GetFileNameWithoutExtension(other);
                Assert.IsFalse(
                    references.Any(reference => reference.Contains(otherName, StringComparison.OrdinalIgnoreCase)),
                    $"{project} 不应直接引用服务项目 {otherName}；跨服务契约走 src/k-spider-grpc/");
            }
        }
    }

    [TestMethod]
    public void V2ServicesReferenceGrpcContract()
    {
        foreach (var project in GrpcConsumers)
        {
            var document = XDocument.Load(Path.Combine(Root, project));
            var references = document.Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Select(element => element.Attribute("Include")?.Value ?? string.Empty)
                .ToArray();

            Assert.IsTrue(
                references.Any(reference => reference.Contains("k-spider-grpc", StringComparison.OrdinalIgnoreCase)),
                $"{project} 应引用 k-spider-grpc 契约项目");
        }
    }

    /// <summary>公共判据和事务故障处理按文件链接。须核对每个文件的编译方，防止服务间规则漂移。</summary>
    [TestMethod]
    public void SharedSourcesHaveExactlyTheirDeclaredConsumers()
    {
        var consumers = new Dictionary<string, string[]>
        {
            ["ArticleInputs.cs"] = ["k-spider-admin", "k-spider-process"],
            ["DetailInputs.cs"] = ["k-spider-admin", "k-spider-crawler"],
            ["InlineFlash.cs"] = ["k-spider-crawler", "k-spider-process"],
            ["JsonArticle.cs"] = ["k-spider-crawler", "k-spider-process"],
            ["TransactionRecovery.cs"] = ["k-spider-admin", "k-spider-crawler", "k-spider-process"],
        };
        var source = Path.Combine(Root, "src");
        CollectionAssert.AreEquivalent(consumers.Keys.ToArray(),
            Directory.GetFiles(source, "*.cs").Select(Path.GetFileName).ToArray(), "新增共享源码需登记编译方");

        // 包含契约项目，防止把服务内部的判据顺带编入公共程序集。
        foreach (var project in ExpectedProjects.Where(path => path.StartsWith("src/", StringComparison.Ordinal)))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var expected = consumers.Where(pair => pair.Value.Contains(name)).Select(pair => pair.Key).ToArray();
            var path = Path.Combine(Root, project);
            var directory = Path.GetDirectoryName(path)!;
            var actual = new List<string>();
            foreach (var item in XDocument.Load(path).Descendants("Compile"))
            {
                if (item.Attribute("Include") is not { } include)
                {
                    continue;
                }
                var file = Path.GetFullPath(include.Value.Replace('\\', '/'), directory);
                var link = (string?)item.Attribute("Link") ?? (string?)item.Element("Link");
                if (link is null && Path.GetDirectoryName(file) != source)
                {
                    continue;
                }
                Assert.AreEqual(source, Path.GetDirectoryName(file), $"{project} 链接来源有误：{file}");
                Assert.AreEqual(Path.GetFileName(file), link, $"{project} 链接名有误：{file}");
                actual.Add(Path.GetFileName(file));
            }
            CollectionAssert.AreEquivalent(expected, actual, $"{project} 的共享源码与分工不符");
        }
    }

    [TestMethod]
    public void DevAndStopScriptsExist()
    {
        Assert.IsTrue(File.Exists(Path.Combine(Root, "scripts", "dev.sh")), "缺少 scripts/dev.sh");
        Assert.IsTrue(File.Exists(Path.Combine(Root, "scripts", "stop.sh")), "缺少 scripts/stop.sh");
    }

    private static string ReadSolution()
    {
        var solution = File.ReadAllText(Path.Combine(Root, "k-spider-dotnet.sln"));
        return solution.Replace('\\', '/');
    }
}
