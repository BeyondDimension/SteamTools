using System.Net;

namespace BD.WTTS.Models;

/// <summary>
/// 普通域名规则按主机和端口匹配。路径及正则规则仍按原始顺序逐请求检查。
/// </summary>
sealed class DomainConfigMatcher
{
    readonly record struct Rule(DomainPattern Pattern, IDomainConfig Config);
    sealed record MatchEntry(string Authority, int DynamicCount, IDomainConfig? Fallback);

    readonly (Rule Rule, int DynamicCount)[] hosts;
    readonly Rule[] dynamicRules;
    // 只保留有限数量的主机名。哈希冲突只会导致重新匹配，不缓存路径或查询参数。
    readonly MatchEntry?[] cache = new MatchEntry[2048];

    public DomainConfigMatcher(IEnumerable<KeyValuePair<DomainPattern, IDomainConfig>> rules)
    {
        var fixedRules = new List<(Rule, int)>();
        var urlRules = new List<Rule>();
        foreach (var (pattern, config) in rules)
        {
            var rule = new Rule(pattern, config);
            if (pattern.ToString().AsSpan().IndexOfAny('/', '?', '#') >= 0)
                urlRules.Add(rule);
            else
                fixedRules.Add((rule, urlRules.Count));
        }
        hosts = fixedRules.ToArray();
        dynamicRules = urlRules.ToArray();
    }

    public IDomainConfig? Match(string url)
    {
        var end = url.AsSpan().IndexOfAny('/', '?', '#');
        var authority = url.AsSpan(0, end < 0 ? url.Length : end);
        var index = (uint)string.GetHashCode(authority, StringComparison.OrdinalIgnoreCase) % (uint)cache.Length;
        ref var slot = ref cache[index];
        var entry = Volatile.Read(ref slot);
        if (entry == null || !authority.Equals(entry.Authority, StringComparison.OrdinalIgnoreCase))
        {
            entry = MatchHost(authority.ToString());
            if (authority.Length <= 512)
                Volatile.Write(ref slot, entry);
        }
        for (int i = 0; i < entry.DynamicCount; ++i)
            if (dynamicRules[i].Pattern.IsMatch(url))
                return dynamicRules[i].Config;
        return entry.Fallback;
    }

    MatchEntry MatchHost(string authority)
    {
        foreach (var (rule, count) in hosts)
            if (rule.Pattern.IsMatch(authority))
                return new(authority, count, rule.Config);
        return new(authority, dynamicRules.Length, null);
    }
}
