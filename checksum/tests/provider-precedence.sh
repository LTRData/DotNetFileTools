#!/usr/bin/env bash
# Usage: provider-precedence.sh /absolute/path/checksum.dll [net10.0|net11.0]
set -euo pipefail
binary_dir=$(dirname "$(realpath "$1")")
tfm=${2:-net10.0}
test_dir=$(cd "$(dirname "$0")" && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
export LocalNuGetPath="$fixture/packages"
mkdir -p "$LocalNuGetPath"
cp "$test_dir/Blake3PrecedenceProbe.cs.txt" Program.cs
cat > ProviderProbe.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$(ProbeTargetFramework)</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="checksum" HintPath="$(ChecksumOutputPath)/checksum.dll" />
    <Reference Include="LTRData.Extensions" HintPath="$(ChecksumOutputPath)/LTRData.Extensions.dll" />
    <Reference Include="Blake3" HintPath="$(ChecksumOutputPath)/Blake3.dll" />
    <Reference Include="System.IO.Hashing" HintPath="$(ChecksumOutputPath)/System.IO.Hashing.dll" />
  </ItemGroup>
</Project>
PROJECT
dotnet build ProviderProbe.csproj -c Release -p:ProbeTargetFramework="$tfm" \
    -p:ChecksumOutputPath="$binary_dir" -p:NuGetAudit=false > build.log || { cat build.log; exit 1; }
printf abc > file
sha256sum -b file > manifest
timeout 30 dotnet "bin/Release/$tfm/ProviderProbe.dll" reflection manifest
timeout 30 dotnet "bin/Release/$tfm/ProviderProbe.dll" alias manifest
echo 'Provider precedence passed'
