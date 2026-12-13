// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Configuration/FastGithubConfig.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Models;

sealed class ReverseProxyConfig : IReverseProxyConfig
{
    readonly SortedDictionary<DomainPattern, IDomainConfig> domainConfigs;
    readonly List<ScriptRule> scriptConfigs;
    readonly DomainConfigMatcher domainMatcher;
    readonly YarpReverseProxyServiceImpl reverseProxyService;
    // Populated before the host starts; requests only read this snapshot.
    readonly Dictionary<int, string> scriptsContent;

    public ReverseProxyConfig(YarpReverseProxyServiceImpl reverseProxyService)
    {
        this.reverseProxyService = reverseProxyService;
        domainConfigs = new();
        scriptsContent = new();
        scriptConfigs = new List<ScriptRule>();
        AddDomainConfigs(domainConfigs, reverseProxyService.ProxyDomains);
        AddScriptConfigs(scriptConfigs, reverseProxyService.Scripts);
        LoadScriptContent(scriptsContent, reverseProxyService.Scripts);
        domainMatcher = new(domainConfigs);
    }

    YarpReverseProxyServiceImpl IReverseProxyConfig.Service => reverseProxyService;

    public ushort HttpProxyPort
    {
        get => reverseProxyService.ProxyPort;
        set => reverseProxyService.ProxyPort = value;
    }

    public IReadOnlyCollection<AccelerateProjectDTO>? ProxyDomains
    {
        get => reverseProxyService.ProxyDomains;
        set => reverseProxyService.ProxyDomains = value;
    }

    public IReadOnlyCollection<ScriptIPCDTO>? ProxyScripts
    {
        get => reverseProxyService.Scripts;
        set => reverseProxyService.Scripts = value;
    }

    static void AddDomainConfigs(IDictionary<DomainPattern, IDomainConfig> dict,
        IEnumerable<AccelerateProjectDTO>? accelerates)
    {
        if (accelerates != null)
        {
            foreach (var item in accelerates)
            {
                var matchDomainNames = item.MatchDomainNames;
                if (string.IsNullOrWhiteSpace(matchDomainNames))
                    throw new ArgumentNullException(nameof(matchDomainNames));
                dict.Add(new DomainPattern(matchDomainNames) { Order = item.Order }, item);
            }
        }
    }

    static void LoadScriptContent(Dictionary<int, string> dict, IEnumerable<ScriptIPCDTO>? scripts)
    {
        if (IReverseProxyService.Constants.Instance.IsEnableScript && scripts != null)
        {
            foreach (var item in scripts)
            {
                if (!dict.ContainsKey(item.LocalId))
                {
                    if (LoadScriptFille(item.CachePath, out string? content))
                    {
                        if (!string.IsNullOrEmpty(content))
                            dict.Add(item.LocalId, content);
                    }
                }
            }
        }
    }

    static bool LoadScriptFille(string cachePath, out string? content)
    {
        var cacheFilePath = Path.Combine(IOPath.CacheDirectory, cachePath);
        if (File.Exists(cacheFilePath))
        {
            content = File.ReadAllText(cacheFilePath);
            return true;
        }
        content = null;
        return false;
    }

    readonly record struct ScriptRule(DomainPattern Pattern, DomainPattern? Exclude, IScriptConfig Script);

    static void AddScriptConfigs(ICollection<ScriptRule> dict,
        IEnumerable<ScriptIPCDTO>? scripts)
    {
        if (IReverseProxyService.Constants.Instance.IsEnableScript && scripts != null)
        {
            foreach (var item in scripts)
            {
                var domainNames = string.Join(DomainPattern.GeneralSeparator, item.MatchDomainNamesArray
                    .Where(rule => !string.IsNullOrWhiteSpace(rule)).Select(GetDomainPatternString));
                if (domainNames.Length == 0)
                    continue;
                IScriptConfig script = item;
                dict.Add(new(new DomainPattern(domainNames) { Order = item.Order }, script.ExcludeDomainPattern, script));
            }

            static string GetDomainPatternString(string s)
            {
                if (s.IndexOf("/") != 0)
                {
                    return "/^" + Regex.Escape(s).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                }
                return s;
            }
        }
    }

    public bool TryGetDomainConfig(string url, [MaybeNullWhen(false)] out IDomainConfig value)
    {
        value = domainMatcher.Match(url);
        return value != null;
    }

    public bool TryGetScriptConfig(string domain, [MaybeNullWhen(false)] out IEnumerable<IScriptConfig> value)
    {
        if (!IReverseProxyService.Constants.Instance.IsEnableScript)
        {
            value = null;
            return false;
        }

        List<IScriptConfig>? matches = null;
        foreach (var item in scriptConfigs)
            if (item.Pattern.IsMatch(domain) && item.Exclude?.IsMatch(domain) != true)
                (matches ??= []).Add(item.Script);
        value = matches;
        return value != null;
    }

    public bool TryGetScriptContent(int lid, out string? content)
    {
        if (!IReverseProxyService.Constants.Instance.IsEnableScript)
        {
            content = null;
            return false;
        }
        if (scriptsContent.TryGetValue(lid, out string? content_))
        {
            if (string.IsNullOrEmpty(content_))
            {
                content = null;
                return false;
            }
            content = content_;
            return true;
        }
        content = null;
        return false;
    }

    public DomainPattern[] GetDomainPatterns() => domainConfigs.Keys.ToArray();
}
