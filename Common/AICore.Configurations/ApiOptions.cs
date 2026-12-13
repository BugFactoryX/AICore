namespace AICore.Configurations;

public sealed class ApiOptions
{
    public const string SectionName = "Api";

    public Uri BaseUrl { get; init; } = new("http://127.0.0.1:5000");

    public bool HasLoopbackHttpAddress()
    {
        return BaseUrl is
        {
            IsAbsoluteUri: true, IsLoopback: true, Scheme: "http", Port: > 0,
            AbsolutePath: "/", UserInfo: "", Query: "", Fragment: ""
        } address && (address.IdnHost == "localhost" || address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6);
    }
}
