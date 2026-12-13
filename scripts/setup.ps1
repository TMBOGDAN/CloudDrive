$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$envPath = Join-Path $workspace '.env'
if (Test-Path -LiteralPath $envPath) { Write-Output '.env already exists; existing secrets were preserved.'; exit 0 }
function New-Secret { $buffer = New-Object byte[] 32; $generator = [Security.Cryptography.RandomNumberGenerator]::Create(); $generator.GetBytes($buffer); $generator.Dispose(); return ([BitConverter]::ToString($buffer)).Replace('-', '').ToLowerInvariant() }
$values = @()
$values += 'POSTGRES_PASSWORD=' + (New-Secret)
$values += 'MINIO_ROOT_USER=clouddrive-root'
$values += 'MINIO_ROOT_PASSWORD=' + (New-Secret)
$values += 'STORAGE_ACCESS_KEY=clouddrive-app'
$values += 'STORAGE_SECRET_KEY=' + (New-Secret)
$values += 'REDIS_PASSWORD=' + (New-Secret)
Set-Content -LiteralPath $envPath -Value $values -Encoding ASCII
Write-Output 'Created .env with random development credentials. Start with: docker compose up --build -d'
