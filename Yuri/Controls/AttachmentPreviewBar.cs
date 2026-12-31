using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Yuri.Localization;
using Yuri.Models;
using Yuri.Styles;

namespace Yuri.Controls;

public sealed class AttachmentPreviewBar : UserControl
{
    private const double ThumbnailSize = 56;
    private const double PreviewHeight = 56;
    private const double PreviewCornerRadius = 8;

    private readonly StackPanel _items = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8
    };
    private readonly List<Bitmap> _bitmaps = new();

    public AttachmentPreviewBar()
    {
        AutomationProperties.SetAutomationId(this, "Composer.Attachments");
        IsVisible = false;

        var scroll = new ScrollViewer
        {
            Content = _items,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };

        Content = scroll;
    }

    public void SetAttachments(IReadOnlyList<Attachment> attachments, Action<Attachment> onRemove)
    {
        Clear();

        if (attachments.Count == 0)
        {
            IsVisible = false;
            return;
        }

        foreach (var attachment in attachments)
            _items.Children.Add(attachment.IsImage
                ? CreateImagePreview(attachment, onRemove)
                : CreateFilePreview(attachment, onRemove));

        IsVisible = true;
    }

    public void Clear()
    {
        _items.Children.Clear();
        foreach (var bitmap in _bitmaps)
            bitmap.Dispose();
        _bitmaps.Clear();
    }

    private Control CreateImagePreview(Attachment attachment, Action<Attachment> onRemove)
    {
        var image = new Image
        {
            Stretch = Stretch.UniformToFill
        };

        var bitmap = TryLoadBitmap(attachment);
        if (bitmap is not null)
        {
            _bitmaps.Add(bitmap);
            image.Source = bitmap;
        }

        var preview = new Border
        {
            Width = ThumbnailSize,
            Height = ThumbnailSize,
            CornerRadius = new CornerRadius(PreviewCornerRadius),
            ClipToBounds = true,
            Background = AppTheme.InputBackground,
            Child = image
        };
        AutomationProperties.SetAutomationId(preview, "Attachment.Preview.Image");
        ToolTip.SetTip(preview, attachment.FileName);

        var removeButton = CreateRemoveButton(onRemove, attachment);
        removeButton.HorizontalAlignment = HorizontalAlignment.Right;
        removeButton.VerticalAlignment = VerticalAlignment.Top;
        removeButton.Margin = new Thickness(0, -4, -4, 0);

        var container = new Grid
        {
            Width = ThumbnailSize,
            Height = ThumbnailSize,
            Margin = new Thickness(0, 0, 4, 0)
        };
        container.Children.Add(preview);
        container.Children.Add(removeButton);
        return container;
    }

    private static Control CreateFilePreview(Attachment attachment, Action<Attachment> onRemove)
    {
        var icon = new TextBlock
        {
            Text = "📄",
            FontSize = 22,
            VerticalAlignment = VerticalAlignment.Center
        };

        var name = new TextBlock
        {
            Text = attachment.FileName,
            Foreground = AppTheme.Foreground,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150
        };

        var size = new TextBlock
        {
            Text = attachment.SizeDisplay,
            Foreground = AppTheme.SecondaryForeground,
            FontSize = AppTheme.FontSizeSecondary
        };

        var info = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1
        };
        info.Children.Add(name);
        info.Children.Add(size);

        var removeButton = CreateRemoveButton(onRemove, attachment);
        removeButton.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(info, 1);
        Grid.SetColumn(removeButton, 2);
        grid.Children.Add(icon);
        grid.Children.Add(info);
        grid.Children.Add(removeButton);

        var chip = new Border
        {
            Height = PreviewHeight,
            Background = AppTheme.SurfaceElevated,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PreviewCornerRadius),
            Padding = new Thickness(10, 6),
            Child = grid
        };
        AutomationProperties.SetAutomationId(chip, "Attachment.Preview.File");
        ToolTip.SetTip(chip, $"{attachment.FileName} ({attachment.SizeDisplay})");
        return chip;
    }

    private static Border CreateRemoveButton(Action<Attachment> onRemove, Attachment attachment)
    {
        var text = new TextBlock
        {
            Text = "✕",
            Foreground = AppTheme.Foreground,
            FontSize = AppTheme.FontSizeSmall,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var button = new Border
        {
            Child = text,
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = AppTheme.WindowBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetAutomationId(button, "Attachment.Preview.Remove");
        AutomationProperties.SetName(button, Loc.T("attachment.remove"));
        ToolTip.SetTip(button, Loc.T("attachment.remove"));

        button.PointerEntered += (_, _) =>
        {
            button.Background = AppTheme.AccentHoverBrush;
            text.Foreground = AppTheme.AccentForeground;
        };
        button.PointerExited += (_, _) =>
        {
            button.Background = AppTheme.WindowBackground;
            text.Foreground = AppTheme.Foreground;
        };
        button.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            onRemove(attachment);
        };

        return button;
    }

    private static Bitmap? TryLoadBitmap(Attachment attachment)
    {
        try
        {
            using var stream = new MemoryStream(attachment.Data);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
