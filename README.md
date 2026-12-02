# Golda — GamePriority

Windows utility that detects foreground games and applies reversible, conservative performance optimizations.

## Requirements
- Windows 10/11
- .NET 8 Desktop Runtime (or publish as self-contained)

## Current scope
- Detect foreground games and common game processes
- Apply High (not Realtime) process priority to the game
- Optionally lower Discord process priority while a game is active
- Restore process priorities and power plan when the game exits
- WPF control panel

No process is terminated. No permanent system setting is changed without an explicit user action.

## Build
Open `Golda.sln` in Visual Studio 2022 with the .NET desktop workload, or run:

```powershell
dotnet build Golda.sln -c Release
```
