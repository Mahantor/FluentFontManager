# Fluent Font Manager

**English** | [فارسی](README.fa.md)

A native Windows font manager built with **WinUI 3 / Windows App SDK**. It scans your font folders, renders every font file with the real typeface and lets you preview, search, deduplicate and clean up your collection — without installing anything first.

![Fluent Font Manager](docs/screenshots/main-dark.png)

## Features

- **Live font previews** — each row renders the sample sentence in the actual font file, styled live (bold / italic / underline / strikethrough, size, text and background colour).
- **Correct Persian / Arabic shaping** — previews are drawn through GDI/Uniscribe in a dedicated helper library (`FontViewer.Preview`), so connected scripts are shaped and positioned properly instead of being drawn letter by letter.
- **Folder tabs** — open one tab per font folder, add or remove folders, rescan with one click and see the live font counter.
- **Search & presets** — filter fonts by name; choose a built-in sample text preset (pangram, Persian sample, …) or type your own.
- **Duplicate finder** — groups files that declare the same family and style so a folder that collected copies over the years can be thinned out, and tells you which copy to keep.
- **Safe cleanup** — delete unused fonts with an optional "Ask before delete" confirmation, an undo stack, and per-row actions (open location, copy, install, delete).
- **Fluent design, dark / light / system theme** — Mica-style window, custom title bar, and a light/dark/system theme switch that is applied per window.
- **Settings you can move** — everything (folders, sample text, window size, theme) is stored in `%APPDATA%\Fluent\Fluent Font Manager\settings.json`; legacy locations are migrated automatically on first run.

## Tech stack

| Part | Technology |
| --- | --- |
| UI | WinUI 3 (Windows App SDK 2.4, unpackaged + self-contained) |
| Runtime | .NET 10 (`net10.0-windows10.0.19041.0`), C# |
| Text rendering | WinForms `TextRenderer` (GDI/Uniscribe shaping) in `FontViewer.Preview` |
| Target | Windows 10 2004 (19041) and newer, Windows 11 |

## Repository layout

```text
FontViewer/           WinUI 3 application (window, pages, services)
FontViewer.Preview/   Small WinForms library that renders the GDI text previews
NuGet.Config          nuget.org feed for CI / clean machines
docs/screenshots/     Preview images used in this README
```

## Build

Requirements: .NET 10 SDK (Windows) only — no Visual Studio required for a command-line build.

```powershell
# restore + publish a self-contained unpackaged build
dotnet publish FontViewer/FontViewer.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true -o out
```

The result is `out\FluentFontManager.exe` together with the self-contained .NET runtime and Windows App SDK binaries; copy the whole folder and run it.

## Releases & CI

Every push and pull request runs **Actions → Build & Release**, which publishes the app and uploads `FluentFontManager-win-x64.zip` as a workflow artifact. Pushing a `v*` tag additionally creates a GitHub Release with the same ZIP attached:

```bash
git tag v1.0.0
git push origin v1.0.0
```

## License

No license file is included in this repository yet.
