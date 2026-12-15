using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;

internal static class Program
{
    private static readonly IPetMeshFactory Factory = new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory());

    [STAThread]
    private static void Main(string[] args)
    {
        if (args[0] == "aura-fallback")
        {
            var fallback = new ProceduralPetMeshFactory();
            var checkedCount = 0;
            foreach (var species in PetCustomizationCatalog.Species)
            foreach (var aura in new[] { "halo_ring", "music_notes", "snowflakes", "starlight", "aurora", "fireflies", "cherry_blossom", "milky_way", "electric" })
            {
                var appearance = new PetAppearance { SpeciesId = species.Id, AuraEffectId = aura };
                var rig = fallback.BuildPetRig(appearance, PetRigEffects.None);
                if (rig.IsExternalAsset || rig.AuraParticles.Count != 8 || rig.AuraEffectId != aura)
                    throw new InvalidDataException($"폴백 풀 불일치: {species.Id}/{aura}");
                var animator = new PetAnimationController();
                animator.AttachRig(rig, appearance.AccentColorHex);
                for (var frame = 0; frame < 420; frame++)
                {
                    animator.UpdateAudioSnapshot(0.65f, 0.50f, 0.40f, frame % 30 == 0);
                    animator.UpdateFrame(1d / 60, 0.4, -0.1);
                    foreach (var p in rig.AuraParticles)
                        if (!double.IsFinite(p.Translate.OffsetX + p.Translate.OffsetY + p.Translate.OffsetZ
                            + p.Scale.ScaleX + p.Scale.ScaleY + p.Scale.ScaleZ + p.Rotation.Angle)
                            || p.Scale.ScaleX <= 0 || p.Scale.ScaleY <= 0 || p.Scale.ScaleZ <= 0)
                            throw new InvalidDataException($"잘못된 입자 변환: {species.Id}/{aura}/{frame}");
                }
                checkedCount++;
            }
            Console.WriteLine($"폴백 오라 검증 통과: {checkedCount}개 조합, 조합당 420프레임");
        }
        else if (args[0] == "render") Render(args[1], args.Skip(2).FirstOrDefault());
        else if (args[0] == "auras")
        {
            Directory.CreateDirectory(args[1]);
            static int Triangles(Model3D model) => model is GeometryModel3D { Geometry: MeshGeometry3D mesh }
                ? mesh.TriangleIndices.Count / 3
                : model is Model3DGroup group ? group.Children.Sum(Triangles) : 0;
            foreach (var species in PetCustomizationCatalog.Species)
            foreach (var aura in new[] { "halo_ring", "music_notes", "snowflakes", "starlight", "aurora", "fireflies", "cherry_blossom", "milky_way", "electric" })
            {
                var appearance = new PetAppearance { SpeciesId = species.Id,
                    BodyColorHex = species.PreviewHex!, AuraEffectId = aura };
                var rig = Factory.BuildPetRig(appearance, PetRigEffects.None);
                var actual = Triangles(rig.RootModel);
                if (actual != rig.TotalTriangleCount)
                    throw new InvalidDataException($"삼각형 집계 불일치: {species.Id}/{aura} {actual}/{rig.TotalTriangleCount}");
                var animator = new PetAnimationController();
                animator.AttachRig(rig, appearance.AccentColorHex);
                for (var frame = 0; frame < 180; frame++)
                {
                    animator.UpdateAudioSnapshot(0.65f, 0.50f, 0.40f, frame % 30 == 0);
                    animator.UpdateFrame(1d / 60, 0.4, -0.1);
                    if (frame % 60 == 59)
                    {
                        var name = $"{species.Id}_{aura}_{frame:D3}.png";
                        Save(View(rig, 20), 320, 320, Path.Combine(args[1], name));
                        var desktop = View(rig, 0);
                        desktop.Camera = new PerspectiveCamera(new Point3D(0, 0.30, 6.65),
                            new Vector3D(0, -0.02, -1), new Vector3D(0, 1, 0), 36);
                        var desktopDirectory = Path.Combine(args[1], "desktop");
                        Directory.CreateDirectory(desktopDirectory);
                        Save(desktop, 214, 224, Path.Combine(desktopDirectory, name));
                        ViewportClipAudit.Check(desktop, 214, 224, Path.Combine(desktopDirectory, name));
                        AuraVisibilityAudit.Check(desktop, 214, 224, Path.Combine(desktopDirectory, name), rig);
                    }
                }
                Console.WriteLine($"오라 캡처: {species.Id}/{aura}, pool={rig.AuraParticles.Count}, triangles={actual}");
            }
        }
        else if (args[0] == "effects") RenderEffects(args[1]);
        else if (args[0] == "animate") Animate(args[1]);
        else if (args[0] == "update") CheckPortableUpdate(args[1]).GetAwaiter().GetResult();
        else Benchmark(args[0]);
    }

    // 기존 포터블의 current 폴더에 이 검증 도구를 복사해 실제 설치 버전과 피드를 사용한다.
    private static async Task CheckPortableUpdate(string feed)
    {
        Velopack.VelopackApp.Build().Run();
        var manager = new Velopack.UpdateManager(Path.GetFullPath(feed));
        var update = await manager.CheckForUpdatesAsync() ?? throw new InvalidDataException("업데이트 후보 없음");
        Console.WriteLine($"현재 {manager.CurrentVersion}, 후보 {update.TargetFullRelease.Version}");
        await manager.DownloadUpdatesAsync(update);
        Console.WriteLine($"다운로드 완료 {manager.UpdatePendingRestart?.Version}");
    }

    private static Viewport3D View(PetRigHandle rig, double degrees)
    {
        var angle = degrees * Math.PI / 180;
        var eye = new Vector3D(Math.Sin(angle) * 5, 0.45, Math.Cos(angle) * 5);
        var view = new Viewport3D { Camera = new OrthographicCamera(new Point3D(0, 0.30, 0) + eye,
            -eye, new Vector3D(0, 1, 0), 3.45) };
        view.Children.Add(new ModelVisual3D { Content = Factory.CreateStudioLights() });
        view.Children.Add(new ModelVisual3D { Content = rig.RootModel });
        return view;
    }

    private static void Render(string directory, string? species)
    {
        Directory.CreateDirectory(directory);
        foreach (var option in PetCustomizationCatalog.Species.Where(o => species == null || o.Id == species))
        foreach (var (pose, degrees) in new (string, double)[] {
            ("정면",0), ("측면",90), ("후면",180), ("사선",45), ("인사",20),
            ("왼쪽30도",-30), ("왼쪽45도",-45), ("왼쪽60도",-60), ("왼쪽75도",-75), ("왼쪽측면",-90),
            ("수면",10), ("타이핑",25), ("춤1",15), ("춤2",15) })
        {
            var appearance = new PetAppearance { SpeciesId = option.Id, BodyColorHex = option.PreviewHex!,
                HeadAccessoryId = pose == "인사" ? "crown" : "none" };
            var rig = Factory.BuildPetRig(appearance, pose == "타이핑" ? PetRigEffects.TypingKeyboard : PetRigEffects.None);
            var animator = new PetAnimationController();
            animator.AttachRig(rig, appearance.AccentColorHex);
            if (pose == "수면") animator.SetSleeping(true);
            if (pose == "인사") animator.TriggerPetReaction();
            int frames = pose switch { "수면" => 150, "타이핑" => 39, "춤1" => 76, "춤2" => 98, "인사" => 12, _ => 0 };
            for (int i = 0; i < frames; i++)
            {
                if (pose.StartsWith("춤")) animator.UpdateAudioSnapshot(0.8f, 0.65f, 0.5f, i % 30 == 0);
                if (pose == "타이핑" && i % 12 == 0) animator.TriggerTypingPawTap();
                animator.UpdateFrame(1d / 60, 0.15, -0.05);
            }
            var view = View(rig, degrees);
            var name = option.Id + "_" + pose + ".png";
            Save(view, 320, 320, Path.Combine(directory, name));
            Directory.CreateDirectory(Path.Combine(directory, "기본크기"));
            var angle = degrees * Math.PI / 180;
            view.Camera = new PerspectiveCamera(new Point3D(6.65 * Math.Sin(angle), 0.30, 6.65 * Math.Cos(angle)),
                new Vector3D(-Math.Sin(angle), -0.02, -Math.Cos(angle)), new Vector3D(0, 1, 0), 36);
            Save(view, 214, 224, Path.Combine(directory, "기본크기", name));
        }
    }

    private static void RenderEffects(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var option in PetCustomizationCatalog.Species)
        foreach (var accessory in new[] { "sprout", "ribbon", "headset", "santa_hat", "crown" })
        {
            var appearance = new PetAppearance
            {
                SpeciesId = option.Id, BodyColorHex = option.PreviewHex!,
                HeadAccessoryId = accessory,
                AuraEffectId = accessory == "santa_hat" ? "snowflakes" : "music_notes"
            };
            var rig = Factory.BuildPetRig(appearance, PetRigEffects.None);
            var animator = new PetAnimationController();
            animator.AttachRig(rig, appearance.AccentColorHex);
            foreach (var frame in new[] { 45, 90, 135 })
            {
                for (var i = 0; i < 45; i++)
                {
                    animator.UpdateAudioSnapshot(0.65f, 0.50f, 0.40f, i % 30 == 0);
                    animator.UpdateFrame(1d / 60, 0.65, -0.15);
                }
                var name = $"{option.Id}_{accessory}_{frame:D3}.png";
                Save(View(rig, 20), 320, 320, Path.Combine(directory, name));
            }
            Console.WriteLine($"캡처: {option.Id}/{accessory}, external={rig.IsExternalAsset}, pool={rig.AuraParticles.Count}");
        }
    }

    private static void Animate(string directory)
    {
        Directory.CreateDirectory(directory);
        var rig = Factory.BuildPetRig(new PetAppearance { SpeciesId = "usagi", BodyColorHex = "#FFF7CC" });
        var animator = new PetAnimationController();
        animator.AttachRig(rig, "#FF9EB5");
        var view = View(rig, 20);
        for (int frame = 0; frame < 180; frame++)
        {
            if (frame == 75) animator.TriggerPetReaction();
            if (frame % 15 == 0 && frame > 108) animator.TriggerTypingPawTap();
            animator.UpdateAudioSnapshot(0.65f, 0.50f, 0.40f, frame % 30 == 0);
            animator.UpdateFrame(1d / 60, Math.Sin(frame / 42d), 0.1);
            if (frame % 3 == 0) Save(view, 240, 240, Path.Combine(directory, $"{frame:D3}.png"));
        }
    }

    private static void Save(Viewport3D view, int width, int height, string path)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        png.Save(stream);
    }

    private static void Benchmark(string mode)
    {
        // 실행 인수: 모드:액세서리ID:오라ID. 같은 조합으로 수정 전후를 비교한다.
        var options = mode.Split(':');
        mode = options[0];
        var accessoryId = options.Length > 1 ? options[1] : "none";
        var auraId = options.Length > 2 ? options[2] : "none";
        var app = new Application();
        var animators = new List<PetAnimationController>();
        var windows = new List<Window>();
        var longRun = mode == "soak";
        var count = mode == "multi" || longRun ? 4 : 1;
        for (int i = 0; i < count; i++)
        {
            var option = PetCustomizationCatalog.Species[(6 + i) % PetCustomizationCatalog.Species.Count];
            var appearance = new PetAppearance
            {
                SpeciesId = option.Id, BodyColorHex = option.PreviewHex!,
                HeadAccessoryId = accessoryId, AuraEffectId = auraId
            };
            Console.WriteLine($"측정 외형: {appearance.SpeciesId}, 액세서리={accessoryId}, 오라={auraId}");
            var rig = Factory.BuildPetRig(appearance);
            Console.WriteLine($"렌더 경로: external={rig.IsExternalAsset}, aura={rig.AuraEffectId}, pool={rig.AuraParticles.Count}, triangles={rig.TotalTriangleCount}");
            if (auraId == "music_notes" && rig.IsExternalAsset && rig.AuraParticles.Count != 8)
                throw new InvalidOperationException("음표 오라 독립 풀 생성 실패");
            var animator = new PetAnimationController();
            animator.AttachRig(rig, appearance.AccentColorHex);
            animators.Add(animator);
            var window = new Window { Left = 80 + i * 160, Top = 100, Width = 160, Height = 160,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
                Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                Content = View(rig, 0) };
            windows.Add(window);
            window.Show();
        }
        var clock = Stopwatch.StartNew();
        var process = Process.GetCurrentProcess();
        var cpu = TimeSpan.Zero;
        int updates = 0, composites = 0;
        var start = 0d;
        var previous = 0d;
        long ram = 0;
        long firstRam = 0, lastRam = 0;
        int handles = 0;
        var gpu = new List<PerformanceCounter>();
        float gpuSum = 0;
        int samples = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Render)
            { Interval = TimeSpan.FromMilliseconds(mode == "idle" ? 40 : 16) };
        CompositionTarget.Rendering += (_, _) => { if (start > 0) composites++; };
        timer.Tick += (_, _) =>
        {
            var now = clock.Elapsed.TotalSeconds;
            var dt = now - previous;
            previous = now;
            foreach (var animator in animators)
            {
                if (longRun)
                {
                    animator.SetSleeping(now % 20 < 4);
                    if (updates % 17 == 0) animator.TriggerTypingPawTap();
                }
                if (mode != "idle") animator.UpdateAudioSnapshot(0.65f, 0.55f, 0.35f, updates % 30 == 0);
                animator.UpdateFrame(dt, 0.3, 0.1);
            }
            if (now < 2) return;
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
                catch (Exception e) { Console.Error.WriteLine(e.Message); }
                start = clock.Elapsed.TotalSeconds;
                cpu = process.TotalProcessorTime;
                return;
            }
            updates++;
            if (now - start >= samples + 1)
            {
                process.Refresh();
                lastRam = process.WorkingSet64;
                if (samples == 0) firstRam = lastRam;
                ram += lastRam;
                handles = process.HandleCount;
                if (longRun && samples % 60 == 0)
                    Console.WriteLine($"경과 {samples}초, 작업 집합 {lastRam / 1048576.0:F1}MiB, 프로세스 핸들 {handles}");
                gpuSum += gpu.Sum(c => c.NextValue());
                samples++;
            }
            if (now - start < (longRun ? 300 : 8)) return;
            if (longRun) Console.WriteLine($"갱신 {updates}회, 작업 집합 시작 {firstRam / 1048576.0:F1}MiB, 종료 {lastRam / 1048576.0:F1}MiB, 종료 핸들 {handles}");
            var seconds = now - start;
            Console.WriteLine(FormattableString.Invariant(
                $"{mode} CPU={100*(process.TotalProcessorTime-cpu).TotalSeconds/seconds/Environment.ProcessorCount:F2}% GPU={(gpu.Count == 0 ? float.NaN : gpuSum/samples):F2}% RAM={ram/samples/1048576.0:F1}MiB UPDATE={updates/seconds:F1}Hz COMPOSE={composites/seconds:F1}Hz"));
            timer.Stop();
            foreach (var c in gpu) c.Dispose();
            foreach (var w in windows) w.Close();
        };
        timer.Start();
        app.Run();
    }
}
