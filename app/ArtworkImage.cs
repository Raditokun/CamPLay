using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Camplay;

internal static class ArtworkImage
{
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
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }
}
