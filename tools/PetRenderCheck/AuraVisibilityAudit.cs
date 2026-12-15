using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using LabPet.Client.Rendering;

internal static class AuraVisibilityAudit
{
    public static void Check(Viewport3D view, int width, int height, string path, PetRigHandle rig)
    {
        var models = new List<GeometryModel3D>();
        bool IsParticleTransform(Transform3D transform)
            => rig.AuraParticles.Any(p => ReferenceEquals(p.Scale, transform))
                || transform is Transform3DGroup group && group.Children.Any(IsParticleTransform);
        void Collect(Model3D? model)
        {
            if (model is GeometryModel3D geometry && IsParticleTransform(geometry.Transform)) models.Add(geometry);
            else if (model is Model3DGroup group)
                foreach (var child in group.Children) Collect(child);
        }
        Collect(rig.RootModel);
        if (models.Count != rig.AuraParticles.Count)
            throw new InvalidDataException($"Aura model count mismatch: {models.Count}/{rig.AuraParticles.Count}");
        byte[] Capture()
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
        var saved = models.Select(m => (Model: m, Front: m.Material, Back: m.BackMaterial)).ToArray();
        var withAura = Capture();
        byte[] withoutAura;
        try
        {
            foreach (var entry in saved) { entry.Model.Material = null; entry.Model.BackMaterial = null; }
            withoutAura = Capture();
        }
        finally
        {
            foreach (var entry in saved) { entry.Model.Material = entry.Front; entry.Model.BackMaterial = entry.Back; }
        }
        var changed = 0;
        var maximum = 0;
        long total = 0;
        for (var pixel = 0; pixel < withAura.Length; pixel += 4)
        {
            var delta = 0;
            for (var channel = 0; channel < 4; channel++)
                delta = Math.Max(delta, Math.Abs(withAura[pixel + channel] - withoutAura[pixel + channel]));
            if (delta > 0) changed++;
            maximum = Math.Max(maximum, delta);
            total += delta;
        }
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(path)!, "visibility.csv"),
            $"{Path.GetFileName(path)},{models.Count},{changed},{maximum},{total}\n");
    }
}
