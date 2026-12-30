using KSpider.Admin.Repository.Exceptions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class TransactionRecoveryTests
{
    /// <summary>拒写可能带业务行，回滚错误可能带连接参数。保留两份异常供诊断，格式化外层错误时不输出消息。</summary>
    [TestMethod]
    public void RollbackFailurePreservesBothErrorsWithoutPrintingPayload()
    {
        var rejection = new InvalidOperationException("测试行载荷");
        var connection = new IOException("测试连接参数");
        var failure = new RollbackFailureException(rejection, connection);
        var error = new KDbException("数据库操作失败", failure);
        Assert.AreSame(rejection, error.GetBaseException());
        Assert.AreSame(connection, failure.RollbackError);
        Assert.IsTrue(error.IsUnavailable);
        Assert.IsTrue(error.MayHaveCommitted);
        var log = error.ToString();
        StringAssert.Contains(log, nameof(InvalidOperationException));
        StringAssert.Contains(log, nameof(IOException));
        Assert.DoesNotContain(rejection.Message, log);
        Assert.DoesNotContain(connection.Message, log);
    }
}
