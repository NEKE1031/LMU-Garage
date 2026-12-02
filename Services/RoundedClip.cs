using System.Windows;
using System.Windows.Media;

namespace LMUGarage.Services;

/// <summary>
/// Clips any FrameworkElement cleanly to rounded corners (used for DataGrids inside rounded Borders).
/// </summary>
public static class RoundedClip
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(double),
            typeof(RoundedClip),
            new PropertyMetadata(0.0, OnCornerRadiusChanged));

    public static double GetCornerRadius(DependencyObject obj) => (double)obj.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject obj, double value) => obj.SetValue(CornerRadiusProperty, value);

    private static void OnCornerRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
            return;

        fe.SizeChanged -= OnSizeChanged;
        fe.Loaded -= OnLoaded;

        if ((double)e.NewValue > 0)
        {
            fe.SizeChanged += OnSizeChanged;
            fe.Loaded += OnLoaded;
            ApplyClip(fe);
        }
        else
        {
            fe.Clip = null;
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            ApplyClip(fe);
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            ApplyClip(fe);
    }

    private static void ApplyClip(FrameworkElement fe)
    {
        double radius = GetCornerRadius(fe);
        if (radius <= 0 || fe.ActualWidth <= 0 || fe.ActualHeight <= 0)
            return;

        var geom = new RectangleGeometry(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight), radius, radius);
        geom.Freeze();
        fe.Clip = geom;
    }
}
