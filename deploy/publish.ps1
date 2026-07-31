# Publishes both components as single, compressed, self-contained files.
#   .\deploy\publish.ps1
#
# Output:
#   publish\linux-x64\revsocks-relay-server   -> copy this one file to the Ubuntu VPS
#   publish\win-x64\RevSocksRelayAgent.exe    -> copy this one file to the agent machine
#
# Neither target machine needs .NET installed.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

Remove-Item (Join-Path $root 'publish') -Recurse -Force -ErrorAction SilentlyContinue

Write-Host '==> Server (linux-x64, trimmed)' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\RevSocksRelay.Server\RevSocksRelay.Server.csproj') `
    -c Release -r linux-x64 -o (Join-Path $root 'publish\linux-x64') --nologo

Write-Host '==> Agent (win-x64)' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\RevSocksRelay.Agent\RevSocksRelay.Agent.csproj') `
    -c Release -r win-x64 -o (Join-Path $root 'publish\win-x64') --nologo

Write-Host ''
Write-Host '==> Result' -ForegroundColor Green
Get-ChildItem (Join-Path $root 'publish') -Recurse -File |
    Select-Object @{n = 'File'; e = { $_.FullName.Replace("$root\", '') } },
                  @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } |
    Format-Table -AutoSize
