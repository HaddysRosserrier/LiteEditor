# Builds the LiteEditor installers for .NET 9, 10 and 11 into installer\bin\x64\Release.
# Each one needs a .NET SDK of at least that version; the .NET 11 SDK builds all three.
$ErrorActionPreference = 'Stop'

# The SDK that dotnet actually uses here (a global.json can choose an older one).
$sdk = (dotnet --version 2>$null | Select-Object -First 1)
$newest = if ($sdk -match '^(\d+)\.') { [int]$Matches[1] } else { 0 }
if (-not $newest -or $newest -lt 9) {
    Write-Error "No .NET SDK 9 or newer found (found: $(if ($sdk) { $sdk } else { 'none' })). Install the .NET 11 SDK from https://dotnet.microsoft.com/download/dotnet/11.0 and run this again."
    exit 1
}

foreach ($v in 9, 10, 11) {
    if ($v -gt $newest) {
        Write-Warning "Skipping the .NET $v installer: it needs the .NET $v SDK or newer, and the SDK in use is $sdk."
        continue
    }
    dotnet build "$PSScriptRoot\LiteEditor.Installer.wixproj" -c Release -p:DotNet=$v
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Get-ChildItem "$PSScriptRoot\bin\x64\Release\*.msi"
