using Avalonia.Controls;

namespace Yuri.Controls.Settings;

public interface ISettingsCategory
{
    string Title { get; }
    string Icon { get; }
    Control CreateView();
    bool Apply(out string? error);
}
