<p align="center">
  <img src="resources/branding/logo.png" alt="Logo von DLSS Manager" width="116">
</p>

<h1 align="center">DLSS Manager</h1>

<p align="center"><strong>Verwalte Upscaling, Frame Generation und NVIDIA-Treiber in einer Windows-App.</strong></p>

<p align="center">
  Windows x64 · C# / WPF · Deutsche und englische Oberfläche<br>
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
| **Einfach- & Experten-Modus** | Wechsle direkt in der Titelleiste zwischen dem **Einfach-Modus** (Ein-Klick-**Auto-Optimieren**, automatische Mod-Schalter, Fehlerkarten nur bei Handlungsbedarf) und dem **Experten-Modus** (vollständige DLL-Tabellen, INI-Editor, Presets und Diagnose). |
| **Spiele finden** | Durchsuche Steam, Epic Games, Ubisoft Connect, GOG und Xbox / Game Pass. Löst abgekürzte oder kryptische Spielordner automatisch offline auf (Launcher-Metadaten, Uninstall-Registry, NVIDIA-DRS-Profile, EXE-PE-Metadaten) und erkennt UE4/5-Shipping-EXEs zuverlässig. |
| **Upscaling-DLLs verwalten** | Prüfe und tausche DLLs für DLSS Super Resolution, Frame Generation, Ray Reconstruction, XeSS und FSR. Lade oder importiere Versionen, prüfe Batch-Änderungen vor dem Anwenden und verwalte lokalen Katalog-Cache sowie Speicherlimit automatisch. |
| **Mods pro Spiel einrichten** | Installiere den FrameGen & MFG Unlocker (SM86) oder OptiScaler, wähle automatisch sichere Proxys oder passe sie manuell an und konfiguriere globale Vorlagen sowie einzelne INI-Profile. |
| **Originaldateien zurückholen** | Stelle Original-DLLs einzeln oder pro Spiel wieder her und rolle unterbrochene Dateivorgänge direkt auf der Spielkarte oder unter **Wiederherstellung** zurück. |
| **NVIDIA-Treiber & App-Updates** | Prüfe WHQL- und Hotfix-Releases, vergleiche Release Notes, wähle ältere Versionen für einen Downgrade und installiere neue DLSS-Manager-Versionen direkt über den integrierten 1-Klick-In-App-Updater. |

## Ein Blick in die App

| DLL-Katalog | Wiederherstellung |
| :---: | :---: |
| [![DLL-Katalog mit Versionen und lokaler Verfügbarkeit](docs/screenshots/dll-catalog.png)](docs/screenshots/dll-catalog.png) | [![Wiederherstellungsansicht mit nach Spielen gruppierten Original-DLL-Sicherungen](docs/screenshots/recovery.png)](docs/screenshots/recovery.png) |
| Versionen durchsuchen, Pakete laden und lokale x64-DLLs importieren. | Original-DLL-Sicherungen prüfen und einzeln oder pro Spiel wiederherstellen. |

## Installation

1. Öffne [GitHub Releases](https://github.com/MrSchwafel/DLSS-Manager/releases) und lade das Windows-x64-ZIP herunter, sobald es verfügbar ist. Du kannst die App auch [aus dem Quellcode bauen](#aus-dem-quellcode-bauen).
2. Entpacke das komplette ZIP in einen beschreibbaren Ordner und starte **DLSSManager.App.exe**. Die .NET Desktop Runtime ist im ZIP enthalten.
3. Standardmäßig nutzt die App `Dokumente\DLSS Manager`. Wähle unter **Einstellungen** einen anderen Ordner oder starte mit `DLSSManager.App.exe --portable`, um den Ordner `data` neben der EXE zu verwenden.

Auf einem deutschsprachigen Windows startet die App auf Deutsch, auf anderen Systemen auf Englisch. Unter **Einstellungen → Allgemein → Sprache** kannst du die Sprache wechseln.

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
.\verify-release.ps1 -Package .\artifacts\DLSS-Manager-CSharp-win-x64-1.0.3.zip
```

Der [Repository-Aufbau](docs/guides/usage.de.md#repository-aufbau) zeigt, wo Oberfläche, Kernlogik und Dokumentation liegen.

## Datenquellen und Credits

- Der FrameGen & MFG Unlocker (SM86) stammt von [sdli1995/dlssg_for_sm86](https://github.com/sdli1995/dlssg_for_sm86).
- Der DLL-Katalog bezieht Versionsinformationen und Download-URLs vom [DLSS Swapper Manifest Builder](https://github.com/beeradmoore/dlss-swapper-manifest-builder).
- RTX-Funktionsangaben und Spieldaten liefert [JZ6/DLSSdb](https://github.com/JZ6/DLSSdb).
- Die unterstützten Mods für Upscaling und Frame Generation umfassen [OptiScaler](https://github.com/optiscaler/OptiScaler).

DLSS Manager ist ein unabhängiges Community-Projekt. Das Logo nimmt künstliche Hardware-Grenzen aufs Korn. Für DLLs, Mods und Daten Dritter gelten deren jeweilige Lizenzen und Nutzungsbedingungen.
