# INZONE Companion

A standalone Windows companion app for the Sony INZONE H9 headset. The goal is to provide battery monitoring and quick audio controls in a modern dark interface without needing INZONE Hub open.

> **Current status:** starter scaffold only. The app currently shows a WPF dashboard and lists available COM ports. It does **not** yet connect to the headset, read battery data, or change headset settings.

## Requirements

- Windows 10 or 11
- .NET 8 SDK (the SDK, not just the .NET runtime)
- Git for cloning the repository

Check that the SDK is installed:

```powershell
dotnet --list-sdks
```

You should see an installed .NET 8 SDK version (for example, `8.0.xxx`). If the command is not recognized or no .NET 8 SDK is listed, install the .NET 8 SDK from the official [.NET download page](https://dotnet.microsoft.com/download/dotnet/8.0), then reopen PowerShell.

## Clone the repository

Choose the directory where you keep projects, then clone the repository:

```powershell
cd $HOME\Kodeprosjekter
git clone https://github.com/khthorse/InzoneCompanion.git
cd .\InzoneCompanion
```

If you use a different projects directory, replace `$HOME\Kodeprosjekter` with that directory.

## Repository layout

The repository root does **not** contain a project or solution file. The actual WPF project is nested under `src\InzoneCompanion`:

```text
InzoneCompanion/
├── README.md
├── docs/
│   └── ROADMAP.md
└── src/
    └── InzoneCompanion/
        ├── InzoneCompanion.csproj
        ├── App.xaml
        ├── App.xaml.cs
        ├── MainWindow.xaml
        └── MainWindow.xaml.cs
```

## Restore, build, and run

Run these commands from the **repository root** (the folder containing this README):

```powershell
dotnet restore .\src\InzoneCompanion\InzoneCompanion.csproj
dotnet build .\src\InzoneCompanion\InzoneCompanion.csproj
dotnet run --project .\src\InzoneCompanion\InzoneCompanion.csproj
```

You can also change into the project directory first:

```powershell
cd .\src\InzoneCompanion
dotnet restore .\InzoneCompanion.csproj
dotnet build .\InzoneCompanion.csproj
dotnet run --project .\InzoneCompanion.csproj
```

**Important:** Running plain `dotnet build` from the repository root will currently fail with `MSB1003`, because there is no `.sln` or `.csproj` file in that root directory. Use the explicit project path shown above.

## Troubleshooting

### MSB1003: Specify a project or solution file

This means the current directory does not contain a project or solution file. From the repository root, run:

```powershell
dotnet build .\src\InzoneCompanion\InzoneCompanion.csproj
```

To locate project files from your current directory:

```powershell
Get-ChildItem -Recurse -Filter *.csproj
```

### Check which folder PowerShell is in

```powershell
Get-Location
Get-ChildItem
```

The repository root should show folders such as `src` and `docs`. The project directory should contain `InzoneCompanion.csproj`.

## Hardware integration notes

The H9 dongle has been observed exposing a serial interface (USB VID 054C, PID 0E53). The serial protocol is undocumented by Sony. The port may be exclusive, so close INZONE Hub before testing a future direct connection.

Protocol work will begin with safe, read-only identification and response parsing. Unknown commands and firmware-update operations are out of scope.

## Roadmap

See [docs/ROADMAP.md](docs/ROADMAP.md).

## License

No license has been selected yet. All rights reserved by default until one is added.
