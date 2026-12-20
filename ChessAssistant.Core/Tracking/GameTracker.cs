using ChessAssistant.Core.Chess;
using ChessAssistant.Core.Vision;

namespace ChessAssistant.Core.Tracking;

public enum TrackerEvent { None, Synced, Moved, TakeBack, NewGame, OrientationFlipped, LostTrack, Corrected }

public sealed record TrackerUpdate(
    TrackerEvent Event,
    Position? Position,
    IReadOnlyList<Move> NewMoves,
    bool SideToMoveCertain,
    string Message);

public sealed class GameTracker
{
    private const float ExplainedMaxExcess = 0.14f;
    private const float ExplainedTotalExcess = 0.45f;
    private const float ChangeMargin = 0.10f;
    private const int StableFramesToCommit = 2;
    private const int StableFramesToResync = 3;

    public const int WatchdogIntervalMs = 5000;

    private Position? _current;
    private Position? _lastGood;
    private bool _sideCertain;

    private long _nextAuditMs = -1;
    private int _framesSeen, _mismatchFrames, _votesWhiteMoved, _votesBlackMoved;
    private readonly float[,] _cost = new float[64, Piece.ClassCount];
    private readonly float[] _minCost = new float[64];

    private ulong _pendingKey;
    private int _pendingCount;
    private string _pendingGreedy = "";
    private int _greedyCount;

    public bool WhiteAtBottom { get; set; } = true;

    public int AssumedSideToMove { get; set; } = Piece.White;

    public Position? Current => _current?.Clone();
    public bool SideToMoveCertain => _sideCertain;

    public bool WatchdogEnabled { get; set; } = true;

    public long LastAuditMs { get; private set; } = -1;
    public string WatchdogStatus { get; private set; } = "waiting";

    public void Reset(bool keepMemory = false)
    {
        if (!keepMemory) _lastGood = null;
        else if (_current != null) _lastGood = _current.Clone();
        _current = null;
        _sideCertain = false;
        _pendingCount = 0;
        _greedyCount = 0;
        _nextAuditMs = -1;
        ClearEvidence();
    }

    public void SetPosition(Position pos)
    {
        _current = pos.Clone();
        _sideCertain = true;
        _pendingCount = 0;
    }

    public Position? FlipSideToMove()
    {
        if (_current == null) return null;
        var flipped = Position.FromFen(FenWithSide(_current, _current.SideToMove ^ 1));
        if (flipped.InCheck(flipped.SideToMove ^ 1)) return Current;
        _current = flipped;
        _sideCertain = true;
        return Current;
    }

    public TrackerUpdate Update(DetectionFrame frame) => Update(frame, Environment.TickCount64);

    public TrackerUpdate Update(DetectionFrame frame, long nowMs)
    {
        LoadCosts(frame, WhiteAtBottom);

        TrackerUpdate? result = null;
        if (_current != null) result = TryFollow();
        result ??= TryResync();

        if (result.Event != TrackerEvent.None && _current != null) _lastGood = _current.Clone();

        if (WatchdogEnabled && _current != null)
        {
            if (_nextAuditMs < 0) _nextAuditMs = nowMs + WatchdogIntervalMs;
            if (result.Event is TrackerEvent.None) CollectEvidence(frame);
            else ClearEvidence();

            if (nowMs >= _nextAuditMs)
            {
                _nextAuditMs = nowMs + WatchdogIntervalMs;
                LastAuditMs = nowMs;
                var fix = Audit();
                if (fix != null && result.Event == TrackerEvent.None) result = fix;
            }
        }
        return result;
    }

    private void ClearEvidence()
    {
        _framesSeen = _mismatchFrames = _votesWhiteMoved = _votesBlackMoved = 0;
    }

    private void CollectEvidence(DetectionFrame frame)
    {
        var pos = _current!;
        _framesSeen++;

        Excess(pos, out float worst);
        if (worst > ExplainedMaxExcess) _mismatchFrames++;

        var hl = frame.HighlightedSquares();
        if (hl.Count != 2) return;
        int a = Calibration.ScreenToBoard(hl[0], WhiteAtBottom), b = Calibration.ScreenToBoard(hl[1], WhiteAtBottom);
        int pa = pos.Board[a], pb = pos.Board[b];
        if ((pa == 0) == (pb == 0)) return;
        int moved = pa != 0 ? pa : pb;
        if (Piece.Color(moved) == Piece.White) _votesWhiteMoved++; else _votesBlackMoved++;
    }

