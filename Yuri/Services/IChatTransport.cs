using System;
using System.Collections.Generic;
using System.Text;
using Yuri.Models;

namespace Yuri.Services;

public interface IChatTransport
{
    IAsyncEnumerable<string> SendAsync(
        IReadOnlyList<Message> history,
        CancellationToken ct = default);
}
