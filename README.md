<p align="center">
  <img src="resources/branding/logo.png" alt="DLSS Manager logo" width="116">
</p>

<h1 align="center">DLSS Manager</h1>

<p align="center"><strong>Manage upscaling, Frame Generation and NVIDIA drivers from one Windows app.</strong></p>

<p align="center">
  Windows x64 · C# / WPF · 10 UI languages (EN, DE, FR, ES, PL, IT, PT, ZH, JA, KO)<br>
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
| **Simple & Expert modes** | Switch instantly in the title bar between **Simple Mode** (1-click **Auto-Optimize** incl. DLSS 4 Transformer DRS preset, automatic mod toggles, action-only error cards) and **Expert Mode** (full DLL tables, INI editor, DLSS 4 DRS overrides, timeline, shareable profiles, and diagnostics). |
| **Find & organize your games** | Auto-discover **Steam, Epic Games, Ubisoft Connect, GOG, Xbox / Game Pass, EA App, Battle.net, and Rockstar Games Launcher**. Resolves abbreviated folders offline, picks UE4/5 shipping EXEs, and supports **★ Favorites** and **persistent library filters** with inline counters. |
| **Manage upscaling DLLs & Patch Guard** | Inspect and swap DLSS SR, FG, RR, XeSS and FSR with batch planning and local cache retention. **Patch Guard** detects game updates that overwrite managed DLLs and offers 1-click **Re-apply after patch** (per game or **Re-apply all**) while updating `.bak` originals. |
| **DLSS 4 DRS overrides & Hardware Advisor** | Control NVIDIA DRS **DLSS SR Preset (Transformer J/K/Latest)**, **SR Scaling/DLAA**, **Ray Reconstruction Preset**, and **Multi-Frame Generation (2x/3x/4x)** per game — with 1-click **Apply recommended** and **Reset all**, backed by GPU/driver-aware recommendations. |
| **Set up mods, timeline & profiles** | Install FrameGen & MFG Unlocker (SM86) or OptiScaler with safe proxy prioritization and INI inheritance. Track every change in the per-game **Change history (Timeline)** and export/import path-free **shareable `.dlssprofile.json` profiles**. |
| **Recover files & clean caches** | View total backup storage size, restore originals individually or by game, safely clean `.bak` backups, roll back interrupted transactions, and clear **NVIDIA, DirectX, AMD & Intel shader caches** in one click. |
| **Manage NVIDIA drivers & app updates** | Review WHQL and Hotfix releases, translate release notes via **DeepL (Free/Pro)** or **Google Translate**, downgrade to previous drivers, and install new DLSS Manager releases via the verified **1-click In-App Self-Updater**. |

## A closer look

| DLL catalog | Recovery |
| :---: | :---: |
| [![DLL catalog showing versions and local availability](docs/screenshots/dll-catalog-en.png)](docs/screenshots/dll-catalog-en.png) | [![Recovery view listing original DLL backups grouped by game](docs/screenshots/recovery-en.png)](docs/screenshots/recovery-en.png) |
| Browse versions, download packages and import local x64 DLLs. | Inspect original DLL backups and restore them individually or by game. |

## Installation

1. Open [GitHub Releases](https://github.com/MrSchwafel/DLSS-Manager/releases) and download the Windows x64 ZIP when available. You can also [build from source](#build-from-source).
2. Extract the entire ZIP to a writable folder and start **DLSSManager.App.exe**. The ZIP includes the .NET Desktop Runtime.
3. The default data folder is `Documents\DLSS Manager`. Choose another folder under **Settings** or run `DLSSManager.App.exe --portable` to use a `data` folder next to the executable.

The app automatically matches your Windows display language (English, German, French, Spanish, Polish, Italian, Portuguese, Simplified Chinese, Japanese, or Korean). Switch languages anytime under **Settings → General → Language**.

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
.\verify-release.ps1 -Package .\artifacts\DLSS-Manager-CSharp-win-x64-1.0.4.zip
```

See the [repository layout](docs/guides/usage.md#repository-layout) for the app, core and documentation paths.

## Data sources and credits

- FrameGen & MFG Unlocker (SM86) comes from [sdli1995/dlssg_for_sm86](https://github.com/sdli1995/dlssg_for_sm86).
- The DLL catalog uses version information and download URLs from the [DLSS Swapper Manifest Builder](https://github.com/beeradmoore/dlss-swapper-manifest-builder).
- RTX feature and game data comes from [JZ6/DLSSdb](https://github.com/JZ6/DLSSdb).
- Upscaling and frame generation mod support includes [OptiScaler](https://github.com/optiscaler/OptiScaler).

DLSS Manager is an independent community project. Its logo pokes fun at artificial hardware restrictions. Third-party DLLs, mods and data remain subject to their respective licenses and terms.
