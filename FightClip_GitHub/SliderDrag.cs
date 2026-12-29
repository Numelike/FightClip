using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FightClip;

/// <summary>
/// 横向きスライダーの、つまみ以外の場所を押しても反応し、そのままドラッグできるようにする。
/// </summary>
public static class SliderDrag
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SliderDrag), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
            return;

        slider.PreviewMouseLeftButtonDown -= Slider_MouseDown;
        slider.PreviewMouseMove -= Slider_MouseMove;
        slider.PreviewMouseLeftButtonUp -= Slider_MouseUp;
        if ((bool)e.NewValue)
        {
            slider.PreviewMouseLeftButtonDown += Slider_MouseDown;
            slider.PreviewMouseMove += Slider_MouseMove;
            slider.PreviewMouseLeftButtonUp += Slider_MouseUp;
        }
    }

    private static void Slider_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        slider.Focus();
        if (!slider.CaptureMouse())
            return;
        MoveTo(slider, e);
        e.Handled = true;
    }

    private static void Slider_MouseMove(object sender, MouseEventArgs e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseCaptured)
            return;
        MoveTo(slider, e);
        e.Handled = true;
    }

    private static void Slider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseCaptured)
            return;
        slider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static void MoveTo(Slider slider, MouseEventArgs e)
    {
        if (slider.Template?.FindName("PART_Track", slider) is not Track track)
            return;
        double thumbWidth = track.Thumb?.ActualWidth ?? 0;
        double range = track.ActualWidth - thumbWidth;
        if (range <= 0)
            return;
        double ratio = Math.Clamp((e.GetPosition(track).X - thumbWidth / 2) / range, 0, 1);
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }
}
