using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace IphoneFluent.AppleProtocol.Services.Ancs;

public static class AncsGuids
{
    public static readonly Guid Service = new("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    public static readonly Guid NotificationSource = new("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    public static readonly Guid ControlPoint = new("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    public static readonly Guid DataSource = new("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");
}

public enum AncsEventId : byte
{
    Added = 0,
    Modified = 1,
    Removed = 2
}

[Flags]
public enum AncsEventFlags : byte
{
    None = 0,
    Silent = 1 << 0,
    Important = 1 << 1,
    PreExisting = 1 << 2,
    PositiveAction = 1 << 3,
    NegativeAction = 1 << 4
}

public enum AncsCategoryId : byte
{
    Other = 0,
    IncomingCall = 1,
    MissedCall = 2,
    Voicemail = 3,
    Social = 4,
    Schedule = 5,
    Email = 6,
    News = 7,
    HealthAndFitness = 8,
    BusinessAndFinance = 9,
    Location = 10,
    Entertainment = 11
}

public enum AncsCommandId : byte
{
    GetNotificationAttributes = 0,
    GetAppAttributes = 1,
    PerformNotificationAction = 2
}

public enum AncsNotificationAttributeId : byte
{
    AppIdentifier = 0,
    Title = 1,
    Subtitle = 2,
    Message = 3,
    MessageSize = 4,
    Date = 5,
    PositiveActionLabel = 6,
    NegativeActionLabel = 7
}

public enum AncsActionId : byte
{
    Positive = 0,
    Negative = 1
}

public readonly record struct AncsNotificationSourceEvent(
    AncsEventId EventId,
    AncsEventFlags Flags,
    AncsCategoryId Category,
    byte CategoryCount,
    uint NotificationUid)
{
    public static bool TryParse(ReadOnlySpan<byte> payload, out AncsNotificationSourceEvent ev)
    {
        ev = default;
        if (payload.Length < 8)
        {
            return false;
        }

        ev = new AncsNotificationSourceEvent(
            (AncsEventId)payload[0],
            (AncsEventFlags)payload[1],
            (AncsCategoryId)payload[2],
            payload[3],
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)));
        return true;
    }
}

public sealed record AncsNotificationAttributesResponse(
    uint NotificationUid,
    string AppIdentifier,
    string Title,
    string Subtitle,
    string Message,
    string? RawDate,
    DateTimeOffset? ParsedDate,
    string? PositiveActionLabel,
    string? NegativeActionLabel);

public sealed record AncsAppAttributesResponse(
    string AppIdentifier,
    string DisplayName);

public static class AncsCodec
{
    public static byte[] BuildGetNotificationAttributes(
        uint notificationUid,
        AncsEventFlags flags,
        ushort titleMaxLen = 128,
        ushort subtitleMaxLen = 128,
        ushort messageMaxLen = 512)
    {
        var requested = GetDefaultRequestedAttributeIds(flags);
        using var ms = new MemoryStream(32);
        ms.WriteByte((byte)AncsCommandId.GetNotificationAttributes);
        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, notificationUid);
        ms.Write(u32);

        Span<byte> u16 = stackalloc byte[2];
        foreach (var attr in requested)
        {
            ms.WriteByte((byte)attr);
            switch (attr)
            {
                case AncsNotificationAttributeId.Title:
                    BinaryPrimitives.WriteUInt16LittleEndian(u16, titleMaxLen);
                    ms.Write(u16);
                    break;
                case AncsNotificationAttributeId.Subtitle:
                    BinaryPrimitives.WriteUInt16LittleEndian(u16, subtitleMaxLen);
                    ms.Write(u16);
                    break;
                case AncsNotificationAttributeId.Message:
                    BinaryPrimitives.WriteUInt16LittleEndian(u16, messageMaxLen);
                    ms.Write(u16);
                    break;
            }
        }

