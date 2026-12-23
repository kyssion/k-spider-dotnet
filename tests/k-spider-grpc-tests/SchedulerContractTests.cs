using Google.Protobuf;
using KSpider.Grpc.Scheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Grpc.Tests;

[TestClass]
public class SchedulerContractTests
{
    /// <summary>锁定 v1 已发布的线号、类型、重复性和双向流，允许在尾部追加兼容字段。</summary>
    [TestMethod]
    public void V1WireContractIsStable()
    {
        var service = Scheduler.Scheduler.Descriptor;
        Assert.AreEqual("kspider.scheduler.v1.Scheduler", service.FullName);
        var method = service.FindMethodByName("Connect");
        Assert.IsTrue(method.IsClientStreaming && method.IsServerStreaming);
        Assert.AreEqual(NodeMessage.Descriptor, method.InputType);
        Assert.AreEqual(AdminMessage.Descriptor, method.OutputType);
        static void Check(Google.Protobuf.Reflection.MessageDescriptor message, params string[] expected)
        {
            for (var i = 0; i < expected.Length; i++)
            {
                var field = message.FindFieldByNumber(i + 1);
                Assert.IsNotNull(field, message.Name);
                var type = field.FieldType == Google.Protobuf.Reflection.FieldType.Message ?
                    field.MessageType.Name : field.FieldType.ToString();
                Assert.AreEqual(expected[i], field.Name + ":" + type + (field.IsRepeated ? "[]" : ""), message.Name);
                if (message == NodeMessage.Descriptor || message == AdminMessage.Descriptor)
                {
                    Assert.AreEqual("payload", field.ContainingOneof?.Name);
                }
            }
        }
        Check(NodeMessage.Descriptor, "register:Register", "heartbeat:Heartbeat", "task_result:TaskResult", "probe_reply:ProbeReply");
        Check(AdminMessage.Descriptor, "register_ack:RegisterAck", "task_dispatch:TaskDispatch", "task_cancel:TaskCancel", "probe_request:ProbeRequest");
        Check(Register.Descriptor, "node_id:String", "node_type:String", "device_json:String", "adapter_capabilities:AdapterCapabilities");
        Check(AdapterCapabilities.Descriptor, "codes:String[]", "execution_version:UInt32", "allowed_hosts:String[]");
        Check(RegisterAck.Descriptor, "node_id:String");
        Check(Heartbeat.Descriptor, "running_tasks:Int32");
        Check(TaskDispatch.Descriptor, "task_id:String", "task_type:String", "task_detail_json:String", "dispatch_token:String");
        Check(TaskResult.Descriptor, "task_id:String", "status:String", "dispatch_token:String", "detail_json:String");
        Check(TaskCancel.Descriptor, "task_id:String", "dispatch_token:String");
        Check(ProbeRequest.Descriptor, "request_id:String", "task_id:String");
        Check(ProbeReply.Descriptor, "request_id:String", "alive:Bool");
    }

    [TestMethod]
    public void TaskDispatchRoundTrips()
    {
        var message = new TaskDispatch
        {
            TaskId = "42",
            TaskType = "channel_round",
            TaskDetailJson = "{\"channel_id\":7}",
            DispatchToken = "token-1",
        };

        var parsed = TaskDispatch.Parser.ParseFrom(message.ToByteArray());

        Assert.AreEqual(message.TaskId, parsed.TaskId);
        Assert.AreEqual(message.TaskType, parsed.TaskType);
        Assert.AreEqual(message.TaskDetailJson, parsed.TaskDetailJson);
        Assert.AreEqual(message.DispatchToken, parsed.DispatchToken);
    }

    [TestMethod]
    public void NodeMessageKeepsRegisterPayload()
    {
        var message = new NodeMessage
        {
            Register = new Register
            {
                NodeId = "node-1",
                NodeType = "crawler",
                DeviceJson = "{\"cpu\":8}",
            },
        };

        var parsed = NodeMessage.Parser.ParseFrom(message.ToByteArray());

        Assert.AreEqual(NodeMessage.PayloadOneofCase.Register, parsed.PayloadCase);
        Assert.AreEqual("node-1", parsed.Register.NodeId);
        Assert.AreEqual("crawler", parsed.Register.NodeType);
    }

    [TestMethod]
    public void RegistrationDistinguishesLegacyEmptyAndPopulatedCapabilities()
    {
        var register = new Register { NodeType = "crawler" };
        Assert.IsNull(Register.Parser.ParseFrom(register.ToByteArray()).AdapterCapabilities);
        register.AdapterCapabilities = new AdapterCapabilities();
        var empty = Register.Parser.ParseFrom(register.ToByteArray());
        Assert.IsNotNull(empty.AdapterCapabilities);
        Assert.IsEmpty(empty.AdapterCapabilities.Codes);
        register.AdapterCapabilities.Codes.Add(["feed", "article"]);
        register.AdapterCapabilities.ExecutionVersion = 1;
        register.AdapterCapabilities.AllowedHosts.Add(["www.stats.gov.cn", "finance.sina.com.cn"]);
        var parsed = NodeMessage.Parser.ParseFrom(new NodeMessage { Register = register }.ToByteArray());
        Assert.AreEqual(register.AdapterCapabilities.Codes, parsed.Register.AdapterCapabilities.Codes);
        Assert.AreEqual(1u, parsed.Register.AdapterCapabilities.ExecutionVersion);
        Assert.AreEqual(register.AdapterCapabilities.AllowedHosts, parsed.Register.AdapterCapabilities.AllowedHosts);
    }

    [TestMethod]
    public void AdminMessageKeepsCancelPayload()
    {
        var message = new AdminMessage
        {
            TaskCancel = new TaskCancel
            {
                TaskId = "42",
                DispatchToken = "token-1",
            },
        };

        var parsed = AdminMessage.Parser.ParseFrom(message.ToByteArray());

        Assert.AreEqual(AdminMessage.PayloadOneofCase.TaskCancel, parsed.PayloadCase);
        Assert.AreEqual("42", parsed.TaskCancel.TaskId);
        Assert.AreEqual("token-1", parsed.TaskCancel.DispatchToken);
    }
}
