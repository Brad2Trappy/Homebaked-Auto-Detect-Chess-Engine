using System.Diagnostics;
using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Engine;

public sealed class Searcher
{
    public const int Infinity = 32000;
    public const int MateScore = 31000;
    public const int MaxPly = 128;
    private const int MateThreshold = MateScore - MaxPly;

    private const byte FlagExact = 0, FlagLower = 1, FlagUpper = 2;

    private struct TTEntry
    {
        public ulong Key;
        public int Move;
        public short Score;
        public sbyte Depth;
        public byte Flag;
    }

    private readonly TTEntry[] _tt;
    private readonly ulong _ttMask;

    private readonly Move[][] _moveBuf = new Move[MaxPly + 4][];
    private readonly int[][] _scoreBuf = new int[MaxPly + 4][];
    private readonly Move[,] _killers = new Move[MaxPly + 4, 2];
    private readonly int[,] _history = new int[16, 64];

    private Position _pos = Position.Start();
    private long _nodes;
    private readonly Stopwatch _clock = new();
    private long _timeLimitMs;
    private bool _stop;
    private CancellationToken _ct;

    public Searcher(int ttSizeMb = 32)
    {
        int entries = 1;
        while ((long)entries * 2 * 16 <= (long)ttSizeMb * 1024 * 1024) entries *= 2;
        _tt = new TTEntry[entries];
        _ttMask = (ulong)(entries - 1);
        for (int i = 0; i < _moveBuf.Length; i++)
        {
            _moveBuf[i] = new Move[256];
            _scoreBuf[i] = new int[256];
        }
    }

    public void ClearHash() => Array.Clear(_tt);

    public AnalysisResult Search(Position root, AnalysisOptions options,
        Action<AnalysisResult>? onIteration, CancellationToken ct)
    {
        _pos = root.Clone();
        _nodes = 0;
        _stop = false;
        _ct = ct;
        _timeLimitMs = Math.Max(10, options.TimeMs);
        _clock.Restart();
        Array.Clear(_killers);
        for (int i = 0; i < 16; i++) for (int j = 0; j < 64; j++) _history[i, j] /= 8;

        var rootMoves = _pos.LegalMoves();
        if (rootMoves.Count == 0) return AnalysisResult.Empty;

        int lineCount = Math.Clamp(options.MultiPv, 1, rootMoves.Count);
        AnalysisResult? best = null;
        var previousOrder = new List<Move>();

        for (int depth = 1; depth <= Math.Min(options.MaxDepth, MaxPly - 8); depth++)
        {
            var lines = new List<(Move move, int score)>();
            var excluded = new List<Move>();
            for (int k = 0; k < lineCount; k++)
            {
                var (score, move) = RootSearch(depth, rootMoves, excluded, previousOrder, storeTT: k == 0);
                if (_stop && depth > 1) break;
                if (move.IsNull) break;
                lines.Add((move, score));
                excluded.Add(move);
            }

            if (_stop && depth > 1) break;

            lines.Sort((a, b) => b.score.CompareTo(a.score));
            previousOrder = lines.Select(l => l.move).ToList();
            best = BuildResult(depth, lines, isFinal: false);
            onIteration?.Invoke(best);

            int topScore = lines[0].score;
            if (Math.Abs(topScore) >= MateThreshold && depth >= (MateScore - Math.Abs(topScore)) + 2) break;
            if (rootMoves.Count == 1 && depth >= 6) break;
            if (_clock.ElapsedMilliseconds > _timeLimitMs * 55 / 100) break;
        }

        return best! with { IsFinal = true, Nodes = _nodes, ElapsedMs = _clock.ElapsedMilliseconds };
    }

    private AnalysisResult BuildResult(int depth, List<(Move move, int score)> lines, bool isFinal)
    {
        var result = new List<AnalysisLine>();
        foreach (var (move, score) in lines)
        {
            var pv = ExtractPv(move, depth);
            var pvSan = Notation.ToSanLine(_pos, pv);
            int? mate = null;
            if (score >= MateThreshold) mate = (MateScore - score + 1) / 2;
            else if (score <= -MateThreshold) mate = -((MateScore + score) / 2);
            result.Add(new AnalysisLine(move, pvSan[0], score, mate, pv, pvSan));
        }
        return new AnalysisResult(depth, _nodes, _clock.ElapsedMilliseconds, result, isFinal);
    }

    private List<Move> ExtractPv(Move first, int maxLen)
    {
        var pv = new List<Move> { first };
        var seen = new HashSet<ulong> { _pos.Hash };
        _pos.MakeMove(first);
        int made = 1;
        while (pv.Count < Math.Min(maxLen, 12) && seen.Add(_pos.Hash))
        {
            ref var e = ref _tt[_pos.Hash & _ttMask];
            if (e.Key != _pos.Hash || e.Move == 0) break;
            var m = new Move(e.Move);
            if (!_pos.LegalMoves().Contains(m)) break;
            pv.Add(m);
            _pos.MakeMove(m);
            made++;
        }
        for (int i = 0; i < made; i++) _pos.UnmakeMove();
        return pv;
    }