        return ms.ToArray();
    }

    public static IReadOnlyList<AncsNotificationAttributeId> GetDefaultRequestedAttributeIds(AncsEventFlags flags)
    {
        var list = new List<AncsNotificationAttributeId>(7)
        {
            AncsNotificationAttributeId.AppIdentifier,
            AncsNotificationAttributeId.Title,
            AncsNotificationAttributeId.Subtitle,
            AncsNotificationAttributeId.Message,
            AncsNotificationAttributeId.Date
        };
        if (flags.HasFlag(AncsEventFlags.PositiveAction))
        {
            list.Add(AncsNotificationAttributeId.PositiveActionLabel);
        }
        if (flags.HasFlag(AncsEventFlags.NegativeAction))
        {
            list.Add(AncsNotificationAttributeId.NegativeActionLabel);
        }
        return list;
    }

    public static byte[] BuildGetAppAttributes(string appIdentifier)
    {
        byte[] idBytes = Encoding.UTF8.GetBytes(appIdentifier);
        byte[] pkt = new byte[1 + idBytes.Length + 1 + 1];
        pkt[0] = (byte)AncsCommandId.GetAppAttributes;
        idBytes.CopyTo(pkt.AsSpan(1));
        pkt[1 + idBytes.Length] = 0x00; // NUL terminator
        pkt[1 + idBytes.Length + 1] = 0x00; // kAppAttributeIDDisplayName
        return pkt;
    }

    public static byte[] BuildPerformNotificationAction(uint notificationUid, AncsActionId actionId)
    {
        byte[] pkt = new byte[6];
        pkt[0] = (byte)AncsCommandId.PerformNotificationAction;
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(1, 4), notificationUid);
        pkt[5] = (byte)actionId;
        return pkt;
    }

    public static DateTimeOffset? TryParseAncsDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTime.TryParseExact(
            raw.Trim(),
            "yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var dt))
        {
            return new DateTimeOffset(dt);
        }

        return null;
    }

    public static string CategoryDisplayName(AncsCategoryId category) => category switch
    {
        AncsCategoryId.IncomingCall => "Incoming Call",
        AncsCategoryId.MissedCall => "Missed Call",
        AncsCategoryId.Voicemail => "Voicemail",
        AncsCategoryId.Social => "Message / Social",
        AncsCategoryId.Schedule => "Calendar",
        AncsCategoryId.Email => "Email",
        AncsCategoryId.News => "News",
        AncsCategoryId.HealthAndFitness => "Health",
        AncsCategoryId.BusinessAndFinance => "Finance",
        AncsCategoryId.Location => "Location",
        AncsCategoryId.Entertainment => "Media",
        _ => "Notification"
    };
}

/// <summary>
/// Reassembles multi-packet BLE GATT Data Source notifications into complete ANCS
/// notification-attribute or app-attribute responses.
/// </summary>
public sealed class AncsDataSourceAssembler
{
    private const int MaxBufferBytes = 64 * 1024;
    private readonly object _sync = new();
    private readonly List<byte> _buf = new(1024);
    private readonly Queue<(uint Uid, int AttrCount)> _pendingNotifRequests = new();
    private readonly Queue<int> _pendingAppAttrCounts = new();

    public void EnqueueNotificationRequest(uint notificationUid, int requestedAttributeCount)
    {
        lock (_sync)
        {
            _pendingNotifRequests.Enqueue((notificationUid, requestedAttributeCount));
        }
    }

    public void EnqueueAppAttributeRequest(int attributeCount = 1)
    {
        lock (_sync)
        {
            _pendingAppAttrCounts.Enqueue(attributeCount);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _buf.Clear();
            _pendingNotifRequests.Clear();
            _pendingAppAttrCounts.Clear();
        }
    }