    private TrackerUpdate? Audit()
    {
        var pos = _current!;
        TrackerUpdate? fix = null;

        int votes = _votesWhiteMoved + _votesBlackMoved;
        if (votes >= 5)
        {
            int justMoved = _votesWhiteMoved > _votesBlackMoved ? Piece.White : Piece.Black;
            double share = Math.Max(_votesWhiteMoved, _votesBlackMoved) / (double)votes;
            if (share >= 0.8 && justMoved == pos.SideToMove)
            {
                var flipped = WithSide(pos, justMoved ^ 1);
                if (!flipped.InCheck(flipped.SideToMove ^ 1))
                {
                    _current = flipped;
                    _sideCertain = true;
                    _lastGood = flipped.Clone();
                    string who = flipped.SideToMove == Piece.White ? "White" : "Black";
                    fix = new TrackerUpdate(TrackerEvent.Corrected, Current, Array.Empty<Move>(), true,
                        $"Watchdog: the board shows it's {who}'s move — fixed");
                }
            }
        }

        if (fix == null && _framesSeen >= 10 && _mismatchFrames >= _framesSeen * 0.8)
        {
            _lastGood = pos.Clone();
            _current = null;
            _greedyCount = 0;
            _pendingCount = 0;
            fix = new TrackerUpdate(TrackerEvent.Corrected, null, Array.Empty<Move>(), false,
                "Watchdog: position didn't match the screen — re-reading the board");
        }

        WatchdogStatus = fix != null ? fix.Message.Replace("Watchdog: ", "") : "all good";
        ClearEvidence();
        return fix;
    }

    private static (Position pos, int plies)? Reanchor(Position memory, int[] board)
    {
        var back = memory.Clone();
        for (int i = 0; i <= Math.Min(back.Ply, 40); i++)
        {
            if (SameBoard(back.Board, board)) return (back.Clone(), -i);
            if (back.Ply == 0) break;
            back.UnmakeMove();
        }

        for (int depth = 1; depth <= 3; depth++)
        {
            var work = memory.Clone();
            var hit = Search(work, board, depth);
            if (hit != null) return (hit, depth);
        }
        return null;

        static Position? Search(Position p, int[] target, int depth)
        {
            foreach (var m in p.LegalMoves())
            {
                p.MakeMove(m);
                Position? found = depth == 1
                    ? (SameBoard(p.Board, target) ? p.Clone() : null)
                    : Search(p, target, depth - 1);
                p.UnmakeMove();
                if (found != null) return found;
            }
            return null;
        }
    }

