namespace IACore.Modules.Abstractions;

public interface ILLMClient
{
    Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken);
}
