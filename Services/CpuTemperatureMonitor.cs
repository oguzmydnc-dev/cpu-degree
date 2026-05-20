using System.IO;
using System.Management;
using System.Text;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace CpuDegree.Services;

public sealed class CpuTemperatureMonitor : IDisposable
{
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsMotherboardEnabled = true,
        IsGpuEnabled = true,
        IsControllerEnabled = true
    };

    private bool _isOpen;
    private string? _openError;

    public CpuTemperatureMonitor()
    {
        try
        {
            _computer.Open();
            _isOpen = true;
        }
        catch (Exception ex)
        {
            _openError = ex.Message;
        }
    }

    public CpuTemperatureReading Read()
    {
        try
        {
            if (!_isOpen)
            {
                return CpuTemperatureReading.Unavailable(
                    "CPU",
                    $"Sensor system could not be opened: {_openError ?? "Unknown error"}");
            }

            foreach (var hardware in _computer.Hardware)
            {
                UpdateHardware(hardware);
            }

            var hardwareTree = _computer.Hardware
                .SelectMany(FlattenHardware)
                .ToArray();
            var cpuHardware = hardwareTree
                .Where(hardware => hardware.HardwareType == HardwareType.Cpu)
                .ToArray();
            var cpuName = GetCpuName(cpuHardware);
            var temperatureSensors = ReadTemperatureSensors(hardwareTree).ToArray();
            var validTemperatureSensors = temperatureSensors
                .Where(sensor => IsValidCpuTemperature(sensor.Value))
                .ToArray();
            var fanReadings = ReadFanSensors(hardwareTree);
            var primaryFan = SelectPrimaryFan(fanReadings);

            if (validTemperatureSensors.Length == 0)
            {
                var wmiSensor = ReadWmiTemperature();

                if (wmiSensor is not null)
                {
                    return CreateReading(cpuName, wmiSensor, new[] { wmiSensor }, primaryFan, fanReadings);
                }

                var zeroSensors = temperatureSensors.Count(sensor => sensor.Value == 0);
                var pawnIoStatus = GetPawnIoStatus();
                var reason = !pawnIoStatus.IsInstalled
                    ? "PawnIO low-level driver is not installed; AMD SMU sensors may return 0 because of this."
                    : zeroSensors > 0
                    ? "A sensor returned 0 C, which is not a valid CPU temperature and was ignored."
                    : "CPU temperature sensor was not found.";

                return CpuTemperatureReading.Unavailable(
                    cpuName,
                    $"{reason} Fix: run winget install --id namazso.PawnIO --source winget in an elevated PowerShell, then restart the computer.",
                    primaryFan,
                    fanReadings);
            }

            var primarySensor = validTemperatureSensors
                .OrderByDescending(sensor => sensor.Score)
                .ThenByDescending(sensor => sensor.Value)
                .First();

            return CreateReading(cpuName, primarySensor, validTemperatureSensors, primaryFan, fanReadings);
        }
        catch (Exception ex)
        {
            return CpuTemperatureReading.Unavailable(
                CpuName: "CPU",
                Error: $"Sensor could not be read: {ex.Message}");
        }
    }

    public string WriteDiagnosticReport(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "cpu-degree-diagnostics.txt");
        var report = new StringBuilder();

        report.AppendLine("CPU Degree diagnostics");
        report.AppendLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Open: {_isOpen}");
        report.AppendLine($"Open error: {_openError ?? "-"}");
        report.AppendLine($"PawnIO: {GetPawnIoStatus().Description}");
        report.AppendLine();
        report.AppendLine("Hardware sensors");
        report.AppendLine("----------------");

        if (_isOpen)
        {
            foreach (var hardware in _computer.Hardware)
            {
                UpdateHardware(hardware);
            }

            foreach (var hardware in _computer.Hardware.SelectMany(FlattenHardware))
            {
                report.AppendLine($"{hardware.HardwareType}: {hardware.Name}");

                foreach (var sensor in hardware.Sensors.OrderBy(sensor => sensor.SensorType).ThenBy(sensor => sensor.Name))
                {
                    report.AppendLine($"  {sensor.SensorType,-16} {sensor.Name,-36} Value={sensor.Value?.ToString("0.###") ?? "null"} Min={sensor.Min?.ToString("0.###") ?? "null"} Max={sensor.Max?.ToString("0.###") ?? "null"}");
                }

                report.AppendLine();
            }

            report.AppendLine("LibreHardwareMonitor report");
            report.AppendLine("---------------------------");
            report.AppendLine(_computer.GetReport());
        }

        report.AppendLine();
        report.AppendLine("WMI MSAcpi_ThermalZoneTemperature");
        report.AppendLine("---------------------------------");
        AppendWmiDiagnostics(report);

        File.WriteAllText(path, report.ToString(), Encoding.UTF8);
        return path;
    }

    private static CpuTemperatureReading CreateReading(
        string cpuName,
        TemperatureSensor primarySensor,
        IReadOnlyCollection<TemperatureSensor> sensors,
        FanReading? primaryFan,
        IReadOnlyList<FanReading> fans)
    {
        return new CpuTemperatureReading(
            CpuName: cpuName,
            SensorName: primarySensor.DisplayName,
            Celsius: primarySensor.Value,
            HottestSensorValue: sensors.Max(sensor => sensor.Value),
            SensorCount: sensors.Count,
            Fan: primaryFan,
            Fans: fans,
            Timestamp: DateTime.Now,
            Error: null);
    }

    private static IEnumerable<TemperatureSensor> ReadTemperatureSensors(IReadOnlyCollection<IHardware> hardwareTree)
    {
        foreach (var hardware in hardwareTree)
        {
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature || !sensor.Value.HasValue)
                {
                    continue;
                }

                if (sensor.Name.Contains("distance", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var score = ScoreTemperatureSensor(sensor.Name, hardware.HardwareType);
                if (score <= 0)
                {
                    continue;
                }

                yield return new TemperatureSensor(
                    Name: sensor.Name,
                    Source: hardware.Name,
                    Value: sensor.Value.Value,
                    Score: score);
            }
        }
    }

    private static IReadOnlyList<FanReading> ReadFanSensors(IReadOnlyCollection<IHardware> hardwareTree)
    {
        return hardwareTree
            .SelectMany(hardware => hardware.Sensors.Select(sensor => new
            {
                Hardware = hardware,
                Sensor = sensor
            }))
            .Where(item => item.Sensor.SensorType == SensorType.Fan)
            .Where(item => item.Sensor.Value.HasValue)
            .Where(item => IsValidFanRpm(item.Sensor.Value!.Value))
            .Select(item => new FanSensor(
                Name: item.Sensor.Name,
                Source: item.Hardware.Name,
                Rpm: item.Sensor.Value!.Value,
                Score: ScoreFanSensor(item.Sensor.Name)))
            .OrderByDescending(sensor => sensor.Rpm > 0)
            .ThenByDescending(sensor => sensor.Score)
            .ThenByDescending(sensor => sensor.Rpm)
            .Select(sensor => new FanReading(
                SensorName: sensor.Name,
                Rpm: sensor.Rpm,
                Score: sensor.Score))
            .ToArray();
    }

    private static FanReading? SelectPrimaryFan(IReadOnlyList<FanReading> fans)
    {
        return fans
            .OrderByDescending(sensor => sensor.Rpm > 0)
            .ThenByDescending(sensor => sensor.Score)
            .ThenByDescending(sensor => sensor.Rpm)
            .FirstOrDefault();
    }

    private static TemperatureSensor? ReadWmiTemperature()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");

            var sensors = searcher
                .Get()
                .OfType<ManagementObject>()
                .Select(sensor => sensor["CurrentTemperature"])
                .Where(value => value is not null)
                .Select(Convert.ToSingle)
                .Select(rawValue => (rawValue - 2732) / 10)
                .Where(IsValidCpuTemperature)
                .Select(value => new TemperatureSensor(
                    Name: "ACPI Thermal Zone",
                    Source: "Windows WMI",
                    Value: value,
                    Score: 30))
                .ToArray();

            return sensors
                .OrderByDescending(sensor => sensor.Value)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static void AppendWmiDiagnostics(StringBuilder report)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\WMI",
                "SELECT * FROM MSAcpi_ThermalZoneTemperature");
            var index = 0;

            foreach (var sensor in searcher.Get().OfType<ManagementObject>())
            {
                index++;
                var rawValue = sensor["CurrentTemperature"];
                var celsius = rawValue is null
                    ? null
                    : ((Convert.ToSingle(rawValue) - 2732) / 10).ToString("0.###");

                report.AppendLine($"  Sensor {index}: Raw={rawValue ?? "null"} Celsius={celsius ?? "null"} Instance={sensor["InstanceName"] ?? "-"}");
            }

            if (index == 0)
            {
                report.AppendLine("  No WMI thermal zone records.");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine($"  WMI error: {ex.Message}");
        }
    }

    private static PawnIoStatus GetPawnIoStatus()
    {
        using var serviceKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");

        if (serviceKey is null)
        {
            return new PawnIoStatus(false, "not installed");
        }

        var imagePath = serviceKey.GetValue("ImagePath")?.ToString() ?? "unknown path";
        var start = serviceKey.GetValue("Start")?.ToString() ?? "unknown start";

        return new PawnIoStatus(true, $"installed, ImagePath={imagePath}, Start={start}");
    }

    private static void UpdateHardware(IHardware hardware)
    {
        hardware.Update();

        foreach (var subHardware in hardware.SubHardware)
        {
            UpdateHardware(subHardware);
        }
    }

    public void Dispose()
    {
        if (!_isOpen)
        {
            return;
        }

        _computer.Close();
        _isOpen = false;
    }

    private static IEnumerable<IHardware> FlattenHardware(IHardware hardware)
    {
        yield return hardware;

        foreach (var subHardware in hardware.SubHardware)
        {
            foreach (var item in FlattenHardware(subHardware))
            {
                yield return item;
            }
        }
    }

    private static string GetCpuName(IReadOnlyCollection<IHardware> cpuHardware)
    {
        return cpuHardware.FirstOrDefault()?.Name ?? "CPU";
    }

    private static bool IsValidCpuTemperature(float value)
    {
        return value is > 1 and < 130;
    }

    private static bool IsValidFanRpm(float value)
    {
        return value is >= 0 and < 20000;
    }

    private static int ScoreTemperatureSensor(string sensorName, HardwareType hardwareType)
    {
        var name = sensorName.ToLowerInvariant();
        var isCpuHardware = hardwareType == HardwareType.Cpu;

        if (name.Contains("package"))
        {
            return isCpuHardware ? 110 : 90;
        }

        if (name.Contains("tctl") || name.Contains("tdie"))
        {
            return isCpuHardware ? 105 : 95;
        }

        if (name.Contains("core max"))
        {
            return isCpuHardware ? 100 : 80;
        }

        if (name.Contains("cpu"))
        {
            return isCpuHardware ? 95 : 85;
        }

        if (name.Contains("processor"))
        {
            return isCpuHardware ? 90 : 80;
        }

        if (name.Contains("socket"))
        {
            return isCpuHardware ? 85 : 75;
        }

        if (name.Contains("ccd"))
        {
            return isCpuHardware ? 80 : 60;
        }

        if (name.Contains("core"))
        {
            return isCpuHardware ? 70 : 0;
        }

        return isCpuHardware ? 10 : 0;
    }

    private static int ScoreFanSensor(string sensorName)
    {
        var name = sensorName.ToLowerInvariant();

        if (name.Contains("cpu"))
        {
            return 100;
        }

        if (name.Contains("processor"))
        {
            return 90;
        }

        if (name.Contains("fan #1") || name.Contains("fan 1"))
        {
            return 75;
        }

        if (name.Contains("pump") || name.Contains("aio"))
        {
            return 35;
        }

        if (name.Contains("system") || name.Contains("sys"))
        {
            return 30;
        }

        return 50;
    }
}

public sealed record CpuTemperatureReading(
    string CpuName,
    string SensorName,
    float? Celsius,
    float? HottestSensorValue,
    int SensorCount,
    FanReading? Fan,
    IReadOnlyList<FanReading> Fans,
    DateTime Timestamp,
    string? Error)
{
    public bool HasValue => Celsius.HasValue;

    public static CpuTemperatureReading Unavailable(
        string CpuName,
        string Error,
        FanReading? Fan = null,
        IReadOnlyList<FanReading>? Fans = null)
    {
        return new CpuTemperatureReading(
            CpuName,
            SensorName: "None",
            Celsius: null,
            HottestSensorValue: null,
            SensorCount: 0,
            Fan,
            Fans ?? Array.Empty<FanReading>(),
            Timestamp: DateTime.Now,
            Error);
    }
}

public sealed record FanReading(string SensorName, float Rpm, int Score);

internal sealed record TemperatureSensor(string Name, string Source, float Value, int Score)
{
    public string DisplayName => $"{Name} ({Source})";
}

internal sealed record FanSensor(string Name, string Source, float Rpm, int Score);

internal sealed record PawnIoStatus(bool IsInstalled, string Description);
