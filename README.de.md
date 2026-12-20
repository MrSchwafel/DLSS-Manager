<p align="center">
  <img src="resources/branding/logo.png" alt="Logo von DLSS Manager" width="116">
</p>

<h1 align="center">DLSS Manager</h1>

<p align="center"><strong>Verwalte Upscaling, Frame Generation und NVIDIA-Treiber in einer Windows-App.</strong></p>

<p align="center">
  Windows x64 · C# / WPF · 10 UI-Sprachen (DE, EN, FR, ES, PL, IT, PT, ZH, JA, KO)<br>
  <a href="README.md">English</a> · <strong>Deutsch</strong>
</p>

<p align="center">
  <strong><a href="https://github.com/MrSchwafel/DLSS-Manager/releases">Releases ansehen</a></strong> ·
  <a href="#installation">Installation</a> ·
  <a href="#erste-schritte">Erste Schritte</a> ·
  <a href="docs/guides/usage.de.md">Anleitung</a>
</p>

<p align="center">
  <a href="docs/screenshots/library.png"><img src="docs/screenshots/library.png" alt="Spielebibliothek mit ausgewähltem Cyberpunk 2077 und den Versionen für DLSS, Frame Generation und Ray Reconstruction" width="1080"></a>
  <br>
  <sub>Spielebibliothek und Ansicht für ein einzelnes Spiel in DLSS Manager. Die Screenshots zeigen Beispieldaten.</sub>
</p>

## Was du damit machen kannst

| Funktion | Beschreibung |
| --- | --- |
| **Einfach- & Experten-Modus** | Wechsle direkt in der Titelleiste zwischen dem **Einfach-Modus** (Ein-Klick-**Auto-Optimieren** inkl. DLSS-4-Transformer-Preset, automatische Mod-Schalter, Fehlerkarten nur bei Bedarf) und dem **Experten-Modus** (DLL-Tabellen, INI-Editor, DLSS-4-DRS-Overrides, Chronik, teilbare Profile & Diagnose). |
| **Spiele finden & organisieren** | Erkennt automatisch **Steam, Epic Games, Ubisoft Connect, GOG, Xbox / Game Pass, EA App, Battle.net und Rockstar Games Launcher**. Löst abgekürzte Ordner offline auf, erkennt UE4/5-Shipping-EXEs und bietet **★ Favoriten** sowie **persistente Bibliotheksfilter** mit Inline-Zählern. |
| **Upscaling-DLLs & Patch-Wächter** | Prüfe und tausche DLSS SR, FG, RR, XeSS und FSR inkl. Batch-Plan und automatischer Katalog-Speicherverwaltung. Der **Patch-Wächter** erkennt überschriebene DLLs nach Spiel-Updates und bietet **1-Klick-„Nach Patch neu anwenden“** (einzeln oder **Alle neu anwenden**) inkl. aktualisiertem `.bak`-Original. |
| **DLSS 4 DRS-Overrides & Hardware-Berater** | Steuere NVIDIA-DRS-**DLSS SR Preset (Transformer J/K/Neueste)**, **SR-Skalierung/DLAA**, **Ray-Reconstruction-Preset** und **Multi-Frame-Generation (2x/3x/4x)** pro Spiel – mit **Empfohlen anwenden**, **Alle zurücksetzen** und GPU-/Treiber-bewussten Empfehlungen. |
| **Mods, Chronik & Spiel-Profile** | Installiere FrameGen & MFG Unlocker (SM86) oder OptiScaler mit sicherer Proxy-Priorisierung und INI-Vererbung. Verfolge alle Änderungen in der **Änderungs-Chronik (Timeline)** pro Spiel und exportiere/importiere pfadfreie **`.dlssprofile.json`-Profile**. |
| **Dateien retten & Caches leeren** | Sieh die gesamte Backup-Größe im Blick, stelle Originale einzeln oder pro Spiel wieder her, bereinige `.bak`-Dateien geschützt, rolle Transaktionen zurück und leere **NVIDIA-, DirectX-, AMD- & Intel-Shader-Caches** mit einem Klick. |
| **NVIDIA-Treiber & App-Updates** | Prüfe WHQL- und Hotfix-Releases, übersetze Release Notes per **DeepL (Free/Pro)** oder **Google Translate**, nutze Treiber-Downgrades und installiere neue DLSS-Manager-Versionen über den geprüften **1-Klick-In-App-Updater**. |

## Ein Blick in die App

