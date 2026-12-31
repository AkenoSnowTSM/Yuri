using System;
using System.Collections.Generic;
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

public sealed class MessageAttachmentsView : StackPanel
{
    private const double ThumbnailSize = 120;
    private const double ThumbnailCornerRadius = 8;

    private readonly List<Bitmap> _bitmaps = new();

    public MessageAttachmentsView(
        IReadOnlyList<Attachment> attachments,
        Action<Attachment> onImageClick)
    {
        Orientation = Orientation.Vertical;
        Spacing = 6;
        Margin = new Thickness(0, 0, 0, 6);

        var imagesPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemWidth = ThumbnailSize,
            ItemHeight = ThumbnailSize
        };
        var hasImages = false;
        var filesPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4
        };
        var hasFiles = false;

        foreach (var attachment in attachments)
        {
            if (attachment.IsImage)
            {
                imagesPanel.Children.Add(CreateImageThumbnail(attachment, onImageClick));
                hasImages = true;
            }
            else
            {
                filesPanel.Children.Add(CreateFileChip(attachment));
                hasFiles = true;
            }
        }

        if (hasImages)
            Children.Add(imagesPanel);
        if (hasFiles)
            Children.Add(filesPanel);

        DetachedFromVisualTree += (_, _) => DisposeBitmaps();
    }

    private Control CreateImageThumbnail(Attachment attachment, Action<Attachment> onImageClick)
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

        var frame = new Border
        {
            Width = ThumbnailSize - 6,
            Height = ThumbnailSize - 6,
            CornerRadius = new CornerRadius(ThumbnailCornerRadius),
            ClipToBounds = true,
            Background = AppTheme.InputBackground,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Child = image
        };

        var button = new Button
        {
            Content = frame,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 6, 6),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        button.Resources["ButtonBackground"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;

        AutomationProperties.SetAutomationId(button, "Message.Attachment.Image");
        AutomationProperties.SetName(button, attachment.FileName);
        ToolTip.SetTip(button, Loc.T("message.open_image"));

        button.PointerEntered += (_, _) => frame.BorderBrush = AppTheme.AccentHoverBrush;
        button.PointerExited += (_, _) => frame.BorderBrush = Brushes.Transparent;
        button.Click += (_, _) => onImageClick(attachment);

        return button;
    }

    private static Control CreateFileChip(Attachment attachment)
    {
        var icon = new TextBlock
        {
            Text = "📄",
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center
        };

        var name = new TextBlock
        {
            Text = attachment.FileName,
            Foreground = AppTheme.Foreground,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220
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

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(info, 1);
        grid.Children.Add(icon);
        grid.Children.Add(info);

        var chip = new Border
        {
            Background = AppTheme.WindowBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6),
            Child = grid
        };
        AutomationProperties.SetAutomationId(chip, "Message.Attachment.File");
        AutomationProperties.SetName(chip, attachment.FileName);
        ToolTip.SetTip(chip, $"{attachment.FileName} ({attachment.SizeDisplay})");
        return chip;
    }

    private static Bitmap? TryLoadBitmap(Attachment attachment)
    {
        try
        {
            using var stream = new System.IO.MemoryStream(attachment.Data);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void DisposeBitmaps()
    {
        foreach (var bitmap in _bitmaps)
            bitmap.Dispose();
        _bitmaps.Clear();
    }
}
