using System.Runtime.InteropServices;
using Vortice;
using Vortice.MediaFoundation;

namespace IphoneFluent.Media;

[ComImport]
[Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISwapChainPanelNative
{
    [PreserveSig]
    int SetSwapChain(nint swapChain);
}

public static class CodecProbe
{
    private static readonly Guid MfVideoFormatHevc = VideoFormatGuids.FromFourCC(new FourCC('H', 'E', 'V', 'C'));
    private static readonly Guid MfVideoFormatH264 = VideoFormatGuids.FromFourCC(new FourCC('H', '2', '6', '4'));
    private static readonly Guid MfVideoFormatHevcEs = VideoFormatGuids.FromFourCC(new FourCC('H', 'E', 'V', 'S'));

    public static (bool HevcAvailable, bool H264Available) ProbeVideoDecoders()
    {
        bool started = false;
        try
        {
            MediaFactory.MFStartup(true);
            started = true;
            bool hevc = HasDecoderForSubtype(MfVideoFormatHevc) || HasDecoderForSubtype(MfVideoFormatHevcEs);
            bool h264 = HasDecoderForSubtype(MfVideoFormatH264) || HasDecoderForSubtype(VideoFormatGuids.H264Es);
            return (hevc, h264);
        }
        catch
        {
            return (false, false);
        }
        finally
        {
            // Balance every successful startup so repeated checks do not leak MF refcounts and a
            // failed startup never decrements a refcount owned by D3D11VideoPresenter.
            if (started)
            {
                try { MediaFactory.MFShutdown(); } catch { }
            }
        }
    }

    private static bool HasDecoderForSubtype(Guid subtype)
    {
        var inputType = new RegisterTypeInfo
        {
            GuidMajorType = MediaTypeGuids.Video,
            GuidSubtype = subtype
        };
        uint flags = (uint)(
            EnumFlag.EnumFlagSyncmft |
            EnumFlag.EnumFlagAsyncmft |
            EnumFlag.EnumFlagHardware |
            EnumFlag.EnumFlagSortandfilter);

        nint activatesPtr = nint.Zero;
        uint count = 0;
        try
        {
            MediaFactory.MFTEnumEx(
                TransformCategoryGuids.VideoDecoder,
                flags,
                inputType,
                null,
                out activatesPtr,
                out count);
            return count > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (activatesPtr != nint.Zero)
            {
                for (uint i = 0; i < count; i++)
                {
                    nint item = Marshal.ReadIntPtr(activatesPtr, (int)(i * nint.Size));
                    if (item != nint.Zero)
                    {
                        Marshal.Release(item);
                    }
                }
                Marshal.FreeCoTaskMem(activatesPtr);
            }
        }
    }
}
