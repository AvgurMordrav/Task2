using GeneticPacking.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GeneticPacking.Storage;

internal sealed class Job
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int Mode { get; set; }
    public bool ParallelPhase { get; set; }
    public int Generation { get; set; }
    public int Target { get; set; }
    public int Population { get; set; }
    public int Seed { get; set; }
    public double Mutation { get; set; }
    public int Interval { get; set; }
}

internal record Quantity(int JobId, int Type, int Count);
internal record Placement(int JobId, int Figure, int X, int Y);
internal record Island(int JobId, int Number, string? Address);
internal record Gene(int JobId, int Number, int Member, int Position, int Figure);

internal sealed class Database(string path) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString());

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Job>().HasIndex(j => j.Name).IsUnique();
        model.Entity<Quantity>().HasKey(q => new { q.JobId, q.Type });
        model.Entity<Placement>().HasKey(p => new { p.JobId, p.Figure });
        model.Entity<Island>().HasKey(i => new { i.JobId, i.Number });
        model.Entity<Gene>().HasKey(g => new { g.JobId, g.Number, g.Member, g.Position });
        model.Entity<Gene>().HasIndex(g => new { g.JobId, g.Number, g.Member, g.Figure }).IsUnique();
        model.Entity<Quantity>().HasOne<Job>().WithMany().HasForeignKey(q => q.JobId);
        model.Entity<Placement>().HasOne<Job>().WithMany().HasForeignKey(p => p.JobId);
        model.Entity<Island>().HasOne<Job>().WithMany().HasForeignKey(i => i.JobId);
        model.Entity<Gene>().HasOne<Island>().WithMany().HasForeignKey(g => new { g.JobId, g.Number });
    }
}

public sealed class TaskStore(string path)
{
    private Database Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var db = new Database(path);
        try { db.Database.EnsureCreated(); return db; }
        catch { db.Dispose(); throw; }
    }

    public string[] Names()
    {
        using var db = Open();
        return db.Set<Job>().OrderBy(j => j.Name).Select(j => j.Name).ToArray();
    }

    public void Save(string name, Checkpoint state)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new ArgumentException("Введите имя от 1 до 100 символов.");
        var input = state.Input;
        if (state.Islands.Length == 0 || state.Islands.Any(i => !(input with { Parents = i.Orders }).ValidGenes()))
            throw new InvalidDataException("Некорректная популяция.");
        using var db = Open();
        using var transaction = db.Database.BeginTransaction();
        if (db.Set<Job>().Any(j => j.Name == name))
            throw new InvalidOperationException("Это имя уже занято. Выберите другое имя.");
        var job = new Job { Name = name, Mode = state.Mode, ParallelPhase = state.ParallelPhase,
            Generation = state.Generation, Target = input.Generations, Population = input.Population,
            Seed = input.Seed, Mutation = input.Mutation, Interval = state.Interval };
        db.Add(job);
        db.SaveChanges();
        db.AddRange(input.Counts.Select((count, type) => new Quantity(job.Id, type, count)));
        db.AddRange(state.Best.Rectangles.Select(r => new Placement(job.Id, r.Id, r.X, r.Y)));
        foreach (var island in state.Islands)
        {
            db.Add(new Island(job.Id, island.Index, island.Address));
            for (int member = 0; member < island.Orders.Length; member++)
                db.AddRange(island.Orders[member].Select((figure, pos) =>
                    new Gene(job.Id, island.Index, member, pos, figure)));
        }
        db.SaveChanges();
        transaction.Commit();
    }

    public Checkpoint Load(string name)
    {
        using var db = Open();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var job = db.Set<Job>().Single(j => j.Name == name);
        var counts = db.Set<Quantity>().Where(q => q.JobId == job.Id).OrderBy(q => q.Type).Select(q => q.Count).ToArray();
        var input = new SolveRequest(counts, job.Population, job.Target, job.Mutation, job.Seed);
        var genes = db.Set<Gene>().Where(g => g.JobId == job.Id).OrderBy(g => g.Member)
            .ThenBy(g => g.Position).AsEnumerable().ToLookup(g => g.Number);
        var islands = db.Set<Island>().Where(i => i.JobId == job.Id).OrderBy(i => i.Number).AsEnumerable()
            .Select(i => new PopulationState(i.Number, i.Address, genes[i.Number].GroupBy(g => g.Member)
                .Select(group => group.Select(g => g.Figure).ToArray()).ToArray())).ToArray();
        if (islands.Length == 0 || islands.Any(i => !(input with { Parents = i.Orders }).ValidGenes()))
            throw new InvalidDataException("Повреждена сохранённая популяция.");
        var shapes = GeneticSolver.Shapes(counts);
        var rectangles = db.Set<Placement>().Where(p => p.JobId == job.Id).AsEnumerable()
            .Select(p => new Rect(p.Figure, shapes[p.Figure].Width, shapes[p.Figure].Height, p.X, p.Y)).ToList();
        return new Checkpoint(input, job.Mode, job.ParallelPhase, job.Generation, islands,
            new Packing(rectangles), job.Interval);
    }
}