    public IReadOnlyList<object> PushChunk(ReadOnlySpan<byte> chunk)
    {
        lock (_sync)
        {
            _buf.AddRange(chunk);
            if (_buf.Count > MaxBufferBytes)
            {
                // Malformed or oversized stream: drop buffered bytes to keep memory bounded.
                _buf.Clear();
                return Array.Empty<object>();
            }
            var completed = new List<object>();

            while (true)
            {
                if (_buf.Count == 0)
                {
                    break;
                }

                var cmd = (AncsCommandId)_buf[0];
                if (cmd == AncsCommandId.GetNotificationAttributes)
                {
                    if (!TryConsumeNotificationAttributes(out var msg, out int consumed))
                    {
                        break;
                    }
                    _buf.RemoveRange(0, consumed);
                    if (msg is not null)
                    {
                        completed.Add(msg);
                    }
                }
                else if (cmd == AncsCommandId.GetAppAttributes)
                {
                    if (!TryConsumeAppAttributes(out var app, out int consumed))
                    {
                        break;
                    }
                    _buf.RemoveRange(0, consumed);
                    if (app is not null)
                    {
                        completed.Add(app);
                    }
                }
                else
                {
                    // Resync by clearing unframed bytes.
                    _buf.Clear();
                    break;
                }
            }

            return completed;
        }
    }

    private bool TryConsumeNotificationAttributes(out AncsNotificationAttributesResponse? result, out int consumed)
    {
        result = null;
        consumed = 0;

        if (_buf.Count < 5)
        {
            return false;
        }

        ReadOnlySpan<byte> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(1, 4));
        int expectedAttrs = PeekExpectedAttrCount(uid);
        int offset = 5;

        string appId = string.Empty;
        string title = string.Empty;
        string subtitle = string.Empty;
        string message = string.Empty;
        string? rawDate = null;
        string? posLabel = null;
        string? negLabel = null;

        for (int i = 0; i < expectedAttrs; i++)
        {
            if (offset + 3 > span.Length)
            {
                return false;
            }

            var attrId = (AncsNotificationAttributeId)span[offset];
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset + 1, 2));
            offset += 3;

            if (offset + len > span.Length)
            {
                return false;
            }

            string val = len == 0 ? string.Empty : Encoding.UTF8.GetString(span.Slice(offset, len));
            offset += len;

            switch (attrId)
            {
                case AncsNotificationAttributeId.AppIdentifier: appId = val; break;
                case AncsNotificationAttributeId.Title: title = val; break;
                case AncsNotificationAttributeId.Subtitle: subtitle = val; break;
                case AncsNotificationAttributeId.Message: message = val; break;
                case AncsNotificationAttributeId.Date: rawDate = val; break;
                case AncsNotificationAttributeId.PositiveActionLabel: posLabel = string.IsNullOrEmpty(val) ? null : val; break;
                case AncsNotificationAttributeId.NegativeActionLabel: negLabel = string.IsNullOrEmpty(val) ? null : val; break;
            }
        }

        ConsumeExpectedAttrCount(uid);
        consumed = offset;
        result = new AncsNotificationAttributesResponse(
            uid,
            appId,
            title,
            subtitle,
            message,
            rawDate,
            AncsCodec.TryParseAncsDate(rawDate),
            posLabel,
            negLabel);
        return true;
    }

    private int PeekExpectedAttrCount(uint uid)
    {
        foreach (var entry in _pendingNotifRequests)
        {
            if (entry.Uid == uid)
            {
                return entry.AttrCount;
            }
        }
        // No record for this UID (e.g. request was enqueued before a reconnect reset). Attribute
        // framing has no terminator, so we must assume a count; 5 is the no-action-label default.
        return 5;
    }

    private void ConsumeExpectedAttrCount(uint uid)
    {
        // Remove only this UID's request; other in-flight requests must stay queued or their
        // responses get parsed with the wrong attribute count and desync the stream.
        if (_pendingNotifRequests.Count == 0)
        {
            return;
        }
        var kept = new Queue<(uint Uid, int AttrCount)>(_pendingNotifRequests.Count);
        bool removed = false;
        while (_pendingNotifRequests.Count > 0)
        {
            var head = _pendingNotifRequests.Dequeue();
            if (!removed && head.Uid == uid)
            {
                removed = true;
                continue;
            }
            kept.Enqueue(head);
        }
        while (kept.Count > 0)
        {
            _pendingNotifRequests.Enqueue(kept.Dequeue());
        }
    }

    private bool TryConsumeAppAttributes(out AncsAppAttributesResponse? result, out int consumed)
    {
        result = null;
        consumed = 0;

        ReadOnlySpan<byte> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buf);
        if (span.Length < 2)
        {
            return false;
        }
        int nulOffset = span[1..].IndexOf((byte)0);
        if (nulOffset < 0)
        {
            return false;
        }
        int nulIdx = nulOffset + 1;

        string appId = Encoding.UTF8.GetString(span.Slice(1, nulIdx - 1));
        int attrCount = _pendingAppAttrCounts.Count > 0 ? _pendingAppAttrCounts.Peek() : 1;
        int offset = nulIdx + 1;
        string displayName = string.Empty;

        for (int i = 0; i < attrCount; i++)
        {
            if (offset + 3 > span.Length)
            {
                return false;
            }

            byte attrId = span[offset];
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset + 1, 2));
            offset += 3;

            if (offset + len > span.Length)
            {
                return false;
            }

            if (attrId == 0 && len > 0)
            {
                displayName = Encoding.UTF8.GetString(span.Slice(offset, len));
            }
            offset += len;
        }

        if (_pendingAppAttrCounts.Count > 0)
        {
            _pendingAppAttrCounts.Dequeue();
        }
        consumed = offset;
        result = new AncsAppAttributesResponse(appId, displayName);
        return true;
    }
}

