using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private static string Fingerprint(byte[] payload) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(payload));
}
