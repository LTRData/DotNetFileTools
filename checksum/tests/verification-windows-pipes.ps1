# Usage: pwsh -File verification-windows-pipes.ps1 dotnet C:\path\checksum.dll
param(
    [Parameter(Mandatory, Position = 0)] [string] $Executable,
    [Parameter(Position = 1)] [string] $AssemblyPath
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) {
    throw 'This test requires Windows.'
}

Add-Type -TypeDefinition (Get-Content -Raw (Join-Path $PSScriptRoot 'WindowsPipeProbe.cs.txt'))
$program = (Get-Command $Executable -CommandType Application).Source
$arguments = if ($AssemblyPath) { '"' + (Resolve-Path -LiteralPath $AssemblyPath).Path + '"' } else { '' }
$fixture = Join-Path ([System.IO.Path]::GetTempPath()) "checksum-winpipe-$([Guid]::NewGuid())"
$null = [System.IO.Directory]::CreateDirectory($fixture)
try {
    [WindowsPipeProbe]::Run($program, $arguments, $fixture)
}
finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
