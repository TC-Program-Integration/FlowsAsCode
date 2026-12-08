# Checks under Mono

> **Note:** For the in-repo core + CLI check runner (12 checks), see `tools/checks/FlowChecks.csproj` (`dotnet run --project tools/checks/FlowChecks.csproj -c Release`). This folder holds `FlowChecks.cs`, the standalone 274-check UI, service, and workflow suite.

These checks run on Linux with Mono, WinForms on a virtual display (Xvfb) and a fake
`IOrganizationService`. They need the plugin DLL plus the XrmToolBox and SDK assemblies in one folder.

```
mcs -langversion:7.3 -out:FlowChecks.exe -r:System.Windows.Forms -r:System.Drawing \
  -r:System.Runtime.Serialization -r:System.ServiceModel -r:FlowsAsCode.dll -r:Microsoft.Xrm.Sdk.dll \
  -r:Microsoft.CrmSdk.XrmTooling.CoreAssembly.dll -r:Newtonsoft.Json.dll -r:XrmToolBox.Extensibility.dll -r:McTools.Xrm.Connection.dll FlowChecks.cs
DISPLAY=:99 MONO_PATH=. mono FlowChecks.exe [folder for screenshots]
```

The folder needs `XrmToolBox.Extensibility.dll` built from the `TC-Program-Integration/XrmToolBox` fork, plus from the NuGet cache: `McTools.Xrm.Connection` (`mscrmtools.xrm.connection`), `Microsoft.Xrm.Sdk` (`microsoft.crmsdk.coreassemblies`), `Microsoft.CrmSdk.XrmTooling.CoreAssembly` (`microsoft.crmsdk.xrmtooling.coreassembly`), `Newtonsoft.Json`, and for Mono to load `PluginControlBase`: `Microsoft.Toolkit.Uwp.Notifications`, `DockPanelSuite` (`WeifenLuo.*`), `Microsoft.Web.WebView2` and `System.ValueTuple`.

Screenshots are taken with ImageMagick's `import`. On Windows the same file compiles as a
console app referencing the same assemblies.

Windows and Mono differ in two places the checks account for:

- **Shell commands.** `BuildRunner` runs `cmd.exe` on Windows and `/bin/sh` elsewhere, so the failing-build
  check uses `echo broken 1>&2 & exit /b 3` on Windows and `echo broken 1>&2; exit 3` on Mono.
- **Settings.** The checks set `Settings.FileOverride` to a temp file first thing, so no check reads or writes
  the user's XrmToolBox settings (`%APPDATA%\MscrmTools\XrmToolBox\Settings\FlowsAsCode.xml`). Defaults such as
  "failed first" off are therefore the same on every machine.

## Running on Windows

Use an SDK-style .NET Framework 4.8 console project. Set `<AssemblyName>FlowChecks</AssemblyName>` so `InternalsVisibleTo("FlowChecks")` grants access to the guided UI and theme internals, and pass the `TC-Program-Integration/XrmToolBox` fork `XrmToolBox.Extensibility.dll`:

1. Build the plugin: `dotnet build src\FlowsAsCode\FlowsAsCode.csproj -c Release -p:DeployToXrmToolBox=false`.
2. Create a console project outside the repo (for example `fc-run.csproj`) with `TargetFramework` `net48`,
   `OutputType` `Exe`, `AssemblyName` `FlowChecks`, `LangVersion` `7.3`, `EnableDefaultCompileItems` `false`, and:
   - `PackageReference` `MscrmTools.Xrm.Connection` `1.2025.9.64`, `Microsoft.CrmSdk.CoreAssemblies` `9.0.2.59`,
     `Microsoft.CrmSdk.XrmTooling.CoreAssembly` `9.1.1.65`, `Newtonsoft.Json` `13.0.3`, and
     `Microsoft.NETFramework.ReferenceAssemblies` `1.0.3` (`PrivateAssets` `all`);
   - `Reference` `XrmToolBox.Extensibility` pointing to `XrmToolBox.Extensibility.dll` from the `TC-Program-Integration/XrmToolBox` fork (plus `XrmToolBox.exe` / WinRT dependencies if needed at runtime);
   - `ProjectReference` to `src\FlowsAsCode\FlowsAsCode.csproj` with `Properties="DeployToXrmToolBox=false"`;
   - `Compile` of `tools\mono-checks\FlowChecks.cs` (full path);
   - `Reference` `System.Windows.Forms`, `System.Drawing`, `System.Runtime.Serialization` and `System.ServiceModel`.
3. `dotnet build fc-run.csproj -c Release`, then run `bin\Release\net48\FlowChecks.exe` from its folder.

The run ends with `ALL PASSED` and no `FAIL` lines (274 PASS across 266 check call sites). The checks set `Settings.FileOverride`, so they
do not touch the user's XrmToolBox settings.
