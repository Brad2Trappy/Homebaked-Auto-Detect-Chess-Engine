# Homebaked Auto Detect Chess Engine

It stares at your screen, finds the chess board and tells you the best move. Like a coach, if your coach were a WPF window that never blinks.

Baked from scratch: own move generator, own engine, own board vision. No Stockfish needed, although Stockfish is welcome to visit.

## Run it

Windows 10/11 and the .NET 8 SDK.

```
cd ChessAssistant
dotnet run
```

Or open `ChessAssistant.sln` and press F5 like a normal person.

## Use it

1. Open a board in your browser. Put this window *next to* it, not on top of it. It can't read through itself.
2. **Find board**: it scans every monitor and politely ignores its own little board.
3. **Calibrate** with the pieces in the starting position. It learns your piece set once and remembers it.
4. **Start watching**. Green arrow = best, blue = second best, orange = "also fine I guess". Red = what the other side is plotting.

The extras live in Settings: arrows drawn on the real board, a watchdog that re-checks the game every 5 seconds in case it got confused about whose move it is, and a think-time slider.

If it still gets lost, press **Flip turn** or paste a FEN. It's homebaked, not magic.

## Tests

```
dotnet run -c Release --project ChessAssistant.Tests
```

Perft numbers match, tactics get found, nothing catches fire.

## Fair play

Point it at analysis boards, puzzles, bots and your own games afterwards. Using it in live rated games is cheating, and chess.com will ban you faster than you can say "en passant".
