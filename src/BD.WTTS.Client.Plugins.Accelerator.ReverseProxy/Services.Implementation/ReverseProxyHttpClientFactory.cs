// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Http/HttpClientFactory.cs

// ReSharper disable once CheckNamespace
using System.Net;

namespace BD.WTTS.Services.Implementation;

sealed class ReverseProxyHttpClientFactory : IReverseProxyHttpClientFactory, IDisposable
{
    readonly HttpHandlerPool pool;

    public ReverseProxyHttpClientFactory(IDomainResolver domainResolver, IReverseProxyConfig reverseProxyConfig)
    {
        var settings = reverseProxyConfig.Service;
        IWebProxy webProxy = HttpNoProxy.Instance;
        if (settings.TwoLevelAgentEnable)
        {
            webProxy = new WebProxy($"{settings.TwoLevelAgentProxyType}://{settings.TwoLevelAgentIp}:{settings.TwoLevelAgentPortId}", true);
            if (!string.IsNullOrEmpty(settings.TwoLevelAgentUserName) || !string.IsNullOrEmpty(settings.TwoLevelAgentPassword))
                webProxy.Credentials = new NetworkCredential(settings.TwoLevelAgentUserName, settings.TwoLevelAgentPassword);
        }
        pool = new HttpHandlerPool(config => new ReverseProxyHttpClientHandler(config, domainResolver, webProxy));
    }

    public ReverseProxyHttpClient CreateHttpClient(string domain, IDomainConfig domainConfig)
        => pool.Rent(domain, domainConfig);

    public void Dispose() => pool.Dispose();
}
