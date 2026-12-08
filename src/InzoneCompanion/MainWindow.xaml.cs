using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Threading;

namespace InzoneCompanion;

public partial class MainWindow : Window
{
    private SerialPort? _serialPort;
    private ushort _transactionId;
    private readonly DispatcherTimer _batteryRefreshTimer;

    public MainWindow()
    {
        InitializeComponent();
        _batteryRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _batteryRefreshTimer.Tick += BatteryRefreshTimer_Tick;
        RefreshPorts();
        Closed += (_, _) => DisconnectFromDevice();
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_serialPort?.IsOpen == true)
        {
            DisconnectFromDevice();
            return;
        }

        if (PortSelector.SelectedItem is not string portName)
        {
            ConnectionStatus.Text = "Select a serial port";
            return;
        }

        try
        {
            _serialPort = new SerialPort(
                portName,
                460800,
                Parity.None,
                8,
                StopBits.One)
            {
                ReadTimeout = 1500,
                WriteTimeout = 1000,
                DtrEnable = true,
                RtsEnable = true,
                Handshake = Handshake.None
            };

            _serialPort.Open();
            ConnectButton.Content = "Disconnect";
            ConnectionStatus.Text = $"Serial link open ({portName})";
            ConnectionDetail.Text = "Connected. Requesting headset battery…";

            try
            {
                var battery = ReadBatteryPercentage(_serialPort);
                if (battery is byte percent)
                {
                    BatteryText.Text = percent <= 100 ? $"{percent}%" : "Not reported";
                    ConnectionStatus.Text = "Headset responding";
                    ConnectionDetail.Text = percent <= 100
                        ? "Battery reading received and validated from the headset."
                        : "The headset replied, but its battery percentage is not currently reported.";
                }
                else
                {
                    BatteryText.Text = "—";
                    ConnectionStatus.Text = "Serial link open";
                    ConnectionDetail.Text = "No matching battery reply was received. Check that the H9 is powered on and connected to the dongle.";
                }
            }
            catch (TimeoutException)
            {
                BatteryText.Text = "—";
                ConnectionStatus.Text = "Serial link open";
                ConnectionDetail.Text = "Battery query timed out. The serial port is open, but the headset did not return a battery reply.";
            }
            catch (InvalidDataException ex)
            {
                BatteryText.Text = "—";
                ConnectionStatus.Text = "Serial link open";
                ConnectionDetail.Text = ex.Message;
            }

            _batteryRefreshTimer.Start();
        }
        catch (Exception ex)
        {
            _serialPort?.Dispose();
            _serialPort = null;
            ConnectionStatus.Text = "Connection failed";
            ConnectionDetail.Text = ex.Message;
            ConnectButton.Content = "Connect";
        }
    }

    private void BatteryRefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_serialPort?.IsOpen != true)
        {
            _batteryRefreshTimer.Stop();
            return;
        }

        try
        {
            var battery = ReadBatteryPercentage(_serialPort);
            if (battery is byte percent)
            {
                BatteryText.Text = percent <= 100 ? $"{percent}%" : "Not reported";
                ConnectionStatus.Text = "Headset responding";
                ConnectionDetail.Text = percent <= 100
                    ? $"Battery updated at {DateTime.Now:HH:mm:ss}. Next update in 30 seconds."
                    : "The headset replied, but its battery percentage is not currently reported.";
            }
            else
            {
                ConnectionStatus.Text = "Serial link open";
                ConnectionDetail.Text = "No matching battery reply was received. The previous reading is being kept; the app will try again in 30 seconds.";
            }
        }
        catch (TimeoutException)
        {
            ConnectionStatus.Text = "Serial link open";
            ConnectionDetail.Text = "Battery refresh timed out. The previous reading is being kept; the app will try again in 30 seconds.";
        }
        catch (InvalidDataException ex)
        {
            ConnectionStatus.Text = "Serial link open";
            ConnectionDetail.Text = $"{ex.Message} The app will try again in 30 seconds.";
        }
        catch (IOException ex)
        {
            _batteryRefreshTimer.Stop();
            ConnectionStatus.Text = "Device communication error";
            ConnectionDetail.Text = ex.Message;
        }
    }

    private byte? ReadBatteryPercentage(SerialPort port)
    {
        var transactionId = unchecked(++_transactionId);
        var command = new byte[]
        {
            0x01, 0x00, 0xFC, 0x08,
            0x96, 0xC3, 0x41, 0x04, 0x01,
            (byte)(transactionId & 0xFF),
            (byte)(transactionId >> 8),
            0x00
        };

        command[^1] = (byte)(command.Skip(4).Take(command.Length - 5).Sum(value => value) & 0xFF);
        port.DiscardInBuffer();
        port.Write(command, 0, command.Length);

        // Ignore unrelated events/notifications and accept only our matching battery GET reply.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var prefix = new byte[3];
            ReadExactly(port, prefix, 0, prefix.Length);

            var eventLength = prefix[2];
            if (prefix[0] != 0x04 || prefix[1] != 0xFF || eventLength < 9 || eventLength > 61)
            {
                throw new InvalidDataException("The dongle returned an unexpected packet header. No battery value was displayed.");
            }

            var packet = new byte[3 + eventLength];
            Buffer.BlockCopy(prefix, 0, packet, 0, prefix.Length);
            ReadExactly(port, packet, 3, eventLength);

            var checksum = packet.Skip(3).Take(packet.Length - 4).Sum(value => value) & 0xFF;
            if (packet[^1] != (byte)checksum)
                continue;

            if (packet.Length < 14 ||
                packet[3] != 0x00 ||
                packet[4] != 0x96 ||
                packet[5] != 0xC3 ||
                packet[6] != 0x14 ||
                packet[7] != 0x04 ||
                packet[8] != 0x10 ||
                packet[9] != (byte)(transactionId & 0xFF) ||
                packet[10] != (byte)(transactionId >> 8))
            {
                continue;
            }

            return packet[12];
        }

        return null;
    }

    private static void ReadExactly(SerialPort port, byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            var bytesRead = port.Read(buffer, offset, count);
            if (bytesRead <= 0)
                throw new TimeoutException("Timed out while reading a reply from the headset.");

            offset += bytesRead;
            count -= bytesRead;
        }
    }

    private void DisconnectFromDevice()
    {
        _batteryRefreshTimer.Stop();
        try
        {
            if (_serialPort?.IsOpen == true)
                _serialPort.Close();
        }
        catch
        {
            // Closing the app should continue even if the USB device was unplugged.
        }
        finally
        {
            _serialPort?.Dispose();
            _serialPort = null;
        }

        if (IsLoaded)
        {
            BatteryText.Text = "—";
            ConnectionStatus.Text = "Not connected";
            ConnectionDetail.Text = "Select the Sony dongle's serial port and connect.";
            ConnectButton.Content = "Connect";
        }
    }

    private void RefreshPorts()
    {
        var selected = PortSelector.SelectedItem as string;
        var ports = SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

        PortSelector.ItemsSource = ports;
        if (selected is not null && ports.Contains(selected))
            PortSelector.SelectedItem = selected;
        else if (ports.Length > 0)
            PortSelector.SelectedIndex = 0;

        if (_serialPort?.IsOpen != true)
            ConnectionStatus.Text = ports.Length == 0 ? "No serial ports detected" : "Not connected";
    }
}
