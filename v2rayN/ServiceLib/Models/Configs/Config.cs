namespace ServiceLib.Models.Configs;

public class Config
{
    #region property

    // A round trip A → B → A is still a new user decision for queued reconnects.
    private long _recoveryRevision;
    internal long RecoveryRevision => Interlocked.Read(ref _recoveryRevision);
    public string IndexId
    {
        get;
        set
        {
            if (value != field) Interlocked.Increment(ref _recoveryRevision);
            field = value;
        }
    }
    public string SubIndexId { get; set; }

    #endregion property

    #region other entities

    public CoreBasicItem CoreBasicItem { get; set; }
    public TunModeItem TunModeItem { get; set; }
    public KcpItem KcpItem { get; set; }
    public GrpcItem GrpcItem { get; set; }
    public RoutingBasicItem RoutingBasicItem { get; set; }
    public GUIItem GuiItem { get; set; }
    public MsgUIItem MsgUIItem { get; set; }
    public UIItem UiItem { get; set; }
    public ConstItem ConstItem { get; set; }
    public SpeedTestItem SpeedTestItem { get; set; }
    public Mux4RayItem Mux4RayItem { get; set; }
    public Mux4SboxItem Mux4SboxItem { get; set; }
    public HysteriaItem HysteriaItem { get; set; }
    public ClashUIItem ClashUIItem { get; set; }
    public SystemProxyItem SystemProxyItem { get; set; }
    public WebDavItem WebDavItem { get; set; }
    public CheckUpdateItem CheckUpdateItem { get; set; }
    public Fragment4RayItem? Fragment4RayItem { get; set; }
    public List<InItem> Inbound { get; set; }
    public List<KeyEventItem> GlobalHotkeys { get; set; }
    public List<CoreTypeItem> CoreTypeItem { get; set; }
    public SimpleDNSItem SimpleDNSItem { get; set; }
    public HappyEyeballs4RayItem HappyEyeballs4RayItem { get; set; }
    public ZapretItem ZapretItem { get; set; }
    public TgWsProxyItem TgWsProxyItem { get; set; }
    public WarpItem WarpItem { get; set; }
    public EmergencyItem EmergencyItem { get; set; }
    public BrowserBridgeItem BrowserBridge { get; set; }
    public BlockMapItem BlockMapItem { get; set; }
    public List<ConnectionRule> ConnectionRules { get; set; }

    internal Config RuleDraft()
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            var draft = (Config)MemberwiseClone();
            draft.ConnectionRules = JsonUtils.DeepCopy(ConnectionRules ?? []) ?? throw new InvalidDataException();
            return draft;
        }
    }
    public List<ConnectionRuleProfile> ConnectionRuleProfiles { get; set; }

    /// <summary>Block internet if the VPN core dies while connected.</summary>
    public bool KillSwitchEnabled { get; set; }

    /// <summary>Switch to another server of the group when the active one stops passing traffic.</summary>
    public bool AutoFailover { get; set; }

    /// <summary>Service checks for imported Xray groups. Independent of profile failover.</summary>
    public ServiceCheckMode ServiceChecks
    {
        get;
        set
        {
            var mode = Enum.IsDefined(value) ? value : ServiceCheckMode.Standard;
            if (field != mode) Interlocked.Increment(ref _recoveryRevision);
            field = mode;
        }
    }

    /// <summary>Reconnect after sleep/network changes and recover Xray once under a live Windows TUN (null = on).</summary>
    public bool? ResumeReconnect
    {
        get;
        set
        {
            if (field != value) Interlocked.Increment(ref _recoveryRevision);
            field = value;
        }
    }

    /// <summary>A site that keeps failing on its path gets checked on the others and a rule (null = on).</summary>
    public bool? AutoFixSites { get; set; }

    public List<string>? PinnedServiceIds { get; set; }

    /// <summary>While a game runs, never switch servers on the fly (null = on).</summary>
    public bool? GameMode { get; set; }

    /// <summary>Random id of this install, sent as X-HWID only to subscriptions that have it turned on.</summary>
    public string? InstallId { get; set; }

    /// <summary>Extra game exe names (without path) on top of the built-in list.</summary>
    public List<string>? GameProcesses { get; set; }

    /// <summary>Pause zapret (winws + WinDivert) while a game with a strict anti-cheat runs (null = off: many anti-cheats live with it).</summary>
    public bool? AntiCheatPause { get; set; }

    /// <summary>While paused, zapret rules go through ByeDPI (no driver) instead of the VPN (null = on).</summary>
    public bool? AntiCheatByeDpi { get; set; }

    /// <summary>Extra exe names that pause zapret, on top of <see cref="AntiCheatGuard.KnownTriggers" />.</summary>
    public List<string>? AntiCheatProcesses { get; set; }

    /// <summary>Test both cores on a server the first time it is picked and keep the better one (null = on).</summary>
    public bool? AutoPickCore { get; set; }

    /// <summary>
    /// First-run wizard: null = not shown yet (shown when there are no servers), false = in progress
    /// (it restarted the app as administrator and shows again), true = closed, never shown again.
    /// </summary>
    public bool? FirstRunDone { get; set; }

    /// <summary>The short tour after the setup wizard was shown (it can be reopened from Help).</summary>
    public bool? TourShown { get; set; }

    /// <summary>Password-protect the local proxy port in TUN mode (null = on).</summary>
    public bool? ProtectLocalProxy { get; set; }

    /// <summary>When set, every rule (except Block) uses this mode: a quick "all via VPN / all via zapret" switch.</summary>
    public EConnectionMode? ConnectionRulesOverride { get; set; }

    #endregion other entities
}
