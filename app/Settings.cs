using System.IO;
using System.Text.Json;

namespace Camplay;

internal sealed class Framing
{
    public double Size { get; set; } = 100;
    public double X { get; set; }
    public double Y { get; set; }

    public void Normalize()
    {
        Size = Math.Clamp(Size, 10, 200);
        X = Math.Clamp(X, -640, 640);
        Y = Math.Clamp(Y, -360, 360);
    }
}

internal sealed class Settings
{
    public const double MinTalk = -70;
    public const double MaxLoud = -3;
    public const double ThresholdGap = 3;
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Camplay");
    private static readonly string FileName = Path.Combine(Folder, "settings.json");

    public static string? LoadError { get; private set; }
    public string Mode { get; set; } = "Avatar";
    public string? CameraId { get; set; }
    public string MicId { get; set; } = "";
    public string Background { get; set; } = "Black";
    public Framing Webcam { get; set; } = new();
    public Framing Avatar { get; set; } = new() { Size = 90 };
    public double Opacity { get; set; } = 100;
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 100;
    public double Saturation { get; set; } = 100;
    public double Talk { get; set; } = -43;
    public double Loud { get; set; } = -18;
    public int HoldMs { get; set; } = 180;
    public string?[] Images { get; set; } = new string?[3];

    public static Settings Load()
    {
        if (!File.Exists(FileName)) return new Settings();
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) ?? new Settings();
            settings.Webcam ??= new Framing();
            settings.Avatar ??= new Framing { Size = 90 };
            settings.Webcam.Normalize();
            settings.Avatar.Normalize();
            settings.Opacity = Math.Clamp(settings.Opacity, 0, 100);
            settings.Brightness = Math.Clamp(settings.Brightness, -60, 60);
            settings.Contrast = Math.Clamp(settings.Contrast, 25, 200);
            settings.Saturation = Math.Clamp(settings.Saturation, 0, 200);
            settings.Talk = Math.Clamp(settings.Talk, MinTalk, MaxLoud - ThresholdGap);
            settings.Loud = Math.Clamp(settings.Loud, settings.Talk + ThresholdGap, MaxLoud);
            settings.HoldMs = Math.Clamp(settings.HoldMs, 0, 600);
            settings.MicId ??= "";
            settings.Images = (settings.Images ?? []).Concat(new string?[3]).Take(3).ToArray();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LoadError = "Could not read saved settings. Camplay loaded defaults.";
            return new Settings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FileName + ".tmp", FileName, overwrite: true);
    }
}
