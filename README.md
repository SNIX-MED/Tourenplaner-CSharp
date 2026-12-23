# Tourenplaner-CSharp

Dieses Repository enthaelt den GAWELA Tourenplaner als .NET-8-WPF-Anwendung.

Das eigentliche Projekt liegt im Unterordner `Tourenplaner.CSharp`.

## Schnellstart

Lokale Vorschau der unveroeffentlichten Version:

```bat
Start-Vorschau.bat
```

Lokalen zuletzt publizierten Release-Build starten:

```bat
Start-Releaseversion.bat
```

Alternativ per Terminal:

```powershell
cd Tourenplaner.CSharp
dotnet build Tourenplaner.CSharp.sln
dotnet run --project src/Tourenplaner.CSharp.App/Tourenplaner.CSharp.App.csproj
```

## Wichtige Dateien

- `Start-Vorschau.bat` startet immer die lokale Entwicklungs-/Vorschauversion.
- `Start-Releaseversion.bat` startet bevorzugt den zuletzt erzeugten Publish-Build.

## Installer und Updates

Ein Windows-Installer wird aus dem Projektordner gebaut:

```powershell
cd Tourenplaner.CSharp
./scripts/publish-windows.ps1 -BuildInstaller
```

Die erzeugten Dateien liegen danach unter:

- `Tourenplaner.CSharp\artifacts\installer\win-x64\GAWELA-Tourenplaner-Setup.exe`
- `Tourenplaner.CSharp\artifacts\installer\win-x64\update-manifest.json`

Der Installer:

- bietet einen grafischen Setup-Assistenten
- erlaubt die Wahl des Installationspfads
- kann Desktop- und Startmenu-Verknuepfungen erstellen
- installiert eine Version mit automatischer Update-Pruefung beim Start

## Weitere Details

- [Entwicklung, Installer und Releases](Tourenplaner.CSharp/README.md)
- [PostgreSQL auf Windows Server einrichten](docs/POSTGRESQL_WINDOWS_SERVER_SETUP.md)
- [PostgreSQL im Mehrbenutzerbetrieb](docs/POSTGRESQL_MULTIUSER_MIGRATION.md)
- [Kartentest](docs/MAP_SMOKE_TEST_PLAN.md) und [Benutzertest für Teillieferungen](docs/TEILLIEFERUNGEN_BENUTZERTEST.md)
