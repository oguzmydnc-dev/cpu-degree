# CPU Degree

CPU Degree is a lightweight Windows desktop utility for monitoring CPU temperature and fan RPM in real time. It is built with WPF and uses LibreHardwareMonitor to read CPU, motherboard, GPU, and controller sensors.

## Highlights

- Real-time CPU temperature monitoring with a two-second refresh interval.
- Primary CPU sensor selection based on sensor type and hardware relevance.
- Fan RPM overview with automatic primary fan selection.
- Manual refresh, pause/resume, always-on-top, and custom window controls.
- Diagnostic report generation for systems where hardware sensors are unavailable.
- WMI thermal-zone fallback when direct hardware sensor data cannot be read.

## Tech Stack

- C#
- WPF
- .NET 10.0 Windows
- LibreHardwareMonitorLib
- Windows Management Instrumentation (WMI)

## Requirements

- Windows 10 or Windows 11.
- .NET 10 SDK for development.
- Administrator privileges at runtime, because low-level hardware sensors usually require elevated access.
- Optional: PawnIO may be required on some AMD systems if SMU sensor values are exposed as 0 C.

## Getting Started

Restore dependencies and build the application:

```powershell
dotnet restore
dotnet build .\CpuDegree.csproj
```

Run the app from source:

```powershell
dotnet run --project .\CpuDegree.csproj
```

The application manifest requests administrator privileges, so Windows may show a UAC prompt.

## Publish

Create a Windows x64 release build:

```powershell
dotnet publish .\CpuDegree.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o .\dist\CpuDegree
```

Run the published executable:

```powershell
.\dist\CpuDegree\CpuDegree.exe
```

The `dist/` directory is ignored by Git and should be used as a local release output folder. If you want to distribute binaries, attach the published output to a GitHub Release instead of committing it to the repository.

## Project Structure

```text
Assets/                         Application icon assets
Services/CpuTemperatureMonitor.cs Hardware sensor reading and diagnostics
MainWindow.xaml                  WPF interface
MainWindow.xaml.cs               UI state, refresh loop, and event handling
CpuDegree.csproj                 Project configuration and dependencies
```

## Notes

Hardware sensor availability depends on the motherboard, CPU, firmware, and installed low-level drivers. If CPU Degree cannot read a valid CPU temperature, use the report button to create `cpu-degree-diagnostics.txt` and inspect which sensors are exposed by the system.
