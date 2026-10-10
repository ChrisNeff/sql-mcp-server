namespace SqlMcpServer;

public sealed class SqlMcpOptions
{
    public string ConnectionString { get; set; } = "";
    public string AgentUser { get; set; } = "agent_reader";
    public int MaxRows { get; set; } = 200;
    public int CommandTimeoutSeconds { get; set; } = 15;
    public double MaxEstimatedCost { get; set; } = 200;
}
