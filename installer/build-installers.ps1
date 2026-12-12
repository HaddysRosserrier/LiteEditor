# Builds the LiteEditor installers for .NET 9, 10 and 11 into installer\bin\x64\Release.
$ErrorActionPreference = 'Stop'
foreach ($v in 9, 10, 11) {
    dotnet build "$PSScriptRoot\LiteEditor.Installer.wixproj" -c Release -p:DotNet=$v
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Get-ChildItem "$PSScriptRoot\bin\x64\Release\*.msi"
