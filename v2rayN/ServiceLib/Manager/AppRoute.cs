namespace ServiceLib.Manager;

[Flags]
internal enum AppPath { Unknown = 1, Web = 2, Video = 4, Main = Web | Video, Direct = 8, Warp = 16, Rule = 32, Block = 64 }

/// <summary>Union of the paths an app may be using. Unknown holds every automatic switch.</summary>
internal readonly record struct AppRoute(AppPath Paths, string? Selector = null)
{
    internal static readonly AppRoute Unknown = new(AppPath.Unknown);
    internal bool Uncertain => Paths == 0 || Paths.HasFlag(AppPath.Unknown);
    internal bool Affects(CheckScope scope) => Uncertain || (Paths & (scope switch
    {
        CheckScope.Web => AppPath.Web,
        CheckScope.Video => AppPath.Video,
        _ => AppPath.Main
    })) != 0;
    internal bool Affects(string selector) => Uncertain || Selector == "*" || Selector == selector;

    // A generic proxy tag can stand for either group. Only count a path whose scope is unique.
    internal CheckScope Scope(IReadOnlyList<ServiceBalancer.Group> groups)
    {
        if (Uncertain || (Paths & ~AppPath.Main) != 0) return CheckScope.None;
        if (groups is [{ Scope: CheckScope.Combined }]) return CheckScope.Combined;
        if (Paths == AppPath.Web && groups.Any(g => g.Scope == CheckScope.Web)) return CheckScope.Web;
        if (Paths == AppPath.Video && groups.Any(g => g.Scope == CheckScope.Video)) return CheckScope.Video;
        return CheckScope.None;
    }

    internal AppRoute Merge(AppRoute other) => new(Paths | other.Paths,
        Selector == null || Selector == other.Selector ? other.Selector : other.Selector == null ? Selector : "*");

    internal static AppRoute Read(ConnectionItem flow, IReadOnlyList<ServiceBalancer.Group> groups)
    {
        if (flow.chains is not { Count: > 0 } chain) return Unknown;
        AppRoute route = default;
        bool hasOutbound = false;
        foreach (var tag in chain)
        {
            if (string.IsNullOrEmpty(tag)) return Unknown;
            if (tag.StartsWith(RuleServerFailover.SelectorPrefix, StringComparison.Ordinal)
                || tag.StartsWith(ZapretWatchdog.SelectorPrefix, StringComparison.Ordinal))
            {
                route = route.Merge(new(AppPath.Rule, tag));
                continue;
            }
            hasOutbound = true;
            var path = tag switch
            {
                Global.ProxyTag => AppPath.Main,
                Global.DirectTag or Global.RecordsTag or Global.ZapretOutboundRemarks => AppPath.Direct,
                Global.WarpOutboundRemarks => AppPath.Warp,
                Global.BlockTag => AppPath.Block,
                _ when RuleServerFailover.Instance.IsMember(tag, chain) => AppPath.Rule,
                _ => AppPath.Unknown
            };
            if (path == AppPath.Main && flow.metadata?.network is "tcp" or "udp")
                foreach (var group in groups)
                    if (group.OnlyNetwork != null && group.OnlyNetwork != flow.metadata.network)
                        path &= group.Scope == CheckScope.Video ? AppPath.Web
                            : group.Scope == CheckScope.Web ? AppPath.Video : AppPath.Main;
            route = route.Merge(new(path));
        }
        // A selector without a reported member might itself be using the main proxy.
        if (!hasOutbound) route = route.Merge(new(AppPath.Main));
        return route;
    }
}
