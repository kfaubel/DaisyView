# Development Guide

> **Note for AI Assistants:** Read this file at the start of each session to understand DaisyView conventions, build/test commands, and safety procedures.

## Project Overview

DaisyView is a Windows desktop image, GIF, FITS (astrophotography), and video viewer built with **C# / .NET 8 WPF** (plus selected Windows Forms dialogs) using an **MVVM + service-oriented** architecture.

- **Solution:** `DaisyView.sln`
- **App Project:** `DaisyView/DaisyView.csproj` (`net8.0-windows`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `NU1701` suppressed for `CSharpFITS`)
- **Test Project:** `DaisyView.Tests/DaisyView.Tests.csproj` (xUnit + Moq)
- **Key Dependencies:** `CSharpFITS`, `Serilog` (File + Console sinks), `Microsoft.Extensions.DependencyInjection`, `XamlAnimatedGif`, `System.Text.Json`, `System.Net.Http.Json`

### Key Directories

```text
DaisyView/
├── Constants/     # AppConstants (thumbnail presets, timing, paths, colors)
├── Converters/    # XAML value converters
├── Helpers/       # MediaTypeHelper (centralized extension checks)
├── Models/        # AppSettings, GitHubRelease, ImageFile, TreeNode
├── Services/      # Filesystem, caching, thumbnails, FITS, settings, logging, updates, DI
├── ViewModels/    # MainWindowViewModel, NavigationHistory, SlideshowSession, RelayCommand, etc.
└── Views/         # MainWindow, SlideshowWindow, HelpWindow, ProgressDialog, MarkedImagesActionDialog

DaisyView.Tests/   # Unit tests
```

## Build, Run, and Test

### Prerequisites
- Windows 10/11 (64-bit)
- .NET 8.0 SDK (and .NET 8 Desktop Runtime)
- Optional for packaging locally: Inno Setup 6 (`installer.iss`)

### Common Commands

```powershell
# Restore and build (Debug)
dotnet build DaisyView.sln

# Build Release
dotnet build DaisyView.sln --configuration Release

# Run unit tests
dotnet test DaisyView.sln

# Run the app
dotnet run --project DaisyView/DaisyView.csproj

# Publish win-x64 release output (matches CI)
dotnet publish DaisyView -c Release -r win-x64 --no-self-contained --output ./publish
```

> Run `dotnet test DaisyView.sln` and `dotnet build DaisyView.sln` before and after structural changes. Because `TreatWarningsAsErrors` is enabled in `DaisyView.csproj`, compiler and nullability warnings fail the build.

## Local Backup Strategy

Before high-risk operations (large refactors of `MainWindowViewModel.cs`, `MainWindow.xaml.cs`, or `FileSystemService.cs`, bulk deletions, git resets/reverts, or multi-file rewrites), create a local backup outside of git tracking:

```powershell
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$backupDir = "backups\DaisyView_backup_$timestamp"
Copy-Item -Path "DaisyView" -Destination $backupDir -Recurse -Exclude "bin","obj"
Write-Host "Backup created: $backupDir"
```

- Do **not** commit local backups to git (`backups/` is not currently listed in `.gitignore`; avoid staging it or add it to `.gitignore` if you keep local backups in the repo root).
- Remove old backups manually once they are no longer needed.

## Development Practices

### Coding Standards
- Follow standard C# conventions: `PascalCase` for types, methods, and properties; `camelCase` for locals and parameters; `_camelCase` for private fields.
- Keep `Nullable` annotations accurate—avoid silencing warnings without justification.
- Centralize magic strings/numbers in `DaisyView/Constants/AppConstants.cs` and media extension checks in `DaisyView/Helpers/MediaTypeHelper.cs`.
- Register application services via `DaisyView/Services/ServiceCollectionExtensions.cs`.
- Implement `IDisposable` properly for services managing watchers, timers, streams, or sinks.
- Put UI-thread updates through the WPF `Dispatcher` and avoid blocking startup or navigation with slow I/O.
- Keep comments focused on non-obvious behavior (threading, STA requirements, generation guards, COM shell shortcuts).

### Code Documentation
- Use C# XML doc comments (`/// <summary>`) on public classes, methods, and non-trivial properties/helpers.
- Document side effects (settings persistence, cache invalidation, filesystem mutation, dispatcher requirements) where relevant.

### Project Documentation
- `README.md` — User-facing overview, installation, shortcuts, and release usage.
- `SPECIFICATION.md` — Detailed contract of observable behavior (the primary technical reference).
- `PROJECT_CONTEXT.md` — Brief architectural summary for quick orientation.
- `QUICK_REFERENCE.md` — Developer cheat sheet (keep in sync when services or constants change).
- `DEVELOPMENT.md` — This guide (conventions, build/test workflow, safety checklist).

### Runtime Data & Diagnostics

Default application data root: `%LOCALAPPDATA%\DaisyView\`

| Path | Purpose |
|---|---|
| `settings.json` | Persistent settings (`AppSettings`) |
| `logs\daisyview-YYYY-MM-DD.log` | Daily rolling Serilog logs |
| `ThumbnailCache\` | Cached JPEG thumbnails |
| `FolderIndexCache\` | Cached folder media index snapshots |

Set `LoggingLevel` to `"Trace"` in `settings.json` when diagnosing navigation, caching, or media playback issues. Cache read/write failures should remain nonfatal and never block the UI.

## Release Process

Releases are automated via `.github/workflows/release.yml` when a tag matching `v*` is pushed.

```powershell
# Bump version, commit, tag, and push (triggers GitHub Actions release)
.\release.ps1 patch   # or minor / major

# Preview changes without modifying anything
.\release.ps1 patch -DryRun
```

The script updates `<Version>` in `DaisyView/DaisyView.csproj`, commits, tags `vX.Y.Z`, and pushes to `origin`. GitHub Actions builds a non-self-contained `win-x64` publish folder, creates `DaisyView-win-x64-vX.Y.Z.zip` (excluding `.pdb` files), builds `DaisyView-Setup-vX.Y.Z.exe` via Inno Setup (`installer.iss`), and attaches both to the GitHub Release.

## Testing Changes

- Add or update xUnit tests in `DaisyView.Tests/` for new services, helpers, converters, or ViewModel logic.
- Run `dotnet test DaisyView.sln` before committing.
- Verify UI-facing changes manually (folder tree, Ctrl+click merged view, Favorites, thumbnail sizes/aspect ratios, fullscreen & floating slideshow, GIF/FITS/video playback).
- Do not modify user settings in `%LOCALAPPDATA%\DaisyView\` from unit tests—pass an isolated temp directory to `SettingsService` or cache classes.

## Git Workflow

- Keep commits focused on a single feature or fix with clear messages explaining what changed and why.
- Run `git status` and review `git diff` before committing so stray files or local backups are not included.
- Do not force-push or rewrite shared history on `main`.

## Safety Checklist

Before running risky commands or making large edits, verify:
- [ ] Recent changes are committed or backed up
- [ ] No unintended uncommitted work will be overwritten
- [ ] You understand what the command will modify
- [ ] `dotnet build DaisyView.sln` and `dotnet test DaisyView.sln` pass after changes

## AI Assistant Interaction Preferences

### Communication Style
- Avoid exclamatory phrases like "Perfect!" or "Excellent!"
- Use direct, matter-of-fact language
- Reflect on requests and push back if an approach looks risky or headed in the wrong direction
- Explain your reasoning when you disagree with an approach

### Decision Making
- Question assumptions that seem risky or suboptimal
- Provide alternatives with pros/cons rather than just one recommendation
- Challenge requests if an approach seems to solve the wrong problem or miss the actual goal
