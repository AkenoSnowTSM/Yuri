using System;
using System.IO;

namespace Yuri.Storage;

public static class AppPaths
{
    public static string DataDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Yuri",
            "YuriAI");

    public static string DatabasePath => Path.Combine(DataDirectory, "yuriai.db");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static void EnsureDataDirectory()
    {
        Directory.CreateDirectory(DataDirectory);
    }
}
