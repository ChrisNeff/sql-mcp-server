namespace SqlMcpServer;

public sealed class SqlMcpOptions
{
    public string ConnectionString { get; set; } = "";
    public string AgentUser { get; set; } = "agent_reader";
    public int CommandTimeoutSeconds { get; set; } = 15;
}
