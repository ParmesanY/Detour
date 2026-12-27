namespace ServiceLib.Handler.Fmt;

public class ClashFmt : BaseFmt
{
    public static ProfileItem? ResolveFull(string strData, string? subRemarks, Dictionary<string, string>? files = null)
    {
        if (Contains(strData, "rules", "-port", "proxies"))
        {
            var fileName = WriteAllText(strData, "yaml", files);

            var profileItem = new ProfileItem
            {
                CoreType = ECoreType.mihomo,
                Address = fileName,
                Remarks = subRemarks ?? "clash_custom"
            };
            return profileItem;
        }

        return null;
    }
}
