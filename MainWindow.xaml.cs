using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CpuDegree.Services;

namespace CpuDegree;

public partial class MainWindow : Window
{
    private static readonly Brush NormalBrush = new SolidColorBrush(Color.FromRgb(78, 209, 125));
    private static readonly Brush WarmBrush = new SolidColorBrush(Color.FromRgb(231, 183, 81));
    private static readonly Brush HotBrush = new SolidColorBrush(Color.FromRgb(240, 98, 93));
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(170, 164, 154));

    private readonly CpuTemperatureMonitor _monitor = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly DispatcherTimer _timer;
    private float? _minimum;
    private float? _maximum;

    public MainWindow()
    {
        InitializeComponent();
        UpdateMaximizeButton();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += async (_, _) => await RefreshAsync();

        Loaded += async (_, _) =>
        {
            _timer.Start();
            await RefreshAsync();
        };

        Closed += (_, _) =>
        {
            _timer.Stop();
            _monitor.Dispose();
            _refreshLock.Dispose();
        };
    }

    private void PinToggle_Checked(object sender, RoutedEventArgs e)
    {
        Topmost = true;
        PinToggle.ToolTip = "Disable always on top";
    }

    private void PinToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        Topmost = false;
        PinToggle.ToolTip = "Keep on top";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizeButton();
    }

    private void UpdateMaximizeButton()
    {
        if (WindowState == WindowState.Maximized)
        {
            MaximizeButton.Content = "\uE923";
            MaximizeButton.ToolTip = "Restore";
            return;
        }

        MaximizeButton.Content = "\uE922";
        MaximizeButton.ToolTip = "Maximize";
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void ReportButton_Click(object sender, RoutedEventArgs e)
    {
        var path = WriteDiagnostics();
        SensorText.Text = $"Diagnostic report saved: {path}";
    }

    private void PauseToggle_Checked(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        PauseToggle.Content = "Resume";
        StatusText.Text = "Paused";
        StatusText.Foreground = ErrorBrush;
    }

    private async void PauseToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        PauseToggle.Content = "Pause";
        _timer.Start();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (!await _refreshLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            RefreshButton.IsEnabled = false;
            var reading = await Task.Run(_monitor.Read);
            ApplyReading(reading);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            _refreshLock.Release();
        }
    }

    private void ApplyReading(CpuTemperatureReading reading)
    {
        CpuNameText.Text = reading.CpuName;
        UpdatedText.Text = $"Last update: {reading.Timestamp:HH:mm:ss}";
        ApplyFanReading(reading.Fan);
        RenderFanList(reading.Fans);

        if (!reading.HasValue)
        {
            var reportPath = WriteDiagnostics();
            TemperatureValueText.Text = "--";
            TemperatureBar.Value = 0;
            MinimumText.Text = "-- \u00B0C";
            MaximumText.Text = "-- \u00B0C";
            SensorText.Text = $"{reading.Error ?? "Sensor could not be read."} Diagnostic report: {reportPath}";
            SetStatus("Unavailable", ErrorBrush, "#2A2823", "#454036");
            return;
        }

        var temperature = reading.Celsius!.Value;
        _minimum = _minimum.HasValue ? Math.Min(_minimum.Value, temperature) : temperature;
        _maximum = _maximum.HasValue ? Math.Max(_maximum.Value, temperature) : temperature;

        var state = GetTemperatureState(temperature);
        TemperatureValueText.Text = FormatTemperatureNumber(temperature);
        TemperatureBar.Value = Math.Clamp(temperature, 0, 100);
        TemperatureBar.Foreground = state.Brush;
        MinimumText.Text = $"{FormatTemperatureNumber(_minimum.Value)} \u00B0C";
        MaximumText.Text = $"{FormatTemperatureNumber(_maximum.Value)} \u00B0C";

        var fanDetails = reading.Fan is null
            ? "Fan sensor was not found."
            : $"Fan: {reading.Fan.SensorName}, {FormatRpm(reading.Fan.Rpm)} RPM.";
        SensorText.Text = $"{reading.SensorName} sensor is in use. {reading.SensorCount} temperature sensors found. {fanDetails}";

        SetStatus(state.Label, state.Brush, state.BadgeBackground, state.BadgeBorder);
    }

    private void ApplyFanReading(FanReading? fan)
    {
        if (fan is null)
        {
            FanRpmText.Text = "-- RPM";
            FanRpmText.Foreground = ErrorBrush;
            return;
        }

        FanRpmText.Text = $"{FormatRpm(fan.Rpm)} RPM";
        FanRpmText.Foreground = fan.Rpm > 0 ? NormalBrush : WarmBrush;
    }

    private void RenderFanList(IReadOnlyList<FanReading> fans)
    {
        FanListPanel.Children.Clear();

        if (fans.Count == 0)
        {
            FanListPanel.Children.Add(new TextBlock
            {
                Text = "Fan sensor was not found.",
                Foreground = ErrorBrush,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        for (var index = 0; index < fans.Count; index++)
        {
            var fan = fans[index];
            var row = new Grid
            {
                Margin = new Thickness(0, index == 0 ? 0 : 7, 0, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBlock
            {
                Text = fan.SensorName,
                Foreground = ErrorBrush,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var rpm = new TextBlock
            {
                Text = $"{FormatRpm(fan.Rpm)} RPM",
                Foreground = fan.Rpm > 0 ? NormalBrush : WarmBrush,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            Grid.SetColumn(rpm, 1);
            row.Children.Add(name);
            row.Children.Add(rpm);
            FanListPanel.Children.Add(row);
        }
    }

    private static string FormatTemperatureNumber(float value)
    {
        return value.ToString("0");
    }

    private static string FormatRpm(float value)
    {
        return value.ToString("0");
    }

    private static TemperatureState GetTemperatureState(float temperature)
    {
        if (temperature >= 85)
        {
            return new TemperatureState("Hot", HotBrush, "#2C1F1D", "#68413E");
        }

        if (temperature >= 70)
        {
            return new TemperatureState("High", WarmBrush, "#2D281B", "#65522E");
        }

        return new TemperatureState("Normal", NormalBrush, "#1F281F", "#33523A");
    }

    private void SetStatus(string text, Brush foreground, string background, string border)
    {
        StatusText.Text = text;
        StatusText.Foreground = foreground;
        StatusBadge.Background = BrushFromHex(background);
        StatusBadge.BorderBrush = BrushFromHex(border);
    }

    private string WriteDiagnostics()
    {
        try
        {
            return _monitor.WriteDiagnosticReport(AppContext.BaseDirectory);
        }
        catch (Exception ex)
        {
            return $"report could not be written: {ex.Message}";
        }
    }

    private static Brush BrushFromHex(string value)
    {
        return (Brush)new BrushConverter().ConvertFromString(value)!;
    }

    private sealed record TemperatureState(string Label, Brush Brush, string BadgeBackground, string BadgeBorder);
}
