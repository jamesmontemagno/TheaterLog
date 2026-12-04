using System.Reflection;

namespace TheaterLog.App.Services;

/// <summary>Build-time configuration plus the optional runtime API override kept in Preferences.</summary>
public static class AppConfig
{
    private const string EndpointKey = "api_endpoint";

    public static string DefaultEndpoint { get; } = Metadata("TheaterLogApiUrl") ?? "";
    public static string? SentryDsn { get; } = Metadata("TheaterLogSentryDsn");

    /// <summary>True when the build was produced with <c>-p:TheaterLogDemoMode=true</c>.</summary>
    public static bool BuildDemoMode { get; } = string.Equals(Metadata("TheaterLogDemoMode"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Set by debug launches that pass the <c>demo</c> intent extra.</summary>
    public static bool DemoRequested { get; set; }

    public static bool IsDemo => BuildDemoMode || DemoRequested;

    public static string Endpoint
    {
        get => Preferences.Default.Get(EndpointKey, DefaultEndpoint);
        set => Preferences.Default.Set(EndpointKey, value.Trim());
    }

    private static string? Metadata(string key) => typeof(AppConfig).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
