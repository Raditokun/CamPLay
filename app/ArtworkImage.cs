using Microsoft.Win32;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Camplay;

internal static class ArtworkImage
{
    private const int MaxCacheEntries = 128;
    private const int ThumbnailSize = 96;
    private sealed record CachedImage(long Length, DateTime Modified, WeakReference<BitmapSource> Image);
    private static readonly Dictionary<string, CachedImage> cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<BitmapSource, BitmapSource> thumbnails = new();

    public static string? Choose(Window owner, string title)
    {
        var picker = new OpenFileDialog
        {
            Title = title,
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true
        };
        return picker.ShowDialog(owner) == true ? picker.FileName : null;
    }

    public static BitmapSource? Read(string? path)
    {
        if (path == null) return null;
        try
        {
            var info = new FileInfo(path);
            if (cache.TryGetValue(info.FullName, out var entry) && entry.Length == info.Length &&
                entry.Modified == info.LastWriteTimeUtc && entry.Image.TryGetTarget(out var cached))
                return cached;

            using var file = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var source = decoder.Frames[0];
            file.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            if (Math.Max(source.PixelWidth, source.PixelHeight) > 2560)
            {
                if (source.PixelWidth >= source.PixelHeight) image.DecodePixelWidth = 2560;
                else image.DecodePixelHeight = 2560;
            }
            image.EndInit();
            image.Freeze();
            if (cache.Count >= MaxCacheEntries)
            {
                foreach (var (key, item) in cache)
                    if (!item.Image.TryGetTarget(out _)) cache.Remove(key);
                if (cache.Count >= MaxCacheEntries) cache.Remove(cache.Keys.First());
            }
            cache[info.FullName] = new(info.Length, info.LastWriteTimeUtc, new(image));
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    public static BitmapSource? Thumbnail(BitmapSource? image) =>
        image == null ? null : thumbnails.GetValue(image, CreateThumbnail);

    private static BitmapSource CreateThumbnail(BitmapSource image)
    {
        var scale = (double)ThumbnailSize / Math.Max(image.PixelWidth, image.PixelHeight);
        if (scale >= 1) return image;
        try
        {
            var scaled = new TransformedBitmap(image, new ScaleTransform(
                Math.Max(scale, 1.0 / image.PixelWidth), Math.Max(scale, 1.0 / image.PixelHeight)));
            var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Pbgra32, null, 0);
            var stride = scaled.PixelWidth * 4;
            var pixels = new byte[stride * scaled.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            var thumbnail = BitmapSource.Create(scaled.PixelWidth, scaled.PixelHeight, 96, 96,
                bgra.Format, null, pixels, stride);
            thumbnail.Freeze();
            return thumbnail;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException or FormatException)
        {
            return image;
        }
    }
}
