using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LMUGarage.Services;

/// <summary>
/// Frame-rate-synced damped smooth wheel scrolling for WPF ScrollViewer / DataGrid.
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static readonly ConditionalWeakTable<ScrollViewer, ScrollAnimator> Animators = new();

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv)
            return;

        if ((bool)e.NewValue)
        {
            sv.PreviewMouseWheel += OnPreviewMouseWheel;
            sv.Unloaded += OnUnloaded;
        }
        else
        {
            sv.PreviewMouseWheel -= OnPreviewMouseWheel;
            sv.Unloaded -= OnUnloaded;
            if (Animators.TryGetValue(sv, out var anim))
                anim.Stop();
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer sv && Animators.TryGetValue(sv, out var anim))
            anim.Stop();
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv)
            return;

        // Keep Shift/Ctrl wheel behavior untouched
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        if (sv.ScrollableHeight <= 0)
            return;

        // Only smooth-scroll pixel-based ScrollViewers (DataGrid with ScrollUnit=Pixel or CanContentScroll=False)
        if (sv.CanContentScroll && sv.TemplatedParent is not DataGrid)
            return;

        var animator = Animators.GetValue(sv, viewer => new ScrollAnimator(viewer));
        animator.AddWheelDelta(e.Delta);
        e.Handled = true;
    }

    private sealed class ScrollAnimator
    {
        private const double PixelsPerWheelNotch = 96.0;
        private const double DampingSpeed = 14.0;
        private const double StopThreshold = 0.35;

        private readonly ScrollViewer _sv;
        private readonly Stopwatch _clock = new();
        private double _targetOffset;
        private double _currentOffset;
        private double _lastAppliedOffset;
        private bool _isRunning;

        public ScrollAnimator(ScrollViewer sv)
        {
            _sv = sv;
        }

        public void AddWheelDelta(int delta)
        {
            double actual = _sv.VerticalOffset;

            // If idle or user moved scrollbar manually (thumb drag / keyboard), re-sync from actual offset
            if (!_isRunning || Math.Abs(actual - _lastAppliedOffset) > 2.0)
            {
                _currentOffset = actual;
                _targetOffset = actual;
            }

            double step = (-delta / 120.0) * PixelsPerWheelNotch;
            _targetOffset = Math.Clamp(_targetOffset + step, 0.0, _sv.ScrollableHeight);

            if (!_isRunning)
            {
                _isRunning = true;
                _lastAppliedOffset = actual;
                _clock.Restart();
                CompositionTarget.Rendering += OnRendering;
            }
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_isRunning)
                return;

            // If user grabbed the scrollbar thumb or content shrunk, stop smoothly
            if (Math.Abs(_sv.VerticalOffset - _lastAppliedOffset) > 2.5)
            {
                Stop();
                return;
            }

            double maxScroll = _sv.ScrollableHeight;
            _targetOffset = Math.Clamp(_targetOffset, 0.0, maxScroll);

            double dt = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            // Clamp dt to avoid giant jumps after window pause/focus switch
            dt = Math.Clamp(dt, 0.001, 0.05);

            double factor = 1.0 - Math.Exp(-DampingSpeed * dt);
            _currentOffset += (_targetOffset - _currentOffset) * factor;

            if (Math.Abs(_targetOffset - _currentOffset) <= StopThreshold)
            {
                _currentOffset = _targetOffset;
                _lastAppliedOffset = _currentOffset;
                _sv.ScrollToVerticalOffset(_currentOffset);
                Stop();
                return;
            }

            _lastAppliedOffset = _currentOffset;
            _sv.ScrollToVerticalOffset(_currentOffset);
        }

        public void Stop()
        {
            if (!_isRunning)
                return;

            _isRunning = false;
            CompositionTarget.Rendering -= OnRendering;
            _clock.Stop();
        }
    }
}
