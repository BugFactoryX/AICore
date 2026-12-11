namespace AICore.Contracts;

public static class ApiEndpoints
{
    public const string Health = "/api/health";
    public const string ActiveModules = "/api/modules/active";
    public const string Sessions = "/api/sessions";
    public const string SessionScopeHeader = "X-AICore-Session-Scope";
    public const string ChatHub = "/hubs/chat";
    public const string ChatMethod = "Chat";
}
