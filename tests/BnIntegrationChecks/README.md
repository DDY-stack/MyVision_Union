# BN integration checks

Run sequentially with other builds of MyVision (the project reference shares its bin/obj):

```powershell
dotnet run --project tests/BnIntegrationChecks/BnIntegrationChecks.csproj
dotnet run --project tests/BnIntegrationChecks/BnIntegrationChecks.csproj -- --render-ui
```

Checks persisted BN configuration, compatibility defaults, mode exclusivity, and the actual workflow region-output selection/validation through reflection. Transport checks use a local simulated PLC; no PLC or camera hardware is contacted.

The optional UI checks instantiate the actual WPF views and view models, verify BN bindings and visibility, and save `bn-process-ui.png`, `bn-personalization-ui.png` and `bn-personalization-output-ui.png` and `free-tcp-personalization-ui.png` beside the executable. Review the PNGs for visual layout.
