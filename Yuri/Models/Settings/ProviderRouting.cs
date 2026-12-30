using System.Collections.Generic;

namespace Yuri.Models.Settings;

public class ProviderRouting
{
    public List<string> Order { get; set; } = new();
    public List<string> Only { get; set; } = new();
    public List<string> Ignore { get; set; } = new();
    public bool AllowFallbacks { get; set; } = true;
    public string? Country { get; set; }

    public bool HasConstraints()
    {
        return Order.Count > 0
            || Only.Count > 0
            || Ignore.Count > 0
            || !AllowFallbacks
            || !string.IsNullOrWhiteSpace(Country);
    }

    public ProviderRouting Clone()
    {
        return new ProviderRouting
        {
            Order = new List<string>(Order),
            Only = new List<string>(Only),
            Ignore = new List<string>(Ignore),
            AllowFallbacks = AllowFallbacks,
            Country = Country
        };
    }
}
