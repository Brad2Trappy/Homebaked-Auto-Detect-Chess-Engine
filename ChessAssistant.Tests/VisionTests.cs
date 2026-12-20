using System.Diagnostics;
using System.Text.Json;
using ChessAssistant.Core.Chess;
using ChessAssistant.Core.Tracking;
using ChessAssistant.Core.Vision;

namespace ChessAssistant.Tests;

public static partial class Program
{
    private static void VisionTests(string dir)
    {
        Console.WriteLine("Vision + tracking:");
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) { Console.WriteLine("  (no test data — skipped)"); return; }
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        ScreenTests(dir, doc.RootElement);

        foreach (var sc in doc.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            string name = sc.GetProperty("name").GetString()!;
            bool whiteBottom = sc.GetProperty("whiteBottom").GetBoolean();
            Console.WriteLine($" Scenario {name}:");

            var cal = sc.GetProperty("calibration");
            var calImg = Load(dir, cal);
            var trueRect = Rect(cal.GetProperty("rect"));
            var rough = Rect(cal.GetProperty("rough"));

            var refined = BoardLocator.Refine(calImg, rough);
            Check(Close(refined.Rect, trueRect, 1.5), $"snap rough selection {rough} → {refined.Rect} (true {trueRect}, confidence {refined.Confidence:F2})");

            var outcome = Calibration.FromStartingPosition(calImg, refined.Rect);
            Check(outcome.Calibration != null, $"calibration: {outcome.Message}");
            if (outcome.Calibration == null) continue;
            Check(outcome.WhiteAtBottom == whiteBottom, $"orientation detected: {(outcome.WhiteAtBottom ? "white" : "black")} at bottom");

            var ms = new MemoryStream();
            outcome.Calibration.Save(ms);
            ms.Position = 0;
            var calibration = Calibration.Load(ms);
            Check(calibration != null, $"calibration save/load ({ms.Length / 1024} KB)");
            if (calibration == null) continue;

            var playTrue = Rect(sc.GetProperty("play").GetProperty("rect"));
            var frames = sc.GetProperty("frames").EnumerateArray().ToList();
            var firstImg = Load(dir, frames[0]);
            var playRefined = BoardLocator.Refine(firstImg, new BoardRect(playTrue.X - 8, playTrue.Y + 6, playTrue.Size - 11)).Rect;
            Check(Close(playRefined, playTrue, 1.5), $"snap at play size → {playRefined} (true {playTrue})");

            var tracker = new GameTracker { WhiteAtBottom = whiteBottom, AssumedSideToMove = Piece.White };
            bool explicitChecks = sc.TryGetProperty("explicitChecks", out var ec) && ec.GetBoolean();
            bool finalExact = sc.TryGetProperty("finalExact", out var fe) && fe.GetBoolean();
            long clock = 0;
            var events = new List<string>();
            int squareErrors = 0, settledFrames = 0, trackErrors = 0, checkpoints = 0;
            long detectMs = 0;
            string? prevExpect = null;
            int run = 0; bool first = true;
            string lastMsg = "";
            foreach (var fr in frames)
            {
                var img = Load(dir, fr);
                var sw = Stopwatch.StartNew();
                var frame = calibration.Detect(img, playRefined);
                detectMs += sw.ElapsedMilliseconds;
                clock += 200;
                var upd = tracker.Update(frame, clock);
                if (upd.Event != TrackerEvent.None) { lastMsg = upd.Message; events.Add(upd.Message); }

                string expect = fr.GetProperty("expect").GetString()!;
                string kind = fr.GetProperty("kind").GetString()!;
                if (kind != "settled") { prevExpect = null; run = 0; continue; }
                run = prevExpect == expect ? run + 1 : 1;

                settledFrames++;
                var exp = Position.FromFen(expect);
                for (int s = 0; s < 64; s++)
                    if (frame.BestClass(s) != Piece.ToClass(exp.Board[Calibration.ScreenToBoard(s, whiteBottom)])) squareErrors++;

                bool isCheckpoint = explicitChecks ? fr.TryGetProperty("check", out var ck) && ck.GetBoolean() : run == (first ? 3 : 2);
                if (isCheckpoint)
                {
                    first = false;
                    checkpoints++;
                    var cur = tracker.Current;
                    string want = string.Join(' ', expect.Split(' ').Take(3));
                    string got = cur == null ? "(none)" : string.Join(' ', cur.ToFen().Split(' ').Take(3));
                    bool guessedTurn = cur != null && !tracker.SideToMoveCertain;
                    if (guessedTurn && want.Split(' ')[0] == got.Split(' ')[0]) { Console.WriteLine("      (turn guessed at sync — OK)"); }
                    else if (want != got)
                    {
                        trackErrors++;
                        if (trackErrors <= 3) Console.WriteLine($"      tracker mismatch: want {want}\n                         got  {got}   [{lastMsg}]");
                    }
                }
                prevExpect = expect;
            }
            if (finalExact)
            {
                var lastExpect = frames[^1].GetProperty("expect").GetString()!;
                string want = string.Join(' ', lastExpect.Split(' ').Take(3));
                string got = tracker.Current == null ? "(none)" : string.Join(' ', tracker.Current.ToFen().Split(' ').Take(3));
                Check(want == got, $"final position exact (turn + castling): {got}");
                Console.WriteLine("    events: " + string.Join(" | ", events.TakeLast(4)));
                if (name == "reanchor")
                    Check(tracker.Current != null && Notation.GameText(tracker.Current).StartsWith("1. e4 e5 2. Ke2"),
                        $"game history kept through missed moves: {(tracker.Current == null ? "" : Notation.GameText(tracker.Current))}");
            }
            Check(squareErrors == 0, $"per-square reading: {squareErrors} wrong squares over {settledFrames} frames × 64");
            Check(trackErrors == 0 && checkpoints > 0, $"tracker followed the game: {checkpoints - trackErrors}/{checkpoints} positions correct (side to move + castling); last event: {lastMsg}");
            Console.WriteLine($"    detection time: {detectMs / Math.Max(1, frames.Count)} ms/frame avg");
        }
    }

    private static void ScreenTests(string dir, JsonElement root)
    {
        if (!root.TryGetProperty("screens", out var screens)) return;
        Console.WriteLine(" Whole-screen board detection:");
        foreach (var sc in screens.EnumerateArray())
        {
            string name = sc.GetProperty("file").GetString()!;
            var img = Load(dir, sc);
            if (sc.TryGetProperty("mask", out var m))
                BoardFinder.Mask(img, m[0].GetInt32(), m[1].GetInt32(), m[2].GetInt32(), m[3].GetInt32());
            var sw = Stopwatch.StartNew();
            var found = BoardFinder.Find(img);
            long ms = sw.ElapsedMilliseconds;
            if (!sc.TryGetProperty("expect", out var exp))
            {
                Check(found == null, $"{name}: no board → {(found == null ? "none found" : "FOUND " + found.Rect)} ({ms} ms)");
                continue;
            }
            var want = Rect(exp);
            BoardRect? refined = found == null ? null : BoardLocator.Refine(img, found.Rect).Rect;
            Check(refined != null && Close(refined.Value, want, 1.5),
                $"{name}: {img.Width}×{img.Height} → found {found?.Rect}, snapped {refined} (true {want}) in {ms} ms");
            if (refined is { } r)
            {
                Check(BoardFinder.LooksLikeBoard(img, r), "  still-there check passes on the board");
                Check(!BoardFinder.LooksLikeBoard(img, r.Offset(r.SquareSize / 2, r.SquareSize / 2)), "  …and fails half a square off");
            }
        }
    }

    private static PixelImage Load(string dir, JsonElement e) =>
        PixelImage.FromRawFile(Path.Combine(dir, e.GetProperty("file").GetString()!), e.GetProperty("w").GetInt32(), e.GetProperty("h").GetInt32());

    private static BoardRect Rect(JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());

    private static bool Close(BoardRect a, BoardRect b, double tol) =>
        Math.Abs(a.X - b.X) <= tol && Math.Abs(a.Y - b.Y) <= tol && Math.Abs(a.Size - b.Size) <= tol * 2;
}
