namespace IACore.Modules.Configurations;

public sealed class ActiveModulesConfigurationException(string errorCode) : InvalidOperationException(errorCode)
{
    public string ErrorCode { get; } = errorCode;
}
