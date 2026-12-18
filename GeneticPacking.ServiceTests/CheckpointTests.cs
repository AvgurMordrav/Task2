using GeneticPacking.Core;
using GeneticPacking.Storage;

public class CheckpointTests(Servers servers) : IClassFixture<Servers>, IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    private static readonly SolveRequest Input = new([3,4,0,1,2,3,4], 10, 12, 0.25, 3);

    public void Dispose() => File.Delete(_path);

    private Checkpoint RoundTrip(Checkpoint original)
    {
        var store = new TaskStore(_path);
        Assert.Empty(store.Names());
        store.Save("Задача А", original);
        Assert.Throws<InvalidOperationException>(() => store.Save(" Задача А ", original));
        store.Save("Задача Б", original);
        Assert.Equal(new[] { "Задача А", "Задача Б" }, new TaskStore(_path).Names());
        var saved = new TaskStore(_path).Load("Задача А");
        Assert.Equal(original.Input.Counts, saved.Input.Counts);
        Assert.Equal(original.Input with { Counts = saved.Input.Counts }, saved.Input);
        Assert.Equal(original.Mode, saved.Mode);
        Assert.Equal(original.ParallelPhase, saved.ParallelPhase);
        Assert.Equal(original.Islands.Select(i => i.Address), saved.Islands.Select(i => i.Address));
        AssertSame(original, saved);
        return saved;
    }

    private static void AssertSame(Checkpoint expected, Checkpoint actual)
    {
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.Best.Rectangles.OrderBy(r => r.Id).Select(r => (r.Id,r.X,r.Y,r.Width,r.Height)),
                     actual.Best.Rectangles.OrderBy(r => r.Id).Select(r => (r.Id,r.X,r.Y,r.Width,r.Height)));
        Assert.Equal(expected.Islands.Length, actual.Islands.Length);
        for (int i = 0; i < expected.Islands.Length; i++)
        {
            Assert.Equal(expected.Islands[i].Index, actual.Islands[i].Index);
            Assert.Equal(expected.Islands[i].Orders.Length, actual.Islands[i].Orders.Length);
            for (int j = 0; j < expected.Islands[i].Orders.Length; j++)
                Assert.Equal(expected.Islands[i].Orders[j], actual.Islands[i].Orders[j]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalResumePreservesEveryChromosome(bool parallel)
    {
        List<Checkpoint> Run(Checkpoint? point)
        {
            var frames = new List<Checkpoint>();
            var p = point?.Input ?? Input;
            int offset = point?.Generation ?? 0;
            var solver = new GeneticSolver(p.Counts, p.Population, p.Generations - offset, p.Mutation, parallel, p.Seed, false);
            int[][] orders = [];
            solver.RunDetailed(default, f => frames.Add(new Checkpoint(p, parallel ? 1 : 0, parallel,
                f.Generation, [new PopulationState(0, null, orders)], f.BestSoFar)),
                parents: point?.Islands[0].Orders, export: o => orders = o, offset: offset, previousBest: point?.Best);
            return frames;
        }
        var original = Run(null);
        var resumed = Run(RoundTrip(original[3]));
        Assert.Equal(8, resumed.Count);
        for (int i = 0; i < resumed.Count; i++) AssertSame(original[i+4], resumed[i]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    public async Task ResumedIslandsKeepMigrationSchedule(int generation)
    {
        async Task<List<Checkpoint>> Run(Checkpoint? start)
        {
            var frames = new List<Checkpoint>();
            var best = start?.Best;
            var result = await IslandSearch.Run(servers.Client, start?.Input ?? Input, servers.Addresses,
                (_,_) => { }, default, resume: start, synchronized: (islands, batch) =>
                {
                    var current = batch.Select(f => f.ToPacking()).MinBy(p => p.Area)!;
                    if (best == null || current.Area < best.Area) best = current;
                    frames.Add(new Checkpoint(Input, 3, true, batch[0].Generation, islands, best));
                });
            Assert.Empty(result.Errors);
            Assert.Equal(2, result.Completed);
            return frames;
        }
        var original = await Run(null);
        var resumed = await Run(RoundTrip(original[generation-1]));
        Assert.Equal(Input.Generations - generation, resumed.Count);
        for (int i = 0; i < resumed.Count; i++) AssertSame(original[i+generation], resumed[i]);
    }
}
