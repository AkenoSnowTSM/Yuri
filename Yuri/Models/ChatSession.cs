using System;
using System.Collections.Generic;

namespace Yuri.Models;

public class ChatSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "Новый чат";
    public List<Message> Messages { get; } = new();
    public bool IsPinned { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
