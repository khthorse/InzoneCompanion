# INZONE Companion

A standalone Windows companion app for the Sony INZONE H9 headset. The goal is to provide battery monitoring and quick audio controls in a modern dark interface without needing INZONE Hub open.

## Status

This is an early starter scaffold. The current app provides a WPF dashboard and COM-port listing only. It does **not** yet communicate with the headset or change headset settings.

## Requirements

- Windows 10/11
- .NET 8 SDK
- Sony INZONE H9 wireless headset and USB dongle (for later hardware integration)

## Build

```powershell
dotnet restore
dotnet build
dotnet run --project src/InzoneCompanion
```

## Hardware integration notes

The H9 dongle has been observed exposing a serial interface (USB VID 054C, PID 0E53). The serial protocol is undocumented by Sony. The port may be exclusive, so close INZONE Hub before testing a future direct connection.

Protocol work will begin with safe, read-only identification and response parsing. Unknown commands and firmware-update operations are out of scope.

## Roadmap

See [docs/ROADMAP.md](docs/ROADMAP.md).

## License

No license has been selected yet. All rights reserved by default until one is added.
