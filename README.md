# Mukyu Manager

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Mukyu Manager is an open-source mod manager for the **Touhou Project shoot 'em up (shmup) games** on Windows. The project aims to support more Touhou shmups over time. The first public release is **0.1.0 Beta**.

## Supported games

| Game | Support |
| --- | --- |
| Touhou Koumakyou: New Classic (Steam) | Supported |
| Other Touhou games | Planned |

The current beta supports Touhou Koumakyou: New Classic. Support for additional shoot 'em up titles is planned for future releases. Fighting games and other spin-offs outside the shmup genre are outside the current scope.

## Features (New Classic)

- Create, import, edit and export music, sound effect, texture and localized text mods.
- Combine several modification types in one package.
- Preview audio and textures directly in the manager.
- Export textures as PNG or DDS and convert edited PNGs back to the original DDS format.
- Save profiles, detect conflicts and restore original files from backups.
- English and Brazilian Portuguese interfaces, with light and dark themes.

![My Mods](screenshots/01-my-mods.png)

![Create Mods](screenshots/02-create-mods.png)

![Profiles](screenshots/03-profiles.png)

## Download and installation

Download the Windows x64 executable or ZIP from the [Releases section](../../releases). Extract the ZIP if you choose the packaged version, then run MukyuManager.exe.

The self-contained release includes the .NET Desktop runtime. The manager obtains the verified thdat-nc archive utility directly from its author's repository on first launch when needed. An internet connection is required for the first download.

Own a copy of Touhou Koumakyou: New Classic on Steam and close the game before applying or restoring mods. Backups and settings are stored locally in %AppData%/MukyuManager.

## Build from source

Requirements:

- Windows 10 or 11 (x64)
- .NET 10 SDK

Run from the project root:

```powershell
dotnet restore TNC-Mod-Manager.slnx
dotnet build TNC-Mod-Manager.slnx -c Release
dotnet run --project TNC.ModManager/TNC.ModManager.csproj -c Release
```

To build the self-contained Windows executable:

```powershell
dotnet publish TNC.ModManager/TNC.ModManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
```

## Bugs and contributions

This project is a beta. Please include your game version, manager version, steps to reproduce and the error message when reporting a bug. Contributions are welcome.

## Credits and license

Developed by **Natiskp**, with assistance from AI. Special thanks to **JonarasGames** and to [Renko6626](https://github.com/Renko6626/thdat-nc) for thdat-nc.

Mukyu Manager is licensed under the [MIT License](LICENSE). Third-party libraries retain their own licenses. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

This is an unofficial fan project. No game files or copyrighted audio are included.

