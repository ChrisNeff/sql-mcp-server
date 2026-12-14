// Smoke test for the PetClinic database, over either transport.
//   dotnet run --project tests/PetClinicSmoke -- stdio <path to SqlMcpServer.dll>
//   dotnet run --project tests/PetClinicSmoke -- http  <url, e.g. http://127.0.0.1:5280/mcp> <api key> [lockout]
// "lockout" adds a check that 5+ bad keys lock the IP out (429). It locks out your own key for a minute,
// and a restart of the --http server clears it, so run it last.
// The server reads its connection string from dotnet user-secrets (see db/setup-petclinic.ps1).
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

IClientTransport transport = args[0] switch
{
    "stdio" => new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "petclinic",
        Command = "dotnet",
        Arguments = [args[1]],
    }),
    "http" => new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(args[1]),
        AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {args[2]}" },
    }),
    _ => throw new ArgumentException("first argument must be 'stdio' or 'http'"),
};

if (args[0] == "http")
{
    var guardFailures = 0;
    using var http = new HttpClient();
    async Task<int> Post(Action<HttpRequestMessage> shape)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, args[1])
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        shape(req);
        return (int)(await http.SendAsync(req)).StatusCode;
    }
    void Guard(string label, int actual, int expected)
    {
        var ok = actual == expected;
        if (!ok) guardFailures++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} http guard, {label}: {actual} (expected {expected})");
    }
    Guard("no key", await Post(_ => { }), 401);
    Guard("wrong key", await Post(r => r.Headers.Authorization = new("Bearer", "wrong-wrong-wrong-wrong-wrong-wrong")), 401);
    Guard("foreign Host header", await Post(r => { r.Headers.Authorization = new("Bearer", args[2]); r.Headers.Host = "evil.example"; }), 403);
    Guard("browser Origin header", await Post(r => { r.Headers.Authorization = new("Bearer", args[2]); r.Headers.Add("Origin", "http://evil.example"); }), 403);
    Guard("valid key", await Post(r => r.Headers.Authorization = new("Bearer", args[2])), 200);
    if (args.Length > 3 && args[3] == "lockout")
    {
        for (var i = 0; i < 5; i++) await Post(r => r.Headers.Authorization = new("Bearer", "wrong-wrong-wrong-wrong-wrong-wrong"));
        Guard("locked out after repeated bad keys (even valid key)", await Post(r => r.Headers.Authorization = new("Bearer", args[2])), 429);
    }
    if (guardFailures > 0) { Console.WriteLine($"\n{guardFailures} FAILED"); return 1; }
}

await using var client = await McpClient.CreateAsync(transport);
var failures = 0;

async Task Expect(string label, string tool, Dictionary<string, object?> arguments, bool isError, string? contains = null)
{
    var result = await client.CallToolAsync(tool, arguments);
    var text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
    var ok = (result.IsError ?? false) == isError && (contains is null || text.Contains(contains, StringComparison.OrdinalIgnoreCase));
    if (!ok) failures++;
    var shown = text.Length > 140 ? text[..140] + "..." : text;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}: isError={result.IsError ?? false} {shown.Replace("\n", " | ")}");
}

Dictionary<string, object?> Sql(string sql) => new() { ["sql"] = sql };

Dictionary<string, object?> Args(params (string, object?)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

var tools = (await client.ListToolsAsync()).Select(t => t.Name).Order().ToList();
var toolsOk = tools.SequenceEqual(["find_owners", "get_owner_profile", "list_vets"]);
if (!toolsOk) failures++;
Console.WriteLine($"{(toolsOk ? "PASS" : "FAIL")} tools: {string.Join(", ", tools)}");

await Expect("find by last name", "find_owners", Args(("lastName", "Franklin")), false, "George");
await Expect("find is case-insensitive", "find_owners", Args(("lastName", "frank")), false, "Franklin");
await Expect("find by city, capped at 25", "find_owners", Args(("city", "Madison"), ("limit", 500)), false, "\"mayHaveMore\":true");
await Expect("limit 0 clamps to 1", "find_owners", Args(("city", "Madison"), ("limit", 0)), false, "\"count\":1");
await Expect("negative limit clamps to 1", "find_owners", Args(("city", "Madison"), ("limit", -5)), false, "\"count\":1");
await Expect("both filters combine", "find_owners", Args(("lastName", "Franklin"), ("city", "Madison")), false, "George");
await Expect("both filters, no match", "find_owners", Args(("lastName", "Franklin"), ("city", "Nowhere")), false, "\"count\":0");
await Expect("whitespace-only filter rejected", "find_owners", Args(("lastName", "   "), ("city", " ")), true, "Provide lastName");
await Expect("no filter rejected", "find_owners", Args(), true, "Provide lastName");
await Expect("sql injection is just a value", "find_owners", Args(("lastName", "x' OR 1=1 --")), false, "\"count\":0");
await Expect("LIKE wildcard is escaped", "find_owners", Args(("lastName", "%")), false, "\"count\":0");
await Expect("owner profile", "get_owner_profile", Args(("ownerId", 1)), false, "recentVisits");
await Expect("owner with pets but no visits", "get_owner_profile", Args(("ownerId", 1)), false, "\"recentVisits\":[]");
await Expect("owner id 0 rejected", "get_owner_profile", Args(("ownerId", 0)), true, "No owner");
await Expect("negative owner id rejected", "get_owner_profile", Args(("ownerId", -5)), true, "No owner");
await Expect("unknown owner", "get_owner_profile", Args(("ownerId", 99999999)), true, "No owner");
await Expect("all vets", "list_vets", Args(), false, "specialties");
await Expect("vets by specialty", "list_vets", Args(("specialty", "radiology")), false, "radiology");
await Expect("unknown specialty", "list_vets", Args(("specialty", "astrology")), true, "No vets");

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
