using System.ComponentModel;
using System.IO;
using System.IO.Ports;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace InzoneCompanion;

public partial class MainWindow : Window
{
    private SerialPort? _serialPort;
    private ushort _transactionId;
    private readonly DispatcherTimer _batteryRefreshTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ContextMenuStrip _trayMenu;
    private Drawing.Icon? _currentTrayIcon;
    private byte? _lastBatteryPercentage;
    private byte? _actualBatteryPercentage;
    private int _lastWarningLevel;
    private bool _allowExit;
    private bool _isTrayPreview;

    public MainWindow()
    {
        InitializeComponent();

        _batteryRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _batteryRefreshTimer.Tick += BatteryRefreshTimer_Tick;

        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.Add("Open INZONE Companion", null, (_, _) => ShowMainWindow());
        var previewMenu = new Forms.ToolStripMenuItem("Preview tray battery");
        previewMenu.DropDownItems.Add("100% — full", null, (_, _) => SetBatteryState(100, true));
        previewMenu.DropDownItems.Add("75% — normal", null, (_, _) => SetBatteryState(75, true));
        previewMenu.DropDownItems.Add("20% — low battery", null, (_, _) => SetBatteryState(20, true));
        previewMenu.DropDownItems.Add("10% — critical", null, (_, _) => SetBatteryState(10, true));
        previewMenu.DropDownItems.Add("Unknown", null, (_, _) => SetBatteryState(null, true));
        previewMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        previewMenu.DropDownItems.Add("Return to live battery", null, (_, _) =>
        {
            _isTrayPreview = false;
            _lastBatteryPercentage = _actualBatteryPercentage;
            UpdateTrayIcon(_actualBatteryPercentage);
        });
        _trayMenu.Items.Add(previewMenu);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "INZONE Companion — battery unknown",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        UpdateTrayIcon(null);

        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            DisconnectFromDevice();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
            _currentTrayIcon?.Dispose();
        };

