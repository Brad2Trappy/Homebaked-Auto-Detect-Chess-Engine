using System.Diagnostics;
using ChessAssistant.Core.Chess;
using ChessAssistant.Core.Engine;

namespace ChessAssistant.Tests;

public static partial class Program
{
    private static void EngineTests()
    {
        Console.WriteLine("Engine:");
        using var engine = new BuiltInEngine();

        var puzzles = new (string fen, string expectUci, string name, int? mate)[]
        {
            ("6k1/5ppp/8/8/8/8/8/R5K1 w - - 0 1", "a1a8", "back-rank mate in 1", 1),
            ("r1bqkbnr/pppp1ppp/2n5/4p3/2B1P3/5Q2/PPPP1PPP/RNB1K1NR w KQkq - 0 1", "f3f7", "scholar's mate", 1),
            ("2r3k1/5ppp/8/8/8/8/3R1PPP/3R2K1 w - - 0 1", "d2d8", "mate in 2 (doubled rooks)", 2),
            ("r3k3/8/8/1N6/8/8/8/4K3 w - - 0 1", "b5c7", "knight fork wins the rook", null),
            ("rnb1kbnr/pppp1ppp/8/4p3/5PPq/8/PPPPP2P/RNBQKBNR b KQkq - 0 3", "h4e1", "nonsense guard", null),
            ("r1b1kb1r/pppp1ppp/5q2/4n3/3KP3/2N3PN/PPP4P/R1BQ1B1R b kq - 0 1", "f8c5", "mate in 3 (Bc5+)", null),
        };

        foreach (var (fen, expect, name, mate) in puzzles)
        {
            var pos = Position.FromFen(fen);
            if (name == "nonsense guard")
            {
                var r0 = engine.AnalyzeAsync(pos, new AnalysisOptions(3, 300), null, CancellationToken.None).Result;
                Check(r0.Lines.Count > 0, $"odd position handled ({r0.Lines.Count} lines)");
                continue;
            }
            var r = engine.AnalyzeAsync(pos, new AnalysisOptions(3, 3000), null, CancellationToken.None).Result;
            var top = r.Lines[0];
            bool ok = top.Move.ToUci() == expect && (mate == null || top.MateIn == mate);
            Check(ok, $"{name}: {top.San} {(top.MateIn.HasValue ? "M" + top.MateIn : top.ScoreCp.ToString())} depth {r.Depth}  pv: {string.Join(' ', top.PvSan)}");
        }

        foreach (var fen in new[] { Position.StartFen, "r1bq1rk1/pp2bppp/2n1pn2/2pp4/3P4/2PBPN2/PP1N1PPP/R1BQ1RK1 w - - 0 8" })
        {
            var sw = Stopwatch.StartNew();
            var r = engine.AnalyzeAsync(Position.FromFen(fen), new AnalysisOptions(3, 2000), null, CancellationToken.None).Result;
            Console.WriteLine($"    2s search: depth {r.Depth}, {r.Nodes:N0} nodes ({r.Nodes * 1000 / Math.Max(1, r.ElapsedMs):N0} n/s), took {sw.ElapsedMilliseconds} ms");
            foreach (var l in r.Lines) Console.WriteLine($"      {l.San,-7} {l.ScoreCp,5}  {string.Join(' ', l.PvSan.Take(6))}");
            Check(r.Lines.Count == 3 && r.Depth >= 7 && sw.ElapsedMilliseconds < 2600, "3 lines, depth ≥ 7, within time");
        }

        var cts = new CancellationTokenSource(150);
        var csw = Stopwatch.StartNew();
        var cr = engine.AnalyzeAsync(Position.Start(), new AnalysisOptions(3, 20000), null, cts.Token).Result;
        Check(csw.ElapsedMilliseconds < 600 && cr.Lines.Count > 0, $"cancellation stops search ({csw.ElapsedMilliseconds} ms)");

        var mated = engine.AnalyzeAsync(Position.FromFen("R5k1/5ppp/8/8/8/8/8/6K1 b - - 0 1"), new AnalysisOptions(), null, CancellationToken.None).Result;
        Check(mated.Lines.Count == 0, "checkmated position → no moves");
    }
}