public static class AncsRetentionPolicy
{
    public const int RetentionDays = 30;
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(RetentionDays);

    public static bool IsWithinRetention(DateTimeOffset receivedAtUtc, DateTimeOffset nowUtc) =>
        receivedAtUtc >= nowUtc - RetentionPeriod;
}

public static class AncsForwardingPolicy
{
    /// <summary>
    /// Only real-time Added notifications (not pre-existing backlog sent on initial BLE connect,
    /// Modified updates, or already-active UIDs) should raise a new Windows toast popup.
    /// </summary>
    public static bool ShouldForwardToWindowsToast(
        AncsEventId eventId,
        AncsEventFlags flags,
        bool alreadyActiveInHistory) =>
        eventId == AncsEventId.Added &&
        (flags & AncsEventFlags.PreExisting) == 0 &&
        !alreadyActiveInHistory;

    public static string BuildToastXml(
        string title,
        string? subtitle,
        string message,
        string appName,
        string? iconPath = null,
        bool silent = false)
    {
        string headline = string.IsNullOrWhiteSpace(subtitle)
            ? (string.IsNullOrWhiteSpace(title) ? appName : title)
            : $"{(string.IsNullOrWhiteSpace(title) ? appName : title)} — {subtitle}";
        string body = string.IsNullOrWhiteSpace(message) ? "(No preview content)" : message;

        string escHeadline = System.Security.SecurityElement.Escape(headline) ?? string.Empty;
        string escBody = System.Security.SecurityElement.Escape(body) ?? string.Empty;
        string escApp = System.Security.SecurityElement.Escape(string.IsNullOrWhiteSpace(appName) ? "iPhone" : appName) ?? "iPhone";

        string logoXml = string.Empty;
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            string fileUri = new Uri(iconPath).AbsoluteUri;
            string escLogo = System.Security.SecurityElement.Escape(fileUri) ?? string.Empty;
            if (!string.IsNullOrEmpty(escLogo))
            {
                logoXml = $"<image placement=\"appLogoOverride\" hint-crop=\"circle\" src=\"{escLogo}\" />";
            }
        }

        string audioXml = silent ? "<audio silent=\"true\" />" : string.Empty;
        return $"<toast launch=\"open\"><visual><binding template=\"ToastGeneric\">{logoXml}<text>{escHeadline}</text><text>{escBody}</text><text placement=\"attribution\">{escApp}</text></binding></visual>{audioXml}</toast>";
    }
}
