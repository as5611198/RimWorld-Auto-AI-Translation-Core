# Project Structure

This repository keeps project files, source code, and the packaged RimWorld mod in separate places.

## C# project files

Keep the RimWorld build project files here:

- `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.csproj`
- `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW15.csproj`
- `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW17.csproj`

The projects intentionally sit side by side:

- `RimWorld-Auto-AI-Translation_Core.csproj` builds the RimWorld 1.6 target.
- `RimWorld-Auto-AI-Translation_Core.RW15.csproj` builds the RimWorld 1.5 target.
- `RimWorld-Auto-AI-Translation_Core.RW17.csproj` builds RimWorld 1.7 on .NET 10 using the shared source.

## C# source files

Keep actual C# source files here:

- `src/RimWorld-Auto-AI-Translation_Core/`

All `.csproj` files compile source files from this shared `src` directory. Do not move source files back beside the `.csproj` files.

## Output folders

Build output stays under the project-file folder:

- `RimWorld-Auto-AI-Translation_Core/bin/Debug/`
- `RimWorld-Auto-AI-Translation_Core/bin/Release/`
- `RimWorld-Auto-AI-Translation_Core/bin/Debug-RW15/`
- `RimWorld-Auto-AI-Translation_Core/bin/Release-RW15/`
- `RimWorld-Auto-AI-Translation_Core/bin/Release-RW17/`

Intermediate output stays under:

- `RimWorld-Auto-AI-Translation_Core/obj/`

These generated folders should not be committed.

## Installable RimWorld mod package

Keep the installable mod package here:

- `rimworld-mods/AI_TranslationCore/`

Version-specific assemblies belong here:

- `rimworld-mods/AI_TranslationCore/1.5/Assemblies/`
- `rimworld-mods/AI_TranslationCore/1.6/Assemblies/`
- `rimworld-mods/AI_TranslationCore/1.7/Assemblies/`

`LoadFolders.xml` controls RimWorld version routing for the packaged mod.

## Local RimWorld files for building and packaging

The repository root can contain a local `app_294100/` directory with RimWorld game files. Git ignores the entire directory. The installable mod package is staged under `rimworld-mods/AI_TranslationCore/`.

| Local path under `app_294100/` | Contents |
| --- | --- |
| `depot_294102/RimWorldMac.app/` | macOS game files, `1.6.4871 rev595` |
| `depot_294103/` | Linux game files, `1.6.4871 rev598` |
| `depot_294104/` | Windows game files, `1.6.4871 rev590` |
| `rimworld 1.5 data/` | RimWorld 1.5 Windows managed assemblies in `RimWorldWin64_Data/Managed/` |

- **1.5** uses `app_294100/rimworld 1.5 data/` by default. Override `RimWorld15Dir` if the 1.5 files are stored elsewhere.
- **1.6** uses `app_294100/depot_294104/` when passed as `RimWorldDir`, as shown below.
- **1.7** uses the RW17 project. Its local `RimWorld17Dir` default is the Steam installation at `E:\Program Files\steam\steamapps\common\RimWorld`. Set `Harmony17Path` to the matching Harmony DLL if it is stored outside the project's default location.

## Design context

Start from `docs/designs/README.md`, which is the authoritative design-document index
and records document status and supersession relationships. Then read `DESIGN_NOTES.md`
before removing or simplifying translation-pipeline features. Several systems, such as
UI interception, static cached translation refresh, global translation memory, and
memory injection, exist to avoid missing translations in RimWorld mods that do not
follow standard language-file patterns.

## Build commands

Run these commands from the repository root in Visual Studio Developer PowerShell.

RimWorld 1.6 target using the local Windows game files:

```powershell
$rimWorld16Dir = Join-Path (Get-Location).Path 'app_294100\depot_294104'
msbuild 'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.csproj' /t:Build /p:Configuration=Release /p:Platform=AnyCPU "/p:RimWorldDir=$rimWorld16Dir" /v:minimal
```

RimWorld 1.5 target using the local reference assemblies:

```powershell
msbuild 'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.RW15.csproj' /t:Build /p:Configuration=Release /p:Platform=AnyCPU /v:minimal
```

Use `Configuration=Debug` or `Configuration=Release`. `Debug-RW15` and `Release-RW15` are output folder names, not MSBuild configuration names.
