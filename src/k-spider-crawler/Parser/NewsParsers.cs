using System.Text;
using System.Text.RegularExpressions;
using KSpider.Crawler.Adapter;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Parser;

/// <summary>门户页同时列出地方局、交易统计和新闻，按总会稿件的栏目及文档路径筛选。</summary>
[CrawlerParser(Code)]
internal sealed partial class CsrcNewsParser : HtmlRuleParser
{
    internal new const string Code = "csrc.news";

    [GeneratedRegex(@"\A/csrc/(?:c100028|c106311)/(?:c[0-9]+|c?[0-9a-fA-F]{32})/content\.shtml\z")]
    private static partial Regex ArticlePath();

    // 图片与标题可能指向同篇，去掉查询串和片段，保留来源给出的实际栏目。
    protected override Uri? Normalize(Uri address) =>
        address.Host == "www.csrc.gov.cn" && ArticlePath().IsMatch(address.AbsolutePath)
            ? new Uri(address.GetLeftPart(UriPartial.Path)) : null;
}

/// <summary>仅同花顺财经要闻列表允许历史编码和该站的明文链接写法。网络层仍只接受 HTTPS。</summary>
[CrawlerParser(Code)]
internal sealed partial class ThsTodayParser : HtmlRuleParser
{
    internal new const string Code = "ths.today";
    private const string Host = "news.10jqka.com.cn";
    private static readonly Encoding Gbk = CodePagesEncodingProvider.Instance.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    [GeneratedRegex(@"\A/[0-9]{8}/c[0-9]+\.shtml\z")]
    private static partial Regex ArticlePath();

    protected override Encoding ListEncoding(byte[] raw)
    {
        // 登记响应转存成了 UTF-8，仍保留旧 meta。只在严格 UTF-8 解码失败时尝试 GBK。
        try
        {
            Utf8.GetCharCount(raw);
            return Utf8;
        }
        catch (DecoderFallbackException)
        {
            try
            {
                // 条目按原编码保存，拒绝不能无损往返的字节序列。
                if (!Gbk.GetBytes(Gbk.GetString(raw)).AsSpan().SequenceEqual(raw))
                {
                    throw new InvalidDataException("同花顺列表不能无损解码");
                }
                return Gbk;
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("同花顺列表编码无效", ex);
            }
        }
    }

    protected override Uri? Target(Uri page, string? value, CrawlRule rule)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith('#') ||
            !Uri.TryCreate(page, value.Trim(), out var address) ||
            address.Host != Host || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
            address.Scheme is not ("http" or "https") || !ArticlePath().IsMatch(address.AbsolutePath))
        {
            return null;
        }
        // 发现和回填走同一路径。先核对来源再构造请求地址，绝不回退为明文或跟随重定向。
        return base.Target(page, $"https://{Host}{address.AbsolutePath}", rule);
    }
}