| DLL-Katalog | Wiederherstellung |
| :---: | :---: |
| [![DLL-Katalog mit Versionen und lokaler Verfügbarkeit](docs/screenshots/dll-catalog.png)](docs/screenshots/dll-catalog.png) | [![Wiederherstellungsansicht mit nach Spielen gruppierten Original-DLL-Sicherungen](docs/screenshots/recovery.png)](docs/screenshots/recovery.png) |
| Versionen durchsuchen, Pakete laden und lokale x64-DLLs importieren. | Original-DLL-Sicherungen prüfen und einzeln oder pro Spiel wiederherstellen. |

## Installation

1. Öffne [GitHub Releases](https://github.com/MrSchwafel/DLSS-Manager/releases) und lade das Windows-x64-ZIP herunter, sobald es verfügbar ist. Du kannst die App auch [aus dem Quellcode bauen](#aus-dem-quellcode-bauen).
2. Entpacke das komplette ZIP in einen beschreibbaren Ordner und starte **DLSSManager.App.exe**. Die .NET Desktop Runtime ist im ZIP enthalten.
3. Standardmäßig nutzt die App `Dokumente\DLSS Manager`. Wähle unter **Einstellungen** einen anderen Ordner oder starte mit `DLSSManager.App.exe --portable`, um den Ordner `data` neben der EXE zu verwenden.

Die App erkennt automatisch deine Windows-Anzeigesprache (Deutsch, Englisch, Französisch, Spanisch, Polnisch, Italienisch, Portugiesisch, Chinesisch vereinfacht, Japanisch oder Koreanisch). Unter **Einstellungen → Allgemein → Sprache** kannst du jederzeit wechseln.

> [!WARNING]
> **DLL-Tausch und Proxy-Mods nur für Einzelspieler-Spiele verwenden.** Sie können Anti-Cheat-Systeme auslösen. Die Erkennung kann Spiele übersehen.

## Erste Schritte

1. Öffne **Scan**, um installierte Spiele zu finden, oder füge in der **Spielebibliothek** einen Eintrag hinzu.
2. Für den schnellsten Weg wechsle in der Titelleiste auf **Einfach** und klicke auf **Auto-Optimieren** (oder aktiviere **Frame Gen Unlocker** / **OptiScaler** mit einem Klick).
3. Für volle Kontrolle im **Experten**-Modus wähle ein Spiel, klicke auf **DLLs scannen** (und bestätige bei Bedarf die Spiel-EXE) und suche im **DLL-Katalog** eine Ersatzversion oder öffne mit **Alle aktualisieren** einen Batch-Plan zur Prüfung.

Die [Anleitung](docs/guides/usage.de.md) erklärt Paketprüfung, DLL- und Mod-Einstellungen, Wiederherstellung, Treibervorschau und Fehlerbehebung.

## Übersetzung beitragen

Verwende die aktuelle deutsche oder englische Sprachdatei als Vorlage für eine neue App-Sprache. [Anleitung für Übersetzungen](docs/localization/README.de.md)

## Aus dem Quellcode bauen

Öffne auf Windows x64 PowerShell 7 im Stammordner des Repositorys. Installiere ein mit [global.json](global.json) kompatibles .NET SDK.

```powershell
.\build.ps1
.\src\DLSSManager.App\bin\Release\net10.0-windows\DLSSManager.App.exe
```

Verwende beim Packen eine Version, für die in `artifacts` noch kein ZIP liegt.

```powershell
.\publish.ps1
.\verify-release.ps1 -Package .\artifacts\DLSS-Manager-CSharp-win-x64-1.0.4.zip
```

Der [Repository-Aufbau](docs/guides/usage.de.md#repository-aufbau) zeigt, wo Oberfläche, Kernlogik und Dokumentation liegen.

## Datenquellen und Credits

- Der FrameGen & MFG Unlocker (SM86) stammt von [sdli1995/dlssg_for_sm86](https://github.com/sdli1995/dlssg_for_sm86).
- Der DLL-Katalog bezieht Versionsinformationen und Download-URLs vom [DLSS Swapper Manifest Builder](https://github.com/beeradmoore/dlss-swapper-manifest-builder).
- RTX-Funktionsangaben und Spieldaten liefert [JZ6/DLSSdb](https://github.com/JZ6/DLSSdb).
- Die unterstützten Mods für Upscaling und Frame Generation umfassen [OptiScaler](https://github.com/optiscaler/OptiScaler).

DLSS Manager ist ein unabhängiges Community-Projekt. Das Logo nimmt künstliche Hardware-Grenzen aufs Korn. Für DLLs, Mods und Daten Dritter gelten deren jeweilige Lizenzen und Nutzungsbedingungen.
