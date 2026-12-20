using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ChessAssistant.Core.Chess;
using ChessAssistant.Core.Engine;
using ChessAssistant.Core.Tracking;
using ChessAssistant.Core.Vision;

namespace ChessAssistant;

public partial class MainWindow : Window
{
    private const int ScanIntervalMs = 200;

    private static readonly string DataDir =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChessAssistant");
    private static readonly string CalibrationFile = System.IO.Path.Combine(DataDir, "calibration.bin");

    private readonly GameTracker _tracker = new();
    private readonly BuiltInEngine _builtIn = new();
    private UciEngine? _external;
    private IAnalysisEngine _engine;

    private Calibration? _calibration;
    private BoardRect? _board;
    private Position? _shownPosition;
    private AnalysisResult? _shownAnalysis;
    private BoardOverlay? _overlay;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _analysisCts;
    private int _shownDepth;
    private bool _suppressSideEvent;
    private bool _searchingBoard;

    private enum RunState { Idle, Watching, Warning }

    public MainWindow()
    {
        _engine = _builtIn;
        InitializeComponent();

        var stockfish = UciEngine.FindStockfish(AppContext.BaseDirectory);
        if (stockfish != null)
        {
            _external = new UciEngine(stockfish);
            StockfishRadio.IsEnabled = true;
            StockfishRadio.ToolTip = $"Use {System.IO.Path.GetFileName(stockfish)}";
        }
        else
        {
            StockfishRadio.Opacity = 0.45;
        }

        LoadCalibration();
        UpdateBoardButton();
        UpdateRunButton();
        DrawBoard(Position.Start(), null);
        UpdateTurnBanner();
        UpdateSetupSummary();
        SetEval(null, null);
        SetState(RunState.Idle, "Idle");
        Closing += OnClosing;
    }

    private bool PlayerIsWhite => WhiteRadio.IsChecked == true;
    private int ThinkMs => (int)(ThinkSlider.Value * 1000);
    private bool Watching => _scanCts != null;
    private bool AutoDetect => AutoDetectSwitch.IsChecked == true;

    private async void SelectBoard_Click(object sender, RoutedEventArgs e)
    {
        if (AutoDetect) { await FindBoardAsync(userAsked: true); return; }
        await PickBoardManuallyAsync();
    }

    private void AutoDetectSwitch_Click(object sender, RoutedEventArgs e)
    {
        UpdateBoardButton();
        UpdateRunButton();
    }

    private void UpdateBoardButton()
    {
        SelectBoardBtn.Content = AutoDetect ? "🔍  Find board" : "📐  Select board";
        SelectBoardBtn.ToolTip = AutoDetect
            ? "Scan the screen for the chess board now"
            : "Drag a square around the chess board";
    }

