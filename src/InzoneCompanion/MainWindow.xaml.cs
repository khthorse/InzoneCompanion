using System.IO.Ports;
using System.Windows;

namespace InzoneCompanion;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        RefreshPorts();
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private void RefreshPorts()
    {
        var selected = PortSelector.SelectedItem as string;
        var ports = SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

        PortSelector.ItemsSource = ports;
        if (selected is not null && ports.Contains(selected))
            PortSelector.SelectedItem = selected;
        else if (ports.Length > 0)
            PortSelector.SelectedIndex = 0;

        ConnectionStatus.Text = ports.Length == 0
            ? "No serial ports detected"
            : "Not connected";
    }
}
