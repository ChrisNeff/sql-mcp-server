<#
 Creates the mcp_server login and read-only agent_reader user in the PetClinic database running in the
 Podman container, then stores the connection string and an HTTP API key in dotnet user-secrets
 (outside the repo, keyed by the project's UserSecretsId).
 Usage:  pwsh db/setup-petclinic.ps1 [-Container sql2025] [-Server 127.0.0.1,1433]
#>
param(
    [string]$Container = 'sql2025',
    [string]$Server = '127.0.0.1,1433'
)
$ErrorActionPreference = 'Stop'

$sa = Read-Host 'sa password' -AsSecureString
$saPlain = [System.Net.NetworkCredential]::new('', $sa).Password

# 32 random chars with upper/lower/digit/symbol so SQL Server's complexity rules are met
$chars = (48..57) + (65..90) + (97..122) | ForEach-Object { [char]$_ }
$mcpPassword = (-join (1..28 | ForEach-Object { $chars | Get-Random })) + 'aZ9!'

# Substitute the password into a temp copy of the script ourselves instead of using sqlcmd -v.
$sql = (Get-Content -Raw "$PSScriptRoot/petclinic-setup.sql").Replace('$(McpPassword)', $mcpPassword)
$tmp = Join-Path $env:TEMP 'petclinic-setup.sql'
Set-Content -Path $tmp -Value $sql -Encoding ascii
$env:MSYS_NO_PATHCONV = '1'
try {
    podman cp $tmp "${Container}:/tmp/petclinic-setup.sql" | Out-Null
    podman exec $Container /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $saPlain -C -b -i /tmp/petclinic-setup.sql
    if ($LASTEXITCODE -ne 0) { throw 'setup script failed' }
}
finally {
    Remove-Item $tmp -ErrorAction SilentlyContinue
    podman exec $Container rm -f /tmp/petclinic-setup.sql | Out-Null
}

# Prove the new login works before saving anything.
podman exec $Container /opt/mssql-tools18/bin/sqlcmd -S localhost -U mcp_server -P $mcpPassword -C -d PetClinic -b -Q "SELECT SUSER_SNAME()" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'mcp_server login check failed after setup' }

$conn = "Server=$Server;Database=PetClinic;User Id=mcp_server;Password=$mcpPassword;TrustServerCertificate=True"
$project = Join-Path $PSScriptRoot '..\src\SqlMcpServer'
dotnet user-secrets set 'SqlMcp:ConnectionString' $conn --project $project | Out-Null
# API key for --http mode
$apiKey = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set 'Http:ApiKey' $apiKey --project $project | Out-Null
Write-Host 'Done. SqlMcp:ConnectionString and Http:ApiKey saved to user-secrets (view: dotnet user-secrets list --project src/SqlMcpServer).'
