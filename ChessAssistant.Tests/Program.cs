using System.Diagnostics;
using ChessAssistant.Core.Chess;

namespace ChessAssistant.Tests;

public static partial class Program
{
    private static int _failures;

    public static int Main(string[] args)
    {
        var only = args.Length > 0 ? args[0] : "all";

        if (only is "all" or "perft") PerftTests();
        if (only is "all" or "san") SanTests();
        if (only is "all" or "engine") EngineTests();
        if (only is "all" or "vision") VisionTests(args.Length > 1 ? args[1] : "testdata");

        Console.WriteLine(_failures == 0 ? "\nALL TESTS PASSED" : $"\n{_failures} TEST(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    internal static void Check(bool ok, string what)
    {
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {what}");
        if (!ok) _failures++;
    }

    private static void PerftTests()
    {
        Console.WriteLine("Perft (move generator correctness):");
        var cases = new (string fen, int depth, long nodes)[]
        {
            (Position.StartFen, 4, 197_281),
            (Position.StartFen, 5, 4_865_609),
            ("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 3, 97_862),
            ("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 4, 4_085_603),
            ("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", 5, 674_624),
            ("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1", 4, 422_333),
            ("rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8", 3, 62_379),
            ("r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10", 3, 89_890),
        };
        foreach (var (fen, depth, expected) in cases)
        {
            var pos = Position.FromFen(fen);
            ulong hashBefore = pos.Hash;
            var sw = Stopwatch.StartNew();
            long got = pos.Perft(depth);
            Check(got == expected && pos.Hash == hashBefore && pos.ToFen() == Position.FromFen(fen).ToFen(),
                $"depth {depth}: {got:N0} (expected {expected:N0}) in {sw.ElapsedMilliseconds} ms — {fen[..Math.Min(30, fen.Length)]}…");
        }

        var p = Position.FromFen("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
        Check(HashWalk(p, 3), "incremental Zobrist hash matches full recompute");
    }

    private static bool HashWalk(Position p, int depth)
    {
        if (p.Hash != p.ComputeHash()) return false;
        if (depth == 0) return true;
        foreach (var m in p.LegalMoves())
        {
            p.MakeMove(m);
            bool ok = HashWalk(p, depth - 1);
            p.UnmakeMove();
            if (!ok) return false;
        }
        return true;
    }

    private static void SanTests()
    {
        Console.WriteLine("SAN notation:");
        var pos = Position.Start();
        Check(Notation.ToSan(pos, Notation.ParseUci(pos, "g1f3")) == "Nf3", "Nf3");
        var p2 = Position.FromFen("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1");
        Check(Notation.ToSan(p2, Notation.ParseUci(p2, "e1g1")) == "O-O", "O-O");
        Check(Notation.ToSan(p2, Notation.ParseUci(p2, "e5f7")) == "Nxf7", "Nxf7");
        var p3 = Position.FromFen("7k/P7/8/8/8/8/8/K7 w - - 0 1");
        Check(Notation.ToSan(p3, Notation.ParseUci(p3, "a7a8q")) == "a8=Q+", "a8=Q+");
        var p4 = Position.FromFen("r6k/8/8/8/8/8/8/R3K3 w Q - 0 1");
        Check(Notation.ToSan(p4, Notation.ParseUci(p4, "a1a8")) == "Rxa8+", "Rxa8+");
        var p5 = Position.FromFen("6k1/5ppp/8/8/8/8/8/R5K1 w - - 0 1");
        Check(Notation.ToSan(p5, Notation.ParseUci(p5, "a1a8")) == "Ra8#", "Ra8#");
        var p6 = Position.FromFen("k7/8/8/8/8/8/4K3/R6R w - - 0 1");
        Check(Notation.ToSan(p6, Notation.ParseUci(p6, "a1d1")) == "Rad1", "Rad1 disambiguation");
        var g = Position.Start();
        foreach (var u in new[] { "e2e4", "e7e5", "g1f3" }) g.MakeMove(Notation.ParseUci(g, u));
        Check(Notation.GameText(g) == "1. e4 e5 2. Nf3", $"game text: {Notation.GameText(g)}");
        var g2 = Position.FromFen("rnbqkbnr/pppp1ppp/8/4p3/4P3/5N2/PPPP1PPP/RNBQKB1R b KQkq - 1 2");
        g2.MakeMove(Notation.ParseUci(g2, "b8c6")); g2.MakeMove(Notation.ParseUci(g2, "f1b5"));
        Check(Notation.GameText(g2) == "2... Nc6 3. Bb5", $"game text from black: {Notation.GameText(g2)}");
    }
}
