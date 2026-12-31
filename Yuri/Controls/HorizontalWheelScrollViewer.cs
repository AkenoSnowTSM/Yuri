using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Yuri.Controls;

/// <summary>
/// ScrollViewer для горизонтально прокручиваемых блоков (таблиц и кода):
/// колесо мыши прокручивает содержимое по горизонтали, а у края событие
/// остаётся необработанным, чтобы прокручивалась внешняя лента чата.
/// </summary>
public sealed class HorizontalWheelScrollViewer : ScrollViewer
{
    private const double WheelScrollStep = 72;
    private const double HorizontalScrollbarInset = 18;

    private Control? _insetTarget;

    public HorizontalWheelScrollViewer()
    {
        ScrollChanged += (_, _) => UpdateContentInset();
        AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(UpdateContentInset, DispatcherPriority.Loaded);
        AddHandler(PointerWheelChangedEvent, OnPreviewPointerWheelChanged, RoutingStrategies.Tunnel);
    }

    // Подкласс должен использовать тему Fluent от базового ScrollViewer (шаблон и скроллбары).
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public void ReserveHorizontalScrollbarInset(Control content)
    {
        _insetTarget = content;
        UpdateContentInset();
    }

    private void OnPreviewPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.Handled && HandleWheel(e))
            e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!e.Handled && HandleWheel(e))
            e.Handled = true;
        // У края или без горизонтального переполнения событие остаётся необработанным,
        // чтобы прокручивалась внешняя лента чата.
    }

    private bool HandleWheel(PointerWheelEventArgs e)
    {
        var horizontalDelta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y)
            ? e.Delta.X
            : e.Delta.Y;

        return Math.Abs(horizontalDelta) > double.Epsilon
            && TryScrollHorizontally(horizontalDelta);
    }

    private bool TryScrollHorizontally(double delta)
    {
        var maxOffset = Math.Max(0, Extent.Width - Viewport.Width);
        if (maxOffset <= 0.5) return false;

        var current = Offset;
        var target = Math.Clamp(current.X - delta * WheelScrollStep, 0, maxOffset);
        if (Math.Abs(target - current.X) < 0.01) return false;

        Offset = new Vector(target, current.Y);
        return true;
    }

    private void UpdateContentInset()
    {
        if (_insetTarget is null) return;

        var bottom = Extent.Width > Viewport.Width + 0.5 ? HorizontalScrollbarInset : 0;
        var margin = _insetTarget.Margin;
        if (Math.Abs(margin.Bottom - bottom) < 0.1) return;

        _insetTarget.Margin = new Thickness(margin.Left, margin.Top, margin.Right, bottom);
    }
}
