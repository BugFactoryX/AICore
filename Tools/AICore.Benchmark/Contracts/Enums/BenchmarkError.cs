namespace AICore.Benchmark.Contracts.Enums;

public enum BenchmarkError
{
    InvalidRequest,
    InvalidProfile,
    RunNotFound,
    RequestConflict,
    RunNotResumable,
    Busy,
    NotLocalRun,
    IncompatibleRun,
    TargetUnavailable,
    TargetChanged,
    RunTimeout,
    StorageFailure
}
