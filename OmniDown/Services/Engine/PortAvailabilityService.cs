using System;
using System.Net;
using System.Net.Sockets;

namespace OmniDown.Services.Engine;

public enum PortUnavailableReason
{
    None,
    InUse,
    ReservedBySystem,
    BindFailed
}

public readonly record struct PortAvailabilityResult(
    bool IsAvailable,
    PortUnavailableReason Reason = PortUnavailableReason.None,
    SocketError? SocketErrorCode = null)
{
    public static PortAvailabilityResult Available => new(true);

    public static PortAvailabilityResult FromSocketException(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.AddressAlreadyInUse => new(false, PortUnavailableReason.InUse, ex.SocketErrorCode),
        SocketError.AccessDenied => new(false, PortUnavailableReason.ReservedBySystem, ex.SocketErrorCode),
        _ => new(false, PortUnavailableReason.BindFailed, ex.SocketErrorCode)
    };
}

internal static class PortAvailabilityService
{
    public static PortAvailabilityResult CheckTcp(int port, IPAddress? address = null) => port == 0
        ? PortAvailabilityResult.Available
        : CanBind(() =>
        {
            TcpListener listener = new(address ?? IPAddress.Any, port) { ExclusiveAddressUse = true };
            listener.Start();
            return listener;
        }, listener => listener.Stop());

    public static PortAvailabilityResult CheckUdp(int port, IPAddress? address = null) => port == 0
        ? PortAvailabilityResult.Available
        : CanBind(() =>
        {
            UdpClient client = new(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
            client.Client.Bind(new IPEndPoint(address ?? IPAddress.Any, port));
            return client;
        }, client => client.Dispose());

    public static bool IsTcpAvailable(int port) => CheckTcp(port).IsAvailable;

    public static bool IsUdpAvailable(int port) => CheckUdp(port).IsAvailable;

    private static PortAvailabilityResult CanBind<T>(Func<T> bind, Action<T> release)
    {
        T? resource = default;
        try
        {
            resource = bind();
            return PortAvailabilityResult.Available;
        }
        catch (SocketException ex)
        {
            return PortAvailabilityResult.FromSocketException(ex);
        }
        finally
        {
            if (resource is not null)
            {
                release(resource);
            }
        }
    }
}
