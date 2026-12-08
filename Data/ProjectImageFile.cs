using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YoloStudio.Data;

public static class ProjectImageFile
{
    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".bmp";

    public static BitmapSource Decode(Stream source)
    {
        BitmapDecoder decoder = BitmapDecoder.Create(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder is not JpegBitmapDecoder and not PngBitmapDecoder and not BmpBitmapDecoder)
            throw new InvalidDataException(T("请选择 JPG、PNG 或 BMP 图片。", "Choose a JPG, PNG, or BMP image."));

        BitmapFrame frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 60_000_000)
            throw new InvalidDataException(T("图片超过 6000 万像素，请缩小后再添加。", "This image exceeds 60 million pixels. Resize it before adding it."));

        ushort orientation = 1;
        if (frame.Metadata is BitmapMetadata metadata)
        {
            orientation = metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value ? value : (ushort)1;
        }

        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        if (orientation is < 2 or > 8)
        {
            bitmap.Freeze();
            return bitmap;
        }

        // WIC uses the source pixel axes. Apply all EXIF transforms before storing annotation coordinates.
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        int outputWidth = orientation >= 5 ? height : width;
        int outputHeight = orientation >= 5 ? width : height;
        var inputPixels = new uint[width * height];
        var outputPixels = new uint[width * height];
        bitmap.CopyPixels(inputPixels, width * sizeof(uint), 0);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            (int mappedX, int mappedY) = orientation switch
            {
                2 => (width - 1 - x, y),
                3 => (width - 1 - x, height - 1 - y),
                4 => (x, height - 1 - y),
                5 => (y, x),
                6 => (height - 1 - y, x),
                7 => (height - 1 - y, width - 1 - x),
                _ => (y, width - 1 - x)
            };
            outputPixels[mappedY * outputWidth + mappedX] = inputPixels[y * width + x];
        }

        BitmapSource result = BitmapSource.Create(outputWidth, outputHeight, 96, 96, PixelFormats.Bgra32,
            null, outputPixels, outputWidth * sizeof(uint));
        result.Freeze();
        return result;
    }

    public static void WritePng(BitmapSource bitmap, string destination)
    {
        string directory = Path.GetDirectoryName(destination) ?? throw new ArgumentException(T("图片目录无效。", "The image directory is invalid."));
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(temporary))
                encoder.Save(stream);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static bool HasSamePixels(BitmapSource first, BitmapSource second, CancellationToken ct)
    {
        if (first.PixelWidth != second.PixelWidth || first.PixelHeight != second.PixelHeight) return false;

        // Decode normalizes both images to BGRA32.
        int stride = first.PixelWidth * 4;
        int rowsPerBlock = Math.Clamp(256 * 1024 / stride, 1, first.PixelHeight);
        var firstBlock = new byte[stride * rowsPerBlock];
        var secondBlock = new byte[firstBlock.Length];
        for (int y = 0; y < first.PixelHeight; y += rowsPerBlock)
        {
            ct.ThrowIfCancellationRequested();
            int rows = Math.Min(rowsPerBlock, first.PixelHeight - y);
            var area = new Int32Rect(0, y, first.PixelWidth, rows);
            first.CopyPixels(area, firstBlock, stride, 0);
            second.CopyPixels(area, secondBlock, stride, 0);
            if (!firstBlock.AsSpan(0, rows * stride).SequenceEqual(secondBlock.AsSpan(0, rows * stride)))
                return false;
        }
        return true;
    }
}
