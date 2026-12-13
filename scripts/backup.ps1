param([string]$Destination = (Join-Path $PSScriptRoot '../.cache/backups'))
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
# Use a container-side archive and docker cp to preserve binary bytes in PowerShell 5.
docker compose exec -T postgres pg_dump -U clouddrive -d clouddrive -Fc -f /tmp/clouddrive-backup.dump
if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL backup failed' }
$containerId = docker compose ps -q postgres
docker cp "${containerId}:/tmp/clouddrive-backup.dump" (Join-Path $Destination "database-$stamp.dump")
if ($LASTEXITCODE -ne 0) { throw 'Copying the PostgreSQL backup failed' }
Write-Output 'Database archive created. Follow docs/OPERATIONS.md for object backups and a common recovery point.'
