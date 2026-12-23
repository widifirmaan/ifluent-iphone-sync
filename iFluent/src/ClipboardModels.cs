using IphoneFluent.Clipboard;

namespace iFluent;

public enum ClipboardContentKind
{
    Text,
    Image,
    File
}

public sealed record ClipboardHistoryEntry(
    Guid Id,
    ClipboardOrigin Origin,
    ClipboardContentKind Kind,
    string Title,
    string Subtitle,
    byte[] RawPayload,
    string? LocalFilePath,
    string? Uti,
    DateTimeOffset TimestampUtc);

public enum ClipboardTransferDirection
{
    UploadToIphone,
    DownloadFromIphone
}

public sealed record ClipboardTransferProgress(
    bool IsActive,
    ClipboardTransferDirection Direction,
    string FileName,
    long BytesTransferred,
    long TotalBytes);
