using System.Reflection;
using Avalonia.Controls;

namespace Yuri;

public static class AppIcon
{
    private const string ResourceName = "Yuri.Assets.icon.png";

    public static void Apply(Window window)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream is null)
            return;

        window.Icon = new WindowIcon(stream);
    }
}
