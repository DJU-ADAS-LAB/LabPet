using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var idle = args.Contains("idle");
        var durationOption = args.FirstOrDefault(a => a.StartsWith("--seconds=", StringComparison.Ordinal));
        var measurementSeconds = durationOption is null ? 12 :
            int.Parse(durationOption[10..], System.Globalization.CultureInfo.InvariantCulture);
        if (measurementSeconds < 1 || measurementSeconds > 86400)
            throw new ArgumentOutOfRangeException(nameof(args), "Measurement duration must be 1..86400 seconds.");
        var accessory = args.ElementAtOrDefault(0) ?? "headset";
        var aura = args.ElementAtOrDefault(1) ?? "music_notes";
        var app = new Application();
        var factory = new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory());
        var animators = new List<PetAnimationController>();
        foreach (var (species, index) in new[] { "usagi", "chiikawa", "chibi_cat", "fluffy_puppy" }.Select((s, i) => (s, i)))
        {
            var appearance = new PetAppearance { SpeciesId = species, HeadAccessoryId = accessory, AuraEffectId = aura };
            var rig = factory.BuildPetRig(appearance);
            if (!rig.IsExternalAsset) throw new InvalidOperationException($"External asset missing: {species}");
            Console.WriteLine($"{species}: triangles={rig.TotalTriangleCount}");
            var animator = new PetAnimationController();
            animator.AttachRig(rig, appearance.AccentColorHex);
            animators.Add(animator);
            var view = new Viewport3D { Camera = new PerspectiveCamera(new Point3D(0, .30, 6.65),
                new Vector3D(0, -.02, -1), new Vector3D(0, 1, 0), 36) };
            view.Children.Add(new ModelVisual3D { Content = factory.CreateStudioLights() });
            view.Children.Add(new ModelVisual3D { Content = rig.RootModel });
            new Window { Left = 80 + index * 220, Top = 100, Width = 214, Height = 224,
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Content = view }.Show();
        }
        var process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        var previous = 0d;
        var start = 0d;
        var cpu = TimeSpan.Zero;
        var updates = 0;
        var composites = 0;
        var samples = 0;
        long ram = 0;
        var gpu = new List<PerformanceCounter>();
        var gpuSum = 0f;
        CompositionTarget.Rendering += (_, _) => { if (start > 0) composites++; };
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(idle ? 40 : 16) };
        timer.Tick += (_, _) =>
        {
            var now = clock.Elapsed.TotalSeconds;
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
                    foreach (var name in new PerformanceCounterCategory("GPU Engine").GetInstanceNames()
                        .Where(n => n.StartsWith($"pid_{process.Id}_") && n.Contains("engtype_3D")))
                    {
                        var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                        counter.NextValue();
                        gpu.Add(counter);
                    }
                }
                catch (Exception e) { Console.Error.WriteLine(e.Message); }
                start = clock.Elapsed.TotalSeconds;
                cpu = process.TotalProcessorTime;
                return;
            }
            updates++;
            if (now - start >= samples + 1)
            {
                process.Refresh();
                ram += process.WorkingSet64;
                gpuSum += gpu.Sum(c => c.NextValue());
                samples++;
            }
            if (now - start < measurementSeconds) return;
            var seconds = now - start;
            Console.WriteLine(FormattableString.Invariant($"{accessory}/{aura} idle={idle} CPU={100 * (process.TotalProcessorTime - cpu).TotalSeconds / seconds / Environment.ProcessorCount:F2}% GPU={(gpu.Count == 0 ? float.NaN : gpuSum / samples):F2}% RAM={ram / (double)samples / 1048576:F1}MiB UPDATE={updates / seconds:F1}Hz COMPOSE={composites / seconds:F1}Hz"));
            timer.Stop();
            foreach (var counter in gpu) counter.Dispose();
            app.Shutdown();
        };
        timer.Start();
        app.Run();
    }
}
