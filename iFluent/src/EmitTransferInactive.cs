using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    private void EmitTransferInactive() =>
        TransferProgressChanged?.Invoke(new ClipboardTransferProgress(false, ClipboardTransferDirection.UploadToIphone, string.Empty, 0, 0));
}
