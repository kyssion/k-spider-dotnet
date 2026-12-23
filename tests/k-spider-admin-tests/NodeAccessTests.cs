using KSpider.Admin.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>配置错误必须在启动监听之前失败，不能把控制台暴露给远程节点。</summary>
[TestClass]
public sealed class NodeAccessTests
{
    [TestMethod]
    [DataRow("Admin:Endpoints:BindAddress", "0.0.0.0")]
    [DataRow("Admin:Endpoints:GrpcBindAddress", "::")]
    [DataRow("Admin:Grpc:CertificatePath", "missing.pfx")]
    [DataRow("Admin:Grpc:NodeToken", "short")]
    [DataRow("Kestrel:Endpoints:Other:Url", "http://0.0.0.0:7000")]
    public void RejectsUnsafeListener(string key, string value)
    {
        var context = new WebHostBuilderContext { Configuration = new ConfigurationManager { [key] = value } };
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            KestrelEndpointConfiguration.Configure(context, new KestrelServerOptions()));
    }
}
