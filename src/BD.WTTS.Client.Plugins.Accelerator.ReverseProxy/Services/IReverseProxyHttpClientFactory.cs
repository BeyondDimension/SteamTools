// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Http/IHttpClientFactory.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

/// <summary>
/// 用于反向代理的 HttpClient 工厂
/// </summary>
public interface IReverseProxyHttpClientFactory
{
    /// <summary>
    /// 借用转发客户端。调用方须在响应体转发完毕后释放，以便回收已淘汰的连接池。
    /// </summary>
    /// <param name="domain"></param>
    /// <param name="domainConfig"></param>
    /// <returns></returns>
    ReverseProxyHttpClient CreateHttpClient(string domain, IDomainConfig domainConfig);
}
