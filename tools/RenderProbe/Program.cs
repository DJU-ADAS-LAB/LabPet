using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Controls;
using LabPet.Client.Interop;
using LabPet.Client.Rendering;
using LabPet.Shared.Models;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Animations;
using HelixToolkit.SharpDX.Assimp;
using HelixToolkit.SharpDX.Model.Scene;
using HelixToolkit.Wpf.SharpDX;

internal static class Program
{

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(ScreenPoint point);
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect { public int Left, Top, Right, Bottom; }
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref MonitorRect rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr order, int x, int y, int w, int h, uint flags);

    private static List<MonitorRect> Monitors()
    {
        var monitors = new List<MonitorRect>();
        EnumDisplayMonitors(0, 0, (IntPtr monitor, IntPtr dc, ref MonitorRect rect, IntPtr data) =>
        {
            monitors.Add(rect);
            return true;
        }, 0);
        return monitors;
    }
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    private static uint DesktopPixel(Window window, Point p)
    {
        var screen = window.PointToScreen(p);
        var dc = GetDC(IntPtr.Zero);
        try { return GetPixel(dc, (int)screen.X, (int)screen.Y); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        using var effects = new DefaultEffectsManager();
        var model = new Importer().Load(Path.GetFullPath(args[0]))
            ?? throw new InvalidDataException("GLB를 읽지 못했습니다.");
        using var view = new Viewport3DX
        {
            EffectsManager = effects, BackgroundColor = Color.FromArgb(0, 0, 0, 0),
            EnableSwapChainRendering = false, ShowViewCube = false, ShowCoordinateSystem = false,
            Camera = new HelixToolkit.Wpf.SharpDX.OrthographicCamera
            {
                Position = new Point3D(0, 0.2, 5), LookDirection = new Vector3D(0, 0, -5),
                UpDirection = new Vector3D(0, 1, 0), Width = 3
            }
        };
        var group = new SceneNodeGroupModel3D();
        var guest = new Importer().Load(Path.GetFullPath(args[0])) ?? throw new InvalidDataException("방문 GLB 오류");
        guest.Root.ModelMatrix = System.Numerics.Matrix4x4.CreateScale(0.50f)
            * System.Numerics.Matrix4x4.CreateTranslation(0.95f, 0.18f, 0);
        group.AddNode(guest.Root);
        var guestClip = guest.Animations!.CreateAnimationUpdaters().Values.First();
        guestClip.RepeatMode = AnimationRepeatMode.Loop;
        group.AddNode(model.Root);
        view.Items.Add(group);
        view.Items.Add(new HelixToolkit.Wpf.SharpDX.AmbientLight3D { Color = Colors.White });
        var nodes = model.Root.Traverse().OfType<BoneSkinMeshNode>().ToArray();
        var clips = model.Animations!.CreateAnimationUpdaters();
        Console.WriteLine($"스킨 메시 {nodes.Length}, 클립 {string.Join(", ", clips.Keys)}");
        var clip = clips.Values.First();
        clip.RepeatMode = AnimationRepeatMode.Loop;
        var background = new Window { Left = 50, Top = 50, Width = 320, Height = 320,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.Magenta, ShowInTaskbar = false,
            Topmost = true, ShowActivated = false };
        background.Show();
        background.UpdateLayout();
        var window = new Window { Width = 320, Height = 320, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, Content = view,
            ShowInTaskbar = false, Title = "LabPet GPU 검증" };
        window.MouseLeftButtonDown += (_, _) => window.DragMove();
        window.Owner = background;
        window.Left = background.Left;
        window.Top = background.Top;
        var watch = Stopwatch.StartNew();
        var frames = 0;
        uint corner = 0, center = 0, controlCorner = 0, controlCenter = 0;
        bool control = false, hitPet = false, hitBehind = false;
        int invalidFrames = 0;
        var factory = new BlenderAssetPetMeshFactory(new ProceduralPetMeshFactory());
        var rig = factory.BuildPetRig(new PetAppearance { SpeciesId = "usagi" }, PetRigEffects.None);
        var reference = new Viewport3D { Camera = new System.Windows.Media.Media3D.OrthographicCamera(
            new Point3D(0, 0.2, 5), new Vector3D(0, 0, -5), new Vector3D(0, 1, 0), 3) };
        reference.Children.Add(new ModelVisual3D { Content = factory.CreateStudioLights() });
        reference.Children.Add(new ModelVisual3D { Content = rig.RootModel });
        float movement = 0;
        var tracked = nodes.First(n => n.Bones?.Any(b => b.Name == "Joint_LeftArm") == true && n.Name.Contains("LeftArm"));
        System.Numerics.Vector3[]? first = null;
        var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        view.OnRendered += (_, _) => frames++;
        var screens = Monitors();
        int screenIndex = -1;
        var monitorPassed = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            clip.Update((float)watch.Elapsed.TotalSeconds, 1);
            guestClip.Update((float)watch.Elapsed.TotalSeconds + 0.20f, 1);
            if (!control && frames > 5)
            {
                corner = DesktopPixel(window, new Point(8, 8));
                center = DesktopPixel(window, new Point(160, 160));
                if (tracked.TryGetSkinnedVertices(effects) is { } vertices)
                {
                    if (vertices.Any(v => !float.IsFinite(v.LengthSquared()))) invalidFrames++;
                    else first ??= vertices.ToArray();
                    for (var i = 0; first != null && i < vertices.Length; i++)
                    {
                        var delta = System.Numerics.Vector3.Distance(first[i], vertices[i]);
                        if (float.IsFinite(delta)) movement = Math.Max(movement, delta);
                    }
                }
            }
            var seconds = watch.Elapsed.TotalSeconds;
            if (!control && seconds >= 6)
            {
                Console.WriteLine($"SharpDX 렌더 {frames}프레임 / {seconds:F2}초, CPU {(process.TotalProcessorTime-cpu).TotalSeconds/seconds*100/Environment.ProcessorCount:F2}%, 작업 집합 {process.WorkingSet64/1048576} MiB");
                control = true;
                window.Content = reference;
            }
            if (seconds >= 7)
            {
                controlCorner = DesktopPixel(window, new Point(8, 8));
                controlCenter = DesktopPixel(window, new Point(160, 160));
                var p = window.PointToScreen(new Point(160, 160));
                var hit = WindowFromPoint(new((int)p.X, (int)p.Y));
                if (seconds < 7.5) hitPet |= hit == new WindowInteropHelper(window).Handle;
                else if (seconds < 8) Win32WindowHelper.SetClickThrough(window, true);
                else hitBehind |= hit == new WindowInteropHelper(background).Handle;
            }
            if (seconds >= 8.5 + (screenIndex + 1))
            {
                if (screenIndex >= 0)
                {
                    Console.WriteLine($"화면 {screenIndex+1} DPI {VisualTreeHelper.GetDpi(window).PixelsPerInchX}, WPF 모서리 {controlCorner:X6}, 중앙 {controlCenter:X6}");
                    monitorPassed &= controlCorner == 0xff00ff && controlCenter != controlCorner;
                }
                screenIndex++;
                if (screenIndex == screens.Count)
                {
                    Console.WriteLine($"모니터 {screens.Count}, 클릭 전환 {hitPet}/{hitBehind}");
                    window.Close();
                    background.Close();
                }
                else
                {
                    var rect = screens[screenIndex];
                    foreach (var target in new[] { background, window })
                        SetWindowPos(new WindowInteropHelper(target).Handle, 0, rect.Left+50, rect.Top+50, 0, 0, 0x15);
                }
            }
        };
        window.Loaded += (_, _) => timer.Start();
        window.Closed += (_, _) => timer.Stop();
        app.Run(window);
        Console.WriteLine($"SharpDX 모서리 {corner:X6}, 중앙 {center:X6}, GPU 정점 이동 {movement:F5}, 비유한 프레임 {invalidFrames}");
        Console.WriteLine($"WPF 대조 창 모서리 {controlCorner:X6}, 중앙 {controlCenter:X6}");
        return frames > 1 && invalidFrames == 0 && movement > 0 && corner == 0xff00ff &&
            center != corner && controlCorner == 0xff00ff && hitPet && hitBehind && monitorPassed ? 0 : 1;
    }
}