    private async Task<bool> FindBoardAsync(bool userAsked)
    {
        if (_searchingBoard) return _board != null;
        _searchingBoard = true;
        try
        {
            if (userAsked) SetStatus("Looking for the board…");
            var screen = NativeMethods.VirtualScreen();
            ScreenRect? me = null;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsVisible && WindowState != WindowState.Minimized) me = NativeMethods.WindowRect(hwnd);

            var found = await Task.Run(() =>
            {
                var img = ScreenGrabber.Capture(screen);
                if (me is { } m) BoardFinder.Mask(img, m.X - screen.X, m.Y - screen.Y, m.Width, m.Height);
                var hit = BoardFinder.Find(img);
                if (hit == null) return (BoardRect?)null;
                var snapped = BoardLocator.Refine(img, hit.Rect);
                var rect = snapped.Confidence >= 1.6 ? snapped.Rect : hit.Rect;
                return rect.Offset(screen.X, screen.Y);
            });

            if (found is not { } board)
            {
                if (userAsked)
                {
                    SetStatus("No chess board found on screen.");
                    BoardInfoText.Text = "Couldn't find a board. Make sure it's fully visible and not covered by this window — " +
                                         "or turn off \"Find the board automatically\" and select it by hand.";
                }
                return false;
            }

            bool moved = _board is not { } old || Math.Abs(old.X - board.X) > 2 || Math.Abs(old.Y - board.Y) > 2
                         || Math.Abs(old.Size - board.Size) > 3;
            _board = board;
            if (_overlay != null && _overlay.IsVisible) _overlay.SetBounds(ToScreenRect(board));
            BoardInfoText.Text = $"Board found automatically ({board.Size:F0} px). It's followed if the window moves.";
            CalibrateBtn.IsEnabled = true;
            UpdateSetupSummary();
            UpdateRunButton();
            if (userAsked) SetStatus(_calibration == null ? "Board found — set up the starting position and click Calibrate." : "Board found.");
            else if (moved) SetStatus("The board moved — found it again.");
            return true;
        }
        catch (Exception ex)
        {
            if (userAsked) SetStatus($"Board search failed: {ex.Message}");
            return false;
        }
        finally
        {
            _searchingBoard = false;
        }
    }

    private async Task PickBoardManuallyAsync()
    {
        bool wasWatching = Watching;
        StopWatching();
        _overlay?.Hide();

        Hide();
        await Task.Delay(250);
        ScreenRect? picked;
        PixelImage? img = null;
        ScreenRect area = default;
        try
        {
            picked = await RegionPicker.PickAsync();
            if (picked is { } sel)
            {
                await Task.Delay(150);
                int padding = Math.Max(16, sel.Width / 10);
                area = sel.Inflate(padding).ClipTo(NativeMethods.VirtualScreen());
                var captureArea = area;
                img = await Task.Run(() => ScreenGrabber.Capture(captureArea));
            }
        }
        finally
        {
            Show();
            Activate();
        }

        if (picked is not { } rough || img == null)
        {
            SetStatus("Board selection cancelled.");
            if (wasWatching) StartWatching();
            return;
        }

        var roughRel = new BoardRect(rough.X - area.X, rough.Y - area.Y, rough.Width);
        var snapped = BoardLocator.Refine(img, roughRel);

        if (snapped.Confidence >= 1.6)
        {
            _board = snapped.Rect.Offset(area.X, area.Y);
            BoardInfoText.Text = $"Board found ({_board.Value.Size:F0} px). If you move or resize the browser, select it again.";
        }
        else
        {
            _board = new BoardRect(rough.X, rough.Y, rough.Width);
            BoardInfoText.Text = "Couldn't find the exact board edges — using your selection as drawn. " +
                                 "For best results, select tightly around the 8×8 squares.";
        }

        CalibrateBtn.IsEnabled = true;
        lock (_tracker) _tracker.Reset();
        UpdateSetupSummary();
        UpdateRunButton();
        SetStatus(_calibration == null
            ? "Now set the game to the starting position and click Calibrate."
            : "Ready — click Start watching.");

        if (wasWatching && _calibration != null) StartWatching();
    }

    private async void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        if (_board == null && AutoDetect) await FindBoardAsync(userAsked: true);
        if (_board is not { } board) return;

        StopWatching();
        SetStatus("Calibrating…");

        bool hid = OverlapsBoard();
        if (hid) { Hide(); await Task.Delay(250); }
        Calibration.CalibrationOutcome outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                var (img, rel) = CaptureBoard(board);
                return Calibration.FromStartingPosition(img, rel);
            });
        }
        finally
        {
            if (hid) { Show(); Activate(); }
        }

        if (outcome.Calibration == null)
        {
            SetStatus("Calibration failed.");
            MessageBox.Show(this, outcome.Message, "Calibration", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _calibration = outcome.Calibration;
        SaveCalibration();
        SetPlayerSide(outcome.WhiteAtBottom);
        lock (_tracker) _tracker.Reset();
        CalibrationText.Text = "✓ Calibrated for this board and piece set (saved for next time).";
        UpdateSetupSummary();
        UpdateRunButton();
        SetStatus($"Calibrated — you're {(outcome.WhiteAtBottom ? "White" : "Black")}. Click Start watching.");
    }

    private void LoadCalibration()
    {
        try
        {
            if (!File.Exists(CalibrationFile)) { CalibrationText.Text = "Not calibrated yet."; return; }
            using var fs = File.OpenRead(CalibrationFile);
            _calibration = Calibration.Load(fs);
            CalibrationText.Text = _calibration != null
                ? "✓ Using your saved calibration. Recalibrate if you change the board or piece theme."
                : "Saved calibration is out of date — please calibrate again.";
        }
        catch (Exception ex)
        {
            CalibrationText.Text = $"Couldn't load saved calibration ({ex.Message}).";
        }
    }

    private void SaveCalibration()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            using var fs = File.Create(CalibrationFile);
            _calibration!.Save(fs);
        }
        catch (Exception ex)
        {
            SetStatus($"Calibrated, but couldn't save it: {ex.Message}");
        }
    }

    private void UpdateSetupSummary()
    {
        string board = _board != null ? "✓ Board" : "○ Board";
        string cal = _calibration != null ? "✓ Calibrated" : "○ Calibrated";
        SetupSummary.Text = $"{board}   {cal}";
    }

    private static (PixelImage img, BoardRect rel) CaptureBoard(BoardRect board)
    {
        var area = new ScreenRect((int)Math.Floor(board.X) - 2, (int)Math.Floor(board.Y) - 2,
            (int)Math.Ceiling(board.Size) + 5, (int)Math.Ceiling(board.Size) + 5);
        var img = ScreenGrabber.Capture(area);
        return (img, board.Offset(-area.X, -area.Y));
    }

    private static ScreenRect ToScreenRect(BoardRect b) =>
        new((int)Math.Round(b.X), (int)Math.Round(b.Y), (int)Math.Round(b.Size), (int)Math.Round(b.Size));

    private bool OverlapsBoard()
    {
        if (_board is not { } b) return false;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsVisible || WindowState == WindowState.Minimized) return false;
        return NativeMethods.WindowRect(hwnd).Intersects(ToScreenRect(b));
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (Watching)
        {
            StopWatching();
            SetStatus("Stopped.");
            return;
        }
        if (_board == null && AutoDetect && !await FindBoardAsync(userAsked: true)) return;
        StartWatching();
    }

    private void UpdateRunButton()
    {
        RunBtn.IsEnabled = _calibration != null && (_board != null || AutoDetect);
        CalibrateBtn.IsEnabled = _board != null || AutoDetect;
        if (Watching)
        {
            RunBtn.Content = "⏸   Stop watching";
            RunBtn.Background = new SolidColorBrush(Color.FromRgb(70, 70, 78));
            RunBtn.BorderBrush = RunBtn.Background;
        }
        else
        {
            RunBtn.Content = "▶   Start watching";
            RunBtn.ClearValue(BackgroundProperty);
            RunBtn.ClearValue(BorderBrushProperty);
        }
    }

    private void StartWatching()
    {
        if (_board == null || _calibration == null) return;
        StopWatching();
        lock (_tracker)
        {
            _tracker.Reset(keepMemory: true);
            _tracker.WhiteAtBottom = PlayerIsWhite;
            _tracker.AssumedSideToMove = PlayerIsWhite ? Piece.White : Piece.Black;
            _tracker.WatchdogEnabled = WatchdogSwitch.IsChecked == true;
        }
        _scanCts = new CancellationTokenSource();
        UpdateRunButton();
        SetState(RunState.Watching, "Watching");
        SetStatus("Watching the board…");
        if (OverlaySwitch.IsChecked == true) ShowOverlay();
        _ = ScanLoopAsync(_scanCts.Token);
    }

    private void StopWatching()
    {
        _scanCts?.Cancel();
        _scanCts = null;
        _analysisCts?.Cancel();
        _overlay?.Hide();
        UpdateRunButton();
        SetState(RunState.Idle, "Idle");
    }

    private async Task ScanLoopAsync(CancellationToken ct)
    {
        var sw = new Stopwatch();
        var calibration = _calibration!;
        int frame = 0, missing = 0;

        while (!ct.IsCancellationRequested)
        {
            sw.Restart();
            var board = _board!.Value;
            bool checkBoard = ++frame % 10 == 0;
            TrackerUpdate update;
            bool stillThere = true;
            try
            {
                (update, stillThere) = await Task.Run(() =>
                {
                    var (img, rel) = CaptureBoard(board);
                    bool there = !checkBoard || BoardFinder.LooksLikeBoard(img, rel);
                    var detection = calibration.Detect(img, rel);
                    lock (_tracker) return (_tracker.Update(detection), there);
                }, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                SetStatus($"Screen capture problem: {ex.Message}");
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                continue;
            }

            if (ct.IsCancellationRequested) break;
            HandleUpdate(update);
            UpdateWatchdogText();

            if (checkBoard)
            {
                missing = stillThere ? 0 : missing + 1;
                if (missing >= 2)
                {
                    if (AutoDetect)
                    {
                        if (!await FindBoardAsync(userAsked: false))
                        {
                            SetState(RunState.Warning, "No board");
                            SetStatus("Can't see the board — is it covered, scrolled away or minimised?");
                        }
                    }
                    else
                    {
                        SetState(RunState.Warning, "No board");
                        SetStatus("The board seems to have moved — click Select board again.");
                    }
                    missing = 0;
                }
            }

            int wait = Math.Max(30, ScanIntervalMs - (int)sw.ElapsedMilliseconds);
            try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private void UpdateWatchdogText()
    {
        if (WatchdogSwitch.IsChecked != true) { WatchdogText.Text = ""; return; }
        long last; string status;
        lock (_tracker) { last = _tracker.LastAuditMs; status = _tracker.WatchdogStatus; }
        if (last < 0) { WatchdogText.Text = "🛡 watchdog ready"; return; }
        long ago = Math.Max(0, (Environment.TickCount64 - last) / 1000);
        WatchdogText.Text = $"🛡 {status} · {ago}s ago";
    }

    private void WatchdogSwitch_Click(object sender, RoutedEventArgs e)
    {
        lock (_tracker) _tracker.WatchdogEnabled = WatchdogSwitch.IsChecked == true;
        UpdateWatchdogText();
    }

    private void HandleUpdate(TrackerUpdate u)
    {
        switch (u.Event)
        {
            case TrackerEvent.None:
                if (OverlapsBoard())
                {
                    SetState(RunState.Warning, "Covered");
                    SetStatus("⚠ This window is covering the board — move it aside.");
                }
                else
                {
                    SetState(RunState.Watching, "Watching");
                    if (!string.IsNullOrEmpty(u.Message)) SetStatus(u.Message);
                }
                return;

            case TrackerEvent.OrientationFlipped:
                SetPlayerSide(_tracker.WhiteAtBottom);
                SetStatus(u.Message);
                return;

            case TrackerEvent.LostTrack:
                SetState(RunState.Warning, "Lost track");
                SetStatus(u.Message);
                return;

            case TrackerEvent.Corrected when u.Position == null:
                SetState(RunState.Warning, "Re-reading");
                SetStatus("🛡 " + u.Message);
                return;
        }

        if (u.Position != null)
        {
            SetState(RunState.Watching, "Watching");
            SetStatus(u.Event == TrackerEvent.Corrected ? "🛡 " + u.Message : u.Message);
            ShowPosition(u.Position);
        }
    }

    private void FlipTurn_Click(object sender, RoutedEventArgs e)
    {
        Position? p;
        lock (_tracker) p = _tracker.FlipSideToMove();
        if (p == null) return;
        if (_shownPosition != null && p.SideToMove == _shownPosition.SideToMove)
        {
            SetStatus("Can't flip the turn: the other side would be giving check.");
            return;
        }
        SetStatus($"Turn set to {(p.SideToMove == Piece.White ? "White" : "Black")}.");
        ShowPosition(p);
    }

    private void Side_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressSideEvent) return;
        lock (_tracker)
        {
            _tracker.Reset();
            _tracker.WhiteAtBottom = PlayerIsWhite;
            _tracker.AssumedSideToMove = PlayerIsWhite ? Piece.White : Piece.Black;
        }
        Redraw();
        UpdateTurnBanner();
    }

    private void SetPlayerSide(bool white)
    {
        _suppressSideEvent = true;
        WhiteRadio.IsChecked = white;
        BlackRadio.IsChecked = !white;
        _suppressSideEvent = false;
        lock (_tracker)
        {
            _tracker.WhiteAtBottom = white;
            _tracker.AssumedSideToMove = white ? Piece.White : Piece.Black;
        }
        Redraw();
        UpdateTurnBanner();
    }

    private void ShowPosition(Position pos)
    {
        _shownPosition = pos;
        _shownAnalysis = null;
        FenBox.Text = pos.ToFen();
        FlipTurnBtn.IsEnabled = true;
        string history = Notation.GameText(pos);
        HistoryText.Text = history.Length > 0 ? history : "—";
        Redraw();
        UpdateTurnBanner();
        StartAnalysis(pos);
    }

    private bool IsMyTurn(Position pos) => (pos.SideToMove == Piece.White) == PlayerIsWhite;

    private async void StartAnalysis(Position pos)
    {
        _analysisCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analysisCts = cts;
        _shownDepth = 0;
        MovesList.ItemsSource = null;
        DepthText.Text = "";

        var legal = pos.LegalMoves();
        if (legal.Count == 0)
        {
            bool mate = pos.InCheck();
            SuggestionTitle.Text = mate ? "CHECKMATE" : "STALEMATE";
            NoMovesText.Text = mate
                ? (IsMyTurn(pos) ? "You've been checkmated." : "Checkmate — you win!")
                : "Draw by stalemate.";
            NoMovesText.Visibility = Visibility.Visible;
            SetEval(pos, null);
            return;
        }

        bool mine = IsMyTurn(pos);
        SuggestionTitle.Text = mine ? "YOUR BEST MOVES" : "OPPONENT'S BEST MOVES";
        if (!mine && OpponentSwitch.IsChecked != true)
        {
            NoMovesText.Text = "Waiting for your opponent…";
            NoMovesText.Visibility = Visibility.Visible;
            return;
        }

        NoMovesText.Text = "Thinking…";
        NoMovesText.Visibility = Visibility.Visible;

        var progress = new Progress<AnalysisResult>(r =>
        {
            if (_analysisCts == cts && !cts.IsCancellationRequested) ShowAnalysis(pos, r);
        });

        try
        {
            var result = await _engine.AnalyzeAsync(pos, new AnalysisOptions(3, ThinkMs), progress, cts.Token);
            if (_analysisCts == cts && !cts.IsCancellationRequested) ShowAnalysis(pos, result);
        }
        catch (Exception ex)
        {
            if (_analysisCts == cts) SetStatus($"Engine error: {ex.Message}");
        }
    }

    private void ShowAnalysis(Position pos, AnalysisResult r)
    {
        if (r.Lines.Count == 0) return;
        if (!r.IsFinal && r.Depth < _shownDepth) return;
        _shownDepth = r.Depth;
        _shownAnalysis = r;

        bool mine = IsMyTurn(pos);
        var palette = mine ? MyArrows : TheirArrows;
        int playerSign = mine ? 1 : -1;
        var items = new List<MoveItem>();
        for (int i = 0; i < r.Lines.Count; i++)
        {
            var line = r.Lines[i];
            var (score, brush) = FormatScore(line, playerSign);
            items.Add(new MoveItem(line.San, string.Join(" ", line.PvSan.Skip(1).Take(6)), score,
                palette[Math.Min(i, palette.Length - 1)], brush));
        }

        MovesList.ItemsSource = items;
        NoMovesText.Visibility = Visibility.Collapsed;
        DepthText.Text = $"depth {r.Depth} · {r.Nodes / 1000:N0}k nodes{(r.IsFinal ? "" : " · thinking…")}";
        SetEval(pos, r.Lines[0]);
        Redraw();
    }

    private static (string text, Brush brush) FormatScore(AnalysisLine line, int playerSign)
    {
        if (line.MateIn is int mate)
        {
            int forPlayer = mate * playerSign;
            return forPlayer > 0 ? ($"M{forPlayer}", GoodBrush) : ($"-M{-forPlayer}", BadBrush);
        }
        double pawns = line.ScoreCp * playerSign / 100.0;
        var b = pawns > 0.3 ? GoodBrush : pawns < -0.3 ? BadBrush : NeutralBrush;
        return ((pawns >= 0 ? "+" : "") + pawns.ToString("F2"), b);
    }

    private void UpdateTurnBanner()
    {
        var p = _shownPosition;
        if (p == null)
        {
            TurnText.Text = $"You're {(PlayerIsWhite ? "White" : "Black")} — start watching to read the board";
            TurnSubText.Visibility = Visibility.Collapsed;
            TurnBanner.Background = NeutralBanner;
            return;
        }

        bool certain;
        lock (_tracker) certain = _tracker.SideToMoveCertain;
        bool mine = IsMyTurn(p);
        TurnText.Text = mine ? "Your move" : "Opponent's move";
        TurnBanner.Background = mine ? MyTurnBanner : NeutralBanner;

        var last = p.LastMove;
        string sub = "";
        if (!last.IsNull)
        {
            var before = p.Clone();
            before.UnmakeMove();
            sub = $"{(before.SideToMove == Piece.White ? "White" : "Black")} played {Notation.ToSan(before, last)}";
        }
        if (!certain) sub = (sub.Length > 0 ? sub + " · " : "") + "turn guessed — press Flip turn if wrong";
        TurnSubText.Text = sub;
        TurnSubText.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetEval(Position? pos, AnalysisLine? best)
    {
        double whiteShare = 0.5;
        string text = "";
        if (pos != null && best != null)
        {
            int sign = pos.SideToMove == Piece.White ? 1 : -1;
            if (best.MateIn is int mate)
            {
                bool whiteMates = mate * sign > 0;
                whiteShare = whiteMates ? 1 : 0;
                text = $"Mate in {Math.Abs(mate)} for {(whiteMates ? "White" : "Black")}";
            }
            else
            {
                double cpWhite = best.ScoreCp * sign;
                whiteShare = 1 / (1 + Math.Pow(10, -cpWhite / 400.0));
                double forPlayer = (PlayerIsWhite ? cpWhite : -cpWhite) / 100.0;
                text = Math.Abs(forPlayer) < 0.3 ? "About equal"
                     : $"You're {(forPlayer > 0 ? "better" : "worse")} by {Math.Abs(forPlayer):F1} pawns";
            }
        }
        else if (pos != null && pos.LegalMoves().Count == 0 && pos.InCheck())
        {
            whiteShare = pos.SideToMove == Piece.White ? 0 : 1;
            text = "Checkmate";
        }

        whiteShare = Math.Clamp(whiteShare, 0.02, 0.98);
        bool whiteBottom = BoardWhiteAtBottom();
        double bottom = whiteBottom ? whiteShare : 1 - whiteShare;
        EvalTopRow.Height = new GridLength(1 - bottom, GridUnitType.Star);
        EvalBottomRow.Height = new GridLength(bottom, GridUnitType.Star);
        EvalTop.Background = whiteBottom ? EvalBlack : EvalWhite;
        EvalBottom.Background = whiteBottom ? EvalWhite : EvalBlack;
        EvalText.Text = text;
    }

    private void OverlaySwitch_Click(object sender, RoutedEventArgs e)
    {
        if (OverlaySwitch.IsChecked == true)
        {
            if (Watching) ShowOverlay();
            else SetStatus("Arrows will appear on the board when you start watching.");
        }
        else
        {
            _overlay?.Hide();
        }
    }

    private void ShowOverlay()
    {
        if (_board is not { } board) return;
        if (_overlay == null)
        {
            _overlay = new BoardOverlay();
            _overlay.Show();
            if (!_overlay.HiddenFromCapture)
            {
                _overlay.Close();
                _overlay = null;
                OverlaySwitch.IsChecked = false;
                MessageBox.Show(this, "Drawing on the board needs Windows 10 (version 2004) or newer. " +
                                      "The arrows on the preview board still work.",
                    "Chess Assistant", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        _overlay.SetBounds(ToScreenRect(board));
        _overlay.Show();
        UpdateOverlay();
    }

    private void UpdateOverlay()
    {
        if (_overlay == null || !_overlay.IsVisible) return;
        var arrows = new List<OverlayArrow>();
        var pos = _shownPosition;
        var r = _shownAnalysis;
        if (pos != null && r != null)
        {
            bool mine = IsMyTurn(pos);
            bool whiteBottom = BoardWhiteAtBottom();
            int count = mine ? r.Lines.Count : Math.Min(1, r.Lines.Count);
            var palette = mine ? MyArrows : TheirArrows;
            for (int i = 0; i < count; i++)
            {
                var m = r.Lines[i].Move;
                arrows.Add(new OverlayArrow(
                    Calibration.BoardToScreen(m.From, whiteBottom),
                    Calibration.BoardToScreen(m.To, whiteBottom),
                    palette[Math.Min(i, palette.Length - 1)],
                    i == 0 ? 0.2 : 0.14));
            }
        }
        _overlay.SetArrows(arrows);
    }

    private void ThinkSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThinkText != null) ThinkText.Text = $"{ThinkSlider.Value:F1} s";
    }

    private void Engine_Checked(object sender, RoutedEventArgs e)
    {
        if (StockfishRadio == null) return;
        _engine = StockfishRadio.IsChecked == true && _external != null ? _external : _builtIn;
        if (IsLoaded && _shownPosition != null) StartAnalysis(_shownPosition);
    }

    private void OpponentSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_shownPosition != null) StartAnalysis(_shownPosition);
    }

    private void FenToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = FenCard.Visibility != Visibility.Visible;
        FenCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FenToggle.Content = show ? "Position / FEN  ▴" : "Position / FEN  ▾";
    }

    private void ApplyFen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var pos = Position.FromFen(FenBox.Text);
            if (pos.InCheck(pos.SideToMove ^ 1))
                throw new FormatException("the side that isn't to move is in check");
            lock (_tracker) _tracker.SetPosition(pos);
            SetStatus("Position set by hand.");
            ShowPosition(pos);
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, $"That FEN isn't valid: {ex.Message}", "Chess Assistant",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void CopyFen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(FenBox.Text);
            SetStatus("FEN copied.");
        }
        catch (Exception ex)
        {
            SetStatus($"Couldn't copy: {ex.Message}");
        }
    }

    private static readonly Brush LightSquare = Frozen(Color.FromRgb(240, 217, 181));
    private static readonly Brush DarkSquare = Frozen(Color.FromRgb(181, 136, 99));
    private static readonly Brush LastMoveBrush = Frozen(Color.FromArgb(110, 155, 199, 0));
    private static readonly Brush CheckBrush = Frozen(Color.FromArgb(150, 230, 40, 40));
    private static readonly Brush GoodBrush = Frozen(Color.FromRgb(78, 201, 140));
    private static readonly Brush BadBrush = Frozen(Color.FromRgb(240, 100, 100));
    private static readonly Brush NeutralBrush = Frozen(Color.FromRgb(200, 200, 200));
    private static readonly Brush WarnBrush = Frozen(Color.FromRgb(241, 196, 15));
    private static readonly Brush IdleBrush = Frozen(Color.FromRgb(119, 119, 119));
    private static readonly Brush MyTurnBanner = Frozen(Color.FromRgb(31, 92, 60));
    private static readonly Brush NeutralBanner = Frozen(Color.FromRgb(45, 45, 49));
    private static readonly Brush EvalWhite = Frozen(Color.FromRgb(242, 242, 242));
    private static readonly Brush EvalBlack = Frozen(Color.FromRgb(59, 59, 63));
    private static readonly Brush[] MyArrows =
    {
        Frozen(Color.FromArgb(225, 39, 174, 96)),
        Frozen(Color.FromArgb(195, 52, 152, 219)),
        Frozen(Color.FromArgb(175, 243, 156, 18)),
    };
    private static readonly Brush[] TheirArrows =
    {
        Frozen(Color.FromArgb(210, 231, 76, 60)),
        Frozen(Color.FromArgb(170, 236, 112, 99)),
        Frozen(Color.FromArgb(140, 241, 148, 138)),
    };
    private static readonly FontFamily PieceFont = new("Segoe UI Symbol");

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private void SetState(RunState state, string text)
    {
        StateText.Text = text;
        StateDot.Fill = state switch
        {
            RunState.Watching => GoodBrush,
            RunState.Warning => WarnBrush,
            _ => IdleBrush,
        };
    }

    private bool BoardWhiteAtBottom()
    {
        if (!Watching) return PlayerIsWhite;
        lock (_tracker) return _tracker.WhiteAtBottom;
    }

    private void Redraw()
    {
        DrawBoard(_shownPosition ?? Position.Start(), _shownAnalysis);
        UpdateOverlay();
    }

    private void DrawBoard(Position pos, AnalysisResult? analysis)
    {
        const double sq = 50;
        bool whiteBottom = BoardWhiteAtBottom();

        BoardCanvas.Children.Clear();
        var last = pos.LastMove;
        int checkedKing = pos.InCheck() ? pos.KingSquare(pos.SideToMove) : -1;

        for (int s = 0; s < 64; s++)
        {
            int screen = Calibration.BoardToScreen(s, whiteBottom);
            double x = (screen % 8) * sq, y = (screen / 8) * sq;
            bool light = (Square.File(s) + Square.Rank(s)) % 2 == 1;
            AddRect(x, y, sq, light ? LightSquare : DarkSquare);
            if (!last.IsNull && (s == last.From || s == last.To)) AddRect(x, y, sq, LastMoveBrush);
            if (s == checkedKing) AddRect(x, y, sq, CheckBrush);

            if (screen % 8 == 0) AddLabel(((char)('1' + Square.Rank(s))).ToString(), x + 2, y + 1, light);
            if (screen / 8 == 7) AddLabel(((char)('a' + Square.File(s))).ToString(), x + sq - 9, y + sq - 15, light);

            int piece = pos.Board[s];
            if (piece != 0) AddPiece(piece, x, y, sq);
        }

        if (analysis != null)
        {
            var palette = IsMyTurn(pos) ? MyArrows : TheirArrows;
            for (int i = analysis.Lines.Count - 1; i >= 0; i--)
            {
                var m = analysis.Lines[i].Move;
                var from = ArrowDrawing.Center(Calibration.BoardToScreen(m.From, whiteBottom), 400);
                var to = ArrowDrawing.Center(Calibration.BoardToScreen(m.To, whiteBottom), 400);
                ArrowDrawing.Add(BoardCanvas, from, to, palette[Math.Min(i, palette.Length - 1)], i == 0 ? 10 : 7);
            }
        }
    }

    private void AddRect(double x, double y, double size, Brush fill)
    {
        var r = new System.Windows.Shapes.Rectangle { Width = size, Height = size, Fill = fill };
        Canvas.SetLeft(r, x);
        Canvas.SetTop(r, y);
        BoardCanvas.Children.Add(r);
    }

    private void AddLabel(string text, double x, double y, bool onLight)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = 10, FontWeight = FontWeights.SemiBold,
            Foreground = onLight ? DarkSquare : LightSquare,
        };
        Canvas.SetLeft(t, x);
        Canvas.SetTop(t, y);
        BoardCanvas.Children.Add(t);
    }

    private void AddPiece(int piece, double x, double y, double sq)
    {
        bool white = Piece.Color(piece) == Piece.White;
        int solid = Piece.Make(Piece.Type(piece), Piece.Black);
        void Glyph(string g, Brush brush)
        {
            var t = new TextBlock
            {
                Text = g, FontFamily = PieceFont, FontSize = sq * 0.8, Foreground = brush,
                Width = sq, Height = sq, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(t, x);
            Canvas.SetTop(t, y - sq * 0.06);
            BoardCanvas.Children.Add(t);
        }
        if (white)
        {
            Glyph(Piece.ToUnicode(solid), Brushes.White);
            Glyph(Piece.ToUnicode(piece), Brushes.Black);
        }
        else
        {
            Glyph(Piece.ToUnicode(solid), Brushes.Black);
        }
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        StopWatching();
        _overlay?.Close();
        _builtIn.Dispose();
        _external?.Dispose();
    }
}

public sealed record MoveItem(string San, string Pv, string Score, Brush RankBrush, Brush ScoreBrush);
