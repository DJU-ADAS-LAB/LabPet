using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LabPet.Client.Social;

namespace LabPet.Client.Views;

public partial class VisitorPetWindow
{
    private Button? _greetOverlayButton;
    private Button? _snowballOverlayButton;
    private Button? _eggOverlayButton;
    private StackPanel? _interactionStrip;
    private StackPanel? _leftInteractionStrip;

    private void InitializeInteractionOverlay()
    {
        if (DismissButton.Parent is not Canvas canvas) return;
        _interactionStrip = new StackPanel { Background = Brushes.Transparent, Width = DismissButton.Width + 8 };
        canvas.Children.Add(_interactionStrip);
        Panel.SetZIndex(_interactionStrip, 10);
        _greetOverlayButton = CreateInteractionButton("👋", "인사하기");
        _snowballOverlayButton = CreateInteractionButton("❄", "눈덩이 던지기");
        _greetOverlayButton.Click += PetFriendMenu_Click;
        _interactionStrip.Children.Add(_greetOverlayButton);
        _interactionStrip.Children.Add(_snowballOverlayButton);
        _interactionStrip.MouseEnter += VisitorSurface_MouseEnter;
        _interactionStrip.MouseLeave += VisitorSurface_MouseLeave;
        // 메뉴의 DataContext는 모든 화면이 공유하는 대상별 SnowballAction이다.
        _snowballOverlayButton.SetBinding(Button.CommandProperty,
            new Binding("DataContext.Command") { Source = SnowballMenuItem });
        _snowballOverlayButton.SetBinding(ToolTipProperty,
            new Binding("DataContext.Tooltip") { Source = SnowballMenuItem });
        _snowballOverlayButton.SetBinding(IsEnabledProperty,
            new Binding("IsEnabled") { Source = SnowballMenuItem });
        _greetOverlayButton.SetBinding(ToolTipProperty,
            new Binding("ToolTip") { Source = PetFriendMenuItem });
        _greetOverlayButton.SetBinding(IsEnabledProperty,
            new Binding("IsEnabled") { Source = PetFriendMenuItem });
        _interactionStrip.Opacity = 0;
        _interactionStrip.IsHitTestVisible = false;

        // 펫 왼쪽에 달걀 던지기 버튼을 배치하며, 세로 높이는 오른쪽 눈덩이 버튼과 정확히 맞춘다.
        _leftInteractionStrip = new StackPanel { Background = Brushes.Transparent, Width = DismissButton.Width + 8 };
        canvas.Children.Add(_leftInteractionStrip);
        Panel.SetZIndex(_leftInteractionStrip, 10);
        _eggOverlayButton = CreateInteractionButton("🥚", "달걀 던지기");
        _eggOverlayButton.Content = LabPet.Client.Rendering.ProjectileVisualFactory.CreateButtonEggIcon(10.5);
        _leftInteractionStrip.Children.Add(_eggOverlayButton);
        _leftInteractionStrip.MouseEnter += VisitorSurface_MouseEnter;
        _leftInteractionStrip.MouseLeave += VisitorSurface_MouseLeave;
        _eggOverlayButton.SetBinding(Button.CommandProperty,
            new Binding("DataContext.Command") { Source = EggMenuItem });
        _eggOverlayButton.SetBinding(ToolTipProperty,
            new Binding("DataContext.Tooltip") { Source = EggMenuItem });
        _eggOverlayButton.SetBinding(IsEnabledProperty,
            new Binding("IsEnabled") { Source = EggMenuItem });
        _leftInteractionStrip.Opacity = 0;
        _leftInteractionStrip.IsHitTestVisible = false;
    }

    private Button CreateInteractionButton(string icon, string label)
    {
        var button = new Button
        {
            Content = icon, ToolTip = label, Width = DismissButton.Width,
            Height = DismissButton.Height, Style = DismissButton.Style,
            Template = DismissButton.Template, Background = DismissButton.Background,
            Foreground = DismissButton.Foreground, BorderBrush = DismissButton.BorderBrush,
            BorderThickness = DismissButton.BorderThickness, FontSize = DismissButton.FontSize,
            Padding = DismissButton.Padding, Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 2, 4, 2)
        };
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }

    private void SetInteractionOverlayVisible(bool visible)
    {
        var duration = TimeSpan.FromMilliseconds(visible ? 160 : 200);
        var targetOpacity = visible ? _petOpacity : 0;
        if (_interactionStrip is not null)
        {
            _interactionStrip.IsHitTestVisible = visible;
            _interactionStrip.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, duration));
        }
        if (_leftInteractionStrip is not null)
        {
            _leftInteractionStrip.IsHitTestVisible = visible;
            _leftInteractionStrip.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, duration));
        }
        if (visible && (_interactionStrip is not null || _leftInteractionStrip is not null))
            VisitorContextMenu_Opened(this, new RoutedEventArgs());
    }

    private void SyncInteractionOverlayOpacity()
    {
        var duration = TimeSpan.FromMilliseconds(80);
        if (_interactionStrip is { IsHitTestVisible: true })
            _interactionStrip.BeginAnimation(OpacityProperty, new DoubleAnimation(_petOpacity, duration));
        if (_leftInteractionStrip is { IsHitTestVisible: true })
            _leftInteractionStrip.BeginAnimation(OpacityProperty, new DoubleAnimation(_petOpacity, duration));
    }

    private void PositionInteractionOverlay(double rightLeft, double top, double leftSideX)
    {
        if (_interactionStrip is null || DismissButton.Parent is not Canvas canvas) return;
        _interactionStrip.Measure(new Size(_interactionStrip.Width, double.PositiveInfinity));
        var groupHeight = DismissButton.Height + 2 + _interactionStrip.DesiredSize.Height;
        // 이름표의 RenderTransform까지 반영한 실제 상단보다 버튼 묶음을 위에 둔다.
        var nameplateTop = VisitorNameplate.TranslatePoint(new Point(), canvas).Y;
        var maxTop = Math.Max(0, Math.Min(VisitorViewport.ActualHeight, nameplateTop) - groupHeight - 8);
        top = Math.Clamp(top, 0, maxTop);
        Canvas.SetTop(DismissButton, top);
        var rightStripTop = top + DismissButton.Height + 2;
        Canvas.SetLeft(_interactionStrip, rightLeft - 4);
        Canvas.SetTop(_interactionStrip, rightStripTop);

        if (_leftInteractionStrip is not null)
        {
            // 오른쪽 눈덩이 버튼은 인사 버튼 슬롯 바로 아래에 있으므로, 왼쪽 달걀 스트립 상단을 동일하게 맞춘다.
            var greetSlotHeight = _greetOverlayButton is { DesiredSize.Height: > 0 } greet
                ? greet.DesiredSize.Height
                : DismissButton.Height + 4;
            Canvas.SetLeft(_leftInteractionStrip, leftSideX - 4);
            Canvas.SetTop(_leftInteractionStrip, rightStripTop + greetSlotHeight);
        }
    }
}
