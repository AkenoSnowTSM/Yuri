using System;
using Yuri.Models;
using Yuri.Models.Settings;

namespace Yuri.Services;

public readonly record struct ContextUsage(
    int UsedTokens,
    int LimitTokens,
    int SystemTokens,
    int MessageTokens,
    int AttachmentTokens)
{
    public int Percent => LimitTokens <= 0
        ? 0
        : (int)Math.Round(UsedTokens * 100.0 / LimitTokens, MidpointRounding.AwayFromZero);

    public double Ratio => LimitTokens <= 0
        ? 0
        : Math.Clamp((double)UsedTokens / LimitTokens, 0, 1);
}

public static class ContextUsageEstimator
{
    public const int CharsPerToken = 4;
    public const int DefaultContextLimit = 100000;

    public static ContextUsage Estimate(ChatSession? chat, ModelProfile? profile)
    {
        var limit = profile?.ContextLimit is int configured && configured > 0
            ? configured
            : DefaultContextLimit;

        var systemPrompt = profile?.SystemPrompt;
        var systemChars = string.IsNullOrWhiteSpace(systemPrompt) ? 0 : systemPrompt.Length;
        var messageChars = 0;
        var attachmentChars = 0;

        if (chat is not null)
        {
            foreach (var message in chat.Messages)
            {
                messageChars += message.Content.Length;
                if (chat.Mode == AgentMode.Agent)
                {
                    foreach (var step in message.ToolSteps)
                    {
                        messageChars += step.Arguments.Length;
                        messageChars += step.Result.Length;
                        if (!string.IsNullOrWhiteSpace(step.ImagePath))
                            attachmentChars += 4000;
                    }
                }

                foreach (var attachment in message.Attachments)
                    attachmentChars += AttachmentService.EstimateAttachmentLength(attachment);

                attachmentChars += AttachmentService.EstimateReferencesLength(message);
            }
        }

        var systemTokens = ToTokens(systemChars);
        var messageTokens = ToTokens(messageChars);
        var attachmentTokens = ToTokens(attachmentChars);
        var usedTokens = systemTokens + messageTokens + attachmentTokens;

        return new ContextUsage(
            usedTokens,
            limit,
            systemTokens,
            messageTokens,
            attachmentTokens);
    }

    private static int ToTokens(int chars)
    {
        return chars <= 0 ? 0 : (chars + CharsPerToken - 1) / CharsPerToken;
    }
}
