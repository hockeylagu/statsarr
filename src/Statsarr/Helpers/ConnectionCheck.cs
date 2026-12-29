using Microsoft.JSInterop;

namespace Statsarr.Helpers;

public static class ConnectionCheck
{
    /// <summary>An answer means that the page still reaches the server. See connection.js.</summary>
    [JSInvokable] public static bool IsConnected() => true;
}