        RefreshPorts();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowExit)
            return;

        e.Cancel = true;
        Hide();
    }

    private void ShowMainWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _allowExit = true;
        Close();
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
                    SetBatteryState(percent <= 100 ? percent : null);
                    ConnectionStatus.Text = "Headset responding";
                    ConnectionDetail.Text = percent <= 100
                        ? "Battery reading received and validated from the headset."
                        : "The headset replied, but its battery percentage is not currently reported.";
                }
                else
                {
                    BatteryText.Text = "—";
                    SetBatteryState(null);
                    ConnectionStatus.Text = "Serial link open";
                    ConnectionDetail.Text = "No matching battery reply was received. Check that the H9 is powered on and connected to the dongle.";
                }
            }
            catch (TimeoutException)
            {
                BatteryText.Text = "—";
                SetBatteryState(null);
                ConnectionStatus.Text = "Serial link open";
                ConnectionDetail.Text = "Battery query timed out. The serial port is open, but the headset did not return a battery reply.";
            }
            catch (InvalidDataException ex)
            {
                BatteryText.Text = "—";
                SetBatteryState(null);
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
            SetBatteryState(null);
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
                SetBatteryState(percent <= 100 ? percent : null);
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

    private void SetBatteryState(byte? percentage, bool isPreview = false)
    {
        _isTrayPreview = isPreview;
        _lastBatteryPercentage = percentage;
        if (!isPreview)
            _actualBatteryPercentage = percentage;
        UpdateTrayIcon(percentage);

        if (percentage is null)
        {
            _lastWarningLevel = 0;
            return;
        }

        var warningLevel = percentage <= 10 ? 2 : percentage <= 20 ? 1 : 0;
        if (warningLevel == 0)
        {
            _lastWarningLevel = 0;
            return;
        }

        if (warningLevel <= _lastWarningLevel)
            return;

        _lastWarningLevel = warningLevel;
        var title = warningLevel == 2 ? "Headset battery critical" : "Headset battery low";
        var message = warningLevel == 2
            ? $"Your INZONE H9 battery is at {percentage}%. Please charge the headset soon."
            : $"Your INZONE H9 battery is at {percentage}%. Consider charging it soon.";

        _trayIcon.BalloonTipTitle = title;
        _trayIcon.BalloonTipText = message;
        _trayIcon.BalloonTipIcon = Forms.ToolTipIcon.Warning;
        _trayIcon.ShowBalloonTip(5000);
    }

    private void SystemEvents_UserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Color or UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateTrayIcon(_lastBatteryPercentage)));
        }
    }

    private void UpdateTrayIcon(byte? percentage)
    {
        var icon = CreateBatteryIcon(percentage, IsWindowsUsingLightTheme());
        var previousIcon = _currentTrayIcon;
        _currentTrayIcon = icon;
        _trayIcon.Icon = icon;
        previousIcon?.Dispose();

        var state = percentage is null
            ? "battery unknown"
            : $"{percentage.Value}% battery";
        _trayIcon.Text = _isTrayPreview
            ? $"INZONE Companion — PREVIEW: {state}"
            : $"INZONE Companion — {state}";
    }

    private static bool IsWindowsUsingLightTheme()
    {
        // AppsUseLightTheme is 1 for light mode and 0 for dark mode.
        var value = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",
            1);

        return value is int themeValue && themeValue != 0;
    }

    private static Drawing.Icon CreateBatteryIcon(byte? percentage, bool isLightTheme)
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.Transparent);
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            var statusColor = percentage is null
                ? Drawing.Color.Gray
                : percentage <= 10
                    ? Drawing.Color.FromArgb(235, 65, 65)
                    : percentage <= 20
                        ? Drawing.Color.FromArgb(245, 185, 55)
                        : Drawing.Color.FromArgb(125, 205, 75);

            // Reverse the headset's light/dark colours with the Windows app theme
            // so the silhouette stays visible on either tray background.
            var headsetColor = isLightTheme
                ? Drawing.Color.FromArgb(35, 48, 64)
                : Drawing.Color.FromArgb(235, 242, 248);
            var earcupColor = isLightTheme
                ? Drawing.Color.FromArgb(48, 65, 84)
                : Drawing.Color.FromArgb(205, 218, 230);
            var accentColor = Drawing.Color.FromArgb(45, 155, 195);
            using var headsetPen = new Drawing.Pen(headsetColor, 4.2f)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round
            };
            using var earcupBrush = new Drawing.SolidBrush(earcupColor);
            using var headsetAccentPen = new Drawing.Pen(accentColor, 1.2f);
            using var statusBrush = new Drawing.SolidBrush(statusColor);
            using var barBackground = new Drawing.SolidBrush(
                percentage is null
                    ? Drawing.Color.FromArgb(175, 185, 198)
                    : Drawing.Color.FromArgb(45, 52, 62));
            using var barOutline = new Drawing.Pen(
                isLightTheme
                    ? Drawing.Color.FromArgb(35, 48, 64)
                    : Drawing.Color.FromArgb(225, 235, 242),
                1.1f);

            // Headband and padded earcups, drawn for legibility at small tray sizes.
            graphics.DrawArc(headsetPen, 5, 0, 22, 20, 185, 170);
            graphics.DrawArc(headsetAccentPen, 7, 1, 18, 17, 190, 160);
            graphics.FillRectangle(earcupBrush, 3, 12, 7, 10);
            graphics.FillRectangle(earcupBrush, 22, 12, 7, 10);
            graphics.DrawRectangle(headsetAccentPen, 3, 12, 6, 9);
            graphics.DrawRectangle(headsetAccentPen, 22, 12, 6, 9);

            // A nearly full-width, thick proportional battery bar sits beneath the headset.
            const int barX = 0;
            const int barY = 22;
            const int barWidth = 32;
            const int barHeight = 9;
            graphics.FillRectangle(barBackground, barX, barY, barWidth, barHeight);
            if (percentage is byte value && value <= 100 && value > 0)
            {
                var fillWidth = Math.Max(1, (int)Math.Round(barWidth * value / 100.0));
                graphics.FillRectangle(statusBrush, barX, barY, fillWidth, barHeight);
            }
            graphics.DrawRectangle(barOutline, barX, barY, barWidth, barHeight);
        }

        var handle = bitmap.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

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

        SetBatteryState(null);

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
