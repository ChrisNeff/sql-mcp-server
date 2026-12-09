-- Least-privilege setup for the SQL MCP server against the PetClinic database.
-- Run as sa via db/setup-petclinic.ps1, which fills in the mcp_server password placeholder.
-- Idempotent: safe to re-run (re-running also resets the mcp_server password).
:on error exit

IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'mcp_server')
    CREATE LOGIN mcp_server WITH PASSWORD = N'$(McpPassword)', CHECK_POLICY = OFF;
ELSE
    ALTER LOGIN mcp_server WITH PASSWORD = N'$(McpPassword)';
GO

USE [PetClinic];
GO

IF DATABASE_PRINCIPAL_ID(N'agent_readers') IS NULL CREATE ROLE agent_readers AUTHORIZATION dbo;
IF DATABASE_PRINCIPAL_ID(N'agent_reader')  IS NULL CREATE USER agent_reader WITHOUT LOGIN WITH DEFAULT_SCHEMA = dbo;
IF DATABASE_PRINCIPAL_ID(N'mcp_server')    IS NULL CREATE USER mcp_server FOR LOGIN mcp_server WITH DEFAULT_SCHEMA = dbo;
GO

ALTER ROLE agent_readers ADD MEMBER agent_reader;
GRANT SELECT   ON SCHEMA::dbo TO agent_readers;
DENY  SELECT   ON dbo.__EFMigrationsHistory TO agent_readers;   -- internal EF bookkeeping
GRANT SHOWPLAN TO agent_readers;                                 -- cost check

-- mcp_server can connect and switch to agent_reader, nothing else.
GRANT IMPERSONATE ON USER::agent_reader TO mcp_server;
GO
