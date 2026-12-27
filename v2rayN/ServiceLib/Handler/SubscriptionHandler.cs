namespace ServiceLib.Handler;

internal readonly record struct SubscriptionDecision(bool Apply = false, bool Retry = false, string? Replacement = null);

public class SubscriptionHandler(
    Config config,
    bool blProxy,
    Func<bool, string, Task> updateFunc)
{
    private readonly Config _config = config;
    private readonly bool _blProxy = blProxy;
    internal Func<bool>? CanApply { get; init; }
    internal string? PendingReloadProfile { get; init; }

    internal Func<SubscriptionUpdate, Task<SubscriptionDecision>>? Review { get; init; }

    public async Task UpdateProcess(string subId)
    {
        await updateFunc(false, ResUI.MsgUpdateSubscriptionStart);
        var subscriptions = await AppManager.Instance.SubItems();
        if (subscriptions is not { Count: > 0 })
        {
            await updateFunc(false, ResUI.MsgNoValidSubscription);
            return;
        }

        var changed = false;
        foreach (var item in subscriptions.Where(s => IsValidSubscription(s, subId)))
        {
            if (CanApply?.Invoke() == false) return;
            try
            {
                if (!item.Enabled)
                {
                    await updateFunc(false, ResUI.MsgSkipSubscriptionUpdate);
                    continue;
                }
                changed |= await RefreshAsync(item.Id);
            }
            catch (Exception ex)
            {
                // Provider and parser exceptions may contain credentials, URLs or response fragments.
                Logging.SaveLog($"UpdateSubscription: {ex.GetType().Name}");
                await updateFunc(false, ResUI.MsgFailedImportSubscription);
            }
        }
        await updateFunc(changed, ResUI.MsgUpdateSubscriptionEnd);
    }

    private async Task<bool> RefreshAsync(string id)
    {
        while (true)
        {
            if (CanApply?.Invoke() == false) return false;
            if (Review != null && SwitchPause.Instance.Current.ProfileHeld)
            {
                await updateFunc(false, AppText.SubDeferred);
                await SwitchPause.Instance.WaitForReleaseAsync();
            }
            var guard = CanApply ?? SwitchPause.Instance.CaptureProfileGuard();
            var item = await AppManager.Instance.GetSubItem(id);
            if (item == null || !item.Enabled || !IsValidSubscription(item, id) || !guard()) return false;
            var update = await SubscriptionUpdate.CaptureAsync(_config, item, guard);
            using var processor = new SubscriptionHandlerProcessor(this, item);
            await updateFunc(false, ResUI.MsgStartGettingSubscriptions);
            var result = await processor.DownloadAllSubscriptions();
            if (!guard())
            {
                if (Review != null) continue;
                return false;
            }

            var outcome = await ProcessAsync(update, result, guard);
            if (outcome == Outcome.Retry) continue;
            if (outcome is Outcome.Updated or Outcome.Unchanged && processor.UserInfo is { } info)
            {
                await SQLiteHelper.Instance.ExecuteAsync(
                    "UPDATE SubItem SET InfoUsed = ?, InfoTotal = ?, InfoExpire = ? WHERE Id = ? AND Url = ? AND (InfoUsed != ? OR InfoTotal != ? OR InfoExpire != ?)",
                    info.Used, info.Total, info.Expire, id, item.Url, info.Used, info.Total, info.Expire);
            }
            return outcome == Outcome.Updated || outcome == Outcome.Unchanged
                && PendingReloadProfile != null && PendingReloadProfile == _config.IndexId && guard();
        }
    }

    private enum Outcome { Kept, Retry, Unchanged, Updated }

    internal async Task<bool> ProcessDownloadResult(string id, string result)
    {
        var guard = CanApply ?? SwitchPause.Instance.CaptureProfileGuard();
        if (await AppManager.Instance.GetSubItem(id) is not { } sub || !guard()) return false;
        var update = await SubscriptionUpdate.CaptureAsync(_config, sub, guard);
        return await ProcessAsync(update, result, guard) == Outcome.Updated;
    }

    private async Task<Outcome> ProcessAsync(SubscriptionUpdate update, string result, Func<bool> guard)
    {
        if (!string.IsNullOrWhiteSpace(result))
            await updateFunc(false, ResUI.MsgStartParsingSubscription);
        if (!guard()) return Review == null ? Outcome.Kept : Outcome.Retry;
        await update.ParseAsync(result);
        if (!guard()) return Review == null ? Outcome.Kept : Outcome.Retry;
        if (update.Unchanged)
        {
            await updateFunc(false, AppText.SubSame);
            return Outcome.Unchanged;
        }

        var choice = default(SubscriptionDecision);
        if (Review != null)
        {
            choice = await Review(update);
            if (choice.Retry) return Outcome.Retry;
            if (!choice.Apply) return Outcome.Kept;
            if (!guard()) return Outcome.Retry;
        }
        else if (!update.Safe)
        {
            await updateFunc(false, update.Complete ? AppText.SubNeedsReview : AppText.SubscriptionIncomplete);
            return Outcome.Kept;
        }

        if (await update.ApplyAsync(choice.Apply, choice.Replacement))
            return Outcome.Updated;
        if (Review != null && !guard()) return Outcome.Retry;
        await updateFunc(false, AppText.SubNotApplied);
        return Outcome.Kept;
    }

    private bool IsValidSubscription(SubItem item, string subId)
    {
        var id = item.Id.TrimEx();
        var url = item.Url.TrimEx();

        if (id.IsNullOrEmpty() || url.IsNullOrEmpty())
        {
            return false;
        }

        if (subId.IsNotEmpty() && item.Id != subId)
        {
            return false;
        }

        if (!url.StartsWith(Global.HttpsProtocol) && !url.StartsWith(Global.HttpProtocol))
        {
            return false;
        }

        return true;
    }

    /// <summary>What a failed subscription body looks like, without a single byte of it.</summary>
    public static string DescribeStart(string s)
    {
        var t = s.TrimStart();
        if (t.Length == 0)
        {
            return "nothing";
        }
        if (t[0] == '<')
        {
            return "'<' (an HTML page?)";
        }
        if (t[0] is '{' or '[')
        {
            return $"'{t[0]}' (JSON)";
        }
        return t.Take(64).All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=' or '-' or '_') ? "base64-like text" : "other text";
    }

    // A partial refresh would replace all existing profiles with just the sources that answered.
    public static async Task<string> CombineSourcesAsync(string main, string? additionalUrls, Func<string, Task<string>> download)
    {
        static string Decode(string body) => Utils.IsBase64String(body) ? Utils.Base64Decode(body) : body;
        static bool Missing(string body) => string.IsNullOrWhiteSpace(body) || body.TrimStart().StartsWith('<');

        if (Missing(main)) return string.Empty;
        var urls = (additionalUrls ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (urls.Length == 0) return main;
        var first = Decode(main);
        if (Missing(first)) return string.Empty;
        var result = new StringBuilder(first);
        foreach (var url in urls)
        {
            var source = Decode(await download(Utils.GetPunycode(url)));
            if (Missing(source)) return string.Empty;
            result.AppendLine().Append(source);
        }
        return result.ToString();
    }

    private class SubscriptionHandlerProcessor : IDisposable
    {
        private readonly DownloadService[] _downloadServices;
        private readonly SubscriptionHandler _handler;
        private readonly SubItem _item;

        private string? MainUrl { get; set; }

        /// <summary>Traffic and expiry the provider reported with the main subscription, if any.</summary>
        public ProviderSubscription.UserInfo? UserInfo { get; private set; }

        public SubscriptionHandlerProcessor(SubscriptionHandler handler, SubItem item)
        {
            _handler = handler;
            _item = item;
            _downloadServices = CreateDownloadHandler();
        }

        private DownloadService[] CreateDownloadHandler()
        {
            if (!HttpRequestHeadersHelper.TryParse(_item.RequestHeaders, out var requestHeaders))
            {
                throw new FormatException(ResUI.SubRequestHeadersInvalid);
            }

            var userAgent = _item.UserAgent.IsNullOrEmpty() ? Utils.GetVersion(false) : _item.UserAgent;
            if (_item.SendHwid)
            {
                var config = _handler._config;
                if (config.InstallId.IsNullOrEmpty())
                {
                    config.InstallId = Guid.NewGuid().ToString("N");
                    _ = ConfigHandler.SaveConfig(config);
                }
                foreach (var (name, value) in ProviderSubscription.DeviceHeaders(config.InstallId!))
                {
                    requestHeaders.TryAdd(name, value); // the user's own headers win
                }
            }
            //var proxyDownloadService = new DownloadService
            //{
            //    GetHandlerFunc = () =>
            //        HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.Instance.ProxyHandler, userAgent, "*/*",
            //            requestHeaders),
            //};
            //var directDownloadService = new DownloadService
            //{
            //    GetHandlerFunc = () =>
            //        HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.Instance.DirectHandler, userAgent, "*/*",
            //            requestHeaders),
            //};
            //return _handler._blProxy
            //    ? [
            //        proxyDownloadService,
            //    directDownloadService,
            //    ]
            //    : [
            //        directDownloadService,
            //    proxyDownloadService,
            //    ];
            var handler = HttpClientHelper.Instance.CreateFallbackHandler(_handler._blProxy, new());
            var headersHandler = HttpRequestHeadersHelper.CreateHandler(handler, userAgent, "*/*", requestHeaders);
            return
            [
                new DownloadService
                {
                    Handler = headersHandler,
                    DisposeHandler = true,
                },
            ];
        }

        private async Task<string> DownloadSubscriptionContent(string url)
        {
            //var result = await downloadServices[0].TryDownloadString(url);

            //// try other ways
            //if (result.IsNullOrEmpty())
            //{
            //    result = await downloadServices[1].TryDownloadString(url);
            //}
            foreach (var downloadService in _downloadServices)
            {
                var result = await downloadService.TryDownloadString(url);
                if (!result.IsNullOrEmpty())
                {
                    if (url == MainUrl && downloadService.LastHeaders?.TryGetValue("subscription-userinfo", out var info) == true)
                    {
                        UserInfo = ProviderSubscription.ParseUserInfo(info);
                    }
                    return result;
                }
            }

            return string.Empty;
        }

        public async Task<string> DownloadAllSubscriptions()
        {
            // Download main subscription content
            var result = await DownloadMainSubscription();

            return await CombineSourcesAsync(result, _item.ConvertTarget.IsNullOrEmpty() ? _item.MoreUrl : null,
                DownloadSubscriptionContent);
        }

        private async Task<string> DownloadMainSubscription()
        {
            // Prepare subscription URL and download directly
            var url = Utils.GetPunycode(_item.Url.TrimEx());

            // If conversion is needed
            if (_item.ConvertTarget.IsNotEmpty())
            {
                var subConvertUrl = _handler._config.ConstItem.SubConvertUrl.IsNullOrEmpty()
                    ? Global.SubConvertUrls.FirstOrDefault()
                    : _handler._config.ConstItem.SubConvertUrl;

                url = string.Format(subConvertUrl!, Utils.UrlEncode(url));

                if (!url.Contains("target="))
                {
                    url += $"&target={_item.ConvertTarget}";
                }

                if (!url.Contains("config="))
                {
                    url += $"&config={Global.SubConvertConfig.FirstOrDefault()}";
                }
            }

            // Download and return result directly
            MainUrl = url;
            return await DownloadSubscriptionContent(url);
        }

        public void Dispose()
        {
            foreach (var downloadService in _downloadServices)
            {
                downloadService.Dispose();
            }
        }
    }
}
