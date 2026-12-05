namespace IACore.Configurations;

public sealed class ApiSettings
{
    public const string SectionName = "Api";

    public required Uri BaseUrl { get; init; }

    public bool HasLoopbackHttpAddress()
    {
        return BaseUrl is
        {
            IsAbsoluteUri: true, IsLoopback: true, Scheme: "http", Port: > 0,
            AbsolutePath: "/", UserInfo: "", Query: "", Fragment: ""
        } address && (address.IdnHost == "localhost" || address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6);
    }
}
