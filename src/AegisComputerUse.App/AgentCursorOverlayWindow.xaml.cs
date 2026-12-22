using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using AegisComputerUse.Core.Native;

namespace AegisComputerUse.App;

/// <summary>
/// Transparent, click-through, capture-excluded floating virtual cursor overlay
/// that visually shows where the Aegis AI agent is pointing and clicking while
/// keeping the user's own hardware cursor free.
/// </summary>
public partial class AgentCursorOverlayWindow : Window
{
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    public AgentCursorOverlayWindow()
    {
        InitializeComponent();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Make 100% click-through & non-activating so user's own mouse never gets blocked
        int exStyle = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE);
        exStyle |= Win32Interop.WS_EX_TRANSPARENT | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE;
        Win32Interop.SetWindowLong(hwnd, Win32Interop.GWL_EXSTYLE, exStyle);

        // Exclude from screenshots so the AI never sees its own virtual cursor
        Win32Interop.SetWindowDisplayAffinity(hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            _dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            _dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
        }
    }

    public void MoveToScreenPoint(int screenX, int screenY, string actionLabel, bool isClick)
    {
        // Tip hotspot sits at (11.5, 11.5) inside the 64x64 overlay canvas so glow & white border never clip
        double dipX = screenX / Math.Max(0.5, _dpiScaleX) - 11.5;
        double dipY = screenY / Math.Max(0.5, _dpiScaleY) - 11.5;
        if (!double.IsFinite(dipX) || !double.IsFinite(dipY))
            return;

        bool wasHiddenOrUnset = !IsVisible || double.IsNaN(Left) || double.IsNaN(Top);
        if (wasHiddenOrUnset)
        {
            BeginAnimation(LeftProperty, null);
            BeginAnimation(TopProperty, null);
            Left = dipX;
            Top = dipY;
            if (!IsVisible) Show();
        }
        else
        {
            double fromX = Left;
            double fromY = Top;
            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(LeftProperty, new DoubleAnimation(fromX, dipX, TimeSpan.FromMilliseconds(65)) { EasingFunction = ease });
            BeginAnimation(TopProperty, new DoubleAnimation(fromY, dipY, TimeSpan.FromMilliseconds(65)) { EasingFunction = ease });
        }

        if (isClick)
        {
            PlayClickRipple();
        }
    }

    public void HideOverlay()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void PlayClickRipple()
    {
        var scaleAnim = new DoubleAnimation(0.35, 1.25, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var opacityAnim = new DoubleAnimation(0.85, 0.0, TimeSpan.FromMilliseconds(200));

        RippleScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleAnim);
        RippleScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleAnim);
        ClickRipple.BeginAnimation(OpacityProperty, opacityAnim);
    }
}
