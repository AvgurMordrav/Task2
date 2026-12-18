namespace GeneticPacking.Core;

public sealed record SolveRequest(int[] Counts, int Population, int Generations, double Mutation, int Seed,
    bool ExportPopulation = false, int[][]? Parents = null, int[]? Migrant = null, int Offset = 0)
{
    public bool ValidGenes()
    {
        int n = Counts.Sum();
        bool Valid(int[]? order) => order is not null && order.Length == n &&
            order.All(id => id >= 0 && id < n) && order.Distinct().Count() == n;
        return Parents is null ? Migrant is null :
            Parents.Length == Population && Parents.All(Valid) && (Migrant is null || Valid(Migrant));
    }
}
public sealed record RectangleDto(int Id, int Width, int Height, int X, int Y);
public sealed record ProgressDto(int Generation, double MeanArea, RectangleDto[] Rectangles, int[][]? Parents = null, int[]? Accepted = null)
{
    public static ProgressDto From(GenerationSnapshot snapshot) => new(snapshot.Generation, snapshot.MeanArea,
        snapshot.BestSoFar.Rectangles.Select(r => new RectangleDto(r.Id, r.Width, r.Height, r.X, r.Y)).ToArray());
    public Packing ToPacking() => new(Rectangles.Select(r => new Rect(r.Id, r.Width, r.Height, r.X, r.Y)).ToList());
}
