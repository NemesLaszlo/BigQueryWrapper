using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BigQueryWrapper.Tests;

/// <summary>
/// A BigQuery REST endpoint on localhost that answers with what the test prepared and records what it was sent. It lets
/// the tests check the requests themselves, which an emulator does not show.
/// </summary>
internal sealed class FakeBigQuery : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Task _loop;
    private readonly Lock _lock = new();
    private readonly List<JsonNode> _jobs = [];
    private readonly List<string> _cancelledJobs = [];

    public FakeBigQuery()
    {
        Endpoint = $"http://127.0.0.1:{GetFreePort()}";
        _listener.Prefixes.Add(Endpoint + "/");
        _listener.Start();
        _loop = Task.Run(ServeAsync);
    }

    public string Endpoint { get; }

    /// <summary>Column definitions as name:type or name:type:mode.</summary>
    public string[] Columns { get; set; } = ["value:INTEGER"];

    /// <summary>The fields of the STRUCT columns.</summary>
    public JsonArray? StructFields { get; set; }

    /// <summary>The result pages; each row is an array of raw REST values.</summary>
    public object?[][][] Pages { get; set; } = [[["1"]]];

    public long? DmlAffectedRows { get; set; }

    /// <summary>While true, jobs stay in the RUNNING state.</summary>
    public bool NeverFinish { get; set; }

    /// <summary>When set, the answer to a job's creation already reports it as finished.</summary>
    public bool FinishAtOnce { get; set; }

    /// <summary>How long the answer to a job's creation takes; the job exists from the start.</summary>
    public TimeSpan InsertDelay { get; set; }

    /// <summary>When set, every request about an existing job, except its cancellation, fails with this status.</summary>
    public HttpStatusCode? PollStatus { get; set; }

    /// <summary>When set, a job is created, but the request for it is answered with 409, as a repeated one is.</summary>
    public bool ConflictOnInsert { get; set; }

    /// <summary>When set, cancelling fails.</summary>
    public bool RefuseCancel { get; set; }

    /// <summary>How long every result page after the first takes.</summary>
    public TimeSpan PageDelay { get; set; }

    /// <summary>When set, jobs whose text contains the key fail with the message.</summary>
    public (string Text, string Message)? Failure { get; set; }

    /// <summary>The query configurations of the jobs, in the order they arrived.</summary>
    public IReadOnlyList<JsonNode> Queries
    {
        get
        {
            lock (_lock)
                return [.. _jobs.Select(j => j["configuration"]!["query"]!)];
        }
    }

    public IReadOnlyList<string> CancelledJobs
    {
        get
        {
            lock (_lock)
                return [.. _cancelledJobs];
        }
    }

    /// <summary>The ids of the jobs, in the order they arrived.</summary>
    public string[] JobIds
    {
        get
        {
            lock (_lock)
                return [.. _jobs.Select(GetId)];
        }
    }

    public string[] Texts => [.. Queries.Select(q => (string)q["query"]!)];

    public BQConnection Connect(int timeout = 30, string? dataset = null, string? datasetProject = null) =>
        new(new BQConnectionInfo("test-project", "EU", null, timeout, datasetProject, dataset, Endpoint));

    public void Dispose()
    {
        _listener.Close();
        _loop.Wait(TimeSpan.FromSeconds(5));
    }

    private static int GetFreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = RespondAsync(context);
        }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        var body = Encoding.UTF8.GetBytes((await AnswerAsync(context.Request)).ToJsonString());
        try
        {
            context.Response.StatusCode = (int)GetStatus(context.Request);
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
        {
            // The client gave up on the request, which is what the cancellation tests do.
        }
    }

    private async Task<JsonNode> AnswerAsync(HttpListenerRequest request)
    {
        var path = request.Url!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (request.HttpMethod == "POST" && path[^1] == "jobs")
        {
            var body = request.Headers["Content-Encoding"] == "gzip"
                ? new GZipStream(request.InputStream, CompressionMode.Decompress)
                : request.InputStream;
            var job = (await JsonNode.ParseAsync(body))!;
            lock (_lock)
            {
                _jobs.Add(job);
            }
            await Task.Delay(InsertDelay);
            return Describe(job, GetId(job), isInsert: true);
        }

        if (path[^1] == "cancel")
        {
            lock (_lock)
                _cancelledJobs.Add(path[^2]);
            return new JsonObject { ["job"] = Describe(FindJob(path[^2]), path[^2], isInsert: false) };
        }

        if (path[^2] == "queries")
        {
            var page = int.Parse(request.QueryString["pageToken"] ?? "0");
            if (page > 0)
                await Task.Delay(PageDelay);
            return CreateResults(path[^1], page);
        }

        return Describe(FindJob(path[^1]), path[^1], isInsert: false);
    }

    private JsonNode FindJob(string id)
    {
        lock (_lock)
            return _jobs.Single(j => GetId(j) == id);
    }

    private static string GetId(JsonNode job) => (string)job["jobReference"]!["jobId"]!;

    private HttpStatusCode GetStatus(HttpListenerRequest request)
    {
        if (request.Url!.AbsolutePath.EndsWith("/cancel", StringComparison.Ordinal))
            return RefuseCancel ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
        if (request.HttpMethod == "POST" && ConflictOnInsert)
            return HttpStatusCode.Conflict;
        return request.HttpMethod == "GET" && PollStatus is { } status ? status : HttpStatusCode.OK;
    }

    private JsonObject Describe(JsonNode job, string id, bool isInsert)
    {
        var query = job["configuration"]!["query"]!;
        var status = new JsonObject { ["state"] = (isInsert && !FinishAtOnce) || NeverFinish ? "RUNNING" : "DONE" };
        if ((!isInsert || FinishAtOnce) && Failure is { } failure && ((string)query["query"]!).Contains(failure.Text, StringComparison.Ordinal))
        {
            JsonObject Error() => new() { ["reason"] = "invalidQuery", ["message"] = failure.Message };
            status["errorResult"] = Error();
            status["errors"] = new JsonArray(Error());
        }

        var statistics = new JsonObject();
        if (!isInsert && (bool?)query["createSession"] == true)
            statistics["sessionInfo"] = new JsonObject { ["sessionId"] = "session-1" };

        return new JsonObject
        {
            ["jobReference"] = CreateReference(id),
            ["configuration"] = job["configuration"]!.DeepClone(),
            ["status"] = status,
            ["statistics"] = statistics
        };
    }

    private JsonObject CreateResults(string id, int page)
    {
        var fields = Columns.Select(c => c.Split(':')).Select(c =>
            (JsonNode)new JsonObject { ["name"] = c[0], ["type"] = c[1], ["mode"] = c.Length > 2 ? c[2] : "NULLABLE", ["fields"] = StructFields?.DeepClone() });
        var rows = (Pages.Length > page ? Pages[page] : []).Select(row => (JsonNode)new JsonObject
        {
            ["f"] = new JsonArray([.. row.Select(v => (JsonNode)new JsonObject { ["v"] = JsonSerializer.SerializeToNode(v) })])
        });

        var results = new JsonObject
        {
            ["jobReference"] = CreateReference(id),
            ["jobComplete"] = true,
            ["totalRows"] = Pages.Sum(p => p.Length).ToString(),
            ["rows"] = new JsonArray([.. rows])
        };
        if (Columns.Length > 0)
            results["schema"] = new JsonObject { ["fields"] = new JsonArray([.. fields]) };
        if (page + 1 < Pages.Length)
            results["pageToken"] = (page + 1).ToString();
        if (DmlAffectedRows is { } affected)
            results["numDmlAffectedRows"] = affected.ToString();
        return results;
    }

    private static JsonObject CreateReference(string id) =>
        new() { ["projectId"] = "test-project", ["jobId"] = id, ["location"] = "EU" };
}
