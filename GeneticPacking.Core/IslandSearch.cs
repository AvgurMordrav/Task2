using System.Net.Http.Json;
using System.Text.Json;

namespace GeneticPacking.Core;

public static class IslandSearch
{
    private sealed record Island(string Address, int Index, int[][]? Parents = null, int[]? Migrant = null);

    // Reports are serialized on the caller's synchronization context when one exists.
    public static async Task<(int Completed, string[] Errors)> Run(HttpClient client, SolveRequest input,
        string[] addresses, Action<string, ProgressDto> report, CancellationToken token, TimeSpan? idle = null,
        Checkpoint? resume = null, Action<PopulationState[], ProgressDto[]>? synchronized = null)
    {
        var timeout = idle ?? TimeSpan.FromMinutes(2);
        var live = resume?.Islands.Select(i => new Island(i.Address!, i.Index, i.Orders)).ToArray()
            ?? addresses.Select((a, i) => new Island(a, i)).ToArray();
        var errors = new List<string>();
        int interval = resume?.Interval ?? Math.Min(5, Math.Max(1, input.Generations / 2));
        for (int offset = resume?.Generation ?? 0; live.Length > 0 && offset < input.Generations;)
        {
            int remaining = input.Generations - offset;
            if (live.Length > 1 && offset > 0 && offset % interval == 0)
                for (int i = 0; i < live.Length; i++)
                    live[i] = live[i] with { Migrant = live[(i + live.Length - 1) % live.Length].Parents![0] };
            int length = live.Length > 1 ? Math.Min(interval - offset % interval, remaining) : remaining;

            // Emit only complete generations. A slow server may trail the other islands.
            var pending = new Dictionary<int, Dictionary<int, ProgressDto>>();
            int next = offset + 1;
            void Flush()
            {
                while (live.Length > 0 && pending.TryGetValue(next, out var group) &&
                    live.All(i => group.ContainsKey(i.Index)))
                {
                    var states = live.Select(i => new PopulationState(i.Index, i.Address, group[i.Index].Parents!)).ToArray();
                    synchronized!(states, live.Select(i => group[i.Index]).ToArray());
                    pending.Remove(next++);
                }
            }
            async Task<(Island? Next, string? Error)> RunBlock(Island island)
            {
                var request = input with
                {
                    Seed = (int)(((long)input.Seed + island.Index) % (1L + int.MaxValue)),
                    Offset = offset, Generations = length, ExportPopulation = synchronized != null || length < remaining,
                    Parents = island.Parents, Migrant = island.Migrant
                };
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    deadline.CancelAfter(timeout);
                    using var message = new HttpRequestMessage(HttpMethod.Post, island.Address.TrimEnd('/') + "/solve")
                        { Content = JsonContent.Create(request) };
                    using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                    response.EnsureSuccessStatusCode();
                    using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
                    int[][]? parents = null;
                    for (int i = 1; i <= length; i++)
                    {
                        deadline.CancelAfter(timeout);
                        var line = await reader.ReadLineAsync(deadline.Token)
                            ?? throw new InvalidDataException("Сервис завершил поток раньше срока.");
                        var frame = JsonSerializer.Deserialize<ProgressDto>(line);
                        if (frame?.Generation != offset + i || frame.Rectangles?.Length != input.Counts.Sum() ||
                            frame.Rectangles.Any(r => r is null) ||
                            (i == 1 && island.Migrant != null && frame.Accepted?.SequenceEqual(island.Migrant) != true))
                            throw new InvalidDataException("Некорректный ответ сервиса.");
                        parents = frame.Parents;
                        if (synchronized != null)
                        {
                            if (parents == null || !(request with { Parents = parents }).ValidGenes())
                                throw new InvalidDataException("Сервис не вернул популяцию поколения.");
                            lock (pending)
                            {
                                if (!pending.TryGetValue(frame.Generation, out var group))
                                    pending[frame.Generation] = group = new();
                                group[island.Index] = frame;
                                Flush();
                            }
                        }
                        report(island.Address, frame with { Parents = null });
                    }
                    if (request.ExportPopulation && (parents is null ||
                        !(request with { Parents = parents }).ValidGenes()))
                        throw new InvalidDataException("Сервис не вернул корректную популяцию.");
                    return (island with { Parents = parents, Migrant = null }, null);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return (null, $"{island.Address} — превышено время ожидания ответа.");
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidDataException or UriFormatException)
                {
                    return (null, $"{island.Address} — {ex.Message}");
                }
            }

            var results = await Task.WhenAll(live.Select(RunBlock));
            errors.AddRange(results.Where(r => r.Error != null).Select(r => r.Error!));
            live = results.Select(r => r.Next).OfType<Island>().ToArray();
            if (synchronized != null) Flush();
            offset += length;
        }
        return (live.Length, errors.ToArray());
    }
}
