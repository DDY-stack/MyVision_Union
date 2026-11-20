# Region parameter regression checks

These checks reproduce HALCON `crop_domain` error #3111 for out-of-bounds work ROIs and for ROIs outside a reduced source domain, then exercise the production preview helper and `OpenRegionConfigCmd` with a recording Prism dialog service.

They verify missing-preview dialogs, cropped-image pixels/domains/dimensions, geometric and painted work ROIs, RGB images, source lifetime, and preservation of detection regions and coordinates after detection has run.

Run from the repository root with the installed HALCON runtime and license:

```powershell
$env:PATH = "$env:HALCONROOT\bin\$env:HALCONARCH;$env:PATH"
dotnet run --project tests/RegionParameterChecks/RegionParameterChecks.csproj
```
