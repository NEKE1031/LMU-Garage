using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LMUGarage.Hud;

public partial class HudOverlayWindow
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int VkLButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private IntPtr _lastCheckedFgHwnd = IntPtr.Zero;
    private bool _lastFgIsLmu;
    private bool _isDrivingOnTrack;
    private bool _isLiveGameConnected;

    // Long-press drag state machine (always keeps WS_EX_TRANSPARENT + WS_EX_NOACTIVATE)
    private bool _wasLeftMouseDown;
    private Border? _holdWidget;
    private string? _holdWidgetKey;
    private Point _holdStartScreenPt;
    private long _holdStartTickMs;
    private bool _isDragging;
    private Point _dragStartCanvasPt;
    private double _dragStartLeft;
    private double _dragStartTop;

    private void ApplyAlwaysClickThroughStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, style | WsExLayered | WsExTransparent | WsExNoActivate | WsExToolWindow);
    }

    private void Widget_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Intentionally empty: dragging is handled via click-through long-press state machine.
    }

    private bool IsLmuGameForeground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            _lastCheckedFgHwnd = IntPtr.Zero;
            _lastFgIsLmu = false;
            return false;
        }

        if (fg == _lastCheckedFgHwnd)
            return _lastFgIsLmu;

        _lastCheckedFgHwnd = fg;
        _lastFgIsLmu = false;

        try
        {
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName ?? string.Empty;
            if (name.Equals("Le Mans Ultimate", StringComparison.OrdinalIgnoreCase)
                || name.Equals("LeMansUltimate", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Le Mans Ultimate", StringComparison.OrdinalIgnoreCase))
            {
                _lastFgIsLmu = true;
            }
        }
        catch
        {
            _lastFgIsLmu = false;
        }

        return _lastFgIsLmu;
    }

    public void UpdateTrackDrivingState(bool isDrivingOnTrack, bool isLiveGameConnected)
    {
        if (_isDrivingOnTrack == isDrivingOnTrack && _isLiveGameConnected == isLiveGameConnected)
            return;

        _isDrivingOnTrack = isDrivingOnTrack;
        _isLiveGameConnected = isLiveGameConnected;
        UpdateVisibilityByGameFocus();
    }

    private void UpdateVisibilityByGameFocus()
    {
        if (!_overlayActive || _hudConfig == null)
            return;

        bool shouldShow = !_hudConfig.OnlyShowWhenGameFocused
            || (IsLmuGameForeground() && _isLiveGameConnected && _isDrivingOnTrack);
        if (shouldShow)
        {
            if (!IsVisible)
            {
                Show();
                ApplyAlwaysClickThroughStyle();
                _onVisibilityChanged?.Invoke(true);
            }
        }
        else
        {
            if (IsVisible)
            {
                CancelLongPressOrDrag(restoreStyle: true);
                Hide();
                _onVisibilityChanged?.Invoke(false);
            }
        }
    }

    private void InteractionTimer_Tick(object? sender, EventArgs e)
    {
        if (!_overlayActive || _hudConfig == null)
            return;

        // 1. Auto hide when not in LMU game window (when OnlyShowWhenGameFocused is enabled)
        UpdateVisibilityByGameFocus();
        if (!IsVisible)
        {
            _wasLeftMouseDown = false;
            return;
        }

        // 2. Long-press drag handling (only when AllowLongPressDrag is enabled)
        if (!_hudConfig.AllowLongPressDrag)
        {
            if (_holdWidget != null || _isDragging)
                CancelLongPressOrDrag(restoreStyle: true);
            _wasLeftMouseDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
            return;
        }

        bool isLeftDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
        if (!GetCursorPos(out var screenPt))
            return;

        if (!TryScreenToCanvas(screenPt, out var canvasPt))
            return;

        long now = Environment.TickCount64;
        int holdThresholdMs = Math.Clamp(_hudConfig.LongPressDragMs, 200, 1200);

        if (isLeftDown && !_wasLeftMouseDown)
        {
            var hit = HitTestWidget(canvasPt);
            if (hit.HasValue)
            {
                _holdWidget = hit.Value.Border;
                _holdWidgetKey = hit.Value.Key;
                _holdStartScreenPt = new Point(screenPt.X, screenPt.Y);
                _holdStartTickMs = now;
                _isDragging = false;
            }
        }
        else if (isLeftDown && _holdWidget != null)
        {
            if (!_isDragging)
            {
                double moveDist = Math.Sqrt(
                    Math.Pow(screenPt.X - _holdStartScreenPt.X, 2) +
                    Math.Pow(screenPt.Y - _holdStartScreenPt.Y, 2));

                if (moveDist > 12.0)
                {
                    CancelLongPressOrDrag(restoreStyle: true);
                }
                else
                {
                    long elapsed = now - _holdStartTickMs;
                    if (elapsed >= holdThresholdMs)
                    {
                        _isDragging = true;
                        _dragStartCanvasPt = canvasPt;
                        _dragStartLeft = Canvas.GetLeft(_holdWidget);
                        _dragStartTop = Canvas.GetTop(_holdWidget);

                        _holdWidget.BorderBrush = BrushOf("#FBBF24");
                        _holdWidget.BorderThickness = new Thickness(2.0);
                        if (_hudConfig.BackgroundOpacity <= 0.03)
                            _holdWidget.Background = new SolidColorBrush(Color.FromArgb(46, 251, 191, 36));

                        string label = WidgetDisplayNames.TryGetValue(_holdWidgetKey ?? "", out var n) ? n : (_holdWidgetKey ?? "模块");
                        TxtDragHint.Text = $"✋ 正在拖动「{label}」· 移动到目标位置后松开鼠标左键自动保存";
                        DragHintBanner.BorderBrush = BrushOf("#FBBF24");
                        DragHintBanner.Visibility = Visibility.Visible;
                    }
                    else if (elapsed >= 150)
                    {
                        _holdWidget.BorderBrush = BrushOf("#AA38BDF8");
                        _holdWidget.BorderThickness = new Thickness(1.5);
                        string label = WidgetDisplayNames.TryGetValue(_holdWidgetKey ?? "", out var n) ? n : (_holdWidgetKey ?? "模块");
                        TxtDragHint.Text = $"⏳ 继续按住以拖动「{label}」...";
                        DragHintBanner.BorderBrush = BrushOf("#38BDF8");
                        DragHintBanner.Visibility = Visibility.Visible;
                    }
                }
            }
            else
            {
                double nx = Math.Clamp(_dragStartLeft + (canvasPt.X - _dragStartCanvasPt.X), 0, Math.Max(0, 1920 - _holdWidget.ActualWidth));
                double ny = Math.Clamp(_dragStartTop + (canvasPt.Y - _dragStartCanvasPt.Y), 0, Math.Max(0, 1080 - _holdWidget.ActualHeight));
                Canvas.SetLeft(_holdWidget, nx);
                Canvas.SetTop(_holdWidget, ny);
            }
        }
        else if (!isLeftDown && _wasLeftMouseDown)
        {
            if (_isDragging && _holdWidget != null && !string.IsNullOrEmpty(_holdWidgetKey)
                && _hudConfig.Widgets.TryGetValue(_holdWidgetKey, out var layout))
            {
                layout.Left = Math.Round(Canvas.GetLeft(_holdWidget), 1);
                layout.Top = Math.Round(Canvas.GetTop(_holdWidget), 1);
                _saveConfig?.Invoke();
            }
            CancelLongPressOrDrag(restoreStyle: true);
        }

        _wasLeftMouseDown = isLeftDown;
    }

    private void CancelLongPressOrDrag(bool restoreStyle)
    {
        if (restoreStyle && _holdWidget != null)
            ApplyNormalWidgetStyle(_holdWidget);

        _holdWidget = null;
        _holdWidgetKey = null;
        _isDragging = false;
        DragHintBanner.Visibility = Visibility.Collapsed;
    }

    private bool TryScreenToCanvas(POINT screenPt, out Point canvasPt)
    {
        canvasPt = default;
        if (PresentationSource.FromVisual(HudCanvas) == null)
            return false;
        try
        {
            canvasPt = HudCanvas.PointFromScreen(new Point(screenPt.X, screenPt.Y));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private (string Key, Border Border)? HitTestWidget(Point canvasPt)
    {
        var map = GetWidgetMap();
        foreach (var (key, border) in map)
        {
            if (border.Visibility != Visibility.Visible) continue;
            double x = Canvas.GetLeft(border);
            double y = Canvas.GetTop(border);
            double w = border.ActualWidth;
            double h = border.ActualHeight;
            if (w <= 0 || h <= 0) continue;
            if (canvasPt.X >= x && canvasPt.X <= x + w && canvasPt.Y >= y && canvasPt.Y <= y + h)
                return (key, border);
        }
        return null;
    }
}
