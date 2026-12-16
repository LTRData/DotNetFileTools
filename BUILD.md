# Building and verifying DotNetFileTools

Use a .NET 11 SDK for the full current solution/restore graph: all executable projects declare .NET 10 and .NET 11 targets (with the Windows suffix for PictureOnMap). netcheck and TestAssembly also declare .NET 8 and .NET 9 targets. Use a matching installed runtime to run the selected executable. Legacy .NET Framework reference assemblies and Windows desktop targeting components are needed for their respective targets. .NET Standard is not a standalone runtime. Use an IDE/MSBuild supporting DotNetFileTools.slnx.

From the repository root:

```sh
dotnet build checksum/checksum.csproj -c Release -f net10.0
dotnet build peinfo/peinfo.csproj -c Release -f net11.0
dotnet build reged/reged.csproj -c Release -f net11.0
```

Shared Directory.Build.props places outputs in Release/<framework>/ or Debug/<framework>/. It enables nullable analysis and VB Option Strict, sets latest language version and disables analyzers during ordinary builds. Do not mistake analyzer-disabled builds for a complete style review. Many package references float; record resolved versions, inspect framework-specific conditions, and use an isolated local package feed for coordinated upstream fixes rather than publishing test packages.

TestProject targets net9.0/net10.0 and references peinfo/reged. Use the .NET 11 SDK for restore of that graph. Focused examples:

```sh
dotnet test TestProject/TestProject.csproj -c Release -f net10.0 --filter FullyQualifiedName~ELFDependencies
dotnet test TestProject/TestProject.csproj -c Release -f net10.0 --filter FullyQualifiedName~TestProject.reged
```

The API-set fixture test needs external files under the path documented in README; do not silently skip missing fixtures or claim a full suite passed. TestAssembly is a tool, not a test suite. For changes to peinfo/reged, build all affected targets and exercise relevant runtime branches, including net11.0. Validate binary and archive parsing against independent fixtures, not the parser's own output; use ELF fixtures for loader search rules and missing symbol versions. Test image writes only on disposable copies and compare bytes/metadata before and after. Use local HTTP fixtures, synthetic metadata and safe temporary files. Windows native device access and PictureOnMap shell integration require actual Windows verification with appropriate privileges. Record compile, link/runtime and fixture coverage separately.
