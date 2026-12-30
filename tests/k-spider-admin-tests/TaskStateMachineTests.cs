using KSpider.Admin.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class TaskStateMachineTests
{
    /// <summary>枚举新增状态时必须明确三类归属。失败待重派保留渠道互斥，但不占节点容量。</summary>
    [TestMethod]
    public void EveryStatusHasExplicitOwnership()
    {
        foreach (var status in Enum.GetValues<AdminTaskStatus>())
        {
            var expected = status switch
            {
                AdminTaskStatus.Pushing or AdminTaskStatus.Pushed or AdminTaskStatus.Running => (true, false, false),
                AdminTaskStatus.PushFailed or AdminTaskStatus.RunFailed => (false, true, false),
                AdminTaskStatus.Success or AdminTaskStatus.Cancelled or AdminTaskStatus.Abandoned => (false, false, true),
                _ => throw new AssertFailedException($"未核对状态 {status} 的归属"),
            };
            Assert.AreEqual(expected, (status.MayBeHeldByNode(), status.IsFailedAttempt(), status.IsTerminal()), status.ToString());
            Assert.AreEqual(status.IsFailedAttempt(), TaskStateMachine.CanRetryManually(status.ToDbValue()));
        }
    }

    [TestMethod]
    public void AdminCanMarkPushedAndPushFailed()
    {
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushing, AdminTaskStatus.Pushed, TransitionActor.Admin));
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushing, AdminTaskStatus.PushFailed, TransitionActor.Admin));
    }

    [TestMethod]
    public void AdminCanRedispatchFromFailedOrPushed()
    {
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.PushFailed, AdminTaskStatus.Pushing, TransitionActor.Admin));
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.RunFailed, AdminTaskStatus.Pushing, TransitionActor.Admin));
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushed, AdminTaskStatus.Pushing, TransitionActor.Admin));
    }

    [TestMethod]
    public void AdminCanRedispatchRunningTaskAfterProbeFailure()
    {
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Running, AdminTaskStatus.Pushing, TransitionActor.Admin));
    }

    [TestMethod]
    public void AdminCanCancelEveryNonTerminalStatus()
    {
        foreach (var status in new[]
                 {
                     AdminTaskStatus.Pushing,
                     AdminTaskStatus.PushFailed,
                     AdminTaskStatus.Pushed,
                     AdminTaskStatus.Running,
                     AdminTaskStatus.RunFailed,
                 })
        {
            Assert.IsTrue(TaskStateMachine.CanTransition(
                status, AdminTaskStatus.Cancelled, TransitionActor.Admin), status.ToString());
        }
    }

    [TestMethod]
    public void TerminalStatusCannotBeCancelledAgain()
    {
        Assert.IsFalse(TaskStateMachine.CanTransition(
            AdminTaskStatus.Success, AdminTaskStatus.Cancelled, TransitionActor.Admin));
        Assert.IsFalse(TaskStateMachine.CanTransition(
            AdminTaskStatus.Abandoned, AdminTaskStatus.Cancelled, TransitionActor.Admin));
    }

    [TestMethod]
    public void NodeCanStartFromPushingOrPushed()
    {
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushing, AdminTaskStatus.Running, TransitionActor.Node));
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushed, AdminTaskStatus.Running, TransitionActor.Node));
    }

    [TestMethod]
    public void NodeCanOnlyFinishFromRunning()
    {
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Running, AdminTaskStatus.Success, TransitionActor.Node));
        Assert.IsTrue(TaskStateMachine.CanTransition(
            AdminTaskStatus.Running, AdminTaskStatus.RunFailed, TransitionActor.Node));
        Assert.IsFalse(TaskStateMachine.CanTransition(
            AdminTaskStatus.Pushed, AdminTaskStatus.Success, TransitionActor.Node));
    }
}
