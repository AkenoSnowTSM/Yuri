using System;
using System.IO;

namespace Yuri.Storage;

public static class AppPaths
{
    public static string AppDataDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Yuri",
            "YuriAI");

    public static string DataDirectory => Path.Combine(AppDataDirectory, "Data");

    public static string ChatsDirectory => Path.Combine(DataDirectory, "chats");

    public static string SnapshotsDirectory => Path.Combine(DataDirectory, "snapshots");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static string SkillsDirectory => Path.Combine(AppDataDirectory, "Skills");

    public static string LegacyDatabasePath => Path.Combine(AppDataDirectory, "yuriai.db");

    public static string LegacySettingsPath => Path.Combine(AppDataDirectory, "settings.json");

    public static void EnsureDataDirectory()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ChatsDirectory);
    }
}
