
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;

namespace TP6S.Transport;

public interface IPrinterTransport : IDisposable
{
    string Description { get; }
    Stream Stream { get; }
}

/// <summary>Bluetooth Serial Port Profile (RFCOMM) socket straight to the printer's MAC address.</summary>
public sealed class BluetoothRfcommTransport : IPrinterTransport
{
    private const AddressFamily AF_BTH = (AddressFamily)32;
    private const ProtocolType BTHPROTO_RFCOMM = (ProtocolType)3;
    public static readonly Guid SerialPortServiceClass = new("00001101-0000-1000-8000-00805F9B34FB");

    private readonly Socket _socket;
    public string Description { get; }
    public Stream Stream { get; }

    public BluetoothRfcommTransport(ulong address, TimeSpan connectTimeout)
    {
        Description = $"Bluetooth {FormatAddress(address)}";
        _socket = new Socket(AF_BTH, SocketType.Stream, BTHPROTO_RFCOMM);
        try
        {
            // Synchronous WSAConnect on a worker: the async path uses ConnectEx, which Bluetooth sockets do not support.
            var ep = new BluetoothEndPoint(address, SerialPortServiceClass);
            var connect = Task.Run(() => _socket.Connect(ep));
            if (!connect.Wait(connectTimeout))
                throw new TimeoutException($"Timed out connecting to {Description}. Is the printer switched on and in range?");
            connect.GetAwaiter().GetResult();
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        Stream = new NetworkStream(_socket, ownsSocket: true);
    }

    public void Dispose() { Stream.Dispose(); _socket.Dispose(); }

    public static string FormatAddress(ulong a) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xFF).ToString("X2")));

    public static ulong ParseAddress(string s)
    {
        var hex = new string(s.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) throw new FormatException($"'{s}' is not a Bluetooth address (expected 12 hex digits)");
        return Convert.ToUInt64(hex, 16);
    }

    /// <summary>Find paired Bluetooth devices by name, from the Bluetooth stack's registry.</summary>
    public static IEnumerable<(ulong Address, string Name)> PairedDevices()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
        if (key == null) yield break;
        foreach (var sub in key.GetSubKeyNames())
        {
            string name = "";
            try
            {
                using var dev = key.OpenSubKey(sub);
                if (dev?.GetValue("Name") is byte[] raw)
                    name = System.Text.Encoding.UTF8.GetString(raw).TrimEnd('\0');
            }
            catch { /* unreadable entry */ }
            if (ulong.TryParse(sub, System.Globalization.NumberStyles.HexNumber, null, out var addr))
                yield return (addr, name);
        }
    }

    private sealed class BluetoothEndPoint : EndPoint
    {
        private readonly ulong _address;
        private readonly Guid _service;
        public BluetoothEndPoint(ulong address, Guid service) { _address = address; _service = service; }
        public override AddressFamily AddressFamily => AF_BTH;

        // SOCKADDR_BTH (packed): u16 family, u64 btAddr, GUID serviceClassId, u32 port  = 30 bytes
        public override SocketAddress Serialize()
        {
            var sa = new SocketAddress(AF_BTH, 30);
            var addr = BitConverter.GetBytes(_address);
            for (int i = 0; i < 8; i++) sa[2 + i] = addr[i];
            var guid = _service.ToByteArray();
            for (int i = 0; i < 16; i++) sa[10 + i] = guid[i];
            for (int i = 0; i < 4; i++) sa[26 + i] = 0;   // port 0 => resolve via SDP
            return sa;
        }

        public override EndPoint Create(SocketAddress socketAddress)
        {
            var b = new byte[8];
            for (int i = 0; i < 8; i++) b[i] = socketAddress[2 + i];
            return new BluetoothEndPoint(BitConverter.ToUInt64(b), _service);
        }
    }
}

/// <summary>
/// Fallback: the virtual "Standard Serial over Bluetooth link" COM port Windows creates when pairing.
/// Opened as a raw device; baud rate and line settings do not apply to Bluetooth virtual ports.
/// </summary>
public sealed class SerialPortTransport : IPrinterTransport
{
    public string Description { get; }
    public Stream Stream { get; }

    public SerialPortTransport(string portName)
    {
        Description = portName;
        Stream = new FileStream(@"\\.\" + portName, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
    }

    public void Dispose() => Stream.Dispose();
}

public static class TransportFactory
{
    public static IPrinterTransport Open(Config cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.ComPort))
            return new SerialPortTransport(cfg.ComPort.Trim());
        ulong addr = ResolveAddress(cfg);
        return new BluetoothRfcommTransport(addr, TimeSpan.FromSeconds(cfg.ConnectTimeoutSeconds));
    }

    public static ulong ResolveAddress(Config cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.BluetoothAddress))
            return BluetoothRfcommTransport.ParseAddress(cfg.BluetoothAddress);
        var match = BluetoothRfcommTransport.PairedDevices()
            .Where(d => d.Name.Equals(cfg.DeviceName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (match.Count == 0)
            throw new InvalidOperationException(
                $"No paired Bluetooth device named '{cfg.DeviceName}'. Pair the printer in Windows Settings > Bluetooth & devices, " +
                "or set BluetoothAddress / ComPort in config.json.");
        return match[0].Address;
    }
}
