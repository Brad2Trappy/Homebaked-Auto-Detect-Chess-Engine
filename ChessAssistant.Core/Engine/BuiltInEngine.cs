using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Engine;

public sealed class BuiltInEngine : IAnalysisEngine
{
    private readonly Searcher _searcher = new(ttSizeMb: 64);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Name => "Built-in engine";

    public async Task<AnalysisResult> AnalyzeAsync(Position position, AnalysisOptions options,
        IProgress<AnalysisResult>? progress, CancellationToken cancellationToken)
    {
        var pos = position.Clone();
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => _searcher.Search(pos, options,
                r => progress?.Report(r), cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
