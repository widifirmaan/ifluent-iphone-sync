using System.Buffers.Binary;
using System.Text;
using IphoneFluent.AppleProtocol.Services.Ancs;

namespace IphoneFluent.Protocol.Tests;

public class AncsCodecTests
{
    [Fact]
    public void AncsNotificationSource_Parses8BytePacketCorrectly()
    {
        byte[] raw = new byte[8];
        raw[0] = (byte)AncsEventId.Added;
        raw[1] = (byte)(AncsEventFlags.Important | AncsEventFlags.PositiveAction | AncsEventFlags.NegativeAction);
        raw[2] = (byte)AncsCategoryId.Social;
        raw[3] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), 0x12345678);

        Assert.True(AncsNotificationSourceEvent.TryParse(raw, out var ev));
        Assert.Equal(AncsEventId.Added, ev.EventId);
        Assert.True(ev.Flags.HasFlag(AncsEventFlags.PositiveAction));
        Assert.True(ev.Flags.HasFlag(AncsEventFlags.NegativeAction));
        Assert.Equal(AncsCategoryId.Social, ev.Category);
        Assert.Equal((byte)3, ev.CategoryCount);
        Assert.Equal(0x12345678u, ev.NotificationUid);
    }

    [Fact]
    public void AncsCommandBuilders_BuildValidRequests()
    {
        byte[] req = AncsCodec.BuildGetNotificationAttributes(
            42,
            AncsEventFlags.PositiveAction | AncsEventFlags.NegativeAction);
        Assert.Equal((byte)AncsCommandId.GetNotificationAttributes, req[0]);
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(req.AsSpan(1, 4)));
        Assert.Equal(7, AncsCodec.GetDefaultRequestedAttributeIds(AncsEventFlags.PositiveAction | AncsEventFlags.NegativeAction).Count);
        Assert.Equal(5, AncsCodec.GetDefaultRequestedAttributeIds(AncsEventFlags.None).Count);

        byte[] appReq = AncsCodec.BuildGetAppAttributes("net.whatsapp.WhatsApp");
        Assert.Equal((byte)AncsCommandId.GetAppAttributes, appReq[0]);
        Assert.Equal((byte)0x00, appReq[^2]); // NUL separator
        Assert.Equal((byte)0x00, appReq[^1]); // DisplayName ID

        byte[] actionReq = AncsCodec.BuildPerformNotificationAction(42, AncsActionId.Negative);
        Assert.Equal(6, actionReq.Length);
        Assert.Equal((byte)AncsCommandId.PerformNotificationAction, actionReq[0]);
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(actionReq.AsSpan(1, 4)));
        Assert.Equal((byte)AncsActionId.Negative, actionReq[5]);
    }

    [Fact]
    public void AncsDataSourceAssembler_ReassemblesSplitMtuNotificationAndAppResponses()
    {
        var assembler = new AncsDataSourceAssembler();
        uint uid = 9901;
        assembler.EnqueueNotificationRequest(uid, 6);

        static byte[] Attr(AncsNotificationAttributeId id, string val)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(val);
            byte[] b = new byte[3 + utf8.Length];
            b[0] = (byte)id;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1, 2), (ushort)utf8.Length);
            utf8.CopyTo(b.AsSpan(3));
            return b;
        }

        byte[] uidBytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(uidBytes, uid);
        byte[] full =
        [
            (byte)AncsCommandId.GetNotificationAttributes,
            .. uidBytes,
            .. Attr(AncsNotificationAttributeId.AppIdentifier, "net.whatsapp.WhatsApp"),
            .. Attr(AncsNotificationAttributeId.Title, "Budi 🔔"),
            .. Attr(AncsNotificationAttributeId.Subtitle, string.Empty),
            .. Attr(AncsNotificationAttributeId.Message, "Halo, meeting mulai jam 10!"),
            .. Attr(AncsNotificationAttributeId.Date, "20261215T223015"),
            .. Attr(AncsNotificationAttributeId.NegativeActionLabel, "Clear")
        ];

        var collected = new List<object>();
        // Slice into small 11-byte MTU fragments splitting mid-UTF8 & mid-attribute headers
        for (int off = 0; off < full.Length; off += 11)
        {
            int len = Math.Min(11, full.Length - off);
            collected.AddRange(assembler.PushChunk(full.AsSpan(off, len)));
        }

        Assert.Single(collected);
        var notif = Assert.IsType<AncsNotificationAttributesResponse>(collected[0]);
        Assert.Equal(uid, notif.NotificationUid);
        Assert.Equal("net.whatsapp.WhatsApp", notif.AppIdentifier);
        Assert.Equal("Budi 🔔", notif.Title);
        Assert.Equal("Halo, meeting mulai jam 10!", notif.Message);
        Assert.Equal("Clear", notif.NegativeActionLabel);
        Assert.NotNull(notif.ParsedDate);
        Assert.Equal(2026, notif.ParsedDate!.Value.Year);

        // Now test GetAppAttributes fragmented response
        assembler.EnqueueAppAttributeRequest();
        byte[] appName = Encoding.UTF8.GetBytes("WhatsApp");
        byte[] lenBytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(lenBytes, (ushort)appName.Length);
        byte[] appFull =
        [
            (byte)AncsCommandId.GetAppAttributes,
            .. Encoding.UTF8.GetBytes("net.whatsapp.WhatsApp"),
            0x00,
            0x00,
            .. lenBytes,
            .. appName
        ];

        Assert.Empty(assembler.PushChunk(appFull.AsSpan(0, 8)));
        var appCollected = assembler.PushChunk(appFull.AsSpan(8));
        Assert.Single(appCollected);
        var appResp = Assert.IsType<AncsAppAttributesResponse>(appCollected[0]);
        Assert.Equal("net.whatsapp.WhatsApp", appResp.AppIdentifier);
        Assert.Equal("WhatsApp", appResp.DisplayName);
    }

    [Fact]
    public async Task AncsDataSourceAssembler_ConcurrentPushEnqueueAndReset_NeverThrows()
    {
        var assembler = new AncsDataSourceAssembler();
        byte[] sampleAppHeaderOnly = [(byte)AncsCommandId.GetAppAttributes];

        Task[] workers = Enumerable.Range(0, 6).Select(id => Task.Run(() =>
        {
            for (int iter = 0; iter < 300; iter++)
            {
                assembler.EnqueueNotificationRequest((uint)iter, 5);
                assembler.PushChunk(sampleAppHeaderOnly);
                assembler.PushChunk([0x00, 0x00, 0x00, 0x00]);
                if (iter % 25 == 0) assembler.Reset();
            }
        })).ToArray();

        await Task.WhenAll(workers);
    }

    [Fact]
    public void AncsRetentionPolicy_KeepsNotificationsUpTo30DaysAndPrunesOlder()
    {
        DateTimeOffset nowUtc = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal(30, AncsRetentionPolicy.RetentionDays);
        Assert.True(AncsRetentionPolicy.IsWithinRetention(nowUtc.AddDays(-29).AddHours(-23), nowUtc));
        Assert.True(AncsRetentionPolicy.IsWithinRetention(nowUtc.AddDays(-30), nowUtc));
        Assert.False(AncsRetentionPolicy.IsWithinRetention(nowUtc.AddDays(-30).AddSeconds(-1), nowUtc));
    }

    [Fact]
    public void AncsForwardingPolicy_FiltersPreExistingAndBuildsEscapedToastXml()
    {
        Assert.True(AncsForwardingPolicy.ShouldForwardToWindowsToast(AncsEventId.Added, AncsEventFlags.PositiveAction, alreadyActiveInHistory: false));
        Assert.False(AncsForwardingPolicy.ShouldForwardToWindowsToast(AncsEventId.Added, AncsEventFlags.PreExisting, alreadyActiveInHistory: false));
        Assert.False(AncsForwardingPolicy.ShouldForwardToWindowsToast(AncsEventId.Modified, AncsEventFlags.None, alreadyActiveInHistory: false));
        Assert.False(AncsForwardingPolicy.ShouldForwardToWindowsToast(AncsEventId.Removed, AncsEventFlags.None, alreadyActiveInHistory: false));
        Assert.False(AncsForwardingPolicy.ShouldForwardToWindowsToast(AncsEventId.Added, AncsEventFlags.None, alreadyActiveInHistory: true));

        string xml = AncsForwardingPolicy.BuildToastXml(
            title: "Budi & Ani",
            subtitle: "<Urgent>",
            message: "Check \"report\" > 90%",
            appName: "WhatsApp",
            iconPath: null,
            silent: true);

        Assert.Contains("Budi &amp; Ani — &lt;Urgent&gt;", xml);
        Assert.Contains("Check &quot;report&quot; &gt; 90%", xml);
        Assert.Contains("placement=\"attribution\">WhatsApp</text>", xml);
        Assert.Contains("<audio silent=\"true\" />", xml);
    }
}
