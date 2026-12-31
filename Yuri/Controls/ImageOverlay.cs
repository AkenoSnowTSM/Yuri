using System;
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

public sealed class ImageOverlay : Grid
{
    private readonly Image _image;
    private readonly TextBlock _fileName;
    private Bitmap? _bitmap;

    public ImageOverlay()
    {
        AutomationProperties.SetAutomationId(this, "Attachment.Overlay");
        Background = new SolidColorBrush(Color.Parse("#CC000000"));
        IsVisible = false;

        var backdrop = new Border
        {
            Background = Brushes.Transparent
        };
        backdrop.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(backdrop).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                Hide();
            }
        };

        _fileName = new TextBlock
        {
            Foreground = AppTheme.Foreground,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        AutomationProperties.SetAutomationId(_fileName, "Attachment.Overlay.FileName");

        var closeText = new TextBlock
        {
            Text = "✕",
            Foreground = AppTheme.Foreground,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var closeButton = new Button
        {
            Content = closeText,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        closeButton.Resources["ButtonBackground"] = Brushes.Transparent;
        closeButton.Resources["ButtonBackgroundPointerOver"] = AppTheme.AccentHoverBrush;
        closeButton.Resources["ButtonBackgroundPressed"] = AppTheme.AccentBrush;
        closeButton.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        closeButton.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;
        AutomationProperties.SetAutomationId(closeButton, "Attachment.Overlay.Close");
        AutomationProperties.SetName(closeButton, Loc.T("image.close"));
        ToolTip.SetTip(closeButton, Loc.T("image.close_tip"));
        closeButton.Click += (_, _) => Hide();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 8, 8, 8)
        };
        Grid.SetColumn(_fileName, 0);
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(_fileName);
        header.Children.Add(closeButton);

        _image = new Image
        {
            Stretch = Stretch.Uniform,
            MaxWidth = 900,
            MaxHeight = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(_image, "Attachment.Overlay.Image");

        var imageContainer = new Border
        {
            Background = AppTheme.WindowBackground,
            Padding = new Thickness(12),
            Child = _image
        };

        var cardGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(imageContainer, 1);
        cardGrid.Children.Add(header);
        cardGrid.Children.Add(imageContainer);

        var card = new Border
        {
            Background = AppTheme.SurfaceBackground,
            BorderBrush = AppTheme.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            MaxWidth = 940,
            MaxHeight = 740,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24),
            Child = cardGrid
        };
        card.PointerPressed += (_, e) => e.Handled = true;

        Children.Add(backdrop);
        Children.Add(card);
    }

    public event Action? Closed;

    public void Show(Attachment attachment)
    {
        DisposeBitmap();

        try
        {
            using var stream = new MemoryStream(attachment.Data);
            _bitmap = new Bitmap(stream);
            _image.Source = _bitmap;
        }
        catch (Exception)
        {
            _bitmap = null;
            _image.Source = null;
        }

        _fileName.Text = attachment.FileName;
        IsVisible = true;
    }

    public void Hide()
    {
        if (!IsVisible) return;

        IsVisible = false;
        _image.Source = null;
        DisposeBitmap();
        Closed?.Invoke();
    }

    private void DisposeBitmap()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
