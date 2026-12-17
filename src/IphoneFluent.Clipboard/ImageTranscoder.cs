using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace IphoneFluent.Clipboard;

public sealed record EncodedImageSet(byte[] PngBytes, byte[] TiffBytes, byte[] JpegBytes);

public static class ImageTranscoder
{
    public static async Task<EncodedImageSet> TranscodeToAppleFormatsAsync(IRandomAccessStream sourceStream)
    {
        sourceStream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(sourceStream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        byte[] png = await EncodeAsync(bitmap, BitmapEncoder.PngEncoderId).ConfigureAwait(false);
        byte[] tiff = await EncodeAsync(bitmap, BitmapEncoder.TiffEncoderId).ConfigureAwait(false);
        byte[] jpg = await EncodeAsync(bitmap, BitmapEncoder.JpegEncoderId).ConfigureAwait(false);
        return new EncodedImageSet(png, tiff, jpg);
    }

    public static async Task<EncodedImageSet> TranscodeBytesToAppleFormatsAsync(byte[] imageBytes)
    {
        using var ras = new InMemoryRandomAccessStream();
        await ras.WriteAsync(imageBytes.AsBuffer());
        return await TranscodeToAppleFormatsAsync(ras).ConfigureAwait(false);
    }

    public static bool IsPngSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 &&
        bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
        bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;

    public static async Task<byte[]?> TryTranscodeToJpegAsync(byte[] sourceBytes)
    {
        try
        {
            using var src = new InMemoryRandomAccessStream();
            await src.WriteAsync(sourceBytes.AsBuffer());
            src.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(src);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            return await EncodeAsync(bitmap, BitmapEncoder.JpegEncoderId).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]?> TryTranscodeToPngAsync(byte[] sourceBytes)
    {
        try
        {
            return await TranscodeToPngAsync(sourceBytes).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]> TranscodeToPngAsync(byte[] sourceBytes)
    {
        using var src = new InMemoryRandomAccessStream();
        await src.WriteAsync(sourceBytes.AsBuffer());
        src.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(src);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        return await EncodeAsync(bitmap, BitmapEncoder.PngEncoderId).ConfigureAwait(false);
    }

    public static async Task<byte[]> EncodeRgbaToPngAsync(ReadOnlyMemory<byte> rgba, int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Image width and height must be positive.");
        long required = (long)width * height * 4;
        if (required > int.MaxValue - 54 || rgba.Length < required)
            throw new ArgumentException("RGBA buffer is smaller than width*height*4.");
        byte[] bmp = BuildBmp32(rgba, width, height);
        return await TranscodeToPngAsync(bmp).ConfigureAwait(false);
    }

    private static byte[] BuildBmp32(ReadOnlyMemory<byte> rgba, int width, int height)
    {
        int rowStride = ((width * 32 + 31) / 32) * 4;
        int pixelBytes = rowStride * height;
        byte[] file = new byte[54 + pixelBytes];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BitConverter.TryWriteBytes(file.AsSpan(2), (uint)file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(10), 54u);
        BitConverter.TryWriteBytes(file.AsSpan(14), 40u);
        BitConverter.TryWriteBytes(file.AsSpan(18), width);
        BitConverter.TryWriteBytes(file.AsSpan(22), -height);
        BitConverter.TryWriteBytes(file.AsSpan(26), (ushort)1);
        BitConverter.TryWriteBytes(file.AsSpan(28), (ushort)32);
        BitConverter.TryWriteBytes(file.AsSpan(34), (uint)pixelBytes);
        for (int y = 0; y < height; y++)
        {
            int srcRow = y * width * 4;
            int dstRow = 54 + y * rowStride;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + x * 4;
                int d = dstRow + x * 4;
                file[d] = rgba.Span[s + 2];
                file[d + 1] = rgba.Span[s + 1];
                file[d + 2] = rgba.Span[s];
                file[d + 3] = rgba.Span[s + 3];
            }
        }
        return file;
    }

    private static async Task<byte[]> EncodeAsync(SoftwareBitmap bitmap, Guid encoderId)
    {
        using var dest = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(encoderId, dest);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        dest.Seek(0);
        var bytes = new byte[dest.Size];
        await dest.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
