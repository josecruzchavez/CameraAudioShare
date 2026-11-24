using System.Net;
using System.Net.Sockets;
using Makaretu.Dns;

namespace ShareCameraAudioSender;

internal sealed class ReceiverDiscoveryService : IDisposable
{
    private static readonly DomainName ServiceType = new("_gdwsharecam._tcp");
    private readonly MulticastService multicast = new();
    private readonly ServiceDiscovery discovery;
    private readonly System.Threading.Timer queryTimer;
    private readonly Dictionary<string, ReceiverServiceRecord> servicesByHost =
        new(StringComparer.OrdinalIgnoreCase);

    public ReceiverDiscoveryService()
    {
        discovery = new ServiceDiscovery(multicast);
        discovery.ServiceInstanceDiscovered += ServiceInstanceDiscovered;
        multicast.AnswerReceived += AnswerReceived;
        multicast.Start();
        queryTimer = new System.Threading.Timer(
            _ => discovery.QueryServiceInstances(ServiceType),
            null,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(5));
    }

    public event Action<ReceiverEndpoint>? ReceiverFound;

    public void Dispose()
    {
        queryTimer.Dispose();
        multicast.AnswerReceived -= AnswerReceived;
        discovery.ServiceInstanceDiscovered -= ServiceInstanceDiscovered;
        discovery.Dispose();
        multicast.Stop();
        multicast.Dispose();
    }

    private void ServiceInstanceDiscovered(object? sender, ServiceInstanceDiscoveryEventArgs e)
    {
        if (e.ServiceInstanceName.ToString().Contains(
                ServiceType.ToString(),
                StringComparison.OrdinalIgnoreCase))
        {
            multicast.SendQuery(e.ServiceInstanceName, type: DnsType.SRV);
        }
    }

    private void AnswerReceived(object? sender, MessageEventArgs e)
    {
        var records = e.Message.Answers.Concat(e.Message.AdditionalRecords).ToArray();
        foreach (var server in records.OfType<SRVRecord>())
        {
            if (!server.Name.ToString().Contains(ServiceType.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var host = server.Target.ToString();
            servicesByHost[host] = new ReceiverServiceRecord(server.Name.ToString(), server.Port);
            multicast.SendQuery(server.Target, type: DnsType.A);
        }

        foreach (var address in records.OfType<AddressRecord>())
        {
            if (address.Address.AddressFamily != AddressFamily.InterNetwork ||
                !servicesByHost.TryGetValue(address.Name.ToString(), out var service) ||
                IPAddress.IsLoopback(address.Address))
            {
                continue;
            }

            ReceiverFound?.Invoke(new ReceiverEndpoint(
                address.Address,
                service.Port,
                GetDisplayName(service.InstanceName)));
        }
    }

    private static string GetDisplayName(string instanceName)
    {
        var firstDot = instanceName.IndexOf('.');
        return firstDot > 0 ? instanceName[..firstDot] : instanceName;
    }

    private sealed record ReceiverServiceRecord(string InstanceName, int Port);
}

internal sealed record ReceiverEndpoint(IPAddress Address, int Port, string Name);
