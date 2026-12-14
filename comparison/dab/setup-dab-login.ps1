<#
 Creates a read-only SQL login (dab_reader) for Data API builder in the PetClinic database in the Podman
 container, then writes MSSQL_CONNECTION_STRING to comparison/dab/.env (gitignored; DAB reads .env from
 the working directory). SELECT only on dbo, no impersonation, no writes.
 Usage:  pwsh comparison/dab/setup-dab-login.ps1 [-Container sql2025] [-Server 127.0.0.1,1433]
#>
param(
    [string]$Container = 'sql2025',
    [string]$Server = '127.0.0.1,1433'
)
$ErrorActionPreference = 'Stop'

$sa = Read-Host 'sa password' -AsSecureString
$saPlain = [System.Net.NetworkCredential]::new('', $sa).Password

$chars = (48..57) + (65..90) + (97..122) | ForEach-Object { [char]$_ }
$pw = (-join (1..28 | ForEach-Object { $chars | Get-Random })) + 'aZ9!'

$sql = @"
IF SUSER_ID(N'dab_reader') IS NULL
    CREATE LOGIN dab_reader WITH PASSWORD = N'$pw', CHECK_POLICY = OFF;
ELSE
    ALTER LOGIN dab_reader WITH PASSWORD = N'$pw';
GO
USE PetClinic;
IF DATABASE_PRINCIPAL_ID(N'dab_reader') IS NULL CREATE USER dab_reader FOR LOGIN dab_reader WITH DEFAULT_SCHEMA = dbo;
GRANT SELECT ON SCHEMA::dbo TO dab_reader;
GO
"@
$tmp = Join-Path $env:TEMP 'dab-login.sql'
Set-Content -Path $tmp -Value $sql -Encoding ascii
$env:MSYS_NO_PATHCONV = '1'
try {
    podman cp $tmp "${Container}:/tmp/dab-login.sql" | Out-Null
    podman exec $Container /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $saPlain -C -b -i /tmp/dab-login.sql
    if ($LASTEXITCODE -ne 0) { throw 'login setup failed' }
}
finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
    podman exec $Container rm -f /tmp/dab-login.sql | Out-Null
}

podman exec $Container /opt/mssql-tools18/bin/sqlcmd -S localhost -U dab_reader -P $pw -C -d PetClinic -b -Q "SELECT COUNT(*) FROM dbo.Owners" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'dab_reader login check failed after setup' }

"MSSQL_CONNECTION_STRING=Server=$Server;Database=PetClinic;User Id=dab_reader;Password=$pw;TrustServerCertificate=True" |
    Set-Content -Path (Join-Path $PSScriptRoot '.env') -Encoding ascii
Write-Host 'Done. Wrote comparison/dab/.env (gitignored).'
