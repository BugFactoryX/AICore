namespace AICore.Benchmark.Results.Models;

internal enum BenchmarkComparisonCondition
{
    ScenarioMismatch,
    EvaluatorMismatch,
    TargetMismatch,
    IncompleteSamples,
    RecordedIdentityUnavailable,
    EffectiveSettingsAndPromptRevisionUnverified,
    RuntimeRevisionMismatch,
    PromptRevisionChanged,
    CatalogRevisionMismatch,
    ModelOrConnectionChanged,
    ContextPolicyChanged,
    GenerationSettingsChanged,
    PricingRevisionChanged
}
