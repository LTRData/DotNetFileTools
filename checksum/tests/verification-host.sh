#!/usr/bin/env bash
# Usage: verification-host.sh /absolute/path/checksum.dll [net10.0|net11.0]
set -euo pipefail
binary_dir=$(dirname "$(realpath "$1")")
tfm=${2:-net10.0}
test_dir=$(cd "$(dirname "$0")" && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
export LocalNuGetPath="$fixture/packages"
mkdir -p "$LocalNuGetPath"
cp "$test_dir/VerificationHostProbe.cs.txt" Program.cs
cat > Host.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$(ProbeTargetFramework)</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="checksum" HintPath="$(ChecksumOutputPath)/checksum.dll" />
    <Reference Include="LTRData.Extensions" HintPath="$(ChecksumOutputPath)/LTRData.Extensions.dll" />
    <Reference Include="Blake3" Condition="Exists('$(ChecksumOutputPath)/Blake3.dll')" HintPath="$(ChecksumOutputPath)/Blake3.dll" />
    <Reference Include="System.IO.Hashing" Condition="Exists('$(ChecksumOutputPath)/System.IO.Hashing.dll')" HintPath="$(ChecksumOutputPath)/System.IO.Hashing.dll" />
  </ItemGroup>
</Project>
PROJECT
dotnet build Host.csproj -c Release -p:ProbeTargetFramework="$tfm" \
    -p:ChecksumOutputPath="$binary_dir" -p:NuGetAudit=false > build.log || { cat build.log; exit 1; }
printf abc > file
md5sum -b file > manifest
timeout 15 dotnet "bin/Release/$tfm/Host.dll" > leaked-out 2> leaked-error
test ! -s leaked-out
test ! -s leaked-error
echo 'Hosted verification output passed'
