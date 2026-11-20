# Free TCP calibration checks

Run on Windows with a licensed HALCON x64 runtime:

```powershell
$env:PATH = "$env:HALCONROOT/bin/$env:HALCONARCH;$env:PATH"
dotnet run --project tests/FreeTcpCalibrationChecks/FreeTcpCalibrationChecks.csproj -p:UseAppHost=false
```

The checks use synthetic images, a fake camera, and a local temporary TCP listener;
they do not move hardware or save a user calibration. They cover protocol handling,
affine fitting, capture validation, production coordinates, and calibration display.

R2 checks treat the reply as a relative motion toward the standard mechanical
position: `delta = standard - converted_current + compensation`, followed by the
per-axis output inversion switches. With compensation and inversion disabled,
the converted current position plus the returned motion must reach the standard;
the checks cover both positive and negative corrections on each axis.

R1 is also a correction toward the template reference angle:
`rotation = -normalized_current_deviation * coefficient + offset`, followed by
the angle output inversion switch. With default settings, current deviation plus
the returned rotation reaches the template angle. Checks cover positive, negative,
and zero deviations, wrapping across ±180 degrees, an explicit negative coefficient,
and applying inversion after the coefficient and offset.

Trajectory checks verify that point eight retains the preceding seven points and
all chronological connections, failures do not append points, point nine remains
after completion, and starting again clears the old trajectory. A buffered HALCON
window verifies actual marker and line pixels and writes
`calibration-trajectory-eight.png` beside the test executable for visual review.

Use `-- --render-ui` to additionally render the calibration dialog layout.
