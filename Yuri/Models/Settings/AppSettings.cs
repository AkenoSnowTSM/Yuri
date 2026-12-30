namespace Yuri.Models.Settings;

public class AppSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public LlmSettings Llm { get; set; } = new();
    public AgentSettings Agent { get; set; } = new();

    public AppSettings Clone()
    {
        return new AppSettings
        {
            Version = Version,
            Llm = Llm.Clone(),
            Agent = Agent.Clone()
        };
    }
}
