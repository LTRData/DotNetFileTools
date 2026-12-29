# Usage: pwsh -File verification-closed-output.ps1 dotnet /absolute/path/checksum.dll
param(
    [Parameter(Mandatory, Position = 0)] [string] $Executable,
    [Parameter(ValueFromRemainingArguments)] [string[]] $ToolArguments
)

$ErrorActionPreference = 'Stop'
$fixture = Join-Path ([System.IO.Path]::GetTempPath()) "checksum-pipe-$([Guid]::NewGuid())"
[System.IO.Directory]::CreateDirectory($fixture) | Out-Null
$process = [System.Diagnostics.Process]::new()
$started = $false
try {
    [System.IO.File]::WriteAllBytes((Join-Path $fixture 'file'), [byte[]](97, 98, 99))
    $info = $process.StartInfo
    $info.FileName = $Executable
    $info.WorkingDirectory = $fixture
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in $ToolArguments) {
        $info.ArgumentList.Add($argument)
    }
    $info.ArgumentList.Add('-j:4')
    $info.ArgumentList.Add('--verify:-')
    $started = $process.Start()
    if (!$started) {
        throw 'Could not start checksum.'
    }

    # Close the output reader before admitting any manifest records.
    $process.StandardOutput.Dispose()
    $process.StandardInput.WriteLine('900150983cd24fb0d6963f7d28e17f72 *file')
    $process.StandardInput.Close()
    if (!$process.WaitForExit(10000)) {
        throw 'Verification did not report the closed output pipe.'
    }
    if ($process.ExitCode -ne 2) {
        throw "Expected exit 2, got $($process.ExitCode). $($process.StandardError.ReadToEnd())"
    }
    Write-Output 'Closed verification output test passed'
}
finally {
    if ($started -and !$process.HasExited) {
        $process.Kill()
        $process.WaitForExit()
    }
    $process.Dispose()
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
