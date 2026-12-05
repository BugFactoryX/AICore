namespace IACore.Domain.Models;

public sealed class ChatPrompt
{
    public ChatPrompt(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Text = text;
    }

    public string Text { get; }
}
