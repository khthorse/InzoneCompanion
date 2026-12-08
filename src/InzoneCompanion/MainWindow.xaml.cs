using System.IO.Ports;
using System.Windows;

namespace InzoneCompanion;

public partial class MainWindow : Window
{
    private SerialPort? _serialPort;

    public MainWindow()
    {
        InitializeComponent();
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
                ReadTimeout = 500,
                WriteTimeout = 500,
                DtrEnable = true,
                RtsEnable = true
            };

            _serialPort.Open();
            ConnectionStatus.Text = $"Serial link open ({portName})";
            ConnectButton.Content = "Disconnect";
            ConnectionDetail.Text = "USB serial interface is open. Headset data has not been queried yet.";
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

    private void DisconnectFromDevice()
    {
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
