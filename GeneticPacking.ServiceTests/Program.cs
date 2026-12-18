using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeneticPacking.Core;
using Microsoft.AspNetCore.Builder;

public sealed class Servers : IAsyncLifetime
{
    public WebApplication[] Apps { get; } = Enumerable.Range(0, 2).Select(_ =>
        PackingServer.Create(["--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default", "Warning"])).ToArray();
    public string[] Addresses => Apps.Select(a => a.Urls.Single()).ToArray();
    public HttpClient Client { get; } = new(new SocketsHttpHandler { MaxResponseDrainSize = 0 })
        { Timeout = TimeSpan.FromSeconds(15) };

    public async Task InitializeAsync()
    {
        foreach (var app in Apps) await app.StartAsync();
        Client.BaseAddress = new Uri(Addresses[0]);
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        foreach (var app in Apps) { await app.StopAsync(); await app.DisposeAsync(); }
    }
}

public class ServiceTests(Servers servers) : IClassFixture<Servers>
{
    private HttpClient Client => servers.Client;
    private static readonly SolveRequest Input = new([8, 0, 0, 5, 0, 0, 3], 12, 4, 0.25, 123);

    [Fact]
    public async Task StreamContainsValidPackings()
    {
        using var response = await Client.PostAsJsonAsync("/solve", Input);
        response.EnsureSuccessStatusCode();
        var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        long previous = long.MaxValue;
        for (int i = 0; i < lines.Length; i++)
        {
            var frame = JsonSerializer.Deserialize<ProgressDto>(lines[i])!;
            var packing = frame.ToPacking();
            Assert.Equal(i + 1, frame.Generation);
            Assert.True(packing.Area <= previous);
            Assert.Equal(Enumerable.Range(0, 16), packing.Rectangles.Select(r => r.Id).Order());
            foreach (var a in packing.Rectangles)
            {
                Assert.True(a.X >= 0 && a.Y >= 0);
                Assert.DoesNotContain(packing.Rectangles, b => a.Id != b.Id && a.Intersects(b));
            }
            previous = packing.Area;
        }
    }

    [Fact]
    public async Task RejectsInvalidInputAndGenes()
    {
        foreach (var request in new[] { Input with { Counts = new int[7] },
            Input with { Parents = Enumerable.Repeat(new int[16], 12).ToArray() },
            Input with { Migrant = [1] } })
        {
            using var response = await Client.PostAsJsonAsync("/solve", request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    private async Task<int> Active() =>
        (await Client.GetFromJsonAsync<JsonElement>("/health")).GetProperty("active").GetInt32();

    [Fact]
    public async Task DisconnectStopsRunningWorker()
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, "/solve")
            { Content = JsonContent.Create(Input with { Counts = [50,2,2,40,2,3,20], Generations = 2000 }) };
        using (var response = await Client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            Assert.Equal(1, await Active());
        }
        for (int i = 0; i < 100 && await Active() != 0; i++) await Task.Delay(50);
        Assert.Equal(0, await Active());
    }

    [Fact]
    public async Task BothIslandsReceiveTheOtherElite()
    {
        var addresses = servers.Addresses;
        var elites = new List<int[]>();
        for (int i = 0; i < 2; i++)
        {
            using var response = await Client.PostAsJsonAsync(addresses[i] + "/solve",
                Input with { Seed = Input.Seed + i, Generations = 2, ExportPopulation = true });
            elites.Add(JsonSerializer.Deserialize<ProgressDto>((await response.Content.ReadAsStringAsync()).Trim().Split('\n')[^1])!.Parents![0]);
        }
        Assert.False(elites[0].SequenceEqual(elites[1]));
        var frames = new System.Collections.Concurrent.ConcurrentBag<(string Address, ProgressDto Frame)>();
        var result = await IslandSearch.Run(Client, Input, addresses, (a, f) => frames.Add((a, f)), default);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Completed);
        Assert.Equal(8, frames.Count);
        for (int i = 0; i < 2; i++)
            Assert.Equal(elites[1-i], frames.Single(x => x.Address == addresses[i] && x.Frame.Generation == 3).Frame.Accepted);
    }

    [Fact]
    public async Task MigrantParticipatesInNextPopulation()
    {
        int[] local = [0,1,2,3], migrant = [3,2,1,0];
        var request = new SolveRequest([1,1,1,1,0,0,0], 2, 1, 0, 1, true, [local, local], migrant);
        using var response = await Client.PostAsJsonAsync("/solve", request);
        var frame = JsonSerializer.Deserialize<ProgressDto>(await response.Content.ReadAsStringAsync())!;
        Assert.Contains(frame.Parents!, order => order[0] == 3 && !order.SequenceEqual(migrant));
    }

    [Fact]
    public async Task StalledStreamDoesNotBlockHealthyIsland()
    {
        await using var stalled = WebApplication.Create();
        stalled.MapPost("/solve", async (Microsoft.AspNetCore.Http.HttpContext ctx) =>
        {
            await ctx.Response.StartAsync();
            await Task.Delay(Timeout.Infinite, ctx.RequestAborted);
        });
        stalled.Urls.Add("http://127.0.0.1:0"); await stalled.StartAsync();
        var result = await IslandSearch.Run(Client, Input, [servers.Addresses[0], stalled.Urls.Single()],
            (_, _) => { }, default, TimeSpan.FromSeconds(1));
        Assert.Equal(1, result.Completed);
        Assert.Contains("время ожидания", Assert.Single(result.Errors));
        await stalled.StopAsync();
    }
}