    private (int score, Move move) RootSearch(int depth, List<Move> rootMoves, List<Move> excluded,
        List<Move> previousOrder, bool storeTT)
    {
        int alpha = -Infinity, beta = Infinity;
        Move bestMove = Move.Null;
        int bestScore = -Infinity;

        var ordered = rootMoves.Where(m => !excluded.Contains(m))
            .OrderByDescending(m =>
            {
                int idx = previousOrder.IndexOf(m);
                if (idx >= 0) return 1_000_000 - idx;
                return OrderScore(m, Move.Null, 0);
            }).ToList();

        int searched = 0;
        foreach (var m in ordered)
        {
            _pos.MakeMove(m);
            int score;
            if (searched == 0)
            {
                score = -Negamax(depth - 1, -beta, -alpha, 1, true);
            }
            else
            {
                score = -Negamax(depth - 1, -alpha - 1, -alpha, 1, true);
                if (score > alpha && !_stop) score = -Negamax(depth - 1, -beta, -alpha, 1, true);
            }
            _pos.UnmakeMove();
            searched++;

            if (_stop && depth > 1) return (bestScore, bestMove);

            if (score > bestScore)
            {
                bestScore = score;
                bestMove = m;
                if (score > alpha) alpha = score;
            }
        }

        if (storeTT && !bestMove.IsNull) Store(_pos.Hash, depth, bestScore, 0, FlagExact, bestMove);
        return (bestScore, bestMove);
    }

    private int Negamax(int depth, int alpha, int beta, int ply, bool allowNull)
    {
        if ((++_nodes & 2047) == 0) CheckTime();
        if (_stop) return 0;

        bool pvNode = beta - alpha > 1;

        if (_pos.HalfMoveClock >= 100 || _pos.IsRepetition() || _pos.IsInsufficientMaterial())
            return 0;

        alpha = Math.Max(alpha, -MateScore + ply);
        beta = Math.Min(beta, MateScore - ply - 1);
        if (alpha >= beta) return alpha;

        int us = _pos.SideToMove;
        bool inCheck = _pos.InCheck(us);
        if (inCheck) depth++;

        if (depth <= 0) return Quiesce(alpha, beta, ply);
        if (ply >= MaxPly) return Evaluator.Evaluate(_pos);

        Move ttMove = Move.Null;
        ref var e = ref _tt[_pos.Hash & _ttMask];
        if (e.Key == _pos.Hash)
        {
            ttMove = new Move(e.Move);
            if (!pvNode && e.Depth >= depth)
            {
                int s = FromTT(e.Score, ply);
                if (e.Flag == FlagExact) return s;
                if (e.Flag == FlagLower && s >= beta) return s;
                if (e.Flag == FlagUpper && s <= alpha) return s;
            }
        }

        int staticEval = inCheck ? -Infinity : Evaluator.Evaluate(_pos);

        if (!pvNode && !inCheck && depth <= 3 && Math.Abs(beta) < MateThreshold
            && staticEval - 120 * depth >= beta)
            return staticEval;

        if (!pvNode && !inCheck && allowNull && depth >= 3 && staticEval >= beta && _pos.HasNonPawnMaterial(us))
        {
            int r = 2 + depth / 6;
            _pos.MakeNullMove();
            int score = -Negamax(depth - 1 - r, -beta, -beta + 1, ply + 1, false);
            _pos.UnmakeMove();
            if (_stop) return 0;
            if (score >= beta) return score >= MateThreshold ? beta : score;
        }

        var moves = _moveBuf[ply];
        var scores = _scoreBuf[ply];
        int n = _pos.GeneratePseudo(moves);
        for (int i = 0; i < n; i++) scores[i] = OrderScore(moves[i], ttMove, ply);

        int legal = 0;
        int bestScore = -Infinity;
        Move bestMove = Move.Null;
        byte flag = FlagUpper;

        for (int i = 0; i < n; i++)
        {
            PickNext(moves, scores, i, n);
            var m = moves[i];
            bool tactical = _pos.IsCapture(m) || m.Promotion != 0;
            int moverPiece = _pos.Board[m.From];

            _pos.MakeMove(m);
            if (_pos.InCheck(us)) { _pos.UnmakeMove(); continue; }
            legal++;
            bool givesCheck = _pos.InCheck(us ^ 1);

            if (!pvNode && !inCheck && !tactical && !givesCheck && legal > 1 && depth <= 2
                && staticEval + 150 * depth <= alpha && Math.Abs(alpha) < MateThreshold)
            {
                _pos.UnmakeMove();
                continue;
            }

            int score;
            int newDepth = depth - 1;
            if (legal == 1)
            {
                score = -Negamax(newDepth, -beta, -alpha, ply + 1, true);
            }
            else
            {
                int reduction = 0;
                if (depth >= 3 && legal > 3 && !tactical && !inCheck && !givesCheck
                    && m != _killers[ply, 0] && m != _killers[ply, 1])
                {
                    reduction = 1;
                    if (legal > 8) reduction++;
                    if (depth > 7 && !pvNode) reduction++;
                }
                score = -Negamax(newDepth - reduction, -alpha - 1, -alpha, ply + 1, true);
                if (reduction > 0 && score > alpha && !_stop)
                    score = -Negamax(newDepth, -alpha - 1, -alpha, ply + 1, true);
                if (score > alpha && score < beta && !_stop)
                    score = -Negamax(newDepth, -beta, -alpha, ply + 1, true);
            }
            _pos.UnmakeMove();

            if (_stop) return 0;

            if (score > bestScore)
            {
                bestScore = score;
                bestMove = m;
                if (score > alpha)
                {
                    alpha = score;
                    flag = FlagExact;
                    if (score >= beta)
                    {
                        flag = FlagLower;
                        if (!tactical)
                        {
                            if (_killers[ply, 0] != m)
                            {
                                _killers[ply, 1] = _killers[ply, 0];
                                _killers[ply, 0] = m;
                            }
                            _history[moverPiece, m.To] = Math.Min(1_000_000, _history[moverPiece, m.To] + depth * depth);
                        }
                        break;
                    }
                }
            }
        }

        if (legal == 0) return inCheck ? -MateScore + ply : 0;

        Store(_pos.Hash, depth, bestScore, ply, flag, bestMove);
        return bestScore;
    }

