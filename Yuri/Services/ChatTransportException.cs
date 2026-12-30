using System;

namespace Yuri.Services;

public class ChatTransportException : Exception
{
    public int? StatusCode { get; }
    public bool IsVisionUnsupported { get; }

    public ChatTransportException(string message, int? statusCode = null, bool isVisionUnsupported = false)
        : base(message)
    {
        StatusCode = statusCode;
        IsVisionUnsupported = isVisionUnsupported;
    }
}
