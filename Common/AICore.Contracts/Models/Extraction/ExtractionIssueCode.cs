namespace AICore.Contracts.Models.Extraction;

public enum ExtractionIssueCode
{
    UncertainIntent,
    UngroundedCondition,
    UnsupportedCondition,
    DuplicateCondition,
    ConflictingCondition,
    ResponseLimit,
    InvalidType,
    UnexpectedField,
    MissingField,
    InvalidJson,
    InvalidExtractionEnvelope
}
