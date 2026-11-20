# Window pixel regression checks

Run on Windows x64 with the project HALCON version installed and licensed:

```powershell
$env:PATH = "$env:HALCONROOT\bin\$env:HALCONARCH;$env:PATH"
dotnet run --project tests/WindowPixelChecks/WindowPixelChecks.csproj -c Release
```

The executable tests the production `HalconWindowInfo.TryReadPixelColor` and invokes the actual mouse handler. It checks grayscale and RGB values, the legacy first-channel behavior of two/four-channel images, integer values above 255, fractional and invalid coordinates, stale display dimensions, empty/multiple/disposed images, reduced domains with a hole, source ownership, and contained HALCON exceptions. A real-valued pixel that cannot be converted to the integer display format must return false with zero outputs.

The `access_channel` HALCON #4051 failure is reproduced deterministically by clearing the native database entry of the old displayed image while retaining its managed key. The test resets this already-cleared key before disposing the wrapper. It then verifies that an independent current-image snapshot survives native deletion and replacement.

The concurrent test executes 2,000 production `ShowImage` replacements and 2,000 actual mouse events, alternating image dimensions and distinct RGB palettes while three background readers access pixels. A readers-ready handshake and bounded checkpoints on alternating palettes require reader progress before the replacement loop ends, and both palettes must be observed while replacement is active. It requires at least 1,000 concurrent read pairs and verifies that bounds and all RGB channels belong to a complete frame. Cancellation and a bounded reader join prevent a deadlock regression from hanging the suite; a join timeout prints a failure and exits with code 1 rather than disposing native resources still in use. The HALCON control is never shown: a native `buffer` window is attached to an unshown control via reflection so `ClearAll`, `DispObj`, and the production replacement lock execute without opening desktop windows. Reflection remains confined to the regression executable.

The executable prints `PASS 53 window pixel checks.` on success. The concurrent read count varies with scheduling. Hardware acquisition, TCP triggering, and a displayed WPF window remain field-verification steps.
