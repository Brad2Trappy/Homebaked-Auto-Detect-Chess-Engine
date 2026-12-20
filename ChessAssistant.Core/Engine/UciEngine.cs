using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Engine;

public sealed class UciEngine : IAnalysisEngine
{
    private readonly string _path;
    private Process? _process;
    private readonly BlockingCollection<string> _lines = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Name { get; }

    public UciEngine(string path)
    {
        _path = path;
        Name = $"{Path.GetFileNameWithoutExtension(path)} (external)";
    }

    public static string? FindStockfish(string baseDirectory)
    {
        var dirs = new[] { baseDirectory, @"C:\stockfish" };
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.EnumerateFiles(dir, "stockfish*.exe").FirstOrDefault();
            if (hit != null) return hit;
        }
        return null;
    }

    private void EnsureStarted()
    {
        if (_process is { HasExited: false }) return;

        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _path,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            },
            EnableRaisingEvents = true,
        };
        _process.OutputDataReceived += (_, e) => { if (e.Data != null) _lines.Add(e.Data); };
        _process.Start();
        _process.BeginOutputReadLine();

        Send("uci");
        WaitFor("uciok", 5000);
        Send($"setoption name Threads value {Math.Max(1, Environment.ProcessorCount / 2)}");
        Send("setoption name Hash value 128");
        Send("isready");
        WaitFor("readyok", 5000);
    }

    private void Send(string cmd)
    {
        _process!.StandardInput.WriteLine(cmd);
        _process.StandardInput.Flush();
    }

    private void WaitFor(string prefix, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (_lines.TryTake(out var line, 100) && line.StartsWith(prefix)) return;
        }
        throw new TimeoutException($"Engine did not answer '{prefix}'");
    }

    public async Task<AnalysisResult> AnalyzeAsync(Position position, AnalysisOptions options,
        IProgress<AnalysisResult>? progress, CancellationToken cancellationToken)
    {
        var pos = position.Clone();
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Run(pos, options, progress, cancellationToken), CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private AnalysisResult Run(Position pos, AnalysisOptions options, IProgress<AnalysisResult>? progress,
        CancellationToken ct)
    {
        EnsureStarted();
        while (_lines.TryTake(out _)) { }

        var legal = pos.LegalMoves();
        if (legal.Count == 0) return AnalysisResult.Empty;
        int multiPv = Math.Clamp(options.MultiPv, 1, legal.Count);

        Send($"setoption name MultiPV value {multiPv}");
        Send("isready");
        WaitFor("readyok", 5000);
        Send($"position fen {pos.ToFen()}");
        Send($"go movetime {options.TimeMs}");

        var sw = Stopwatch.StartNew();
        var current = new Dictionary<int, (int depth, int score, int? mate, string[] pv)>();
        AnalysisResult last = AnalysisResult.Empty;
        bool stopSent = false;
        long nodes = 0;

        while (true)
        {
            if (ct.IsCancellationRequested && !stopSent) { Send("stop"); stopSent = true; }
            if (!_lines.TryTake(out var line, 50))
            {
                if (sw.ElapsedMilliseconds > options.TimeMs + 10_000) break;
                continue;
            }

            if (line.StartsWith("bestmove")) break;
            if (!line.StartsWith("info") || !line.Contains(" pv ")) continue;

            int depth = IntAfter(line, "depth") ?? 0;
            int idx = IntAfter(line, "multipv") ?? 1;
            nodes = IntAfter(line, "nodes") ?? nodes;
            int? cp = IntAfter(line, "score cp");
            int? mate = IntAfter(line, "score mate");
            var pvText = line[(line.IndexOf(" pv ", StringComparison.Ordinal) + 4)..]
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);

            int score = mate.HasValue
                ? (mate.Value > 0 ? Searcher.MateScore - (2 * mate.Value - 1) : -Searcher.MateScore + 2 * -mate.Value)
                : cp ?? 0;
            current[idx] = (depth, score, mate, pvText);

            if (idx == multiPv)
            {
                last = Build(pos, current, multiPv, depth, nodes, sw.ElapsedMilliseconds);
                progress?.Report(last);
            }
        }

        if (current.Count > 0)
            last = Build(pos, current, multiPv, current.Values.Max(v => v.depth), nodes, sw.ElapsedMilliseconds);
        return last with { IsFinal = true };
    }

    private static AnalysisResult Build(Position pos,
        Dictionary<int, (int depth, int score, int? mate, string[] pv)> current,
        int multiPv, int depth, long nodes, long ms)
    {
        var lines = new List<AnalysisLine>();
        for (int i = 1; i <= multiPv; i++)
        {
            if (!current.TryGetValue(i, out var info)) continue;
            var moves = new List<Move>();
            var p = pos.Clone();
            foreach (var uci in info.pv.Take(12))
            {
                var m = Notation.ParseUci(p, uci);
                if (m.IsNull) break;
                moves.Add(m);
                p.MakeMove(m);
            }
            if (moves.Count == 0) continue;
            var san = Notation.ToSanLine(pos, moves);
            lines.Add(new AnalysisLine(moves[0], san[0], info.score, info.mate, moves, san));
        }
        return new AnalysisResult(depth, nodes, ms, lines, false);
    }

    private static int? IntAfter(string line, string key)
    {
        var m = Regex.Match(line, $@"\b{Regex.Escape(key)} (-?\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    public void Dispose()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                Send("quit");
                if (!_process.WaitForExit(1000)) _process.Kill();
            }
        }
        catch { }
        _process?.Dispose();
        _gate.Dispose();
    }
}
