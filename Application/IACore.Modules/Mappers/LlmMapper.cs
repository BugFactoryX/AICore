namespace IACore.Modules.Mappers;

internal static class LlmMapper
{
    public static LlmRequestDto ToDto(this ChatPrompt prompt, string systemPrompt)
    {
        return new LlmRequestDto(prompt.Text, systemPrompt);
    }

    public static ChatResponseDto ToDto(this LlmResponseDto response)
    {
        return new ChatResponseDto(response.Text);
    }
}
