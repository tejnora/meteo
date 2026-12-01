using System.Reflection;

namespace Meteo.Api;

/// <summary>Version of the running server: the release tag (CI passes -p:Version=1.2.0 from the tag v1.2.0), "0.1.0-dev" locally.</summary>
public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev";
}
