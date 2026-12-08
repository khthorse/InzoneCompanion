using System.ComponentModel;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Ports;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace InzoneCompanion;

public partial class MainWindow : Window
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private HwndSource? _windowSource;
    private SerialPort? _serialPort;
    private readonly ConcurrentQueue<byte[]> _controlEvents = new();
    private readonly AutoResetEvent _controlEventAvailable = new(false);
    private Thread? _controlReaderThread;
    private volatile bool _controlReaderRunning;
    private ushort _transactionId;
    private readonly DispatcherTimer _batteryRefreshTimer;
    private readonly DispatcherTimer _settingsWriteTimer;
    private Action? _pendingSettingsWrite;
    private bool _isUpdatingControls;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ContextMenuStrip _trayMenu;
    private Drawing.Icon? _currentTrayIcon;
    private byte? _lastBatteryPercentage;
    private byte? _actualBatteryPercentage;
    private int _lastWarningLevel;
    private bool _allowExit;
    private bool _isTrayPreview;
    private byte _ambientMode;
    private byte _ambientLevel = 10;
    private bool _voiceFocus;
    private byte _headphoneVolume;
    private byte _headphoneVolumePercent = 0xFF;
    private bool _headphoneMuted;
    private byte _gameChatBalance = 50;
    private byte _sidetoneVolume;
    private byte _sidetonePercent = 0xFF;
    private byte _autoPowerOffSetting;

    public MainWindow()
    {
        InitializeComponent();

        _batteryRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _batteryRefreshTimer.Tick += BatteryRefreshTimer_Tick;

        _settingsWriteTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _settingsWriteTimer.Tick += SettingsWriteTimer_Tick;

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

        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
        Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            if (_windowSource is not null)
            {
                _windowSource.RemoveHook(WindowProc);
                _windowSource = null;
            }
            DisconnectFromDevice();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
            _currentTrayIcon?.Dispose();
        };

        RefreshPorts();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _windowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _windowSource?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmDeviceChange &&
            (wParam.ToInt32() == DbtDeviceArrival || wParam.ToInt32() == DbtDeviceRemoveComplete))
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsLoaded)
                    return;

                RefreshPorts();
                if (_serialPort?.IsOpen != true)
                {
                    ConnectionStatus.Text = "USB devices changed";
                    ConnectionDetail.Text = "The serial-port list was refreshed. Select the Sony dongle if it is listed, then press Connect.";
                }
            }));
        }

        return IntPtr.Zero;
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
            StartControlReader(_serialPort);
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

            try
            {
                var ambientSettings = ReadAmbientSettings(_serialPort);
                _ambientMode = ambientSettings.Mode;
                _ambientLevel = ambientSettings.Level;
                _voiceFocus = ambientSettings.VoiceFocus;
                UpdateSoundControls();
                AmbientStatusText.Text = "Sound settings read from the INZONE H9.";
                SetSoundControlsEnabled(true);
            }
            catch (TimeoutException)
            {
                AmbientStatusText.Text = "The headset did not return its sound settings. Battery monitoring remains available.";
                SetSoundControlsEnabled(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                AmbientStatusText.Text = ex.Message;
                SetSoundControlsEnabled(false);
            }

            var audioReadErrors = new List<string>();
            try
            {
                var volume = ReadHeadphoneVolume(_serialPort);
                _headphoneMuted = volume.Muted;
                _headphoneVolume = volume.Value;
                _headphoneVolumePercent = volume.Percent;
                UpdateHeadphoneVolumeControls();
                SetHeadphoneVolumeControlsEnabled(true);
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                audioReadErrors.Add($"Headphone volume: {ex.Message}");
                SetHeadphoneVolumeControlsEnabled(false);
            }

            try
            {
                _gameChatBalance = ReadGameChatBalance(_serialPort);
                UpdateGameChatBalanceControls();
                SetGameChatBalanceControlsEnabled(true);
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                audioReadErrors.Add($"Game/Chat balance: {ex.Message}");
                SetGameChatBalanceControlsEnabled(false);
            }

            try
            {
                var sidetone = ReadSidetone(_serialPort);
                _sidetoneVolume = sidetone.Value;
                _sidetonePercent = sidetone.Percent;
                UpdateSidetoneControls();
                SetSidetoneControlsEnabled(true);
                SidetoneStatusText.Text = "Sidetone read from the INZONE H9.";
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                audioReadErrors.Add($"Sidetone: {ex.Message}");
                SetSidetoneControlsEnabled(false);
                SidetoneStatusText.Text = ex.Message;
            }

            try
            {
                _autoPowerOffSetting = ReadAutoPowerOff(_serialPort);
                UpdateAutoPowerOffControls();
                SetAutoPowerOffControlsEnabled(true);
                AutoPowerOffStatusText.Text = "Auto power off setting read from the INZONE H9.";
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                SetAutoPowerOffControlsEnabled(false);
                AutoPowerOffStatusText.Text = ex.Message;
            }

            AudioControlsStatusText.Text = audioReadErrors.Count == 0
                ? "Headphone volume, Game/Chat balance and sidetone read from the INZONE H9."
                : string.Join(" ", audioReadErrors);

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

    private void SoundModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_serialPort?.IsOpen != true || sender is not System.Windows.Controls.Button button ||
            !byte.TryParse(button.Tag?.ToString(), out var mode))
            return;

        _settingsWriteTimer.Stop();
        _pendingSettingsWrite = null;
        ApplySoundSettings(mode, (byte)AmbientLevelSlider.Value, VoiceFocusCheckBox.IsChecked == true);
    }

    private void AmbientLevelSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AmbientLevelText is null)
            return;

        AmbientLevelText.Text = $"{(int)AmbientLevelSlider.Value} / 20";
        if (!_isUpdatingControls && _serialPort?.IsOpen == true)
            QueueSettingsWrite(() => ApplySoundSettings(
                _ambientMode, (byte)AmbientLevelSlider.Value, VoiceFocusCheckBox.IsChecked == true));
    }

    private void VoiceFocusCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isUpdatingControls && _serialPort?.IsOpen == true)
            QueueSettingsWrite(() => ApplySoundSettings(
                _ambientMode, (byte)AmbientLevelSlider.Value, VoiceFocusCheckBox.IsChecked == true));
    }

    private void ApplySoundSettings(byte mode, byte level, bool voiceFocus)
    {
        if (_serialPort?.IsOpen != true)
        {
            AmbientStatusText.Text = "Connect to the headset before changing sound settings.";
            return;
        }

        try
        {
            AmbientStatusText.Text = "Sending setting to headset…";
            SetSoundControlsEnabled(false);
            var result = WriteAmbientSettings(_serialPort, mode, level, voiceFocus);
            _ambientMode = result.Mode;
            _ambientLevel = result.Level;
            _voiceFocus = result.VoiceFocus;
            UpdateSoundControls();
            AmbientStatusText.Text = "Headset confirmed the new sound settings.";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AmbientStatusText.Text = $"Could not confirm the change: {ex.Message}";
        }
        finally
        {
            SetSoundControlsEnabled(_serialPort?.IsOpen == true);
        }
    }

    private void SetSoundControlsEnabled(bool enabled)
    {
        SoundOffButton.IsEnabled = enabled;
        NoiseCancellingButton.IsEnabled = enabled;
        AmbientButton.IsEnabled = enabled;
        AmbientLevelSlider.IsEnabled = enabled;
        VoiceFocusCheckBox.IsEnabled = enabled;
    }

    private void UpdateSoundControls()
    {
        _isUpdatingControls = true;
        try
        {
            AmbientLevelSlider.Value = Math.Clamp(_ambientLevel, (byte)1, (byte)20);
            AmbientLevelText.Text = $"{_ambientLevel} / 20";
            VoiceFocusCheckBox.IsChecked = _voiceFocus;
            SoundOffButton.FontWeight = _ambientMode == 0 ? FontWeights.Bold : FontWeights.Normal;
            NoiseCancellingButton.FontWeight = _ambientMode == 1 ? FontWeights.Bold : FontWeights.Normal;
            AmbientButton.FontWeight = _ambientMode == 2 ? FontWeights.Bold : FontWeights.Normal;
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private (byte Mode, byte Level, bool VoiceFocus) ReadAmbientSettings(SerialPort port)
    {
        var payload = ExchangeControlPacket(port, 0x41, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 4 || payload[0] > 2 || payload[1] is < 1 or > 20 || payload[3] > 1)
            throw new InvalidDataException("The headset returned an invalid ambient sound setting.");
        return (payload[0], payload[1], payload[3] == 1);
    }

    private (byte Mode, byte Level, bool VoiceFocus) WriteAmbientSettings(
        SerialPort port, byte mode, byte level, bool voiceFocus)
    {
        if (mode > 2 || level is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(mode), "Sound mode or ambient level is outside the supported range.");

        var parameters = new byte[] { mode, level, 0xFF, voiceFocus ? (byte)1 : (byte)0 };
        var payload = ExchangeControlPacket(port, 0x41, 0x02, parameters, 0x20);
        if (payload.Length != 4 || payload[0] > 2 || payload[1] is < 1 or > 20 || payload[3] > 1)
            throw new InvalidDataException("The headset returned an invalid confirmation for the sound setting.");
        return (payload[0], payload[1], payload[3] == 1);
    }

    private byte[] ExchangeControlPacket(
        SerialPort port, byte eventId, byte commandType, byte[] parameters, byte expectedReplyType)
    {
        var transactionId = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        var command = new byte[12 + parameters.Length];
        command[0] = 0x01; command[1] = 0x00; command[2] = 0xFC;
        command[3] = (byte)(8 + parameters.Length);
        command[4] = 0x96; command[5] = 0xC3; command[6] = 0x41;
        command[7] = eventId; command[8] = commandType;
        command[9] = (byte)transactionId; command[10] = (byte)(transactionId >> 8);
        Buffer.BlockCopy(parameters, 0, command, 11, parameters.Length);
        command[^1] = (byte)(command.Skip(4).Take(command.Length - 5).Sum(value => value) & 0xFF);
        port.Write(command, 0, command.Length);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            while (_controlEvents.TryDequeue(out var packet))
            {
                if (packet.Length >= 12 && packet[3] == 0x00 &&
                    packet[4] == 0x96 && packet[5] == 0xC3 && packet[6] == 0x14 &&
                    packet[7] == eventId && packet[8] == expectedReplyType &&
                    packet[9] == (byte)transactionId && packet[10] == (byte)(transactionId >> 8))
                    return packet[11..^1];
            }
            var remaining = deadline - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero) _controlEventAvailable.WaitOne(remaining);
        }
        throw new TimeoutException("No matching confirmation arrived from the headset.");
    }

    private void HeadphoneVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HeadphoneVolumeText is null)
            return;

        HeadphoneVolumeText.Text = $"{(int)HeadphoneVolumeSlider.Value} / 30";
        if (!_isUpdatingControls && _serialPort?.IsOpen == true)
            QueueSettingsWrite(WriteCurrentHeadphoneVolume);
    }

    private void WriteCurrentHeadphoneVolume()
    {
        if (_serialPort?.IsOpen != true)
            return;

        try
        {
            var result = WriteHeadphoneVolume(
                _serialPort,
                _headphoneMuted,
                (byte)HeadphoneVolumeSlider.Value,
                _headphoneVolumePercent);
            _headphoneMuted = result.Muted;
            _headphoneVolume = result.Value;
            _headphoneVolumePercent = result.Percent;
            UpdateHeadphoneVolumeControls();
            AudioControlsStatusText.Text = "Headphone volume change confirmed by the headset.";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AudioControlsStatusText.Text = $"Headphone volume was not confirmed: {ex.Message}";
        }
    }

    private void SidetoneSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SidetoneValueText is null)
            return;

        SidetoneValueText.Text = $"{(int)SidetoneSlider.Value} / 10";
        if (!_isUpdatingControls && _serialPort?.IsOpen == true)
            QueueSettingsWrite(WriteCurrentSidetone);
    }

    private void WriteCurrentSidetone()
    {
        if (_serialPort?.IsOpen != true)
            return;

        try
        {
            var result = WriteSidetone(_serialPort, (byte)SidetoneSlider.Value, _sidetonePercent);
            _sidetoneVolume = result.Value;
            _sidetonePercent = result.Percent;
            UpdateSidetoneControls();
            SidetoneStatusText.Text = "Sidetone change confirmed by the headset.";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            SidetoneStatusText.Text = $"Sidetone change was not confirmed: {ex.Message}";
        }
    }

    private void AutoPowerOffSelector_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || _serialPort?.IsOpen != true ||
            AutoPowerOffSelector.SelectedItem is not System.Windows.Controls.ComboBoxItem item ||
            item.Tag is not string tag)
            return;

        if (!byte.TryParse(tag, System.Globalization.NumberStyles.HexNumber, null, out var setting))
            return;

        QueueSettingsWrite(() => WriteCurrentAutoPowerOff(setting));
    }

    private void WriteCurrentAutoPowerOff(byte setting)
    {
        if (_serialPort?.IsOpen != true)
            return;

        try
        {
            _autoPowerOffSetting = WriteAutoPowerOff(_serialPort, setting);
            UpdateAutoPowerOffControls();
            AutoPowerOffStatusText.Text = "Auto power off change confirmed by the headset.";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AutoPowerOffStatusText.Text = $"Auto power off change was not confirmed: {ex.Message}";
        }
    }

    private void SetAutoPowerOffControlsEnabled(bool enabled)
    {
        AutoPowerOffSelector.IsEnabled = enabled;
    }

    private void UpdateAutoPowerOffControls()
    {
        _isUpdatingControls = true;
        try
        {
            var tag = _autoPowerOffSetting.ToString("X2");
            AutoPowerOffSelector.SelectedItem = AutoPowerOffSelector.Items
                .OfType<System.Windows.Controls.ComboBoxItem>()
                .FirstOrDefault(item => item.Tag?.ToString() == tag);
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private byte ReadAutoPowerOff(SerialPort port)
    {
        var payload = ExchangeControlPacket(port, 0x81, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 1 || !IsSupportedAutoPowerOff(payload[0]))
            throw new InvalidDataException("The headset returned an unsupported auto power off value.");
        return payload[0];
    }

    private byte WriteAutoPowerOff(SerialPort port, byte setting)
    {
        if (!IsSupportedAutoPowerOff(setting))
            throw new ArgumentOutOfRangeException(nameof(setting), "Unsupported auto power off value.");
        var payload = ExchangeControlPacket(port, 0x81, 0x02, new[] { setting }, 0x20);
        if (payload.Length != 1 || !IsSupportedAutoPowerOff(payload[0]))
            throw new InvalidDataException("The headset returned an invalid auto power off confirmation.");
        return payload[0];
    }

    private static bool IsSupportedAutoPowerOff(byte setting) =>
        setting is 0x00 or 0x05 or 0x0F or 0x1E or 0x3C or 0xB4;

    private void GameChatBalanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GameChatBalanceText is null)
            return;

        var value = (int)(Math.Round(GameChatBalanceSlider.Value / 10.0) * 10);
        if (GameChatBalanceSlider.Value != value)
        {
            _isUpdatingControls = true;
            GameChatBalanceSlider.Value = value;
            _isUpdatingControls = false;
        }

        GameChatBalanceText.Text = FormatGameChatBalance((byte)value);

        if (!_isUpdatingControls && _serialPort?.IsOpen == true)
            QueueSettingsWrite(WriteCurrentGameChatBalance);
    }

    private void WriteCurrentGameChatBalance()
    {
        if (_serialPort?.IsOpen != true)
            return;

        try
        {
            _gameChatBalance = WriteGameChatBalance(_serialPort, (byte)GameChatBalanceSlider.Value);
            UpdateGameChatBalanceControls();
            AudioControlsStatusText.Text = "Game/Chat balance change confirmed by the headset.";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AudioControlsStatusText.Text = $"Game/Chat balance was not confirmed: {ex.Message}";
        }
    }

    private void SetHeadphoneVolumeControlsEnabled(bool enabled)
    {
        HeadphoneVolumeSlider.IsEnabled = enabled;
    }

    private void SetGameChatBalanceControlsEnabled(bool enabled)
    {
        GameChatBalanceSlider.IsEnabled = enabled;
    }

    private void SetSidetoneControlsEnabled(bool enabled)
    {
        SidetoneSlider.IsEnabled = enabled;
    }

    private void UpdateSidetoneControls()
    {
        _isUpdatingControls = true;
        try
        {
            SidetoneSlider.Value = _sidetoneVolume;
            SidetoneValueText.Text = $"{_sidetoneVolume} / 10";
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private void UpdateHeadphoneVolumeControls()
    {
        _isUpdatingControls = true;
        try
        {
            HeadphoneVolumeSlider.Value = _headphoneVolume;
            HeadphoneVolumeText.Text = $"{_headphoneVolume} / 30";
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private void UpdateGameChatBalanceControls()
    {
        _isUpdatingControls = true;
        try
        {
            GameChatBalanceSlider.Value = _gameChatBalance;
        }
        finally
        {
            _isUpdatingControls = false;
        }
        GameChatBalanceText.Text = FormatGameChatBalance(_gameChatBalance);
    }

    private static string FormatGameChatBalance(byte value) => value switch
    {
        0 => "All Game",
        50 => "Balanced",
        100 => "All Chat",
        _ when value < 50 => "More Game",
        _ => "More Chat"
    };

    private (bool Muted, byte Value, byte Percent) ReadHeadphoneVolume(SerialPort port)
    {
        var payload = ExchangeControlPacket(port, 0x21, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 3 || payload[0] > 1 || payload[1] > 30)
            throw new InvalidDataException("The headset returned an invalid headphone volume.");
        return (payload[0] == 1, payload[1], payload[2]);
    }

    private (bool Muted, byte Value, byte Percent) WriteHeadphoneVolume(
        SerialPort port, bool muted, byte value, byte percent)
    {
        if (value > 30)
            throw new ArgumentOutOfRangeException(nameof(value));
        var parameters = new byte[] { muted ? (byte)1 : (byte)0, value, percent };
        var payload = ExchangeControlPacket(port, 0x21, 0x02, parameters, 0x20);
        if (payload.Length != 3 || payload[0] > 1 || payload[1] > 30)
            throw new InvalidDataException("The headset returned an invalid headphone volume confirmation.");
        return (payload[0] == 1, payload[1], payload[2]);
    }

    private (byte Value, byte Percent) ReadSidetone(SerialPort port)
    {
        var payload = ExchangeControlPacket(port, 0x23, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 2 || payload[0] > 10)
            throw new InvalidDataException("The headset returned an invalid sidetone setting.");
        return (payload[0], payload[1]);
    }

    private (byte Value, byte Percent) WriteSidetone(SerialPort port, byte value, byte percent)
    {
        if (value > 10)
            throw new ArgumentOutOfRangeException(nameof(value));
        var payload = ExchangeControlPacket(port, 0x23, 0x02, new[] { value, percent }, 0x20);
        if (payload.Length != 2 || payload[0] > 10)
            throw new InvalidDataException("The headset returned an invalid sidetone confirmation.");
        return (payload[0], payload[1]);
    }

    private byte ReadGameChatBalance(SerialPort port)
    {
        var payload = ExchangeControlPacket(port, 0x22, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 1 || payload[0] > 100)
            throw new InvalidDataException("The headset returned an invalid Game/Chat balance.");
        return payload[0];
    }

    private byte WriteGameChatBalance(SerialPort port, byte value)
    {
        if (value > 100)
            throw new ArgumentOutOfRangeException(nameof(value));
        var payload = ExchangeControlPacket(port, 0x22, 0x02, new[] { value }, 0x20);
        if (payload.Length != 1 || payload[0] > 100)
            throw new InvalidDataException("The headset returned an invalid Game/Chat balance confirmation.");
        return payload[0];
    }

    private void QueueSettingsWrite(Action write)
    {
        _pendingSettingsWrite = write;
        _settingsWriteTimer.Stop();
        _settingsWriteTimer.Start();
    }

    private void SettingsWriteTimer_Tick(object? sender, EventArgs e)
    {
        _settingsWriteTimer.Stop();
        var write = _pendingSettingsWrite;
        _pendingSettingsWrite = null;
        write?.Invoke();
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
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            HandleDongleDisconnected(ex);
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
            graphics.DrawArc(headsetPen, 6, 1, 20, 18, 185, 170);
            graphics.DrawArc(headsetAccentPen, 8, 2, 16, 15, 190, 160);
            graphics.FillRectangle(earcupBrush, 3, 13, 7, 8);
            graphics.FillRectangle(earcupBrush, 22, 13, 7, 8);
            graphics.DrawRectangle(headsetAccentPen, 3, 13, 6, 7);
            graphics.DrawRectangle(headsetAccentPen, 22, 13, 6, 7);

            // A nearly full-width, thick proportional battery bar sits beneath the headset.
            const int barX = 0;
            const int barY = 24;
            const int barWidth = 32;
            const int barHeight = 8;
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
        var payload = ExchangeControlPacket(port, 0x04, 0x01, Array.Empty<byte>(), 0x10);
        if (payload.Length != 2)
            throw new InvalidDataException("The headset returned an invalid battery response.");
        return payload[1] <= 100 ? payload[1] : null;
    }

    private void StartControlReader(SerialPort port)
    {
        _controlReaderRunning = true;
        _controlReaderThread = new Thread(() => ControlReaderLoop(port))
        {
            IsBackground = true,
            Name = "INZONE headset event reader"
        };
        _controlReaderThread.Start();
    }

    private void ControlReaderLoop(SerialPort port)
    {
        var previous = -1;
        while (_controlReaderRunning && port.IsOpen)
        {
            try
            {
                var current = port.ReadByte();
                if (previous == 0x04 && current == 0xFF)
                {
                    var eventLength = port.ReadByte();
                    if (eventLength is < 9 or > 61) { previous = -1; continue; }
                    var packet = new byte[3 + eventLength];
                    packet[0] = 0x04; packet[1] = 0xFF; packet[2] = (byte)eventLength;
                    for (var i = 3; i < packet.Length; i++)
                        packet[i] = (byte)port.ReadByte();

                    var checksum = packet.Skip(3).Take(packet.Length - 4).Sum(value => value) & 0xFF;
                    if (packet[^1] == (byte)checksum && packet[3] == 0x00 &&
                        packet[4] == 0x96 && packet[5] == 0xC3 && packet[6] == 0x14)
                    {
                        _controlEvents.Enqueue(packet);
                        while (_controlEvents.Count > 100 && _controlEvents.TryDequeue(out _)) { }
                        _controlEventAvailable.Set();
                        if (packet[8] is 0x20 or 0xA0)
                            Dispatcher.BeginInvoke(new Action(() => ApplyHeadsetNotification(packet)));
                    }
                    previous = -1;
                }
                else previous = current;
            }
            catch (TimeoutException) { previous = -1; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
            {
                Dispatcher.BeginInvoke(new Action(() => HandleDongleDisconnected(ex)));
                break;
            }
        }
    }

    private void ApplyHeadsetNotification(byte[] packet)
    {
        if (_serialPort?.IsOpen != true || packet.Length < 13) return;
        var payload = packet[11..^1];
        switch (packet[7])
        {
            case 0x21 when payload.Length == 3 && payload[0] <= 1 && payload[1] <= 30:
                _headphoneMuted = payload[0] == 1;
                _headphoneVolume = payload[1];
                _headphoneVolumePercent = payload[2];
                UpdateHeadphoneVolumeControls();
                break;
            case 0x22 when payload.Length == 1 && payload[0] <= 100:
                _gameChatBalance = payload[0];
                UpdateGameChatBalanceControls();
                break;
            case 0x41 when payload.Length == 4 && payload[0] <= 2 &&
                payload[1] is >= 1 and <= 20 && payload[3] <= 1:
                _ambientMode = payload[0];
                _ambientLevel = payload[1];
                _voiceFocus = payload[3] == 1;
                UpdateSoundControls();
                AmbientStatusText.Text = "Sound settings updated from the INZONE H9.";
                break;
            case 0x04 when payload.Length == 2 && payload[1] <= 100:
                BatteryText.Text = $"{payload[1]}%";
                SetBatteryState(payload[1]);
                break;
        }
    }

    private void HandleDongleDisconnected(Exception error)
    {
        if (_serialPort is null)
            return;

        DisconnectFromDevice();
        ConnectionStatus.Text = "Dongle disconnected";
        ConnectionDetail.Text = $"The USB dongle connection was lost. Plug it back in, refresh the port list, and reconnect. ({error.Message})";
    }

    private void DisconnectFromDevice()
    {
        _batteryRefreshTimer.Stop();
        _settingsWriteTimer.Stop();
        _pendingSettingsWrite = null;
        _controlReaderRunning = false;
        _controlEventAvailable.Set();
        try
        {
            if (_controlReaderThread is { IsAlive: true } reader && reader != Thread.CurrentThread)
                reader.Join(500);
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
            _controlReaderThread = null;
            while (_controlEvents.TryDequeue(out _)) { }
        }

        SetBatteryState(null);
        SetSoundControlsEnabled(false);
        SetHeadphoneVolumeControlsEnabled(false);
        SetGameChatBalanceControlsEnabled(false);
        SetSidetoneControlsEnabled(false);
        SetAutoPowerOffControlsEnabled(false);
        AmbientStatusText.Text = "Connect to the headset to read sound settings.";
        SidetoneStatusText.Text = "Connect to the headset to read sidetone.";
        AutoPowerOffStatusText.Text = "Connect to the headset to read auto power off.";
        AudioControlsStatusText.Text = "Connect to the headset to read audio settings.";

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
