using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

internal static class ViewportClipAudit
{
    // Expand the field of view and canvas together, preserving pixels per world unit.
    // Pixels outside the original centered viewport reveal otherwise hidden clipping.
    private static bool _controlVerified;

    public static void Check(Viewport3D view, int width, int height, string imagePath, bool positiveControl = false)
    {
        if (view.Camera is not PerspectiveCamera original) return;
        if (!_controlVerified && !positiveControl)
        {
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection { new(-3, -3, 0), new(3, -3, 0), new(3, 3, 0), new(-3, 3, 0) },
                TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 }
            };
            mesh.Freeze();
            var material = new DiffuseMaterial(Brushes.White);
            var control = new Viewport3D { Camera = original.Clone() };
            control.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
            control.Children.Add(new ModelVisual3D { Content = new GeometryModel3D(mesh, material) { BackMaterial = material } });
            Check(control, width, height, Path.Combine(Path.GetDirectoryName(imagePath)!, "positive-control.png"), true);
            _controlVerified = true;
        }
        const int margin = 64;
        var expandedWidth = width + margin * 2;
        var expandedHeight = height + margin * 2;
        var camera = original.Clone();
        camera.FieldOfView = 2 * Math.Atan(Math.Tan(original.FieldOfView * Math.PI / 360)
            * expandedWidth / width) * 180 / Math.PI;
        try
        {
            view.Camera = camera;
            view.Measure(new Size(expandedWidth, expandedHeight));
            view.Arrange(new Rect(0, 0, expandedWidth, expandedHeight));
            var bitmap = new RenderTargetBitmap(expandedWidth, expandedHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var stride = expandedWidth * 4;
            var pixels = new byte[stride * expandedHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            var inside = 0;
            var outside = 0;
            var maxOutsideAlpha = 0;
            for (var y = 0; y < expandedHeight; y++)
            for (var x = 0; x < expandedWidth; x++)
            {
                var alpha = pixels[y * stride + x * 4 + 3];
                if (alpha == 0) continue;
                if (x >= margin && x < margin + width && y >= margin && y < margin + height)
                    inside++;
                else
                {
                    maxOutsideAlpha = Math.Max(maxOutsideAlpha, alpha);
                    if (alpha >= 4) outside++;
                }
            }
            if (inside == 0) throw new InvalidDataException($"Empty render: {imagePath}");
            if (positiveControl && outside == 0)
                throw new InvalidDataException("Clipping positive control failed: no outside pixels detected.");
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(imagePath)!, "clipping.csv"),
                $"{Path.GetFileName(imagePath)},{inside},{outside},{maxOutsideAlpha}\n");
        }
        finally
        {
            view.Camera = original;
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
        }
    }
}
