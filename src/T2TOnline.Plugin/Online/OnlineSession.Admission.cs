#if HAS_INTEROP
using T2TOnline.Core.Session;
namespace T2TOnline.Plugin.Online;
internal sealed partial class OnlineSession
{
    private readonly InboundTally _inbound = new();
}
#endif
