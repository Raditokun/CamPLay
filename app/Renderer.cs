using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Camplay;

internal sealed class Renderer
{
    private const int Width = FrameOutput.Width;
    private const int Height = FrameOutput.Height;
    private static readonly Rect Canvas = new(0, 0, Width, Height);
    private static readonly SolidFrame Black = new(Brushes.Black);
    private static readonly SolidFrame Green = new(Brushes.Lime);
    private static readonly SolidFrame Blue = new(Brushes.Blue);
    private static readonly SolidFrame Slate = new(Brush(23, 27, 43));
    private readonly DrawingVisual drawing = new();
    private RenderTargetBitmap? target;
    private BitmapSource? directCamera;
    private SolidFrame solid = Black;
    private byte[] cameraPixels = [];
    private WriteableBitmap? adjusted;

    public void Draw(Settings settings, BitmapSource? image, Pose pose, bool sample)
    {
        var webcam = settings.Mode == "Webcam";
        var framing = webcam ? settings.Webcam : settings.Avatar;
        solid = settings.Background switch
        {
            "Green screen" => Green,
            "Blue screen" => Blue,
            "Slate" => Slate,
            _ => Black
        };
        var neutralColor = settings.Brightness == 0 && settings.Contrast == 100 && settings.Saturation == 100;
        directCamera = null;
        if (webcam && neutralColor && settings.Opacity == 100 && framing is { Size: 100, X: 0, Y: 0 } &&
            image is { PixelWidth: Width, PixelHeight: Height } && image.Format == PixelFormats.Bgr32)
        {
            ReleaseTarget();
            directCamera = image;
            return;
        }

        if (image == null && (webcam || !sample))
        {
            ReleaseTarget();
            return;
        }

        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(solid.Brush, null, Canvas);
            if (image != null)
            {
                if (webcam)
                {
                    if (!neutralColor) image = AdjustColor(image, settings);
                    dc.PushOpacity(settings.Opacity / 100);
                }
                dc.DrawImage(image, Destination(image.PixelWidth, image.PixelHeight, framing));
                if (webcam) dc.Pop();
            }
            else DrawSample(dc, Destination(600, 600, framing), pose);
        }
        target ??= new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        target.Clear();
        target.Render(drawing);
    }

    private void ReleaseTarget()
    {
        if (target == null) return;
        drawing.RenderOpen().Close();
        target = null;
    }

    public unsafe void CopyPixels(IntPtr destination)
    {
        var bitmap = directCamera ?? target;
        if (bitmap != null)
            bitmap.CopyPixels(Int32Rect.Empty, destination, FrameOutput.Bytes, FrameOutput.Stride);
        else
            new Span<uint>(destination.ToPointer(), Width * Height).Fill(solid.Pixel);
    }

    public ImageSource UpdatePreview(ref WriteableBitmap? preview)
    {
        if (target == null)
        {
            preview = null;
            return (ImageSource?)directCamera ?? solid.Preview;
        }
        preview ??= new(Width, Height, 96, 96, PixelFormats.Bgr32, null);
        var bounds = new Int32Rect(0, 0, Width, Height);
        preview.Lock();
        try
        {
            target.CopyPixels(bounds, preview.BackBuffer, preview.BackBufferStride * Height, preview.BackBufferStride);
            preview.AddDirtyRect(bounds);
        }
        finally { preview.Unlock(); }
        return preview;
    }


    public void ReleaseCamera()
    {
        cameraPixels = [];
        adjusted = null;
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

    private sealed class SolidFrame
    {
        public SolidColorBrush Brush { get; }
        public DrawingImage Preview { get; }
        public uint Pixel { get; }

        public SolidFrame(SolidColorBrush brush)
        {
            Brush = brush;
            Preview = new(new GeometryDrawing(brush, null, new RectangleGeometry(Canvas)));
            Preview.Freeze();
            var color = brush.Color;
            Pixel = 0xff000000u | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
        }
    }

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
