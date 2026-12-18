namespace GeneticPacking.Core;

// Arrays are immutable once a generation has been evaluated.
public record PopulationState(int Index, string? Address, int[][] Orders);
public record Checkpoint(SolveRequest Input, int Mode, bool ParallelPhase, int Generation,
    PopulationState[] Islands, Packing Best, int Interval = 5);