    private TrackerUpdate? TryFollow()
    {
        var pos = _current!;
        float stay = Excess(pos, out float stayMax);
        bool stayExplains = stayMax <= ExplainedMaxExcess && stay <= ExplainedTotalExcess;

        Candidate best = new(CandidateKind.Stay, Array.Empty<Move>(), stay, stayMax, null);

        void Consider(Candidate c)
        {
            if (c.Total < best.Total) best = c;
        }

        var sides = _sideCertain ? new[] { pos } : new[] { pos, WithSide(pos, pos.SideToMove ^ 1) };
        foreach (var basePos in sides)
        {
            if (basePos.InCheck(basePos.SideToMove ^ 1)) continue;
            var work = basePos.Clone();
            foreach (var m1 in work.LegalMoves())
            {
                work.MakeMove(m1);
                float e1 = Excess(work, out float max1);
                Consider(new Candidate(CandidateKind.Move, new[] { m1 }, e1, max1, basePos, 0.02f));

                if (e1 < stay - 0.1f)
                {
                    foreach (var m2 in work.LegalMoves())
                    {
                        work.MakeMove(m2);
                        float e2 = Excess(work, out float max2);
                        Consider(new Candidate(CandidateKind.Move, new[] { m1, m2 }, e2, max2, basePos, 0.12f));
                        work.UnmakeMove();
                    }
                }
                work.UnmakeMove();
            }
        }

        if (pos.Ply > 0)
        {
            var back = pos.Clone();
            back.UnmakeMove();
            float eb = Excess(back, out float mb);
            Consider(new Candidate(CandidateKind.TakeBack1, Array.Empty<Move>(), eb, mb, null, 0.15f));
            if (back.Ply > 0)
            {
                back.UnmakeMove();
                float eb2 = Excess(back, out float mb2);
                Consider(new Candidate(CandidateKind.TakeBack2, Array.Empty<Move>(), eb2, mb2, null, 0.2f));
            }
        }

        var start = Position.Start();
        float es = Excess(start, out float ms);
        Consider(new Candidate(CandidateKind.NewGame, Array.Empty<Move>(), es, ms, null, 0.15f));

        bool explains = best.Max <= ExplainedMaxExcess && best.Raw <= ExplainedTotalExcess;

        if (best.Kind == CandidateKind.Stay)
        {
            _pendingCount = 0;
            if (stayExplains) _greedyCount = 0;
            return stayExplains ? Quiet() : null;
        }

        if (!explains || best.Raw > stay - ChangeMargin)
        {
            _pendingCount = 0;
            return stayExplains ? Quiet() : null;
        }

        ulong key = ResultKey(best);
        if (key == _pendingKey) _pendingCount++;
        else { _pendingKey = key; _pendingCount = 1; }
        if (_pendingCount < StableFramesToCommit) return Quiet();
        _pendingCount = 0;
        _greedyCount = 0;

        switch (best.Kind)
        {
            case CandidateKind.Move:
            {
                var next = best.Base!.Clone();
                foreach (var m in best.Moves) next.MakeMove(m);
                bool sideWasGuess = !_sideCertain;
                _current = next;
                _sideCertain = true;
                var san = SanList(best.Base, best.Moves);
                return new TrackerUpdate(TrackerEvent.Moved, Current, best.Moves, true,
                    (sideWasGuess && best.Base.SideToMove != pos.SideToMove ? "Turn corrected. " : "") + "Played " + string.Join(", ", san));
            }
            case CandidateKind.TakeBack1:
            case CandidateKind.TakeBack2:
                pos.UnmakeMove();
                if (best.Kind == CandidateKind.TakeBack2) pos.UnmakeMove();
                return new TrackerUpdate(TrackerEvent.TakeBack, Current, Array.Empty<Move>(), true, "Move taken back");
            default:
                _current = Position.Start();
                _sideCertain = true;
                return new TrackerUpdate(TrackerEvent.NewGame, Current, Array.Empty<Move>(), true, "New game");
        }
    }

    private TrackerUpdate TryResync()
    {
        var board = new int[64];
        for (int sq = 0; sq < 64; sq++)
        {
            int bestCls = 0;
            for (int c = 1; c < Piece.ClassCount; c++)
                if (_cost[sq, c] < _cost[sq, bestCls]) bestCls = c;
            board[sq] = Piece.FromClass(bestCls);
        }

        var startBoard = Position.Start().Board;
        if (!SameBoard(board, startBoard) && SameBoard(Rotate(board), startBoard))
        {
            WhiteAtBottom = !WhiteAtBottom;
            _greedyCount = 0;
            return new TrackerUpdate(TrackerEvent.OrientationFlipped, null, Array.Empty<Move>(), false,
                "Board is shown from the other side — switched orientation");
        }

        string key = string.Join(",", board);
        if (key == _pendingGreedy) _greedyCount++;
        else { _pendingGreedy = key; _greedyCount = 1; }

        string? problem = Validate(board);
        if (problem != null)
        {
            if (_current != null && _greedyCount >= StableFramesToResync)
                return new TrackerUpdate(TrackerEvent.LostTrack, null, Array.Empty<Move>(), _sideCertain,
                    "Can't make sense of the board: " + problem);
            return Quiet(problem);
        }

        if (_greedyCount < StableFramesToResync) return Quiet("Reading board…");

        bool isStart = SameBoard(board, startBoard);

        if (!isStart && _lastGood != null && Reanchor(_lastGood, board) is { } anchored)
        {
            _current = anchored.pos;
            _sideCertain = true;
            _greedyCount = 0;
            _pendingCount = 0;
            string how = anchored.plies > 0 ? $"caught up {anchored.plies} missed move(s)"
                       : anchored.plies < 0 ? $"went back {-anchored.plies} move(s)" : "back on track";
            return new TrackerUpdate(TrackerEvent.Synced, Current, Array.Empty<Move>(), true, $"Found the game again — {how}");
        }
        int side = AssumedSideToMove;
        bool certain = false;

        var probe = Position.FromPlacement(board, Piece.White);
        bool whiteInCheck = probe.InCheck(Piece.White), blackInCheck = probe.InCheck(Piece.Black);
        if (isStart) { side = Piece.White; certain = true; }
        else if (whiteInCheck && !blackInCheck) { side = Piece.White; certain = true; }
        else if (blackInCheck && !whiteInCheck) { side = Piece.Black; certain = true; }

        _current = Position.FromPlacement(board, side);
        _sideCertain = certain;
        _greedyCount = 0;
        _pendingCount = 0;
        string who = side == Piece.White ? "White" : "Black";
        return new TrackerUpdate(isStart ? TrackerEvent.NewGame : TrackerEvent.Synced, Current, Array.Empty<Move>(), certain,
            isStart ? "Starting position" : certain ? $"Position read — {who} to move" : $"Position read — assuming {who} to move (use Flip turn if wrong)");
    }

