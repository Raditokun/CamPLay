using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Camplay;

internal sealed class Renderer
{
    private const int Width = FrameOutput.Width;
    private const int Height = FrameOutput.Height;
    private readonly DrawingVisual drawing = new();
    private readonly RenderTargetBitmap target = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
    private readonly byte[] output = new byte[FrameOutput.Bytes];
    private byte[] cameraPixels = [];
    private WriteableBitmap? adjusted;
    public WriteableBitmap Preview { get; } = new(Width, Height, 96, 96, PixelFormats.Bgr32, null);
    public byte[] Pixels => output;

    public void Draw(Settings settings, BitmapSource? image, Pose pose, bool sample)
    {
        var webcam = settings.Mode == "Webcam";
        var framing = webcam ? settings.Webcam : settings.Avatar;
        using (var dc = drawing.RenderOpen())
        {
            var background = settings.Background switch
            {
                "Green screen" => Brushes.Lime,
                "Blue screen" => Brushes.Blue,
                "Slate" => SampleSlates,
                _ => Brushes.Black
            };
            dc.DrawRectangle(background, null, new Rect(0, 0, Width, Height));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, Width, Height)));
            if (image != null)
            {
                if (webcam)
                {
                    image = AdjustColor(image, settings);
                    dc.PushOpacity(settings.Opacity / 100);
                }
                dc.DrawImage(image, Destination(image.PixelWidth, image.PixelHeight, framing));
                if (webcam) dc.Pop();
            }
            else if (sample && !webcam) DrawSample(dc, Destination(600, 600, framing), pose);
            dc.Pop();
        }
        target.Clear();
        target.Render(drawing);
        target.CopyPixels(output, FrameOutput.Stride, 0);
        Preview.WritePixels(new Int32Rect(0, 0, Width, Height), output, FrameOutput.Stride, 0);
    }

    private static Rect Destination(int width, int height, Framing framing)
    {
        var scale = Math.Min((double)Width / width, (double)Height / height) * framing.Size / 100;
        var w = width * scale;
        var h = height * scale;
        return new Rect((Width - w) / 2 + framing.X, (Height - h) / 2 + framing.Y, w, h);
    }

    private BitmapSource AdjustColor(BitmapSource image, Settings s)
    {
        if (s.Brightness == 0 && s.Contrast == 100 && s.Saturation == 100) return image;
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var stride = width * 4;
        if (cameraPixels.Length != stride * height) cameraPixels = new byte[stride * height];
        if (adjusted == null || adjusted.PixelWidth != width || adjusted.PixelHeight != height)
            adjusted = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        image.CopyPixels(cameraPixels, stride, 0);
        var contrast = (float)s.Contrast / 100;
        var saturation = (float)s.Saturation / 100;
        var shift = 127.5f * (1 - contrast) + (float)s.Brightness * 2.55f;
        var gain = saturation * contrast;
        for (var i = 0; i < cameraPixels.Length; i += 4)
        {
            var luma = 0.0722f * cameraPixels[i] + 0.7152f * cameraPixels[i + 1] + 0.2126f * cameraPixels[i + 2];
            var bias = shift + (contrast - gain) * luma;
            cameraPixels[i] = (byte)Math.Clamp(cameraPixels[i] * gain + bias, 0, 255);
            cameraPixels[i + 1] = (byte)Math.Clamp(cameraPixels[i + 1] * gain + bias, 0, 255);
            cameraPixels[i + 2] = (byte)Math.Clamp(cameraPixels[i + 2] * gain + bias, 0, 255);
        }
        adjusted.WritePixels(new Int32Rect(0, 0, width, height), cameraPixels, stride, 0);
        return adjusted;
    }

    private static readonly Brush SampleSlates = Brush(23, 27, 43);
    private static readonly Brush SampleLilac = Brush(192, 168, 255);
    private static readonly Brush SampleMint = Brush(140, 237, 213);
    private static readonly Brush SamplePink = Brush(255, 183, 208);
    private static readonly Brush SampleInk = Brush(29, 26, 47);

    private static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static void DrawSample(DrawingContext dc, Rect bounds, Pose pose)
    {
        dc.PushTransform(new TranslateTransform(bounds.X, bounds.Y));
        var scale = bounds.Width / 600;
        dc.PushTransform(new ScaleTransform(scale, scale));
        var material = pose == Pose.Loud ? SamplePink : pose == Pose.Talking ? SampleMint : SampleLilac;
        dc.DrawRoundedRectangle(material, null, new Rect(100, 110, 400, 380), 142, 142);
        dc.DrawEllipse(SampleInk, null, new Point(228, 266), 20, 25);
        dc.DrawEllipse(SampleInk, null, new Point(372, 266), 20, 25);
        dc.DrawEllipse(SampleInk, null, new Point(300, 360), pose == Pose.Loud ? 58 : 42,
            pose == Pose.Idle ? 6 : pose == Pose.Talking ? 24 : 42);
        if (pose == Pose.Loud)
        {
            dc.DrawEllipse(material, null, new Point(535, 137), 18, 18);
            dc.DrawEllipse(material, null, new Point(550, 87), 8, 8);
        }
        dc.Pop();
        dc.Pop();
    }
}