    private int Quiesce(int alpha, int beta, int ply)
    {
        if ((++_nodes & 2047) == 0) CheckTime();
        if (_stop) return 0;
        if (ply >= MaxPly) return Evaluator.Evaluate(_pos);

        int us = _pos.SideToMove;
        bool inCheck = _pos.InCheck(us);
        int best, standPat = 0;

        if (inCheck)
        {
            best = -Infinity;
        }
        else
        {
            standPat = Evaluator.Evaluate(_pos);
            if (standPat >= beta) return standPat;
            if (standPat > alpha) alpha = standPat;
            best = standPat;
        }

        var moves = _moveBuf[ply];
        var scores = _scoreBuf[ply];
        int n = _pos.GeneratePseudo(moves, tacticalOnly: !inCheck);
        for (int i = 0; i < n; i++) scores[i] = OrderScore(moves[i], Move.Null, ply);

        int legal = 0;
        for (int i = 0; i < n; i++)
        {
            PickNext(moves, scores, i, n);
            var m = moves[i];

            if (!inCheck && m.Promotion == 0)
            {
                int victim = m.Flag == Move.FlagEnPassant ? Piece.Pawn : Piece.Type(_pos.Board[m.To]);
                if (standPat + Piece.OrderValue[victim] + 200 < alpha) continue;
            }

            _pos.MakeMove(m);
            if (_pos.InCheck(us)) { _pos.UnmakeMove(); continue; }
            legal++;
            int score = -Quiesce(-beta, -alpha, ply + 1);
            _pos.UnmakeMove();
            if (_stop) return 0;

            if (score > best)
            {
                best = score;
                if (score > alpha)
                {
                    alpha = score;
                    if (score >= beta) break;
                }
            }
        }

        if (inCheck && legal == 0) return -MateScore + ply;
        return best;
    }

    private int OrderScore(Move m, Move ttMove, int ply)
    {
        if (m == ttMove) return 10_000_000;
        int score = 0;
        if (m.Promotion == Piece.Queen) score += 900_000;
        if (_pos.IsCapture(m))
        {
            int victim = m.Flag == Move.FlagEnPassant ? Piece.Pawn : Piece.Type(_pos.Board[m.To]);
            int attacker = Piece.Type(_pos.Board[m.From]);
            return 1_000_000 + score + Piece.OrderValue[victim] * 10 - Piece.OrderValue[attacker] / 10;
        }
        if (score > 0) return score;
        if (m == _killers[ply, 0]) return 800_000;
        if (m == _killers[ply, 1]) return 700_000;
        return _history[_pos.Board[m.From], m.To];
    }

    private static void PickNext(Move[] moves, int[] scores, int start, int n)
    {
        int best = start;
        for (int j = start + 1; j < n; j++)
            if (scores[j] > scores[best]) best = j;
        if (best != start)
        {
            (moves[start], moves[best]) = (moves[best], moves[start]);
            (scores[start], scores[best]) = (scores[best], scores[start]);
        }
    }

    private void CheckTime()
    {
        if (_ct.IsCancellationRequested || _clock.ElapsedMilliseconds >= _timeLimitMs) _stop = true;
    }

    private void Store(ulong key, int depth, int score, int ply, byte flag, Move move)
    {
        ref var e = ref _tt[key & _ttMask];
        if (e.Key == key && e.Depth > depth && flag != FlagExact) return;
        e.Key = key;
        e.Move = move.Data;
        e.Score = (short)ToTT(score, ply);
        e.Depth = (sbyte)Math.Clamp(depth, -1, 127);
        e.Flag = flag;
    }

    private static int ToTT(int score, int ply) =>
        score >= MateThreshold ? score + ply : score <= -MateThreshold ? score - ply : score;

    private static int FromTT(int score, int ply) =>
        score >= MateThreshold ? score - ply : score <= -MateThreshold ? score + ply : score;
}
