#if HAS_INTEROP
using T2TOnline.Core.Campaign;
namespace T2TOnline.Plugin.Campaign;
// Local restores do not access a Steam Cloud account.
internal static class SteamCloudCopies
{
    public static SteamCopy Read(string file, out string why)
    {
        why = "Steam Cloud is unavailable in the direct build";
        return SteamCopy.Unavailable;
    }
}
#endif
