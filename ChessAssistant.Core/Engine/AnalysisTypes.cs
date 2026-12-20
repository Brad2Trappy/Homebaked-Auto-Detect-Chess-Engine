using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Engine;

public sealed record AnalysisLine(
    Move Move,
    string San,
    int ScoreCp,
    int? MateIn,
    IReadOnlyList<Move> Pv,
    IReadOnlyList<string> PvSan);

public sealed record AnalysisResult(
    int Depth,
    long Nodes,
    long ElapsedMs,
    IReadOnlyList<AnalysisLine> Lines,
    bool IsFinal)
{
    public static AnalysisResult Empty { get; } = new(0, 0, 0, Array.Empty<AnalysisLine>(), true);
}

public sealed record AnalysisOptions(int MultiPv = 3, int TimeMs = 2000, int MaxDepth = 64);

public interface IAnalysisEngine : IDisposable
{
    string Name { get; }

    Task<AnalysisResult> AnalyzeAsync(Position position, AnalysisOptions options,
        IProgress<AnalysisResult>? progress, CancellationToken cancellationToken);
}
