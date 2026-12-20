using System.Buffers.Binary;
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
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(sourceStream);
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
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(src);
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

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(src);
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

    /// <summary>
    /// Decodes any supported image into a CF_DIB payload (BITMAPINFOHEADER + bottom-up BGRA rows)
    /// so legacy Win32 apps that ignore the registered "PNG" format can still paste the bitmap.
    /// </summary>
    public static async Task<byte[]?> TryBuildDibAsync(byte[] sourceBytes)
    {
        try
        {
            using var src = new InMemoryRandomAccessStream();
            await src.WriteAsync(sourceBytes.AsBuffer());
            src.Seek(0);

            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(src);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            int width = bitmap.PixelWidth;
            int height = bitmap.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            int rowStride = width * 4;
            long pixelBytes = (long)rowStride * height;
            if (pixelBytes > int.MaxValue - 40) return null;

            byte[] pixels = new byte[pixelBytes];
            bitmap.CopyToBuffer(pixels.AsBuffer());

            byte[] dib = new byte[40 + pixelBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), width);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), height);
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(20, 4), (uint)pixelBytes);
            for (int y = 0; y < height; y++)
            {
                // DIB rows are bottom-up.
                System.Buffer.BlockCopy(pixels, y * rowStride, dib, 40 + (height - 1 - y) * rowStride, rowStride);
            }
            return dib;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] BuildBmp32(ReadOnlyMemory<byte> rgba, int width, int height)
    {
        int rowStride = width * 4;
        int pixelBytes = rowStride * height;
        byte[] file = new byte[54 + pixelBytes];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2, 4), (uint)file.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(10, 4), 54u);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(14, 4), 40u);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22, 4), -height);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(28, 2), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(34, 4), (uint)pixelBytes);
        ReadOnlySpan<byte> src = rgba.Span;
        for (int y = 0; y < height; y++)
        {
            int srcRow = y * rowStride;
            int dstRow = 54 + srcRow;
            for (int x = 0; x < rowStride; x += 4)
            {
                int s = srcRow + x;
                int d = dstRow + x;
                file[d] = src[s + 2];
                file[d + 1] = src[s + 1];
                file[d + 2] = src[s];
                file[d + 3] = src[s + 3];
            }
        }
        return file;
    }

    private static async Task<byte[]> EncodeAsync(SoftwareBitmap bitmap, Guid encoderId)
    {
        using var dest = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(encoderId, dest);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        dest.Seek(0);
        var bytes = new byte[dest.Size];
        await dest.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
