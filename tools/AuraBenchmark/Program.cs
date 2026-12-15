using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;

internal static class Program
{
    // Identical source is built against main and the working tree. Rendering callbacks
    // and update frequency are diagnostic counters, not presented-frame measurements.
    [STAThread]
    private static void Main(string[] args)
    {
        var accessory = args.ElementAtOrDefault(0) ?? "headset";
        var aura = args.ElementAtOrDefault(1) ?? "music_notes";
        var idle = args.ElementAtOrDefault(2) == "idle";
        var count = int.Parse(args.ElementAtOrDefault(3) ?? "4");
        var duration = double.Parse(args.ElementAtOrDefault(4) ?? "15", System.Globalization.CultureInfo.InvariantCulture);
        if (count < 1 || count > 16 || duration < 5 || duration > 3600)
            throw new ArgumentOutOfRangeException(nameof(args));
        var app = new Application();
        var factory = new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory());
        var animators = new List<PetAnimationController>();
        var windows = new List<Window>();
        var triangles = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var species = PetCustomizationCatalog.Species[(6 + i) % PetCustomizationCatalog.Species.Count];
            var appearance = new PetAppearance { SpeciesId = species.Id, BodyColorHex = species.PreviewHex!, HeadAccessoryId = accessory, AuraEffectId = aura };
            var rig = factory.BuildPetRig(appearance);
            if (!rig.IsExternalAsset) throw new InvalidOperationException("Expected Blender asset: " + species.Id);
            triangles.Add(rig.TotalTriangleCount);
            var animator = new PetAnimationController();
            animator.AttachRig(rig, appearance.AccentColorHex);
            animators.Add(animator);
            var view = new Viewport3D { Camera = new PerspectiveCamera(new Point3D(0, .30, 6.65), new Vector3D(0, -.02, -1), new Vector3D(0, 1, 0), 36) };
            view.Children.Add(new ModelVisual3D { Content = factory.CreateStudioLights() });
            view.Children.Add(new ModelVisual3D { Content = rig.RootModel });
            var window = new Window { Left = 40 + i * 220, Top = 80, Width = 214, Height = 224, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Content = view };
            windows.Add(window);
            window.Show();
        }
        using var process = Process.GetCurrentProcess();
        var gpu = new List<PerformanceCounter>();
        var watch = Stopwatch.StartNew();
        var previous = 0d;
        var start = 0d;
        var cpuStart = TimeSpan.Zero;
        var updates = 0;
        var callbacks = 0;
        var samples = 0;
        double ramSum = 0, gpuSum = 0;
        long ramFirst = 0, ramLast = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(idle ? 40 : 16) };
        EventHandler rendering = (_, _) => { if (start > 0) callbacks++; };
        CompositionTarget.Rendering += rendering;
        timer.Tick += (_, _) =>
        {
            var now = watch.Elapsed.TotalSeconds;
            var dt = now - previous;
            previous = now;
            foreach (var animator in animators)
            {
                if (!idle) animator.UpdateAudioSnapshot(.65f, .55f, .35f, updates % 30 == 0);
                animator.UpdateFrame(dt, .3, .1);
            }
            if (now < 3) return;
            if (start == 0)
            {
                try
                {
                    var category = new PerformanceCounterCategory("GPU Engine");
                    foreach (var instance in category.GetInstanceNames().Where(n => n.StartsWith($"pid_{process.Id}_") && n.Contains("engtype_3D")))
                    {
                        var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", instance, true);
                        gpu.Add(counter);
                        counter.NextValue();
                    }
                }
                catch (Exception e) { Console.Error.WriteLine("GPU unavailable: " + e.Message); }
                start = watch.Elapsed.TotalSeconds;
                previous = start;
                cpuStart = process.TotalProcessorTime;
                return;
            }
            updates++;
            var elapsed = now - start;
            if (elapsed >= samples + 1)
            {
                process.Refresh();
                ramLast = process.WorkingSet64;
                if (samples == 0) ramFirst = ramLast;
                ramSum += ramLast;
                gpuSum += gpu.Sum(c => c.NextValue());
                samples++;
            }
            if (elapsed < duration) return;
            timer.Stop();
            Console.WriteLine(JsonSerializer.Serialize(new { accessory, aura, idle, count, seconds = elapsed, samples, triangles, cpuPercent = 100 * (process.TotalProcessorTime - cpuStart).TotalSeconds / elapsed / Environment.ProcessorCount, gpu3DPercent = gpu.Count == 0 ? (double?)null : gpuSum / samples, ramMeanMiB = ramSum / samples / 1048576, ramFirstMiB = ramFirst / 1048576d, ramLastMiB = ramLast / 1048576d, updateHz = updates / elapsed, compositionCallbackHz = callbacks / elapsed }));
            CompositionTarget.Rendering -= rendering;
            foreach (var counter in gpu) counter.Dispose();
            foreach (var window in windows) window.Close();
            app.Shutdown();
        };
        timer.Start();
        app.Run();
    }
}
