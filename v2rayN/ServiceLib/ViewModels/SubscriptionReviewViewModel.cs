namespace ServiceLib.ViewModels;

public partial class SubscriptionReviewViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;
    internal SubscriptionDecision Decision { get; private set; }
    public string Name { get; }
    public string Count { get; }
    public string Summary { get; }
    public string Impact { get; }
    public string Details { get; }
    public bool NeedsReplacement { get; }
    public List<string> Choices { get; }
    [Reactive]
    public partial int Choice { get; set; }
    public ReactiveCommand<RxVoid, RxVoid> ApplyCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> KeepCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RetryCmd { get; }

    internal SubscriptionReviewViewModel(SubscriptionUpdate update)
    {
        Name = Label(update.Title);
        Count = string.Format(AppText.SubCount, update.After.Count, update.Before.Count);
        Summary = string.Format(AppText.SubDiff, update.Added.Count, update.Changed.Count, update.Removed.Count)
            + Environment.NewLine + string.Format(AppText.SubSkipped, update.Invalid, update.Filtered, update.Duplicates);
        Impact = !update.ActiveHere ? AppText.SubOtherGroup : update.ActiveRemoved ? AppText.SubMainGone
            : update.ActiveChanged ? AppText.SubMainChanged : AppText.SubMainSame;
        if (update.Ambiguous) Impact += Environment.NewLine + AppText.SubAmbiguous;
        if (!update.Complete) Impact = AppText.SubscriptionIncomplete;

        var details = new StringBuilder();
        if (update.References.Count > 0)
        {
            details.AppendLine(AppText.SubRuleMatches);
            foreach (var (target, name, before, after, elsewhere, oldMatch, newMatch) in update.References)
            {
                details.Append($"{Label(target)}  ·  {Label(name)}    ");
                if (ConnectionRuleParser.IsAutoServer(name))
                {
                    details.AppendLine(AppText.PreviewAuto);
                    continue;
                }
                details.Append($"{before} → {after}");
                if (elsewhere > 0) details.Append("  ·  ").AppendFormat(AppText.SubOtherMatches, elsewhere);
                details.AppendLine();
                details.Append("  ").Append(Match(oldMatch, update.Id));
                if (oldMatch != newMatch) details.Append(" → ").Append(Match(newMatch, update.Id));
                details.AppendLine();
            }
            details.AppendLine();
        }
        details.AppendLine(AppText.SubDetails);
        foreach (var p in update.Removed) details.AppendLine($"−  {Label(p.Remarks)}");
        var previous = update.Before.ToDictionary(p => p.IndexId);
        foreach (var p in update.Changed)
        {
            var old = previous[p.IndexId];
            var rename = old.Remarks == p.Remarks ? "" : $"{Label(old.Remarks)} → ";
            details.AppendLine($"~  {rename}{Label(p.Remarks)} · {p.ConfigType}");
        }
        foreach (var p in update.Added) details.AppendLine($"+  {Label(p.Remarks)}");
        Details = details.ToString().TrimEnd();
        NeedsReplacement = update.Complete && update.ActiveRemoved;
        Choices = NeedsReplacement ? update.After.Select((p, i) => $"{i + 1}  ·  {Label(p.GetSummary())}").ToList() : [];
        Choice = -1;
        ApplyCmd = ReactiveCommand.Create(() =>
        {
            if (update.Complete && (!NeedsReplacement || Choice >= 0 && Choice < Choices.Count))
                Close(new(Apply: true, Replacement: NeedsReplacement ? update.After[Choice].IndexId : null));
        }, this.WhenAnyValue(x => x.Choice, i => update.Complete && (!NeedsReplacement || i >= 0 && i < Choices.Count)));
        RetryCmd = ReactiveCommand.Create(() => Close(new(Retry: true)));
        KeepCmd = ReactiveCommand.Create(() => Close(default));
    }

    private static string Match(ServiceServerResolver.Match match, string subId)
    {
        if (match.Server == null) return match.Count == 0 ? AppText.PreviewMissing : AppText.PreviewAmbiguous;
        var text = match.Exact ? AppText.PreviewExact : $"{AppText.PreviewPartial} · {Label(match.Server.Remarks)}";
        return match.Server.Subid == subId ? text : $"{text} · {AppText.SubOutside}";
    }

    private static string Label(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains("://")) return "—";
        var text = DiagnosticsExport.RedactText(value.ReplaceLineEndings(" "), []);
        return text.Length <= 120 ? text : text[..119] + "…";
    }

    private void Close(SubscriptionDecision decision)
    {
        Decision = decision;
        RequestClose?.Invoke(this, EventArgs.Empty);
    }
}
