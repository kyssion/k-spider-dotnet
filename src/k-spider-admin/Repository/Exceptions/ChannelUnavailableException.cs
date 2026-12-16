namespace KSpider.Admin.Repository.Exceptions;

/// <summary>调度读取后渠道已暂停、退役或删除，放弃本轮建单即可。</summary>
public sealed class ChannelUnavailableException : InvalidOperationException
{
    /// <summary>标记预期的渠道状态竞争，区别于存储故障。</summary>
    public ChannelUnavailableException() : base("渠道已不可调度")
    {
    }
}
