<p align="center">
  <img src="resources/branding/logo.png" alt="DLSS Manager logo" width="116">
</p>

<h1 align="center">DLSS Manager</h1>

<p align="center"><strong>Manage upscaling, Frame Generation and NVIDIA drivers from one Windows app.</strong></p>

<p align="center">
  Windows x64 · C# / WPF · English and German interface<br>
  <strong>English</strong> · <a href="README.de.md">Deutsch</a>
</p>

<p align="center">
  <strong><a href="https://github.com/MrSchwafel/DLSS-Manager/releases">View releases</a></strong> ·
  <a href="#installation">Installation</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="docs/guides/usage.md">User guide</a>
</p>

<p align="center">
  <a href="docs/screenshots/library-en.png"><img src="docs/screenshots/library-en.png" alt="Game library with Cyberpunk 2077 selected and its DLSS, Frame Generation and Ray Reconstruction versions displayed" width="1080"></a>
  <br>
  <sub>Game library and per-game controls in DLSS Manager. Screenshots use sample data.</sub>
</p>

## What you can do

| Feature | What it does |
| --- | --- |
| **Simple & Expert modes** | Switch instantly in the title bar between **Simple Mode** (1-click **Auto-Optimize**, automatic mod toggles, action-only error cards) and **Expert Mode** (full DLL tables, INI editor, presets and diagnostics). |
| **Find your games** | Scan Steam, Epic Games, Ubisoft Connect, GOG and Xbox / Game Pass. Automatically resolves abbreviated or cryptic game folders offline (launcher metadata, Uninstall registry, NVIDIA DRS profiles, PE metadata) and reliably picks UE4/5 shipping executables. |
| **Manage upscaling DLLs** | Inspect and swap DLSS Super Resolution, Frame Generation, Ray Reconstruction, XeSS and FSR. Download or import versions, review batch changes before applying them and automatically manage local catalog cache retention and storage limits. |
| **Set up mods per game** | Install the FrameGen & MFG Unlocker (SM86) or OptiScaler, prioritize safe proxies automatically or choose one manually, and configure global templates and individual INI profiles. |
| **Recover original files** | Restore original DLL backups individually or by game, and roll back interrupted file operations directly from the game card or **Recovery**. |
| **Manage NVIDIA drivers & app updates** | Review WHQL and Hotfix releases, compare driver notes, select a previous version for a downgrade and install new DLSS Manager releases with the built-in 1-click verified self-updater. |

## A closer look

| DLL catalog | Recovery |
| :---: | :---: |
| [![DLL catalog showing versions and local availability](docs/screenshots/dll-catalog-en.png)](docs/screenshots/dll-catalog-en.png) | [![Recovery view listing original DLL backups grouped by game](docs/screenshots/recovery-en.png)](docs/screenshots/recovery-en.png) |
| Browse versions, download packages and import local x64 DLLs. | Inspect original DLL backups and restore them individually or by game. |

## Installation

1. Open [GitHub Releases](https://github.com/MrSchwafel/DLSS-Manager/releases) and download the Windows x64 ZIP when available. You can also [build from source](#build-from-source).
2. Extract the entire ZIP to a writable folder and start **DLSSManager.App.exe**. The ZIP includes the .NET Desktop Runtime.
3. The default data folder is `Documents\DLSS Manager`. Choose another folder under **Settings** or run `DLSSManager.App.exe --portable` to use a `data` folder next to the executable.

The app uses German on German Windows installations and English on other systems. Choose a language under **Settings → General → Language**.

> [!WARNING]
> **Use DLL replacements and proxy mods only with single-player games.** They can trigger anti-cheat systems. Detection can miss games.

## Quick start

1. Open **Scan** to discover games, or add a game manually in the **Game Library**.
2. For a streamlined workflow, switch to **Simple** mode in the title bar and click **Auto-Optimize** (or toggle **Frame Gen Unlocker** / **OptiScaler** with one click).
3. For full control in **Expert** mode, select a game and choose **Scan DLLs**, confirm the game executable if there are multiple candidates, then browse the **DLL Catalog** or use **Update all** to review a batch plan before applying it.

The [user guide](docs/guides/usage.md) covers package verification, DLL and mod settings, recovery, driver previews, and troubleshooting.

## Contribute a translation

Use the current English or German catalog as a template for a new app language. [Translation guide](docs/localization/README.md)

## Build from source

On Windows x64, open PowerShell 7 in the repository root. Install a compatible .NET SDK using the baseline in [global.json](global.json).

```powershell
.\build.ps1
.\src\DLSSManager.App\bin\Release\net10.0-windows\DLSSManager.App.exe
```

To package the app, use a version with no existing ZIP in `artifacts`.

```powershell
.\publish.ps1
.\verify-release.ps1 -Package .\artifacts\DLSS-Manager-CSharp-win-x64-1.0.3.zip
```

See the [repository layout](docs/guides/usage.md#repository-layout) for the app, core and documentation paths.

## Data sources and credits

- FrameGen & MFG Unlocker (SM86) comes from [sdli1995/dlssg_for_sm86](https://github.com/sdli1995/dlssg_for_sm86).
- The DLL catalog uses version information and download URLs from the [DLSS Swapper Manifest Builder](https://github.com/beeradmoore/dlss-swapper-manifest-builder).
- RTX feature and game data comes from [JZ6/DLSSdb](https://github.com/JZ6/DLSSdb).
- Upscaling and frame generation mod support includes [OptiScaler](https://github.com/optiscaler/OptiScaler).

DLSS Manager is an independent community project. Its logo pokes fun at artificial hardware restrictions. Third-party DLLs, mods and data remain subject to their respective licenses and terms.
