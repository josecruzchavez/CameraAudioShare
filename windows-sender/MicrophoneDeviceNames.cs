using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ShareCameraAudioSender;

internal static class MicrophoneDeviceNames
{
    private const uint DriverQueryDeviceInterfaceSize = 0x0800;
    private const uint DriverQueryDeviceInterface = 0x0801;

    [DllImport("winmm.dll", EntryPoint = "waveInMessage", ExactSpelling = true)]
    private static extern int WaveInMessage(
        IntPtr deviceHandle,
        uint message,
        IntPtr parameter1,
        IntPtr parameter2);

    public static IReadOnlyDictionary<int, string> GetFullNames(int deviceCount)
    {
        var friendlyNamesByInterface = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var friendlyNames = new List<string>();
        using (var enumerator = new MMDeviceEnumerator())
        {
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                try
                {
                    friendlyNamesByInterface[GetEndpointId(device.ID)] = device.FriendlyName;
                    friendlyNames.Add(device.FriendlyName);
                }
                finally
                {
                    device.Dispose();
                }
            }
        }

        var names = new Dictionary<int, string>();
        for (var index = 0; index < deviceCount; index++)
        {
            var interfaceName = GetDeviceInterfaceName(index);
            if (interfaceName is not null &&
                friendlyNamesByInterface.TryGetValue(GetEndpointId(interfaceName), out var friendlyName))
            {
                names[index] = friendlyName;
                continue;
            }

            var shortName = WaveIn.GetCapabilities(index).ProductName;
            var prefixMatches = friendlyNames
                .Where(name => name.StartsWith(shortName, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();
            if (prefixMatches.Length == 1)
            {
                names[index] = prefixMatches[0];
            }
        }

        return names;
    }

    private static string GetEndpointId(string deviceId)
    {
        const string endpointInterfacePrefix = "MMDEVAPI#";
        var prefixIndex = deviceId.IndexOf(endpointInterfacePrefix, StringComparison.OrdinalIgnoreCase);
        if (prefixIndex >= 0)
        {
            var endpointIdStart = prefixIndex + endpointInterfacePrefix.Length;
            var endpointIdEnd = deviceId.IndexOf('#', endpointIdStart);
            if (endpointIdEnd > endpointIdStart)
            {
                return deviceId[endpointIdStart..endpointIdEnd];
            }
        }

        return deviceId;
    }

    private static string? GetDeviceInterfaceName(int deviceNumber)
    {
        var deviceHandle = new IntPtr(deviceNumber);
        var sizePointer = Marshal.AllocHGlobal(sizeof(uint));
        try
        {
            if (WaveInMessage(
                    deviceHandle,
                    DriverQueryDeviceInterfaceSize,
                    sizePointer,
                    IntPtr.Zero) != 0)
            {
                return null;
            }

            var bufferSize = unchecked((uint)Marshal.ReadInt32(sizePointer));
            if (bufferSize == 0 || bufferSize > 64 * 1024)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                if (WaveInMessage(
                        deviceHandle,
                        DriverQueryDeviceInterface,
                        buffer,
                        new IntPtr(bufferSize)) != 0)
                {
                    return null;
                }

                return Marshal.PtrToStringUni(buffer)?.TrimEnd('\0');
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(sizePointer);
        }
    }
}
