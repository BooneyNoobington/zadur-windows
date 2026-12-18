using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Zadur.Core.Model;

namespace Zadur.App.Services;

/// <summary>
/// Windows Imaging Component (WIC / WinRT BitmapDecoder + BitmapEncoder) cover processor:
/// reads HEIC/WebP/TIFF/BMP/PNG/JPEG, applies EXIF orientation upright, scales down to maxPixels,
/// and encodes clean JPEG without GPS metadata.
/// </summary>
public sealed class WindowsCoverProcessor : ICoverImageProcessor
{
    public (int Width, int Height)? GetPixelSize(byte[] data)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(data.AsBuffer());
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                return ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
            }).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public byte[] ConvertToUprightJpeg(byte[] data, int maxPixels, int quality = 90)
    {
        return Task.Run(async () =>
        {
            using var inStream = new InMemoryRandomAccessStream();
            await inStream.WriteAsync(data.AsBuffer());
            inStream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(inStream);
            var origW = decoder.OrientedPixelWidth;
            var origH = decoder.OrientedPixelHeight;
            var longSide = Math.Max(origW, origH);

            var targetW = origW;
            var targetH = origH;
            if (longSide > (uint)maxPixels)
            {
                var scale = (double)maxPixels / longSide;
                targetW = Math.Max(1u, (uint)Math.Round(origW * scale));
                targetH = Math.Max(1u, (uint)Math.Round(origH * scale));
            }

            var transform = new BitmapTransform
            {
                ScaledWidth = targetW,
                ScaledHeight = targetH,
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);

            using var outStream = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(quality / 100.0, Windows.Foundation.PropertyType.Single)
            };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, props);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                targetW,
                targetH,
                96,
                96,
                pixelData.DetachPixelData());
            await encoder.FlushAsync();

            var outBytes = new byte[outStream.Size];
            outStream.Seek(0);
            await outStream.ReadAsync(outBytes.AsBuffer(), (uint)outBytes.Length, InputStreamOptions.None);
            return outBytes;
        }).GetAwaiter().GetResult();
    }
}