    private static string? Validate(int[] b)
    {
        int wk = 0, bk = 0, wp = 0, bp = 0, total = 0;
        for (int sq = 0; sq < 64; sq++)
        {
            int p = b[sq];
            if (p == 0) continue;
            total++;
            if (p == Piece.Make(Piece.King, Piece.White)) wk++;
            if (p == Piece.Make(Piece.King, Piece.Black)) bk++;
            if (Piece.Type(p) == Piece.Pawn)
            {
                if (Piece.Color(p) == Piece.White) wp++; else bp++;
                if (Square.Rank(sq) is 0 or 7) return "pawn on the first or last rank";
            }
        }
        if (wk != 1 || bk != 1) return "need exactly one king per side";
        if (wp > 8 || bp > 8 || total > 32) return "too many pieces";
        var probe = Position.FromPlacement(b, Piece.White);
        if (probe.InCheck(Piece.White) && probe.InCheck(Piece.Black)) return "both kings in check";
        return null;
    }

    private void LoadCosts(DetectionFrame frame, bool whiteAtBottom)
    {
        for (int sq = 0; sq < 64; sq++)
        {
            int screen = Calibration.BoardToScreen(sq, whiteAtBottom);
            float min = float.MaxValue;
            for (int c = 0; c < Piece.ClassCount; c++)
            {
                float v = frame.Cost[screen, c];
                _cost[sq, c] = v;
                if (v < min) min = v;
            }
            _minCost[sq] = min;
        }
    }

    private float Excess(Position p, out float maxSquare)
    {
        float total = 0; maxSquare = 0;
        var b = p.Board;
        for (int sq = 0; sq < 64; sq++)
        {
            float e = _cost[sq, Piece.ToClass(b[sq])] - _minCost[sq];
            total += e;
            if (e > maxSquare) maxSquare = e;
        }
        return total;
    }

    private enum CandidateKind { Stay, Move, TakeBack1, TakeBack2, NewGame }

    private sealed record Candidate(CandidateKind Kind, Move[] Moves, float Raw, float Max, Position? Base, float Penalty = 0)
    {
        public float Total => Raw + Penalty;
    }

    private static ulong ResultKey(Candidate c)
    {
        ulong h = (ulong)c.Kind * 0x9E3779B97F4A7C15UL;
        foreach (var m in c.Moves) h = h * 31 + (ulong)m.Data;
        if (c.Base != null) h ^= c.Base.Hash;
        return h;
    }

    private TrackerUpdate Quiet(string message = "") =>
        new(TrackerEvent.None, null, Array.Empty<Move>(), _sideCertain, message);

    private static Position WithSide(Position p, int side)
    {
        var clone = Position.FromFen(FenWithSide(p, side));
        return clone;
    }

    private static string FenWithSide(Position p, int side)
    {
        var parts = p.ToFen().Split(' ');
        parts[1] = side == Piece.White ? "w" : "b";
        parts[3] = "-";
        return string.Join(' ', parts);
    }

    private static List<string> SanList(Position basePos, IReadOnlyList<Move> moves) =>
        Notation.ToSanLine(basePos.Clone(), moves);

    private static bool SameBoard(int[] a, int[] b)
    {
        for (int i = 0; i < 64; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static int[] Rotate(int[] b)
    {
        var r = new int[64];
        for (int i = 0; i < 64; i++) r[63 - i] = b[i];
        return r;
    }
}
