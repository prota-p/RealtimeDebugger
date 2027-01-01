using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Hosting;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Hosts.App.Services;

/// <summary>Runs the server of Observation (WebSocket for debuggees and the Control API) along with the start and stop of the host.</summary>
/// <remarks>
/// A startup failure is not swallowed but becomes a startup failure of the host (no facts arrive at all if Observation does not come up).
/// Registered before the UI endpoint, so it starts before the UI and stops after the UI.
/// A stop request from the Control API is connected to stopping the host (the same order as Ctrl+C).
/// </remarks>
internal sealed class ObservationServerHostedService(
    DebuggerHost debuggerHost,
    DebuggerHostOptions options,
    IHostApplicationLifetime lifetime) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        debuggerHost.ShutdownRequested += lifetime.StopApplication;
        try
        {
            await debuggerHost.StartAsync(cancellationToken);
        }
        catch (Exception ex) when (PortInUseException.IsAddressInUse(ex))
        {
            throw new PortInUseException("--port", options.Port, ex);
        }
        catch (Exception ex) when (ListenAddressUnavailableException.IsAddressNotAvailable(ex))
        {
            throw new ListenAddressUnavailableException(options.RemoteDebuggeeListenAddresses, ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        debuggerHost.ShutdownRequested -= lifetime.StopApplication;
        return debuggerHost.StopAsync();
    }
}

/// <summary>Cannot start because an address given for remote debuggees is not an address of this PC now (typically the network it belongs to is down).</summary>
/// <remarks>Startup stops instead of skipping the address: a debugger that came up without it would leave "the device cannot connect" unexplained.</remarks>
internal sealed class ListenAddressUnavailableException(IReadOnlyList<IPAddress> addresses, Exception inner)
    : Exception(
        $"Cannot listen on {string.Join(", ", addresses)} (--accept-remote-debuggees): not an address of this PC right now. "
        + "Check that the network it belongs to is up (for example that Tailscale is running) and that the address is the one of this PC, then start again.",
        inner)
{
    public static bool IsAddressNotAvailable(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.AddressNotAvailable })
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Cannot start because the port of an endpoint is in use. Holds which startup option can change it.</summary>
internal sealed class PortInUseException(string optionName, int port, Exception inner)
    : Exception($"Port {port} is already in use. Stop the other process or choose another port with {optionName}.{DebuggeeHint(optionName)}", inner)
{
    // If the endpoint for debuggees is changed, the app cannot connect unless its connection target is changed too (the UI endpoint has nothing to do with the debuggee).
    private static string DebuggeeHint(string optionName) => optionName == "--port"
        ? " With another --port, point the app at it too: set the environment variable RTD_OBSERVATION_URL=ws://localhost:<port>/ws."
        : string.Empty;

    public static bool IsAddressInUse(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is AddressInUseException)
            {
                return true;
            }
        }

        return false;
    }
}
