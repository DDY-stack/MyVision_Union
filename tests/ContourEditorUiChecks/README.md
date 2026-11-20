Run from the repository root in PowerShell with HALCON installed and licensed:

```powershell
$env:PATH = "$env:HALCONROOT/bin/$env:HALCONARCH;$env:PATH"
dotnet run --project tests/ContourEditorUiChecks/ContourEditorUiChecks.csproj
```

The harness creates an isolated WPF application and synthetic image. It opens the
template editor without starting the main application, cameras, lights, or project
services. It verifies native HALCON window initialization, the two-button contour
editor, removal of extra controls and help text, WPF bindings, conversion preserving
the original region boundary, mouse erasing and release endpoints, erasing every
path without falling back to region modeling, regenerating the original boundary,
reopening an existing edited template, and cleanup.
No user template files are read or written.

Preview images are generated under the test executable's `preview` directory:
`contour-editor.png` captures the full editor and `native-contours.png` captures
the HALCON canvas. A 35-second watchdog stops the harness if initialization fails.
