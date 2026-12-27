using System.Reflection;

namespace Statsarr.Helpers;

public static class AppVersion
{
    /// <summary>The version set in the project file, without the commit the build adds after a plus sign.</summary>
    public static string Current { get; } =
        (typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];
}
