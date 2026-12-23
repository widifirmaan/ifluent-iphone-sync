using System.Text;
using IphoneFluent.AppleProtocol;
using IphoneFluent.AppleProtocol.Services;
using IphoneFluent.Clipboard;

namespace iFluent;


public partial class ClipboardServer
{
    internal static byte[] ZipSingleFile(string entryName, byte[] content)
    {
        Trace.Step("src/ZipSingleFile.cs:12", "enter method");
        using var ms = new MemoryStream(content.Length + 256);
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            Trace.Step("src/ZipSingleFile.cs:15", "enter using");
            var entry = archive.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
            using var es = entry.Open();
            es.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }
}
