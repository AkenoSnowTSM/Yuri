using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Yuri.Styles;

namespace Yuri;

public partial class MainWindow
{
    private const double AutoScrollIndicatorWidth = 24;
    private const double AutoScrollIndicatorHeight = 40;
    private const double AutoScrollDeadZone = 12;
    private const double AutoScrollMaxSpeed = 3000;

    private Canvas? _autoScrollOverlay;
    private Border? _autoScrollIndicator;
    private DispatcherTimer? _autoScrollTimer;
    private Point _autoScrollAnchor;
    private Point _autoScrollCurrentPoint;
    private long _autoScrollLastTick;
    private bool _autoScrollActive;

    private void InitializeAutoScroll()
    {
        _autoScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _autoScrollTimer.Tick += OnAutoScrollTick;
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowAutoScrollKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowAutoScrollKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_autoScrollActive) return;
        StopAutoScroll();
        e.Handled = true;
    }

    private Control BuildAutoScrollOverlay()
    {
        _autoScrollOverlay = new Canvas
        {
            IsHitTestVisible = false,
            IsVisible = false,
            ZIndex = 20
        };

        var arrows = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        arrows.Children.Add(new TextBlock
        {
            Text = "▲",
            FontSize = 7,
            Foreground = AppTheme.SecondaryForeground,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        arrows.Children.Add(new TextBlock
        {
            Text = "●",
            FontSize = 9,
            Foreground = AppTheme.AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -1)
        });
        arrows.Children.Add(new TextBlock
        {
            Text = "▼",
            FontSize = 7,
            Foreground = AppTheme.SecondaryForeground,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        _autoScrollIndicator = new Border
        {
            Width = AutoScrollIndicatorWidth,
            Height = AutoScrollIndicatorHeight,
            CornerRadius = new CornerRadius(12),
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.AccentBrush,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = arrows
        };
        _autoScrollOverlay.Children.Add(_autoScrollIndicator);
        return _autoScrollOverlay;
    }

    private bool TryStartAutoScroll(PointerPressedEventArgs e)
    {
        if (_scroll is null || _autoScrollOverlay is null) return false;

        var point = e.GetPosition(_scroll);
        if (point.X < 0 || point.Y < 0
            || point.X > _scroll.Bounds.Width || point.Y > _scroll.Bounds.Height)
            return false;

        var maxY = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        if (maxY <= 0.5) return false;

        _autoScrollAnchor = point;
        _autoScrollCurrentPoint = point;
        _autoScrollLastTick = Stopwatch.GetTimestamp();
        _autoScrollActive = true;
        PositionAutoScrollIndicator(point);
        _autoScrollOverlay.IsVisible = true;
        _autoScrollTimer?.Start();
        return true;
    }

    private void PositionAutoScrollIndicator(Point point)
    {
        if (_autoScrollOverlay is null || _autoScrollIndicator is null) return;

        var width = _autoScrollOverlay.Bounds.Width > 0
            ? _autoScrollOverlay.Bounds.Width
            : _scroll.Bounds.Width;
        var height = _autoScrollOverlay.Bounds.Height > 0
            ? _autoScrollOverlay.Bounds.Height
            : _scroll.Bounds.Height;

        var left = Math.Clamp(point.X - AutoScrollIndicatorWidth / 2, 0, Math.Max(0, width - AutoScrollIndicatorWidth));
        var top = Math.Clamp(point.Y - AutoScrollIndicatorHeight / 2, 0, Math.Max(0, height - AutoScrollIndicatorHeight));
        Canvas.SetLeft(_autoScrollIndicator, left);
        Canvas.SetTop(_autoScrollIndicator, top);
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_autoScrollActive || _scroll is null) return;
        _autoScrollCurrentPoint = e.GetPosition(_scroll);
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_autoScrollActive || _scroll is null)
        {
            StopAutoScroll();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = (now - _autoScrollLastTick) / (double)Stopwatch.Frequency;
        _autoScrollLastTick = now;
        if (dt <= 0) return;
        dt = Math.Min(dt, 0.05);

        var deltaY = _autoScrollCurrentPoint.Y - _autoScrollAnchor.Y;
        var distance = Math.Abs(deltaY) - AutoScrollDeadZone;
        if (distance <= 0) return;

        var viewportHeight = Math.Max(1, _scroll.Viewport.Height);
        var rampDistance = Math.Max(80, viewportHeight * 0.35);
        var factor = Math.Clamp(distance / rampDistance, 0, 1);
        var speed = AutoScrollMaxSpeed * factor;

        var offset = _scroll.Offset;
        var maxY = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        var targetY = Math.Clamp(offset.Y + Math.Sign(deltaY) * speed * dt, 0, maxY);
        if (Math.Abs(targetY - offset.Y) > 0.001)
            _scroll.Offset = new Vector(offset.X, targetY);
    }

    private void StopAutoScroll()
    {
        if (!_autoScrollActive) return;

        _autoScrollActive = false;
        _autoScrollTimer?.Stop();
        if (_autoScrollOverlay is not null)
            _autoScrollOverlay.IsVisible = false;
    }
}
