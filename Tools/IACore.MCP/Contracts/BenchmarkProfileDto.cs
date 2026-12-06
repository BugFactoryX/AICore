namespace IACore.MCP.Contracts;

public sealed record BenchmarkProfileDto(string Id, string ModuleId, string DatasetId, int MaxParallelism, int WarmupRequests,
    int Repetitions, int ConnectionTimeoutSeconds, int CaseTimeoutSeconds, int RunTimeoutSeconds);
