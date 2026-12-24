namespace KSpider.Admin.Repository.Exceptions;

/// <summary>渠道状态、版本、互斥或进度复核不通过，放弃本轮建单。</summary>
public sealed class ChannelUnavailableException : InvalidOperationException
{
    /// <summary>标记预期的渠道状态竞争，区别于存储故障。</summary>
    public ChannelUnavailableException() : base("渠道已不可调度")
    {
    }
}
