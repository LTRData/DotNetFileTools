#!/usr/bin/env bash
# Usage: provider-fallback.sh /absolute/path/checksum.dll [net10.0|net11.0]
set -euo pipefail
binary_dir=$(dirname "$(realpath "$1")")
tfm=${2:-net10.0}
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cd "$fixture"
export LocalNuGetPath="$fixture/packages"
mkdir -p "$LocalNuGetPath" Dependency Plugin Host data
cat > Directory.Build.props <<'PROJECT'
<Project>
  <PropertyGroup>
    <TargetFramework>$(ProbeTargetFramework)</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
PROJECT
printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk" />' > Dependency/Dependency.csproj
printf '%s\n' 'public class MissingBase { }' > Dependency/Dependency.cs
cat > Plugin/Plugin.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup><ProjectReference Include="../Dependency/Dependency.csproj" /></ItemGroup>
</Project>
PROJECT
cat > Plugin/Plugin.cs <<'CS'
using System.Security.Cryptography;

public class UnavailableType : MissingBase { }

public sealed class ProbeDigestManaged : HashAlgorithm
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public ProbeDigestManaged() => HashSizeValue = 256;

    public override void Initialize() => _ = hash.GetHashAndReset();

    protected override void HashCore(byte[] input, int offset, int count) =>
        hash.AppendData(input, offset, count);

    protected override byte[] HashFinal() => hash.GetHashAndReset();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hash.Dispose();
        }

        base.Dispose(disposing);
    }
}
CS
cat > Host/Host.csproj <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <Reference Include="checksum" HintPath="$(ChecksumOutputPath)/checksum.dll" />
    <Reference Include="LTRData.Extensions" HintPath="$(ChecksumOutputPath)/LTRData.Extensions.dll" />
    <Reference Include="Blake3" HintPath="$(ChecksumOutputPath)/Blake3.dll" />
    <Reference Include="System.IO.Hashing" HintPath="$(ChecksumOutputPath)/System.IO.Hashing.dll" />
  </ItemGroup>
</Project>
PROJECT
cat > Host/Program.cs <<'CS'
using System.IO;
using System.Reflection;

var plugin = Assembly.LoadFrom(Path.GetFullPath("Plugin.dll"));
try
{
    _ = plugin.GetTypes();
    throw new System.InvalidOperationException("The fixture must have an unavailable type.");
}
catch (ReflectionTypeLoadException)
{
    checksum.Program.Main(args);
}
CS
dotnet build Plugin/Plugin.csproj -c Release -p:ProbeTargetFramework="$tfm" > plugin.log || { cat plugin.log; exit 1; }
dotnet build Host/Host.csproj -c Release -p:ProbeTargetFramework="$tfm" \
    -p:ChecksumOutputPath="$binary_dir" > build.log || { cat build.log; exit 1; }

# Copy only the plugin. Its dependency remains outside the host's probe path.
cp "Plugin/bin/Release/$tfm/Plugin.dll" data/
cd data
host="../Host/bin/Release/$tfm/Host.dll"
printf abc > file
printf '6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85 *file\n' > blake
printf '352441c2 *file\n' > crc
sha256sum -b file > custom
timeout 15 dotnet "$host" -a:BLAKE3 --verify:blake --quiet
timeout 15 dotnet "$host" -a:CRC32-ISO-HDLC --verify:crc --quiet
timeout 15 dotnet "$host" -a:ProbeDigest --verify:custom --quiet
timeout 15 dotnet "$host" -l > providers
for name in BLAKE3 CRC32-ISO-HDLC ProbeDigest; do
    rg -Fxq "$name" providers
done
echo 'Provider discovery with a partially loadable assembly passed'
