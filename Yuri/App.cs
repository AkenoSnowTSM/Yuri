using System;
using System.Collections.Generic;
using System.Text;
using Avalonia;
using Avalonia.Themes.Fluent;
using Yuri.Storage;
using Yuri.Styles;

namespace Yuri;

public class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        AppTheme.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            LegacyDataMigrator.MigrateIfNeeded();
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
