using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;

namespace Feeder.Matrix;

/// <summary>
/// Answers a device build that cannot reach the PC address it was built with (the PC got a new address): the app
/// broadcasts <see cref="Ask"/> over UDP on the LAN port and links to whoever answers, so the phone needs no new install.
/// </summary>
public sealed class DeviceDiscovery(IOptions<MatrixOptions> options, ILogger<DeviceDiscovery> logger) : BackgroundService
{
    public const string Ask = "feeder-matrix?";
    public const string Answer = "feeder-matrix ";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (settings.LanPort <= 0 || string.IsNullOrEmpty(settings.LanToken))
            return;
        UdpClient udp;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, settings.LanPort));
        }
        catch (SocketException e)
        {
            logger.LogWarning(e, "Device discovery off: UDP port {LanPort} is taken", settings.LanPort);
            return;
        }
        using (udp)
        {
            var reply = Encoding.UTF8.GetBytes(Answer + settings.LanPort);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var request = await udp.ReceiveAsync(stoppingToken);
                    if (Encoding.UTF8.GetString(request.Buffer).StartsWith(Ask, StringComparison.Ordinal))
                        await udp.SendAsync(reply, request.RemoteEndPoint, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException e)
                {
                    logger.LogDebug(e, "Device discovery packet failed");
                }
            }
        }
    }
}
