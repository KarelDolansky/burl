# Builds the frontend and publishes self-contained executables for win-x64 and linux-x64 into artifacts/publish/.
# Usage: scripts/build.ps1 [-Rids win-x64,linux-x64]
param(
  [string[]] $Rids = @('win-x64', 'linux-x64')
)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

function Invoke-Checked([scriptblock] $Command) {
  & $Command
  if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $Command" }
}

Invoke-Checked { pnpm install --frozen-lockfile }
Invoke-Checked { pnpm build }

foreach ($rid in $Rids) {
  Write-Host "==> Publishing $rid"
  Invoke-Checked { dotnet publish src/Burl.Host/Burl.Host.csproj -c Release -r $rid --self-contained -o "artifacts/publish/$rid" }
}
