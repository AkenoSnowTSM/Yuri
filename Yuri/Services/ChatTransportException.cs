using System;

namespace Yuri.Services;

public class ChatTransportException : Exception
{
    public int? StatusCode { get; }

    public ChatTransportException(string message, int? statusCode = null)
        : base(message)
    {
        StatusCode = statusCode;
    }
}
