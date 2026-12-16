using System.Security.Cryptography;
using System.Text;

namespace KSpider.Crawler.Common;

/// <summary>窗口只使用持久化值，重派 token、进程和机器时区不能影响去重。</summary>
internal static class RecordKey
{
    internal static string Create(string prefix, long channelId, Uri address, string? window)
    {
        var input = address.AbsoluteUri;
        if (window is not null)
        {
            input += "\n" + window;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        return FormattableString.Invariant($"{prefix}:{channelId}:{hash}");
    }
}
