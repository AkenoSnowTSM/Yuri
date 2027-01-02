namespace Yuri.Models.Settings;

public class AppSettings
{
    public const int CurrentVersion = 1;
    public const string EnglishLanguage = "en";
    public const string RussianLanguage = "ru";

    public int Version { get; set; } = CurrentVersion;
    public string? Language { get; set; }
    public string? Currency { get; set; }
    public LlmSettings Llm { get; set; } = new();
    public AgentSettings Agent { get; set; } = new();

    public AppSettings Clone()
    {
        return new AppSettings
        {
            Version = Version,
            Language = Language,
            Currency = Currency,
            Llm = Llm.Clone(),
            Agent = Agent.Clone()
        };
    }
}
