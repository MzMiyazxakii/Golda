# Golda — Game Optimizer

Windows utility for selecting a specific game, applying reversible process-priority changes, and comparing measured frame rates with optimization on and off.

## Requirements

- Windows 10/11 x64
- Run Golda as administrator (Windows displays a UAC confirmation)
- The published package includes the .NET runtime and PresentMon frame capture utility

## Features

- Select a currently running application or an installed application discovered from Windows uninstall entries and Start Menu shortcuts.
- Apply High (never Realtime) process priority to the selected application while it is running.
- Optionally lower Discord process priority while the selected game is running.
- Turn optimization on or off at any time; restore the original process priorities.
- Capture frame timing with PresentMon and show current FPS plus average FPS with optimization enabled and disabled.
- Show the measured FPS difference only after both modes have valid samples. A short settling period is skipped after switching modes to reduce overlap between measurements.

## FPS comparison

For a useful comparison, select and launch the game, play a representative scene with optimization disabled, then enable optimization and repeat the same scene with the same graphics settings. Golda reports the average of its measured FPS samples for each mode. Results can vary with the scene, background activity, frame caps, and other system conditions; a positive difference is not guaranteed.

## Build

Open `Golda.sln` in Visual Studio 2022 with the .NET desktop workload, or run:

```powershell
dotnet publish src/Golda/Golda.csproj -c Release -r win-x64 --self-contained true
```

The GitHub Actions workflow additionally downloads the official PresentMon command-line capture tool and verifies its SHA-256 checksum before packaging it.


## STALZONE network diagnostics

The STALZONE tab can automatically look for a running STALZONE/STALCRAFT process, list its local UDP ports and established TCP peers, and continuously measure ICMP latency to the default gateway and a public connectivity target. Windows' standard UDP socket table exposes local UDP endpoints, not the remote peer; therefore Golda does not label an arbitrary address as the game server or claim that ICMP measurements represent hit registration. This diagnostics feature does not modify game packets, memory, or anti-cheat-sensitive components.


## Installation and automatic updates

For normal use, install Golda with **Golda-Setup.exe** from the latest GitHub Release. The installed app checks GitHub Releases for updates at startup and also has a manual update button. Updates are downloaded and applied by Velopack, then Golda restarts. Running the old portable artifact directly from a folder does not support in-place auto-updates; install the setup package once. User data is kept outside the application install directory.

New installable releases are published by pushing a version tag such as `v1.0.1`, or by manually running the `Release Golda installer` workflow with a semantic version.


## STALZONE active endpoint diagnostics

The STALZONE monitor now uses the built-in Windows Packet Monitor (`pktmon`) for a short 7-second capture while the game is actively exchanging UDP traffic. It correlates the game's local UDP ports (from the owning PID) with observed packet headers to identify the actual remote IP:port, then measures ICMP round-trip time, jitter, and ICMP reply ratio to that endpoint and compares it with the default gateway. The temporary ETL/text capture is deleted after extraction; Golda does not decode or store game payloads.

ICMP is not the game's UDP protocol: some servers do not answer echo requests, so ICMP loss must not be interpreted as game-packet loss. If the endpoint is not captured, enter the game world and retry while traffic is flowing. The app requires administrator elevation for Packet Monitor.

EXBO's official support guide recommends disabling peer-to-peer downloading in the EXBO launcher when STALZONE has high ping or connection problems. Golda reports diagnostics but does not silently change launcher settings. See https://support.exbo.games/en/help-center/articles/89/92/105/otklyucenie-peer-to-peer-zagruzki.
