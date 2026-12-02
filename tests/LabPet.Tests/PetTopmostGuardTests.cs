using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using LabPet.Client.Interop;
using Xunit;

namespace LabPet.Tests;

[Collection("WpfUi")]
public sealed class PetTopmostGuardTests
{
    [Fact]
    public async Task NativeDemotion_IsRecoveredByTimer_WithoutMovingOrStealingFocus()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var originalCount = PetTopmostGuard.AttachedCount;
            var pet = new Window { Width = 120, Height = 100, Left = 200, Top = 200, ShowActivated = false };
            var work = new Window { Width = 150, Height = 100, Left = 400, Top = 200 };
            var popup = new Popup { PlacementTarget = pet, Child = new TextBox { Text = "入力", Width = 100, Height = 30 }, StaysOpen = true };
            try
            {
                PetTopmostGuard.Attach(pet);
                PetTopmostGuard.Attach(pet);
                Assert.Equal(originalCount + 1, PetTopmostGuard.AttachedCount);
                pet.Show();
                work.Show();
                work.Activate();
                popup.IsOpen = true;
                await WpfTestHost.FlushAsync();
                var petHandle = new WindowInteropHelper(pet).Handle;
                var popupHandle = ((HwndSource)PresentationSource.FromVisual(popup.Child)).Handle;
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalBounds(pet, out var before));
                var foreground = GetForegroundWindow();
                var focus = System.Windows.Input.Keyboard.FocusedElement;
                Assert.True(SetWindowPos(petHandle, new IntPtr(-2), 0, 0, 0, 0, 0x0013 | 0x0200));
                Assert.Equal(0, GetWindowLong(petHandle, -20) & 8);
                var deadline = DateTime.UtcNow.AddSeconds(4);
                while ((GetWindowLong(petHandle, -20) & 8) == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(25);
                Assert.NotEqual(0, GetWindowLong(petHandle, -20) & 8);
                Assert.True(Win32WindowHelper.IsWindowAbove(petHandle, new WindowInteropHelper(work).Handle));
                Assert.True(Win32WindowHelper.IsWindowAbove(popupHandle, petHandle));
                Assert.Equal(foreground, GetForegroundWindow());
                Assert.Same(focus, System.Windows.Input.Keyboard.FocusedElement);
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalBounds(pet, out var after));
                Assert.Equal(before, after);
            }
            finally
            {
                popup.IsOpen = false;
                work.Close();
                pet.Close();
            }
            Assert.Equal(originalCount, PetTopmostGuard.AttachedCount);
            Assert.Equal(originalCount > 0, PetTopmostGuard.IsMonitoring);
        });
    }

    [Fact]
    public async Task HiddenWindow_IsNotRaisedOrShown_AndClosingReleasesGuard()
    {
        await WpfTestHost.RunAsync(async () =>
        {
            var originalCount = PetTopmostGuard.AttachedCount;
            var pet = new Window { Width = 100, Height = 100, ShowActivated = false };
            try
            {
                PetTopmostGuard.Attach(pet);
                pet.Show();
                await WpfTestHost.FlushAsync();
                pet.Hide();
                var handle = new WindowInteropHelper(pet).Handle;
                Assert.True(SetWindowPos(handle, new IntPtr(-2), 0, 0, 0, 0, 0x0013 | 0x0200));
                PetTopmostGuard.Refresh();
                Assert.False(pet.IsVisible);
                Assert.Equal(0, GetWindowLong(handle, -20) & 8);
                pet.Show();
                await WpfTestHost.FlushAsync();
                Assert.NotEqual(0, GetWindowLong(handle, -20) & 8);
            }
            finally { pet.Close(); }
            Assert.Equal(originalCount, PetTopmostGuard.AttachedCount);
            Assert.Equal(originalCount > 0, PetTopmostGuard.IsMonitoring);
        });
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
}
