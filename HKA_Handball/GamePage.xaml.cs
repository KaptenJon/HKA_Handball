using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using HKA_Handball.Controls;
using HKA_Handball.Services;
using ControlsApplication = Microsoft.Maui.Controls.Application;
using G = Microsoft.Maui.Graphics;
using L = HKA_Handball.Services.Localization;
#if WINDOWS
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
#endif

namespace HKA_Handball;

public partial class GamePage : ContentPage
{
    const double TwoPlayerClusterInset = 182;
    const double HudBottomMargin = 12;

    readonly GameState _state;
    readonly GameDrawable _drawable;
    readonly IDispatcherTimer _timer;
    readonly SoundManager? _soundManager;
    readonly GameMode _gameMode;
    long _lastFrameTimestamp;
    double _accumulatedFrameSeconds;
    bool _leaveConfirmationActive;
#if WINDOWS
    HashSet<VirtualKey> _keysDown = new();
    UIElement? _winKeyTarget;
    bool _advanceHeld;
    bool _pauseKeyHeld;
#endif

    /// <summary>Parameterless constructor for XAML previewer. Sound effects are disabled.</summary>
    public GamePage() : this(GameMode.SinglePlayer, Difficulty.Medium, null, null, null) { }

    public GamePage(GameMode mode, Difficulty difficulty, SoundManager? soundManager,
        TeamColorOption? homeColors = null, TeamColorOption? awayColors = null)
    {
        _gameMode = mode;
        _soundManager = soundManager;
        _state = new GameState(mode, difficulty);

        InitializeComponent();
        foreach (var button in new[] { CameraButton, PauseButton, ResumeButton, NewMatchButton, MenuButton,
                     PassUpButton, PassDownButton, AwayPassUpButton, AwayPassDownButton,
                     SwitchDefenderButton, AwaySwitchDefenderButton })
            button.FlowDirection = L.TextDirection;
        StatusBadge.FlowDirection = L.TextDirection;
        MatchActionsPanel.FlowDirection = L.TextDirection;
        ApplyTeamControlAccents(homeColors, awayColors);
        _drawable = new GameDrawable(_state, homeColors, awayColors);
#if ANDROID
        _drawable.GetCanvasPixelSize = () => GameView.Handler?.PlatformView is Android.Views.View view
            ? new Size(view.Width, view.Height) : default;
#endif
        GameView.Drawable = _drawable;
        UpdateCameraButtonText();

        _state.GameEvent += OnGameEvent;
        _state.InputResetRequested += ResetInputState;

        SizeChanged += (_, __) => LayoutTouchControls();

        Joystick.ValueChanged += (_, p) =>
        {
            const double maxSpeed = 110;
            _state.ActiveMoveInput = new Point(p.X * maxSpeed, p.Y * maxSpeed);
        };

        Joystick2.ValueChanged += (_, p) =>
        {
            const double maxSpeed = 110;
            _state.AwayActiveMoveInput = new Point(p.X * maxSpeed, p.Y * maxSpeed);
        };

        // Wire up goal-aim views: tapping on the mini goal aims and fires a shot
        HomeGoalAim.ShotAimed += (_, aimX) => _state.QueueShootAt(aimX);
        AwayGoalAim.ShotAimed += (_, aimX) => _state.AwayQueueShootAt(aimX);

        if (mode == GameMode.TwoPlayerLocal)
        {
            // In two-player mode, each player's controls must be on the same side:
            // Player 1 (home) on the left, Player 2 (away) on the right.
            Player1Buttons.HorizontalOptions = LayoutOptions.Start;
            Player1Buttons.Margin = new Microsoft.Maui.Thickness(TwoPlayerClusterInset, 0, 0, HudBottomMargin);

            Player2Buttons.HorizontalOptions = LayoutOptions.End;
            Player2Buttons.Margin = new Microsoft.Maui.Thickness(0, 0, TwoPlayerClusterInset, HudBottomMargin);

            Joystick2Panel.Margin = new Microsoft.Maui.Thickness(0, 0, HudBottomMargin, HudBottomMargin);
        }

#if WINDOWS
        Loaded += (_, __) =>
        {
            // Attach keyboard handlers to the Window content root so key events
            // are received regardless of which child control has focus.
            var nativeWindow = (ControlsApplication.Current?.Windows.FirstOrDefault()
                ?.Handler?.PlatformView as Microsoft.UI.Xaml.Window);
            if (nativeWindow?.Content is UIElement root)
            {
                _winKeyTarget = root;
                root.KeyDown += OnWinKeyDown;
                root.KeyUp += OnWinKeyUp;
            }
        };
#endif

        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += OnTimerTick;
        _timer.Start();
    }

    // Tint each player's control cluster with their team colour so it is obvious who controls what.
    void ApplyTeamControlAccents(TeamColorOption? homeColors, TeamColorOption? awayColors)
    {
        if (homeColors is not null)
        {
            var home = Color.FromArgb(homeColors.Light);
            JoystickPanel.Stroke = Player1Buttons.Stroke = home;
            JoystickPanel.StrokeThickness = Player1Buttons.StrokeThickness = 2;
        }
        if (awayColors is not null)
        {
            var away = Color.FromArgb(awayColors.Light);
            Joystick2Panel.Stroke = Player2Buttons.Stroke = away;
            Joystick2Panel.StrokeThickness = Player2Buttons.StrokeThickness = 2;
        }
    }

    void LayoutTouchControls()
    {
        if (Width <= 0 || Height <= 0) return;
        bool narrowHud = Width < 560;
        double joystickSize = Width < 760 || Height < 420 ? 88 : 112;
        double actionWidth = Width < 640 ? 172 : 196;
        if (_gameMode == GameMode.TwoPlayerLocal && Width >= 512)
            actionWidth = Math.Clamp(Width / 2 - joystickSize - 44, 136, 196);
        Joystick.WidthRequest = Joystick.HeightRequest = joystickSize;
        Joystick2.WidthRequest = Joystick2.HeightRequest = joystickSize;
        Player1Buttons.WidthRequest = Player2Buttons.WidthRequest = actionWidth;
        bool compact = Height < 420;
        float courtTopInset = narrowHud ? 178 : _gameMode == GameMode.SinglePlayer ? 88 : 112;
        CameraButton.Margin = PauseButton.Margin = new Microsoft.Maui.Thickness(8, narrowHud ? 88 : 8, 8, 0);
        CameraButton.MaximumWidthRequest = PauseButton.MaximumWidthRequest = Math.Max(0, Width / 2 - 20);
        double controlOverhead = 44 + (compact ? 4 + 12 : 6 + 16) + 16;
        double maxGoalHeight = compact
            ? Math.Clamp(Height - courtTopInset - controlOverhead - Math.Max(90, Height * 0.32), 72, 110)
            : 136;
        double goalHeight = Math.Clamp((actionWidth - (compact ? 12 : 16) - 8) * 2 / 3 + 22, 72, maxGoalHeight);
        HomeGoalAim.HeightRequest = AwayGoalAim.HeightRequest = goalHeight;
        Player1Buttons.Padding = Player2Buttons.Padding = new Microsoft.Maui.Thickness(compact ? 6 : 8);
        Player1ButtonsGrid.RowSpacing = Player2ButtonsGrid.RowSpacing = compact ? 4 : 6;
        PassUpButton.HeightRequest = PassDownButton.HeightRequest =
            AwayPassUpButton.HeightRequest = AwayPassDownButton.HeightRequest = 44;
        bool compactLocal = _gameMode == GameMode.TwoPlayerLocal && Width < 760;
        PassUpButton.MinimumWidthRequest = PassDownButton.MinimumWidthRequest =
            AwayPassUpButton.MinimumWidthRequest = AwayPassDownButton.MinimumWidthRequest = compactLocal ? 56 : 76;
        PassUpButton.FontSize = PassDownButton.FontSize =
            AwayPassUpButton.FontSize = AwayPassDownButton.FontSize = compactLocal ? 12 : 14;
        PassUpButton.Padding = PassDownButton.Padding =
            AwayPassUpButton.Padding = AwayPassDownButton.Padding = new Microsoft.Maui.Thickness(6, 0);
        _drawable.CourtTopInset = courtTopInset;
        if (_gameMode == GameMode.SinglePlayer && !narrowHud)
        {
            StatusBadge.VerticalOptions = LayoutOptions.End;
            StatusBadge.Margin = new Microsoft.Maui.Thickness(joystickSize + 36, 0, actionWidth + 36, 20);
        }
        else
        {
            StatusBadge.VerticalOptions = LayoutOptions.Start;
            StatusBadge.Margin = new Microsoft.Maui.Thickness(12, narrowHud ? 136 : 88, 12, 0);
        }
        StatusBadge.MaximumWidthRequest = Math.Max(0, Width - 32);
        MatchActionsPanel.MaximumWidthRequest = Math.Max(0, Width - 24);
        if (_gameMode == GameMode.TwoPlayerLocal)
        {
            bool stacked = Width < 512;
            double inset = stacked ? HudBottomMargin : joystickSize + 32;
            Player1Buttons.Margin = new Microsoft.Maui.Thickness(inset, 0, 0, HudBottomMargin);
            Player2Buttons.Margin = new Microsoft.Maui.Thickness(0, 0, inset, HudBottomMargin);
            double stackedJoystickInset = goalHeight + controlOverhead + HudBottomMargin;
            JoystickPanel.Margin = new Microsoft.Maui.Thickness(HudBottomMargin, 0, 0,
                stacked ? stackedJoystickInset : HudBottomMargin);
            Joystick2Panel.Margin = new Microsoft.Maui.Thickness(0, 0, HudBottomMargin,
                stacked ? stackedJoystickInset : HudBottomMargin);
        }
        UpdateCameraButtonText();
        GameView.Invalidate();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_leaveConfirmationActive)
            return true;

        if (!_state.IsPaused && !_state.IsMatchOver)
        {
            _soundManager?.StopAll();
            ResetInputState();
            _state.IsPaused = true;
            UpdateMatchActions();
            GameView.Invalidate();
            return true;
        }

        _ = ConfirmLeaveMatchAsync();
        return true;
    }

    async Task ConfirmLeaveMatchAsync()
    {
        if (_leaveConfirmationActive) return;
        _leaveConfirmationActive = true;
        try
        {
            string message = L.Text(_state.IsMatchOver ? "LeaveFinished" : "LeaveInProgress");
            bool leave = await DisplayAlertAsync(L.Text("LeaveTitle"), message, L.Text("Leave"), L.Text("Stay"), L.TextDirection);
            if (leave && Navigation.NavigationStack.Count > 1)
                await Navigation.PopAsync();
        }
        finally
        {
            _leaveConfirmationActive = false;
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is Android.App.Activity activity)
            activity.RequestedOrientation = Android.Content.PM.ScreenOrientation.SensorLandscape;
#endif
        ResetInputState();
        if (!_timer.IsRunning)
            _timer.Start();

        // Subscribe to window lifecycle to auto-pause when minimized
        if (Window is not null)
        {
            Window.Stopped += OnWindowStopped;
            Window.Resumed += OnWindowResumed;
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _soundManager?.StopAll();
        ResetInputState();
        _timer.Stop();

        if (Window is not null)
        {
            Window.Stopped -= OnWindowStopped;
            Window.Resumed -= OnWindowResumed;
        }
#if WINDOWS
        _pauseKeyHeld = false;
        if (_winKeyTarget is not null)
        {
            _winKeyTarget.KeyDown -= OnWinKeyDown;
            _winKeyTarget.KeyUp -= OnWinKeyUp;
            _winKeyTarget = null;
        }
#endif
    }

    void ResetInputState()
    {
        _state.ResetInputState();
        _lastFrameTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        _accumulatedFrameSeconds = 0;
        Joystick.Reset();
        Joystick2.Reset();
#if WINDOWS
        _keysDown.Clear();
        _advanceHeld = false;
#endif
    }

    void OnWindowStopped(object? sender, EventArgs e)
    {
        _soundManager?.StopAll();
        ResetInputState();
#if WINDOWS
        _pauseKeyHeld = false;
#endif
        // Auto-pause when the app goes to background (minimized)
        if (!_state.IsMatchOver && !_state.IsHalfTime)
            _state.IsPaused = true;
    }

    void OnWindowResumed(object? sender, EventArgs e)
    {
        ResetInputState();
        // Don't auto-resume — let the user tap to resume
    }

    void OnTimerTick(object? sender, EventArgs e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsed = _lastFrameTimestamp == 0 ? GameState.SimulationStepSeconds
            : (double)(now - _lastFrameTimestamp) / System.Diagnostics.Stopwatch.Frequency;
        _lastFrameTimestamp = now;
        if (_state.IsPaused)
        {
            UpdateMatchActions();
            _accumulatedFrameSeconds = 0;
            // Hide all controls while paused
            PassUpButton.IsVisible = false;
            PassDownButton.IsVisible = false;
            HomeGoalAim.IsVisible = false;
            SwitchDefenderButton.IsVisible = false;
            Player1Buttons.IsVisible = false;
            JoystickPanel.IsVisible = false;
            if (_gameMode == GameMode.TwoPlayerLocal)
            {
                AwayPassUpButton.IsVisible = false;
                AwayPassDownButton.IsVisible = false;
                AwayGoalAim.IsVisible = false;
                AwaySwitchDefenderButton.IsVisible = false;
                Joystick2Panel.IsVisible = false;
                Player2Buttons.IsVisible = false;
            }
            StatusLabel.Text = "";
            StatusBadge.IsVisible = false;
            GameView.Invalidate();
            return;
        }

        // Advance boost from joystick (X > 0.5) or keyboard (Space on Windows)
        var jv = Joystick.Value;
        bool advanceKeyboard = false;
#if WINDOWS
        advanceKeyboard = _advanceHeld;
#endif
        if (jv.X > 0.5 || advanceKeyboard)
            _state.AdvanceHeld();
        else
            _state.AdvanceReleased();

        // Player 2 advance boost from joystick2 (X < -0.5 = forward for away team)
        if (_gameMode == GameMode.TwoPlayerLocal)
        {
            var jv2 = Joystick2.Value;
            if (jv2.X < -0.5)
                _state.AwayAdvanceHeld();
            else
                _state.AwayAdvanceReleased();
        }

        // Refresh the controls from the new state, including half/full-time transitions.
        _accumulatedFrameSeconds += Math.Min(elapsed, 0.096);
        while (_accumulatedFrameSeconds >= GameState.SimulationStepSeconds)
        {
            _accumulatedFrameSeconds -= GameState.SimulationStepSeconds;
            _state.Update(GameState.SimulationStepSeconds);
        }
        UpdateMatchActions();

        var defending = _state.IsHomeDefending;
        bool awayAttacking = _state.BallOwnerType == BallOwnershipType.Opponent;
        bool controlsActive = !_state.IsMatchOver
            && !_state.IsHalfTime
            && !_state.IsGoalCelebration
            && !_state.IsRestartingAfterGoal;
        bool restartPaused = _state.IsRestartPaused;

        // Player 1 controls — goal aim stays visible during shot to show GK diving
        PassUpButton.IsVisible = !defending && controlsActive;
        PassDownButton.IsVisible = !defending && controlsActive;
        HomeGoalAim.IsVisible = (!defending || _state.IsShootActive) && controlsActive;
        SwitchDefenderButton.IsVisible = defending && !_state.IsShootActive && controlsActive;
        Player1Buttons.IsVisible = controlsActive;
        JoystickPanel.IsVisible = controlsActive;
        PassUpButton.IsEnabled = !restartPaused;
        PassDownButton.IsEnabled = !restartPaused;
        HomeGoalAim.IsEnabled = !restartPaused;
        SwitchDefenderButton.IsEnabled = !restartPaused;

        // Update home goal-aim view: show away GK position (home attacks right goal)
        HomeGoalAim.GoalkeeperNormalizedX = _state.GetAwayGkNormalizedX();
        HomeGoalAim.GoalkeeperJerseyColor = _drawable.GetAwayGkColor();
        HomeGoalAim.GoalColor = _drawable.GetAwayColor();
        HomeGoalAim.ShowShotInProgress = _state.IsShootActive;
        if (_state.IsShootActive)
            HomeGoalAim.ShotAimNormalizedX = _state.GetShootAimNormalizedX();
        HomeGoalAim.InvalidateView();

        // Player 2 controls (two-player mode only)
        if (_gameMode == GameMode.TwoPlayerLocal)
        {
            bool awayDefending = !awayAttacking && !_state.IsMatchOver;
            AwayPassUpButton.IsVisible = awayAttacking && controlsActive;
            AwayPassDownButton.IsVisible = awayAttacking && controlsActive;
            AwayGoalAim.IsVisible = (awayAttacking || _state.IsAwayShootActive) && controlsActive;
            AwaySwitchDefenderButton.IsVisible = awayDefending && !_state.IsAwayShootActive && controlsActive;
            Joystick2Panel.IsVisible = controlsActive;
            Player2Buttons.IsVisible = controlsActive;
            AwayPassUpButton.IsEnabled = !restartPaused;
            AwayPassDownButton.IsEnabled = !restartPaused;
            AwayGoalAim.IsEnabled = !restartPaused;
            AwaySwitchDefenderButton.IsEnabled = !restartPaused;

            // Update away goal-aim view: show home GK position (away attacks left goal)
            AwayGoalAim.GoalkeeperNormalizedX = _state.GetHomeGkNormalizedX();
            AwayGoalAim.GoalkeeperJerseyColor = _drawable.GetHomeGkColor();
            AwayGoalAim.GoalColor = _drawable.GetHomeColor();
            AwayGoalAim.ShowShotInProgress = _state.IsAwayShootActive;
            if (_state.IsAwayShootActive)
                AwayGoalAim.ShotAimNormalizedX = _state.GetAwayShootAimNormalizedX();
            AwayGoalAim.InvalidateView();
        }

        string status = _state.StatusText;
        string notification = GetMatchNotification(status);
        StatusLabel.Text = notification;
        // Highlight warnings (passive-play etc.) in amber so they read as an alert, not just info.
        StatusLabel.TextColor = status.StartsWith('⚠') ? Colors.Orange : Color.FromArgb("#F4F4F4");
        StatusAccent.Color = _state.PassivePlayWarningActive
            ? Colors.Orange
            : _state.IsGoalCelebration
                ? Colors.Gold
                : _state.IsRestartingAfterGoal
                    ? Colors.CornflowerBlue
                    : Color.FromArgb("#66FFFFFF");
        StatusBadge.IsVisible = !string.IsNullOrWhiteSpace(notification) && !_state.IsMatchOver && !_state.IsHalfTime;
        GameView.Invalidate();
    }

    static string GetMatchNotification(string status)
    {
        if (status.StartsWith("Boll:", StringComparison.Ordinal)
            || status.StartsWith("Försvarar med #", StringComparison.Ordinal)
            || status.StartsWith("Försvarare #", StringComparison.Ordinal)
            || status.StartsWith("Borta #", StringComparison.Ordinal)
            || status.StartsWith("Borta försvarare #", StringComparison.Ordinal))
            return "";

        // Core emits invariant Swedish status IDs; never feed translated text back into gameplay.
        string? key = status switch
        {
            "MÅL! 🎉" => "StatusHomeGoal",
            "Borta gör mål!" => "StatusAwayGoal",
            "STRAFFMÅL! 🎉" => "StatusHomePenaltyGoal",
            "Borta straffmål!" => "StatusAwayPenaltyGoal",
            "Boll upptagen - passa/skjut inom 3 steg" => "StatusPickedUpBall",
            "HALVTID" => "HalfTime",
            "SLUTSIGNAL" => "FullTime",
            "Seger!" => "Win",
            "Förlust" => "Loss",
            "Oavgjort" => "Draw",
            "Passivt spel: motståndarboll" => "StatusPassiveAwayBall",
            "Passivt spel: hemmaboll" => "StatusPassiveHomeBall",
            "⚠ Passivt spel - skjut!" => "StatusPassiveShoot",
            "⚠ Passivt spel - avsluta!" => "StatusPassiveFinish",
            "Spelare utvisad: motståndarboll" => "StatusSuspendedTurnover",
            "Målgård: motståndarboll" => "StatusGoalAreaTurnover",
            "Passbrytning!" => "StatusPassIntercepted",
            "Målvaktsräddning!" or "Målvaktsräddning" => "StatusSave",
            "Brytning av försvarare!" or "Brytning av försvarare" => "StatusDefenderInterception",
            "Skott utanför" => "StatusShotWide",
            "Avkast" => "StatusThrowOff",
            "Straffskytte - Hemma" => "StatusPenaltyHome",
            "Straffskytte - Borta" => "StatusPenaltyAway",
            "Frikast - Hemma startar" => "StatusFreeThrowHome",
            "Frikast - Borta startar" => "StatusFreeThrowAway",
            "Frikast" => "StatusFreeThrow",
            "7-meterstraff + 2 min utvisning!" or "7m + 2 min utvisning!" => "StatusPenaltySuspension",
            "2 min utvisning + frikast!" => "StatusSuspensionFreeThrow",
            "Frikast - snabbt uppspel!" => "StatusQuickFreeThrow",
            "Tappad boll: motståndarboll" => "StatusLostBall",
            "Boll vunnen!" => "StatusWonBall",
            "Avkast - Andra halvlek" => "StatusSecondHalfThrowOff",
            "Avkast - Ny match!" => "StatusNewMatchThrowOff",
            "7-meterstraff! Hemma skjuter" => "StatusSevenMeterHome",
            "7-meterstraff! Borta skjuter" => "StatusSevenMeterAway",
            "Straffskytte: Målvaktsräddning!" => "StatusPenaltySave",
            "Straff missat" => "StatusPenaltyMiss",
            _ => null
        };
        if (key is not null) return L.Text(key);

        const string separator = " - frikast ";
        int split = status.IndexOf(separator, StringComparison.Ordinal);
        if (split < 0) return ""; // Continuous actions and possession changes remain intentionally silent.
        string? violation = status[..split] switch
        {
            "Dubbelstuds" => "StatusDoubleDribble",
            "3 steg" => "StatusThreeSteps",
            "Hållen boll i 3 sekunder" => "StatusHeldBall",
            _ => null
        };
        string? restart = status[(split + separator.Length)..] switch
        {
            "Hemma" => "StatusViolationFreeThrowHome",
            "Borta" => "StatusViolationFreeThrowAway",
            _ => null
        };
        return violation is not null && restart is not null ? L.Format(restart, L.Text(violation)) : "";
    }

    void OnTapped(object? sender, TappedEventArgs e)
    {
        if (_state.IsMatchOver || _leaveConfirmationActive) return;
        var pos = e.GetPosition(GameView);
        if (pos is Point p)
        {
            // Resume from pause on tap
            if (_state.IsPaused)
            {
                ResetInputState();
                _state.IsPaused = false;
                UpdateMatchActions();
                GameView.Invalidate();
                return;
            }
            _state.TargetPoint = _drawable.ScreenToCourt(p, new Size(GameView.Width, GameView.Height));
        }
    }

    void OnPauseClicked(object? sender, EventArgs e)
    {
        if (_leaveConfirmationActive || _state.IsMatchOver || (_state.IsHalfTime && !_state.IsPaused)) return;
        TogglePause();
        _soundManager?.PlayClick();
    }

    void TogglePause()
    {
        if (_leaveConfirmationActive || _state.IsMatchOver || (_state.IsHalfTime && !_state.IsPaused)) return;
        ResetInputState();
        _state.IsPaused = !_state.IsPaused;
        if (_state.IsPaused)
            _soundManager?.StopAll();
        UpdateMatchActions();
        GameView.Invalidate();
    }

    void OnNewMatchClicked(object? sender, EventArgs e)
    {
        if (!_state.IsMatchOver) return;
        _soundManager?.StopAll();
        _soundManager?.PlayClick();
        ResetInputState();
        _state.RestartMatch();
        UpdateMatchActions();
        GameView.Invalidate();
    }

    async void OnMenuClicked(object? sender, EventArgs e)
    {
        _soundManager?.PlayClick();
        if (_state.IsPaused)
        {
            await ConfirmLeaveMatchAsync();
            return;
        }
        if (Navigation.NavigationStack.Count > 1)
            await Navigation.PopAsync();
    }

    void UpdateMatchActions()
    {
        bool over = _state.IsMatchOver;
        bool paused = _state.IsPaused;
        PauseButton.IsVisible = !over && !_state.IsHalfTime && !paused;
        CameraButton.IsVisible = !over && !_state.IsHalfTime && !paused;
        MatchActionsPanel.IsVisible = over || paused;
        ResumeButton.IsVisible = !over && paused;
        NewMatchButton.IsVisible = over;
    }

    void OnCameraClicked(object? sender, EventArgs e)
    {
        _drawable.CameraMode = _drawable.CameraMode switch
        {
            CourtCameraMode.BroadcastFixed => CourtCameraMode.BroadcastFollow,
            CourtCameraMode.BroadcastFollow => CourtCameraMode.Tactical,
            _ => CourtCameraMode.BroadcastFixed
        };
        UpdateCameraButtonText();
        GameView.Invalidate();
    }

    void UpdateCameraButtonText()
    {
        string mode = L.Text(_drawable.CameraMode switch
        {
            CourtCameraMode.BroadcastFollow => "CameraFollow",
            CourtCameraMode.Tactical => "CameraTactical",
            _ => "CameraFixed"
        });
        CameraButton.Text = Width < 640 ? mode : L.Format("CameraFormat", mode);
    }

    void OnPassUp(object? sender, EventArgs e)
        => _state.QueuePassVertical(-1);

    void OnPassDown(object? sender, EventArgs e)
        => _state.QueuePassVertical(1);

    void OnDribble(object? sender, EventArgs e)
        => _state.QueueDribble();

    void OnSwitchDefender(object? sender, EventArgs e) => _state.SwitchControlledDefender();

    void OnAwayPassUp(object? sender, EventArgs e)
        => _state.AwayQueuePassVertical(-1);

    void OnAwayPassDown(object? sender, EventArgs e)
        => _state.AwayQueuePassVertical(1);

    void OnAwayDribble(object? sender, EventArgs e)
        => _state.AwayQueueDribble();

    void OnAwaySwitchDefender(object? sender, EventArgs e) => _state.AwaySwitchControlledDefender();

#if WINDOWS
    void OnWinKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            if (_pauseKeyHeld) return;
            _pauseKeyHeld = true;
            TogglePause();
            e.Handled = true;
            return;
        }
        if (!_keysDown.Add(e.Key)) return;
        if (_state.IsPaused || _state.IsHalfTime || _state.IsMatchOver) return;
        switch (e.Key)
        {
            case VirtualKey.Q: _state.QueuePassVertical(-1); break;
            case VirtualKey.E: _state.QueuePassVertical(1); break;
            case VirtualKey.B: _state.QueueDribble(); break;
            case VirtualKey.F: _state.QueueShoot(); break;
            case VirtualKey.R: _state.SwitchControlledDefender(); break;
            case VirtualKey.H: _state.ShowKeyboardHelp = !_state.ShowKeyboardHelp; break;
        }
        UpdateKeyboardInput();
    }
    void OnWinKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
            _pauseKeyHeld = false;
        _keysDown.Remove(e.Key);
        UpdateKeyboardInput();
    }
    void UpdateKeyboardInput()
    {
        if (_state.IsPaused || _state.IsHalfTime || _state.IsMatchOver) return;
        double x = 0, y = 0;
        if (_keysDown.Contains(VirtualKey.W) || _keysDown.Contains(VirtualKey.Up)) y -= 1;
        if (_keysDown.Contains(VirtualKey.S) || _keysDown.Contains(VirtualKey.Down)) y += 1;
        if (_keysDown.Contains(VirtualKey.A) || _keysDown.Contains(VirtualKey.Left)) x -= 1;
        if (_keysDown.Contains(VirtualKey.D) || _keysDown.Contains(VirtualKey.Right)) x += 1;
        var len = Math.Sqrt(x * x + y * y);
        if (len > 0) { x /= len; y /= len; }
        const double maxSpeed = 110;
        _state.ActiveMoveInput = new Point(x * maxSpeed, y * maxSpeed);
        if (_keysDown.Contains(VirtualKey.Space)) _advanceHeld = true; else _advanceHeld = false;

    }
#endif

    void OnGameEvent(GameEventType eventType)
    {
        if (eventType is GameEventType.GoalHome or GameEventType.GoalAway)
            ResetInputState();

        if (_soundManager is null) return;
        switch (eventType)
        {
            case GameEventType.GoalHome:
            case GameEventType.GoalAway:
                _soundManager.PlayGoal();
                break;
            case GameEventType.Shoot:
            case GameEventType.AwayShoot:
                _soundManager.PlayShoot();
                break;
            case GameEventType.Pass:
            case GameEventType.AwayPass:
                _soundManager.PlayPass();
                break;
            case GameEventType.Save:
                _soundManager.PlaySave();
                break;
            case GameEventType.Interception:
                _soundManager.PlayInterception();
                break;
            case GameEventType.Whistle:
            case GameEventType.PenaltyAwarded:
                _soundManager.PlayWhistle();
                break;
            case GameEventType.HalfTime:
                _soundManager.PlayHalfTime();
                break;
            case GameEventType.FullTime:
                _soundManager.PlayFullTime();
                break;
            case GameEventType.Suspension:
                if (!_state.IsPenaltyActive)
                    _soundManager.PlaySuspension();
                break;
        }
    }
}

public enum BallOwnershipType { Player, Teammate, Opponent, Loose }

public class Actor
{
    public Point Position;
    public Point Velocity;
    public bool IsGoalkeeper;
    public double BaseY;
    public double BaseX;
    public bool WasAdvancing; // track if this actor initiated advance
    public double SuspensionGameSecondsRemaining;
    public bool IsSuspended => SuspensionGameSecondsRemaining > 0;
    public Point PreviousPosition;
    public double MovementSpeed;
    public double StridePhase;
    // Off-ball tactical repositioning around the formation spot (see GameState.ApplyTacticalMovement)
    public Point TacticalOffset;
    public Point TacticalOffsetTarget;
    public double TacticalDecisionSeconds;
    public int TacticalPhase; // 0 = none, 1 = attacking, -1 = defending
    public int TacticalBallSide;
}

// ── Confetti particle for goal celebration ──
public struct ConfettiParticle
{
    public float X, Y, VX, VY;
    public int ColorIndex;
    public int LifeTicks;
}

// ── Intro particle for match start effects ──
public struct IntroParticle
{
    public float X, Y, VX, VY;
    public int ParticleType; // 0 = fire, 1 = spark, 2 = smoke
    public int LifeTicks;
    public float Size;
    public float Rotation;
}

// ── Motion trail particle for ball and player movement ──
public struct MotionTrail
{
    public float X, Y;
    public int LifeTicks;
    public Color TrailColor;
}

public class GameState
{
    const int TeamSize = 7;
    public const double CourtWidth = 1200;
    public const double CourtHeight = 600;
    public const double SimulationStepSeconds = 0.016;
    public const double GoalCenterInset = 20;
    public const double GoalAreaRadius = 160;
    public const double FreeThrowRadius = 240;
    public const double FieldMargin = 14;

    // Goalkeeper vertical range: half the goal-mouth height (goal is 160px tall)
    const double GoalMouthHalf = 80;

    // Gameplay tuning constants (base values — adjusted by difficulty)
    const double PassInterceptDistance = 34;
    const double PassInterceptChance = 0.12;
    const double ShotInterceptChance = 0.25;
    const double GoalkeeperAdvanceOffset = 40;
    const double AwayPassClosestChance = 0.70;
    const double AwayPassSecondClosestChance = 0.95; // cumulative (25% for second closest)

    // Match clock constants (game-time seconds per half)
    public const double HalfDurationSeconds = 30 * 60; // 30 game-minutes per half
    const double GameTimeMultiplier = 6.0; // 1 real second = 6 game seconds (so 5 min = 30 game-min)
    const int HalfTimeDisplayTicks = 180; // ~3 seconds display at 60fps
    const int FullTimeDisplayTicks = 300; // ~5 seconds display

    // Passive play constants
    const double PassivePlayWarningSeconds = 28; // warn after 28 game-seconds of possession
    const double PassivePlayTurnoverSeconds = 34; // turnover after 34 game-seconds

    // Fast break constants
    const int FastBreakDurationTicks = 135; // ~2.2 seconds of speed boost
    const double FastBreakSpeedMultiplier = 1.75;

    // Penalty (7m) constants
    const double PenaltyFoulZoneRadius = 50; // foul within this distance of goal area triggers 7m
    const double PenaltyShotDuration = 0.7f;
    const double PenaltySaveChance = 0.45; // 45% GK save on penalties
    const double PenaltyAwardChance = 0.12; // reduced by 60% (was 0.30) for fewer penalty calls

    // Two minutes of match-clock time
    const double SuspensionDurationGameSeconds = 2 * 60;
    const double SuspensionChance = 0.05; // general foul-check chance for a suspension; reduced from 0.12 for fewer suspensions

    // Shot distance factor constants
    const double MaxShotDistance = 400; // beyond this distance, shots are very unlikely to score
    const double CloseRangeShotBonus = 0.15; // bonus save reduction for close shots

    // Away AI attack constants
    const double AwayPushForwardThreshold = 40; // distance from arc before AI settles and starts passing
    const int ThrowOffCarrierIndex = 1; // preferred field player index used for throw-off ball carrier
    const double GoalResetLineupOffsetX = 72;
    const double DefenderMarkingGapX = 34;
    const double DefenderMarkingStepX = 46;
    const double DeepDefenseRadius = GoalAreaRadius + 25;
    const double AdvancedDefenseRadius = FreeThrowRadius + 25;
    const double DefenseLaneAngle = 45;
    const double DefenseMaxShiftAngle = 12;
    const double DefensePressureLimit = 18;
    const double DefenseRouteClearance = GoalAreaRadius + 14;
    const double DefenseRouteStepAngle = 20 * Math.PI / 180;
    const double AwayAIPositionVariation = 0.20; // AI positioning randomness for variety
    const double AwayAIPressureDistance = 140; // distance where AI recognizes pressure and acts
    const double AwayAIFastPassChance = 0.25; // chance AI does quick pass under pressure
    const int GoalResetDurationTicks = 135; // ~2.2 seconds for teams to reset after goals
    const double GoalResetKeeperSpeed = 420;
    const double GoalResetCarrierSpeed = 380;
    const double GoalResetBaseFieldSpeed = 260;
    const double GoalResetSpeedStepPerLane = 22;
    const double AIOutfieldMaxSpeed = 260;
    const double AIOutfieldAcceleration = 900;
    const double AIOutfieldDeceleration = 1100;

    // Natural off-ball movement once players have settled into formation
    const double TacticalSettleDistance = 70; // only adjust once near the formation spot
    const double TacticalMinDecisionSeconds = 0.9;
    const double TacticalMaxDecisionSeconds = 2.4;
    const double TacticalBallSideReactionSeconds = 0.35; // base delay before reacting to a ball-side switch
    const double TacticalHoldChance = 0.3; // chance to hold the current spot for another interval
    const double TacticalOffsetResponse = 2.2; // 1/s exponential smoothing of the offset target
    const double TacticalMaxOffset = 38;
    const double TacticalMinChange = 6; // ignore adjustments too small to read as intent (no jitter)
    const double TacticalBallSideLaneWidth = 130;
    const double DefenseBallSideStepOut = 16;
    const double DefenseHelpSideTuck = 14;
    const double DefenseLateralShade = 14;
    const double DefenseAdvancedDepthVariation = 12;
    const double AttackSupportRunDepth = 28;
    const double AttackGapLateral = 22;
    const double AttackWidthVariation = 18;
    const double AttackResetDepth = 20;
    const double PivotSlideRange = 32;

    // Free throw positioning
    public const double FreeThrowMinDefenderDistance = 45; // ~3 meters — IHF minimum distance defenders must keep
    const int FreeThrowQuickAttackTicks = 90; // brief set-play window after a whistle restart
    const int BallCarrierStepLimit = 3;
    const double BallCarrierHoldLimitSeconds = 3.0; // real seconds, not game-time seconds
    const double BallCarrierStepDistance = 34;
    const double DribbleDurationSeconds = 0.28;
    const double DribbleBounceHeight = 14;
    const double CarrierMovementThreshold = 5; // pixels/second, matching carrier input dead zone
    const double DribblePickupDelaySeconds = 0.18; // tolerate brief pauses and joystick jitter
    const double FreeThrowRestartLineOffset = 8;
    const double FreeThrowRestartVerticalPadding = 45;
    const int DribbleStatusTicks = 35;
    const int BallHandlingViolationStatusTicks = 110;
    const int GoalkeeperOutletHoldTicks = 28;
    const int HomeGoalkeeperOutletHoldTicks = 32;

    // Away-team attack tuning
    const double AwayBaseShotChance = 0.04;
    const double AwayCentralShotBonus = 0.05;
    const double AwayWingShotBonus = 0.09;
    const double AwayFastBreakShotBonus = 0.14;
    const double AwayPassivePlayShotBonus = 0.18;
    const double AwayFreeThrowShotBonus = 0.16;
    const double AwayMinShotChance = 0.03; // AI still threatens when a lane opens
    const double AwayMaxShotChance = 0.58; // cap to avoid unrealistic shot spam
    const int AwayFreeThrowPassCooldownTicks = 18;

    const double AttackWingAngle = 75;
    const double AttackBackAngle = 28;
    const double AwayBreakthroughSpeed = 160;

    // Defensive tackle constants
    const double TackleDistance = 22;
    const double TackleStealChance = 0.30;
    const double TackleFoulChance = 0.10; // reduced from 0.20 for fewer fouls
    // Free-throw award chance on frontal collision (after suspension check); reduced from 0.30
    const double FrontalFoulFreeThrowChance = 0.15;
    const double ControlledDefenderInterceptBonus = 0.25;
    const double GoalkeeperSaveRadius = 32;
    const int TackleCooldownDuration = 25;

    // Goalkeeper on-target save chances
    const double OnTargetSaveBase = 0.30;
    const double OnTargetDistBonus = 0.25;
    const double OnTargetCloseRangePenalty = 0.10;
    const double OnTargetPositionBonus = 0.20;

    // Shot accuracy — probability a shot misses the goal frame entirely
    const double ShotMissChance = 0.15;        // 15% miss rate for uncontrolled (button-press) shots
    const double AimedShotMissChance = 0.05;   // 5% miss rate for player-aimed shots (human error)
    const double AIMissEasyBonus = 0.10;       // extra miss chance added for AI on Easy difficulty
    const double PenaltyMissChance = 0.08;     // 8% miss rate for penalty shots
    const double ShotMissRangeMin = 90;        // minimum Y offset (pixels) beyond goal mouth for a miss
    const double ShotMissRangeMax = 150;       // maximum Y offset for a miss

    // ── Difficulty multipliers (set in constructor) ──
    readonly double _diffInterceptMult;        // multiplier on AI intercept chances
    readonly double _diffBreakthroughMult;     // multiplier on AI breakthrough chance
    readonly int _diffPassCooldownBase;        // base ticks for AI pass cooldown
    readonly int _diffPassCooldownRange;       // random range added to pass cooldown
    readonly double _diffHomeGkBonus;          // bonus save chance for player's GK
    readonly double _diffAwayGkBonus;          // bonus save chance for opponent GK
    readonly double _diffTackleStealBonus;     // bonus steal chance for player tackles

    // ── Match statistics ──
    public int ShotsHome { get; private set; }
    public int ShotsAway { get; private set; }
    public int SavesHome { get; private set; }  // saves by home GK (against away shots)
    public int SavesAway { get; private set; }  // saves by away GK (against home shots)
    public int PassesHome { get; private set; }
    public int PassesAway { get; private set; }

    // ── Confetti system ──
    public const int MaxConfetti = 30;
    public readonly ConfettiParticle[] Confetti = new ConfettiParticle[MaxConfetti];
    public int ConfettiCount { get; private set; }

    // ── Match intro system ──
    public const int MaxIntroParticles = 60;
    public readonly IntroParticle[] IntroParticles = new IntroParticle[MaxIntroParticles];
    public int IntroParticleCount { get; private set; }
    readonly Point[] _goalResetHomeTargets = new Point[TeamSize];
    readonly Point[] _goalResetAwayTargets = new Point[TeamSize];
    bool _matchIntroActive;
    int _matchIntroTicks;
    const int MatchIntroDuration = 90; // ~1.5 seconds of intro effects

    // ── Motion trail system ──
    public const int MaxMotionTrails = 40;
    public readonly MotionTrail[] MotionTrails = new MotionTrail[MaxMotionTrails];
    public int MotionTrailCount { get; private set; }
    int _trailSpawnCooldown;

    public Size ViewSize { get; set; }
    public readonly Actor[] HomePlayers = new Actor[TeamSize];
    public readonly Actor[] AwayPlayers = new Actor[TeamSize];
    public readonly GameMode Mode;
    public readonly Difficulty Difficulty;

    /// <summary>Raised when a notable game event occurs (goal, shot, pass, etc.).</summary>
    public event Action<GameEventType>? GameEvent;
    public event Action? InputResetRequested;

    // Ownership
    public int BallOwnerPlayerIndex { get; private set; } = 1;
    public BallOwnershipType BallOwnerType { get; private set; } = BallOwnershipType.Player;
    public int BallOwnerAwayIndex { get; private set; } = -1;
    public int ControlledDefenderIndex { get; private set; } = 1;
    public bool IsHomeDefending => BallOwnerType != BallOwnershipType.Player && !IsMatchOver;
    public Point BallPos { get; private set; } = new(100, 300);

    // Input
    public Point ActiveMoveInput { get; set; }
    public Point? TargetPoint { get; set; } // tap target (optional future use)

    public void ResetInputState()
    {
        ActiveMoveInput = Point.Zero;
        AwayActiveMoveInput = Point.Zero;
        TargetPoint = null;
        _advanceBoost = false;
        _awayAdvanceBoost2 = false;
        _defenderAdvanceBoost = false;
        _attackDiagonalBoostY = 0;
        _defenderSideBoostY = 0;
        _defenderDiagBoostY = 0;
    }

    // Pass state
    bool _passActive;
    int _passTargetHomeIndex = -1;
    Point _passStartPos; // position where pass originated
    public bool IsPassActive => _passActive;
    public int PassTargetTeammateIndex => _passTargetHomeIndex; // expose for drawable

    // Shoot state
    bool _shootActive;
    float _shootTime;
    Point _shootStart;
    Point _shootEnd;
    public bool IsShootActive => _shootActive;
    public Point ShootEnd => _shootEnd;

    // Away shoot state
    bool _awayShootActive;
    float _awayShootTime;
    Point _awayShootStart;
    Point _awayShootEnd;
    public bool IsAwayShootActive => _awayShootActive;
    public Point AwayShootEnd => _awayShootEnd;

    // Away pass state
    bool _awayPassActive;
    int _awayPassTargetIndex = -1;
    int _awayPassCooldownTicks;
    int _awayBuildupPasses;       // total passes completed in this possession
    bool _awayBreakthrough;       // an attacker is breaking through to shoot

    // Retreat state
    bool _retreatingFormerOwner;
    int _formerOwnerIndex = -1;

    // Score / status
    public int ScoreHome { get; private set; }
    public int ScoreAway { get; private set; }
    public string StatusText { get; private set; } = "";
    bool _advanceBoost;
    string _statusOverrideText = "";
    int _statusOverrideTicks;
    double _attackDiagonalBoostY;
    Rect _rightGoal;
    Rect _leftGoal;
    double _defenderSideBoostY;
    double _defenderDiagBoostY;
    bool _defenderAdvanceBoost;
    bool _resettingAfterGoal;
    int _resetCountdown;
    bool _viewInitialized;

    // Match clock state
    public int CurrentHalf { get; private set; } = 1; // 1 or 2
    public double MatchClockSeconds { get; private set; } // game-time elapsed in current half
    public bool IsHalfTime { get; private set; }
    public bool IsMatchOver { get; private set; }
    bool _isPaused;
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value) return;
            _isPaused = value;
            ResetAIOutfieldVelocities();
        }
    }
    public bool ShowKeyboardHelp { get; set; }
    int _halfTimeCountdown;

    // Passive play state
    double _possessionTimer; // game-time seconds since last ownership change
    public bool PassivePlayWarningActive { get; private set; }

    // Fast break state
    int _homeFastBreakTicks;
    int _awayFastBreakTicks;
    public bool IsHomeFastBreak => _homeFastBreakTicks > 0;
    public bool IsAwayFastBreak => _awayFastBreakTicks > 0;

    // Penalty (7m) state
    bool _penaltyActive;
    bool _penaltyIsHome; // true = home team shoots penalty
    float _penaltyTime;
    Point _penaltyStart;
    Point _penaltyEnd;
    public bool IsPenaltyActive => _penaltyActive;
    public bool PenaltyIsHome => _penaltyIsHome;

    // Ball height simulation for visual arcs
    public double BallHeight { get; private set; } // 0 = ground, 1 = max height
    public double SimulationSeconds { get; private set; }

    // Goalkeeper hold after save
    int _keeperHoldTicks; // ticks remaining for away keeper to hold ball before auto-throw
    int _homeKeeperHoldTicks; // ticks remaining for home keeper to hold ball before auto-throw

    // Tackle cooldown
    int _tackleCooldownTicks;

    // Free throw cooldown — prevents consecutive free throws from rapid re-collision
    int _freeThrowCooldownTicks;
    const int FreeThrowCooldownDuration = 75; // ~1.25 seconds at 60fps
    int _awayFreeThrowAttackTicks;
    bool _freeThrowSpacingActive;
    Point _freeThrowRestartPosition;
    bool _freeThrowRestartForHome;

    // Ball-handling legality for the current carrier.
    int _carrierStepCount;
    double _carrierStepDistance;
    double _carrierHoldSeconds;
    bool _carrierHasDribbled;
    bool _dribbleActive;
    double _dribbleTime;
    double _dribbleStoppedSeconds;
    BallOwnershipType _dribbleOwnerType;
    int _dribbleOwnerIndex = -1;

    // Smoothed press line to prevent abrupt target jumps on possession change
    double _smoothedPressLineX = 350;

    // Player 2 input (two-player local mode)
    public Point AwayActiveMoveInput { get; set; }
    bool _awayAdvanceBoost2;
    public int ControlledAwayAttackerIndex { get; private set; } = 1; // away ball carrier index player 2 controls
    public int ControlledAwayDefenderIndex { get; private set; } = 1; // away defender player 2 controls when home has ball

    // Goal celebration
    int _goalCelebrationTicks;
    public bool IsGoalCelebration => _goalCelebrationTicks > 0;
    public string GoalCelebrationText { get; private set; } = "";

    // Match intro
    public bool IsMatchIntro => _matchIntroActive;

    // Suspension display
    public int HomeSuspensionCount => HomePlayers.Count(p => p.IsSuspended);
    public int AwaySuspensionCount => AwayPlayers.Count(p => p.IsSuspended);

    /// <summary>Score at the half-time break; meaningful in the second half.</summary>
    public int HalfTimeScoreHome { get; private set; }
    public int HalfTimeScoreAway { get; private set; }

    /// <summary>Match-clock seconds until the team's next suspended player returns, or 0.</summary>
    public double HomeNextReturnSeconds => NextReturnSeconds(HomePlayers);
    public double AwayNextReturnSeconds => NextReturnSeconds(AwayPlayers);

    static double NextReturnSeconds(Actor[] team) => team.Where(p => p.IsSuspended)
        .Select(p => p.SuspensionGameSecondsRemaining).DefaultIfEmpty(0).Min();
    public int BallCarrierStepCount => _carrierStepCount;
    public double BallCarrierHoldSeconds => _carrierHoldSeconds;
    public bool BallCarrierHasDribbled => _carrierHasDribbled;
    public bool IsDribbleActive => _dribbleActive;
    public bool IsRestartPaused => _freeThrowCooldownTicks > 0;
    public bool IsRestartingAfterGoal => _resettingAfterGoal;

    public GameState(GameMode mode = GameMode.SinglePlayer, Difficulty difficulty = Difficulty.Medium)
    {
        Mode = mode;
        Difficulty = difficulty;

        // Set difficulty multipliers
        switch (difficulty)
        {
            case Difficulty.Easy:
                _diffInterceptMult = 0.5;
                _diffBreakthroughMult = 0.5;
                _diffPassCooldownBase = 50;
                _diffPassCooldownRange = 30;
                _diffHomeGkBonus = 0.10;
                _diffAwayGkBonus = -0.08;
                _diffTackleStealBonus = 0.10;
                break;
            case Difficulty.Hard:
                _diffInterceptMult = 1.5;
                _diffBreakthroughMult = 1.5;
                _diffPassCooldownBase = 20;
                _diffPassCooldownRange = 15;
                _diffHomeGkBonus = -0.05;
                _diffAwayGkBonus = 0.10;
                _diffTackleStealBonus = -0.08;
                break;
            default: // Medium
                _diffInterceptMult = 1.0;
                _diffBreakthroughMult = 1.0;
                _diffPassCooldownBase = 30;
                _diffPassCooldownRange = 20;
                _diffHomeGkBonus = 0.0;
                _diffAwayGkBonus = 0.0;
                _diffTackleStealBonus = 0.0;
                break;
        }

        _rightGoal = new Rect(0, 120, 12, 160);
        _leftGoal = new Rect(8, 120, 12, 160);
        InitTeam(HomePlayers, GoalCenterInset + GoalAreaRadius + 30, true);
        InitTeam(AwayPlayers, 700, false);
        BallPos = HomePlayers[BallOwnerPlayerIndex].Position;
        UpdateStatus();

        // Start match with intro effects
        StartMatchIntro();
        OnViewSizeChanged(new Size(CourtWidth, CourtHeight));
    }

    void InitTeam(Actor[] team, double startX, bool leftToRight)
    {
        double topY = 80;
        double bottomY = ViewSize.Height > 0 ? ViewSize.Height - 120 : 520;
        if (bottomY <= topY) bottomY = topY + 240;

        for (int i = 0; i < team.Length; i++)
        {
            var laneY = i == 0
                ? (ViewSize.Height > 0 ? ViewSize.Height / 2 : 300)
                : topY + (i - 1) * ((bottomY - topY) / (team.Length - 2));
            double posX;
            if (i == 0) // Goalkeeper: close to goal line
                posX = leftToRight
                    ? GoalCenterInset + 20
                    : (ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - 20 : startX);
            else
                posX = startX;
            team[i] = new Actor
            {
                Position = new Point(posX, laneY),
                Velocity = Point.Zero,
                IsGoalkeeper = i == 0,
                BaseY = laneY,
                BaseX = posX,
                WasAdvancing = false
            };
        }
    }

    void SetTeamBasePositions(Actor[] team, double startX, bool leftToRight)
    {
        double topY = 80;
        double bottomY = ViewSize.Height > 0 ? ViewSize.Height - 120 : 520;
        if (bottomY <= topY) bottomY = topY + 240;

        for (int i = 0; i < team.Length; i++)
        {
            var laneY = i == 0
                ? (ViewSize.Height > 0 ? ViewSize.Height / 2 : 300)
                : topY + (i - 1) * ((bottomY - topY) / (team.Length - 2));
            double posX;
            if (i == 0) // Goalkeeper: close to goal line
                posX = leftToRight
                    ? GoalCenterInset + 20
                    : (ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - 20 : startX);
            else
                posX = startX;
            team[i].BaseX = posX;
            team[i].BaseY = laneY;
            team[i].WasAdvancing = false;
        }
    }

    /// <summary>Called when the rendering area size changes. Updates ViewSize and recalculates base positions.</summary>
    public void OnViewSizeChanged(Size newSize)
    {
        ViewSize = newSize;
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0) return;
        double homeStartX = GoalCenterInset + GoalAreaRadius + 30;
        double awayStartX = ViewSize.Width - GoalCenterInset - GoalAreaRadius - 30;
        SetTeamBasePositions(HomePlayers, homeStartX, true);
        SetTeamBasePositions(AwayPlayers, awayStartX, false);
    }

    public void SwitchControlledDefender()
    {
        if (IsPaused) return;
        int startIdx = ControlledDefenderIndex;
        for (int attempt = 0; attempt < HomePlayers.Length - 1; attempt++)
        {
            ControlledDefenderIndex++;
            if (ControlledDefenderIndex >= HomePlayers.Length)
                ControlledDefenderIndex = 1;
            if (!HomePlayers[ControlledDefenderIndex].IsSuspended)
                break;
        }
        SetStatusOverride($"Försvarare #{ControlledDefenderIndex}", 45);
    }

    public void DefenderSideUpPressed()
    {
        if (!IsHomeDefending) return;
        _defenderSideBoostY = -140;
    }

    public void DefenderSideDownPressed()
    {
        if (!IsHomeDefending) return;
        _defenderSideBoostY = 140;
    }

    public void DefenderSideReleased() => _defenderSideBoostY = 0;

    public void AwayAdvanceHeld()
    {
        if (Mode != GameMode.TwoPlayerLocal) return;
        _awayAdvanceBoost2 = true;
    }
    public void AwayAdvanceReleased()
    {
        _awayAdvanceBoost2 = false;
    }

    public void AwaySwitchControlledAttacker()
    {
        if (IsPaused) return;
        if (Mode != GameMode.TwoPlayerLocal) return;
        for (int attempt = 0; attempt < AwayPlayers.Length - 1; attempt++)
        {
            ControlledAwayAttackerIndex++;
            if (ControlledAwayAttackerIndex >= AwayPlayers.Length)
                ControlledAwayAttackerIndex = 1;
            if (!AwayPlayers[ControlledAwayAttackerIndex].IsSuspended)
                break;
        }
        SetStatusOverride($"Borta #{ControlledAwayAttackerIndex}", 45);
    }

    public void AwaySwitchControlledDefender()
    {
        if (IsPaused) return;
        if (Mode != GameMode.TwoPlayerLocal) return;
        for (int attempt = 0; attempt < AwayPlayers.Length - 1; attempt++)
        {
            ControlledAwayDefenderIndex++;
            if (ControlledAwayDefenderIndex >= AwayPlayers.Length)
                ControlledAwayDefenderIndex = 1;
            if (!AwayPlayers[ControlledAwayDefenderIndex].IsSuspended)
                break;
        }
        SetStatusOverride($"Borta försvarare #{ControlledAwayDefenderIndex}", 45);
    }

    public void AwayQueuePassVertical(int dirY)
    {
        if (Mode != GameMode.TwoPlayerLocal) return;
        if (BallOwnerType != BallOwnershipType.Opponent) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        var owner = AwayPlayers[BallOwnerAwayIndex];
        (int idx, Actor actor)? best = null; double bestMetric = double.MaxValue;
        for (int i = 0; i < AwayPlayers.Length; i++)
        {
            if (i == BallOwnerAwayIndex) continue;
            if (AwayPlayers[i].IsSuspended) continue;
            var dy = AwayPlayers[i].Position.Y - owner.Position.Y;
            if (dirY < 0 && dy >= 0) continue;
            if (dirY > 0 && dy <= 0) continue;
            var metric = Distance(owner.Position, AwayPlayers[i].Position);
            if (metric < bestMetric) { bestMetric = metric; best = (i, AwayPlayers[i]); }
        }
        if (best is null) return;
        _awayPassActive = true;
        _awayPassTargetIndex = best.Value.idx;
        _awayPassCooldownTicks = _diffPassCooldownBase;
        _awayBuildupPasses++;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerAwayIndex = -1;
        BallOwnerPlayerIndex = -1;
        ResetBallHandlingState();
        PassesAway++;
        GameEvent?.Invoke(GameEventType.AwayPass);
    }

    public void AwayQueueShoot()
    {
        if (Mode != GameMode.TwoPlayerLocal) return;
        if (BallOwnerType != BallOwnershipType.Opponent) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        StartAwayShoot(AwayPlayers[BallOwnerAwayIndex].Position);
    }

    public void AwayQueueDribble()
    {
        if (Mode != GameMode.TwoPlayerLocal) return;
        if (BallOwnerType != BallOwnershipType.Opponent) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        RejectManualDribbleAfterPickup();
    }

    /// <summary>
    /// Queue an away-team shot aimed at a specific position in the goal (two-player mode).
    /// normalizedAimX: 0=left of goal (front view), 1=right of goal.
    /// Maps to actual Y position on the court (0→top, 1→bottom).
    /// </summary>
    public void AwayQueueShootAt(double normalizedAimX)
    {
        if (Mode != GameMode.TwoPlayerLocal) return;
        if (BallOwnerType != BallOwnershipType.Opponent) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        StartAwayShootAt(AwayPlayers[BallOwnerAwayIndex].Position, normalizedAimX);
    }

    public void DefenderDiagUpPressed()
    {
        if (!IsHomeDefending) return;
        _defenderDiagBoostY = -140;
    }

    public void DefenderDiagDownPressed()
    {
        if (!IsHomeDefending) return;
        _defenderDiagBoostY = 140;
    }

    public void DefenderDiagReleased() => _defenderDiagBoostY = 0;

    public void AttackDiagonalUpPressed()
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        _attackDiagonalBoostY = -140;
    }

    public void AttackDiagonalDownPressed()
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        _attackDiagonalBoostY = 140;
    }

    public void AttackDiagonalReleased() => _attackDiagonalBoostY = 0;

    public void QueuePassVertical(int dirY)
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        var owner = HomePlayers[BallOwnerPlayerIndex];
        (int idx, Actor actor)? best = null; double bestMetric = double.MaxValue;
        // Allow passing to any teammate including goalkeeper (index 0)
        for (int i = 0; i < HomePlayers.Length; i++)
        {
            if (i == BallOwnerPlayerIndex) continue;
            if (HomePlayers[i].IsSuspended) continue;
            var dy = HomePlayers[i].Position.Y - owner.Position.Y;
            if (dirY < 0 && dy >= 0) continue;
            if (dirY > 0 && dy <= 0) continue;
            // Use full distance (not just Y) so passes go to the closest teammate
            var metric = Distance(owner.Position, HomePlayers[i].Position);
            if (metric < bestMetric) { bestMetric = metric; best = (i, HomePlayers[i]); }
        }
        if (best is null) return;
        _passActive = true;
        _passTargetHomeIndex = best.Value.idx;
        _passStartPos = BallPos;
        _formerOwnerIndex = BallOwnerPlayerIndex;
        _retreatingFormerOwner = true;
        _advanceBoost = false; // stop boost on pass
        HomePlayers[_formerOwnerIndex].WasAdvancing = true;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerPlayerIndex = -1;
        BallOwnerAwayIndex = -1;
        ResetBallHandlingState();
        _possessionTimer = 0; // reset passive play on pass attempt
        PassesHome++;
        GameEvent?.Invoke(GameEventType.Pass);
    }

    public void QueueShoot()
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        _formerOwnerIndex = BallOwnerPlayerIndex;
        _retreatingFormerOwner = true;
        _advanceBoost = false;
        _shootStart = BallPos;
        // Shot accuracy: ShotMissChance probability of missing the frame entirely
        double shootOffsetY;
        if (Random.Shared.NextDouble() < ShotMissChance)
        {
            // Miss: place endpoint outside the goal mouth (±[90,150]px from centre)
            double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
            shootOffsetY = (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
        }
        else
        {
            // On target: aim within goal mouth (±75px from centre ≤ GoalMouthHalf)
            shootOffsetY = (Random.Shared.NextDouble() - 0.5) * 150;
        }
        _shootEnd = new Point(ViewSize.Width - 14, ViewSize.Height / 2 + shootOffsetY);
        _shootTime = 0f;
        _shootActive = true;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerPlayerIndex = -1;
        BallOwnerAwayIndex = -1;
        ResetBallHandlingState();
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        ShotsHome++;
        GameEvent?.Invoke(GameEventType.Shoot);
    }

    /// <summary>
    /// Queue a shot aimed at a specific position in the goal.
    /// normalizedAimX: 0=left of goal (front view), 1=right of goal.
    /// Maps to actual Y position on the court (0→top, 1→bottom).
    /// </summary>
    public void QueueShootAt(double normalizedAimX)
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        _formerOwnerIndex = BallOwnerPlayerIndex;
        _retreatingFormerOwner = true;
        _advanceBoost = false;
        _shootStart = BallPos;
        // Map normalized aim to actual goal Y position, with small miss jitter
        double centerY = ViewSize.Height / 2;
        double aimY = centerY - GoalMouthHalf + normalizedAimX * (GoalMouthHalf * 2);
        if (Random.Shared.NextDouble() < AimedShotMissChance)
        {
            double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
            aimY = centerY + (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
        }
        _shootEnd = new Point(ViewSize.Width - 14, aimY);
        _shootTime = 0f;
        _shootActive = true;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerPlayerIndex = -1;
        BallOwnerAwayIndex = -1;
        ResetBallHandlingState();
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        ShotsHome++;
        GameEvent?.Invoke(GameEventType.Shoot);
    }

    public void QueueDribble()
    {
        if (BallOwnerType != BallOwnershipType.Player) return;
        if (IsPaused || IsMatchOver || IsHalfTime || _freeThrowCooldownTicks > 0) return;
        if (RejectBallHandlingActionIfIllegal()) return;
        RejectManualDribbleAfterPickup();
    }

    void RejectManualDribbleAfterPickup()
    {
        // Movement owns automatic dribbling; legacy input must not stop it or restart after pickup.
        if (_carrierHasDribbled && !_dribbleActive)
            ApplyBallHandlingViolation("Dubbelstuds");
    }

    void StartCarrierDribble()
    {
        _carrierHasDribbled = true;
        _dribbleActive = true;
        _dribbleTime = 0;
        _dribbleStoppedSeconds = 0;
        _dribbleOwnerType = BallOwnerType;
        _dribbleOwnerIndex = BallOwnerType == BallOwnershipType.Player
            ? BallOwnerPlayerIndex : BallOwnerAwayIndex;
        _carrierStepCount = 0;
        _carrierStepDistance = 0;
        _carrierHoldSeconds = 0;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        SetStatusOverride("Auto-studs", DribbleStatusTicks);
    }

    void PickUpDribble()
    {
        _dribbleActive = false;
        _dribbleTime = 0;
        _dribbleStoppedSeconds = 0;
        _dribbleOwnerType = BallOwnershipType.Loose;
        _dribbleOwnerIndex = -1;
        _carrierStepCount = 0;
        _carrierStepDistance = 0;
        _carrierHoldSeconds = 0;
        BallHeight = 0;
        SetStatusOverride("Boll upptagen - passa/skjut inom 3 steg", DribbleStatusTicks);
    }

    void ResetBallHandlingState()
    {
        _carrierStepCount = 0;
        _carrierStepDistance = 0;
        _carrierHoldSeconds = 0;
        _carrierHasDribbled = false;
        _dribbleActive = false;
        _dribbleTime = 0;
        _dribbleStoppedSeconds = 0;
        _dribbleOwnerType = BallOwnershipType.Loose;
        _dribbleOwnerIndex = -1;
    }

    Actor? GetCurrentBallCarrier()
    {
        if (BallOwnerType == BallOwnershipType.Player
            && BallOwnerPlayerIndex >= 0
            && BallOwnerPlayerIndex < HomePlayers.Length)
            return HomePlayers[BallOwnerPlayerIndex];
        if (BallOwnerType == BallOwnershipType.Opponent
            && BallOwnerAwayIndex >= 0
            && BallOwnerAwayIndex < AwayPlayers.Length)
            return AwayPlayers[BallOwnerAwayIndex];
        return null;
    }

    bool TrackBallCarrierHandling(Actor carrier, Point previousPosition, double dt)
    {
        if (_freeThrowCooldownTicks > 0 || _matchIntroActive || dt <= 0)
            return false;
        if (!ReferenceEquals(GetCurrentBallCarrier(), carrier))
            return false;

        double distanceMoved = Distance(previousPosition, carrier.Position);
        bool isMoving = distanceMoved > CarrierMovementThreshold * dt;
        if (_dribbleActive)
        {
            _dribbleStoppedSeconds = isMoving ? 0 : _dribbleStoppedSeconds + dt;
            if (_dribbleStoppedSeconds >= DribblePickupDelaySeconds)
                PickUpDribble();
            // The pickup frame is not a held-ball step; counting starts on the next movement.
            return false;
        }

        if (isMoving && !_carrierHasDribbled)
        {
            if (RejectBallHandlingActionIfIllegal())
                return true;
            StartCarrierDribble();
            return false;
        }

        _carrierHoldSeconds += dt;
        _carrierStepDistance += distanceMoved;
        while (_carrierStepDistance >= BallCarrierStepDistance)
        {
            _carrierStepDistance -= BallCarrierStepDistance;
            _carrierStepCount++;
        }

        if (_carrierStepCount > BallCarrierStepLimit)
        {
            ApplyBallHandlingViolation("3 steg");
            return true;
        }

        if (_carrierHoldSeconds >= BallCarrierHoldLimitSeconds)
        {
            ApplyBallHandlingViolation("Hållen boll i 3 sekunder");
            return true;
        }

        return false;
    }

    bool RejectBallHandlingActionIfIllegal()
    {
        if (_carrierStepCount <= BallCarrierStepLimit
            && _carrierHoldSeconds < BallCarrierHoldLimitSeconds)
            return false;

        ApplyBallHandlingViolation(_carrierStepCount > BallCarrierStepLimit
            ? "3 steg"
            : "Hållen boll i 3 sekunder");
        return true;
    }

    void ApplyBallHandlingViolation(string violation)
    {
        bool homeCarrier = BallOwnerType == BallOwnershipType.Player
                           && BallOwnerPlayerIndex >= 0
                           && BallOwnerPlayerIndex < HomePlayers.Length;
        bool awayCarrier = BallOwnerType == BallOwnershipType.Opponent
                           && BallOwnerAwayIndex >= 0
                           && BallOwnerAwayIndex < AwayPlayers.Length;
        if (!homeCarrier && !awayCarrier)
            return;

        var carrier = homeCarrier
            ? HomePlayers[BallOwnerPlayerIndex]
            : AwayPlayers[BallOwnerAwayIndex];
        bool restartForHome = awayCarrier;
        StartFreeThrowRestart(
            restartForHome,
            carrier.Position,
            $"{violation} - frikast {(restartForHome ? "Hemma" : "Borta")}");
    }

    void StartFreeThrowRestart(
        bool homeRestart,
        Point foulPosition,
        string status,
        bool emitWhistle = true,
        int statusTicks = BallHandlingViolationStatusTicks)
    {
        ClearAllActiveActions();

        var restartPosition = GetFreeThrowRestartPosition(foulPosition, homeRestart);
        if (homeRestart)
        {
            var restartIndex = GetNearestHomeIndex(restartPosition);
            BallOwnerType = BallOwnershipType.Player;
            BallOwnerPlayerIndex = restartIndex;
            BallOwnerAwayIndex = -1;
            HomePlayers[restartIndex].Position = restartPosition;
            BallPos = restartPosition;
            PushDefendersBackFromFreeThrow(restartPosition, AwayPlayers);
            _awayFreeThrowAttackTicks = 0;
        }
        else
        {
            var restartIndex = GetNearestAwayIndex(restartPosition);
            BallOwnerType = BallOwnershipType.Opponent;
            BallOwnerAwayIndex = restartIndex;
            BallOwnerPlayerIndex = -1;
            AwayPlayers[restartIndex].Position = restartPosition;
            BallPos = restartPosition;
            PushDefendersBackFromFreeThrow(restartPosition, HomePlayers);
            _awayPassCooldownTicks = AwayFreeThrowPassCooldownTicks;
            _awayFreeThrowAttackTicks = FreeThrowQuickAttackTicks;
        }

        _homeFastBreakTicks = 0;
        _awayFastBreakTicks = 0;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        ResetBallHandlingState();
        _freeThrowRestartPosition = restartPosition;
        _freeThrowRestartForHome = homeRestart;
        ApplyRestartPause(enforceFreeThrowSpacing: true);
        SetStatusOverride(status, statusTicks);
        if (emitWhistle)
            GameEvent?.Invoke(GameEventType.Whistle);
    }

    Point GetFreeThrowRestartPosition(Point foulPosition, bool homeRestart)
    {
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0)
            return foulPosition;

        double leftFreeThrowLine = GoalCenterInset + FreeThrowRadius + FreeThrowRestartLineOffset;
        double rightFreeThrowLine = ViewSize.Width - GoalCenterInset - FreeThrowRadius - FreeThrowRestartLineOffset;
        double x = homeRestart
            ? Math.Min(foulPosition.X, rightFreeThrowLine)
            : Math.Max(foulPosition.X, leftFreeThrowLine);

        x = homeRestart
            ? Math.Max(FieldMargin + 20, x)
            : Math.Min(ViewSize.Width - FieldMargin - 20, x);
        return new Point(x, Math.Clamp(foulPosition.Y,
            FieldMargin + FreeThrowRestartVerticalPadding,
            ViewSize.Height - FieldMargin - FreeThrowRestartVerticalPadding));
    }

    public void AdvanceHeld()
    {
        if (BallOwnerType == BallOwnershipType.Player)
        {
            _advanceBoost = true;
            return;
        }

        if (IsHomeDefending)
            _defenderAdvanceBoost = true;
    }
    public void AdvanceReleased()
    {
        _advanceBoost = false;
        _defenderAdvanceBoost = false;
    }

    static void AdvanceSuspensions(Actor[] team, double elapsedMatchSeconds)
    {
        foreach (var player in team)
        {
            if (!player.IsSuspended) continue;
            double remaining = player.SuspensionGameSecondsRemaining - elapsedMatchSeconds;
            player.SuspensionGameSecondsRemaining = remaining > 0.0000001 ? remaining : 0;
        }
    }

    public void Update(double dt)
    {
        if (IsPaused || IsMatchOver || !double.IsFinite(dt) || dt <= 0) return;
        SimulationSeconds += dt;
        if (_awayPassCooldownTicks > 0)
            _awayPassCooldownTicks--;

        if (_awayFreeThrowAttackTicks > 0)
            _awayFreeThrowAttackTicks--;

        // Away goalkeeper hold: auto-throw to wing for fast break after hold expires
        if (_keeperHoldTicks > 0)
        {
            _keeperHoldTicks--;
            if (_keeperHoldTicks == 0 && BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex == 0)
            {
                // Prefer wings (index 1 or 6) for fast-break throw if available
                int targetField = -1;
                if (1 < AwayPlayers.Length && !AwayPlayers[1].IsSuspended)
                {
                    targetField = 1;
                }
                else if (6 < AwayPlayers.Length && !AwayPlayers[6].IsSuspended)
                {
                    targetField = 6;
                }
                if (targetField < 0)
                    targetField = GetNearestAwayIndex(AwayPlayers[0].Position);

                if (targetField >= 1)
                {
                    _awayPassTargetIndex = targetField;
                    _awayPassActive = true;
                    _awayPassCooldownTicks = _diffPassCooldownBase;
                    BallOwnerType = BallOwnershipType.Loose;
                    BallOwnerAwayIndex = -1;
                    BallOwnerPlayerIndex = -1;
                    ResetBallHandlingState();
                    PassesAway++;
                    GameEvent?.Invoke(GameEventType.AwayPass);
                }
            }
        }

        // Home goalkeeper hold: auto-throw to wing for fast break after hold expires
        if (_homeKeeperHoldTicks > 0)
        {
            _homeKeeperHoldTicks--;
            if (_homeKeeperHoldTicks == 0 && BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex == 0)
            {
                // Prefer wings (index 1 or 5) for fast-break throw if available
                int targetField = -1;
                if (1 < HomePlayers.Length && !HomePlayers[1].IsSuspended)
                {
                    targetField = 1;
                }
                else if (5 < HomePlayers.Length && !HomePlayers[5].IsSuspended)
                {
                    targetField = 5;
                }
                if (targetField < 0)
                    targetField = GetNearestHomeIndex(HomePlayers[0].Position);

                if (targetField >= 1)
                {
                    _passTargetHomeIndex = targetField;
                    _passActive = true;
                    _passStartPos = HomePlayers[0].Position;
                    BallOwnerType = BallOwnershipType.Loose;
                    BallOwnerPlayerIndex = -1;
                    BallOwnerAwayIndex = -1;
                    ResetBallHandlingState();
                    PassesHome++;
                    GameEvent?.Invoke(GameEventType.Pass);
                }
            }
        }

        // Match clock
        if (!IsMatchOver && !IsHalfTime && !_resettingAfterGoal)
        {
            double previousClock = MatchClockSeconds;
            MatchClockSeconds = Math.Min(HalfDurationSeconds, MatchClockSeconds + dt * GameTimeMultiplier);
            double elapsedMatchSeconds = MatchClockSeconds - previousClock;
            AdvanceSuspensions(HomePlayers, elapsedMatchSeconds);
            AdvanceSuspensions(AwayPlayers, elapsedMatchSeconds);

            if (MatchClockSeconds >= HalfDurationSeconds)
            {
                if (CurrentHalf == 1)
                {
                    IsHalfTime = true;
                    HalfTimeScoreHome = ScoreHome;
                    HalfTimeScoreAway = ScoreAway;
                    _halfTimeCountdown = HalfTimeDisplayTicks;
                    SetStatusOverride("HALVTID", HalfTimeDisplayTicks);
                    GameEvent?.Invoke(GameEventType.HalfTime);
                    ClearAllActiveActions();
                }
                else
                {
                    IsMatchOver = true;
                    SetStatusOverride("SLUTSIGNAL", FullTimeDisplayTicks);
                    GameEvent?.Invoke(GameEventType.FullTime);
                    ClearAllActiveActions();
                }
            }
        }

        // Half-time countdown
        if (IsHalfTime)
        {
            _halfTimeCountdown--;
            if (_halfTimeCountdown <= 0)
            {
                IsHalfTime = false;
                StartSecondHalf();
            }
            return;
        }

        // Full-time: stop the game
        if (IsMatchOver) return;

        // Goal celebration visuals (do not freeze gameplay transitions)
        if (_goalCelebrationTicks > 0)
        {
            _goalCelebrationTicks--;
        }

        // Match intro pause — effects at start of match.
        // Do not return before the one-time ViewSize-based initialization
        // has had a chance to run later in Update.
        if (_matchIntroActive)
        {
            _matchIntroTicks--;
            UpdateIntroParticles(dt);
            if (_matchIntroTicks <= 0)
                _matchIntroActive = false;
            if (!_viewInitialized && ViewSize.Width <= 0)
                return;
        }

        // Fast break timers
        if (_homeFastBreakTicks > 0) _homeFastBreakTicks--;
        if (_awayFastBreakTicks > 0) _awayFastBreakTicks--;

        // Passive play tracking
        bool isHomePassivePossession = BallOwnerType == BallOwnershipType.Player && !_shootActive && !_passActive && !_dribbleActive;
        bool isAwayPassivePossession = BallOwnerType == BallOwnershipType.Opponent && !_awayShootActive && !_awayPassActive && !_dribbleActive;
        if (isHomePassivePossession || isAwayPassivePossession)
        {
            _possessionTimer += dt * GameTimeMultiplier;
            if (_possessionTimer >= PassivePlayTurnoverSeconds)
            {
                // Passive play turnover
                _possessionTimer = 0;
                PassivePlayWarningActive = false;
                if (isHomePassivePossession)
                {
                    GiveBallToOpponent(GetNearestAwayIndex(BallPos), "Passivt spel: motståndarboll");
                    ApplyRestartPause();
                }
                else
                {
                    GiveBallToPlayer(GetNearestHomeIndex(BallPos), "Passivt spel: hemmaboll");
                    ApplyRestartPause();
                }
                GameEvent?.Invoke(GameEventType.Whistle);
                return;
            }
            else if (_possessionTimer >= PassivePlayWarningSeconds && !PassivePlayWarningActive)
            {
                PassivePlayWarningActive = true;
                SetStatusOverride(isHomePassivePossession
                    ? "⚠ Passivt spel - skjut!"
                    : "⚠ Passivt spel - avsluta!", 90);
                GameEvent?.Invoke(GameEventType.Whistle);
            }
        }

        // Penalty shot processing
        if (_penaltyActive)
        {
            UpdatePenalty(dt);
            return;
        }

        if (ViewSize.Width > 0)
        {
            var centerY = ViewSize.Height / 2 - _rightGoal.Height / 2;
            _rightGoal = new Rect(ViewSize.Width - _rightGoal.Width - 8, centerY, _rightGoal.Width, _rightGoal.Height);
            _leftGoal = new Rect(8, centerY, _leftGoal.Width, _leftGoal.Height);
            if (!_viewInitialized)
            {
                InitTeam(HomePlayers, GoalCenterInset + GoalAreaRadius + 30, true);
                InitTeam(AwayPlayers, ViewSize.Width - GoalCenterInset - GoalAreaRadius - 30, false);
                if (BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex >= 0)
                    BallPos = HomePlayers[BallOwnerPlayerIndex].Position;
                _viewInitialized = true;
            }
        }
        for (int i = 0; i < TeamSize; i++)
        {
            HomePlayers[i].PreviousPosition = HomePlayers[i].Position;
            AwayPlayers[i].PreviousPosition = AwayPlayers[i].Position;
        }
        UpdatePlayers(dt);
        for (int i = 0; i < TeamSize; i++)
        {
            UpdatePlayerAnimation(HomePlayers[i], dt);
            UpdatePlayerAnimation(AwayPlayers[i], dt);
        }
        UpdateBall(dt);
        UpdateBallHeight(dt);
        UpdateConfetti(dt);
        UpdateMotionTrails(dt);
        UpdateStatus();
    }

    static void UpdatePlayerAnimation(Actor actor, double dt)
    {
        double distance = Distance(actor.Position, actor.PreviousPosition);
        actor.MovementSpeed = actor.IsSuspended ? 0 : Math.Min(distance / dt, 500);
        if (actor.MovementSpeed > CarrierMovementThreshold)
            actor.StridePhase = (actor.StridePhase + Math.Min(distance, 8) * 0.14) % (Math.PI * 2);
    }

    void UpdatePlayers(double dt)
    {
        EnsureControlledDefenderIndices();

        if (_resettingAfterGoal)
        {
            _resetCountdown--;
            bool allArrived = true;
            foreach (var team in new[] { HomePlayers, AwayPlayers })
            {
                for (int pi = 0; pi < team.Length; pi++)
                {
                    var actor = team[pi];
                    if (!actor.IsGoalkeeper)
                        actor.Velocity = Point.Zero;
                    var target = team == HomePlayers ? _goalResetHomeTargets[pi] : _goalResetAwayTargets[pi];
                    var dx = target.X - actor.Position.X;
                    var dy = target.Y - actor.Position.Y;
                    var dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist > 3)
                    {
                        allArrived = false;
                        double speed;
                        if (actor.IsGoalkeeper)
                            speed = GoalResetKeeperSpeed;
                        else if ((BallOwnerPlayerIndex >= 0 && team == HomePlayers && pi == BallOwnerPlayerIndex)
                              || (BallOwnerAwayIndex >= 0 && team == AwayPlayers && pi == BallOwnerAwayIndex))
                            speed = GoalResetCarrierSpeed;
                        else
                            speed = GoalResetBaseFieldSpeed + (pi * GoalResetSpeedStepPerLane);
                        var step = Math.Min(speed * dt, dist);
                        actor.Position = new Point(
                            actor.Position.X + dx / dist * step,
                            actor.Position.Y + dy / dist * step);
                    }
                    else
                    {
                        actor.Position = target;
                    }
                }
            }

            if (BallOwnerPlayerIndex >= 0)
                BallPos = LerpPoint(BallPos, HomePlayers[BallOwnerPlayerIndex].Position, 0.35);
            else if (BallOwnerAwayIndex >= 0)
                BallPos = LerpPoint(BallPos, AwayPlayers[BallOwnerAwayIndex].Position, 0.35);

            if (allArrived || _resetCountdown <= 0)
            {
                _resettingAfterGoal = false;
                // No instant snap — remaining players will transition smoothly
                // via normal game logic (lerp-based movement)
            }

            return;
        }

        double defenseFrontX = AwayPlayers.Skip(1).Min(a => a.Position.X);
        double rawPressLineX = defenseFrontX - 36;
        _smoothedPressLineX = Lerp(_smoothedPressLineX, rawPressLineX, 0.08);
        double pressLineX = _smoothedPressLineX;

        // Owner movement: joystick gives direct control; otherwise auto-advance smoothly
        if (BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex >= 0)
        {
            var owner = HomePlayers[BallOwnerPlayerIndex];
            if (owner.IsSuspended)
            {
                owner.Velocity = Point.Zero;
                GiveBallToOpponent(GetNearestAwayIndex(owner.Position), "Spelare utvisad: motståndarboll");
                ApplyRestartPause();
                return;
            }

            var previousOwnerPosition = owner.Position;
            double fastBreakMult = _homeFastBreakTicks > 0 ? FastBreakSpeedMultiplier : 1.0;
            bool hasManualInput = Math.Abs(ActiveMoveInput.X) > CarrierMovementThreshold || Math.Abs(ActiveMoveInput.Y) > CarrierMovementThreshold
                                  || _advanceBoost || Math.Abs(_attackDiagonalBoostY) > 0.1;

            if (_freeThrowCooldownTicks > 0)
            {
                owner.Velocity = Point.Zero;
                // Ball carrier must stay still during free throw whistle pause
            }
            else if (hasManualInput)
            {
                owner.Velocity = Point.Zero;
                // Direct joystick / button control
                double forwardExtra = _advanceBoost ? 220 : 0;
                double diagonalForwardExtra = _attackDiagonalBoostY == 0 ? 0 : 140;
                var nextPos = new Point(
                    owner.Position.X + (ActiveMoveInput.X + forwardExtra + diagonalForwardExtra) * dt * fastBreakMult,
                    owner.Position.Y + (ActiveMoveInput.Y + _attackDiagonalBoostY) * dt * fastBreakMult);
                owner.Position = nextPos;
            }
            else if (owner.IsGoalkeeper)
            {
                // No manual input: auto-advance naturally toward the press line
                double targetX = Math.Min(pressLineX - 40, ViewSize.Width - 250);
                targetX = Math.Max(owner.BaseX + 20, targetX);
                double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
                double lerpRate = _homeFastBreakTicks > 0 ? 0.04 : 0.025;
                owner.Position = new Point(
                    Lerp(owner.Position.X, targetX, lerpRate),
                    Lerp(owner.Position.Y, centerY, 0.01));
            }
            else
            {
                var target = GetAttackingPosition(BallOwnerPlayerIndex, homeAttacking: true);
                MoveActorTowardTarget(owner, GetOutfieldMovementTarget(owner.Position, target), dt, fastBreakMult);
            }

            if (IsInsideRightGoalArea(owner.Position))
            {
                GiveBallToOpponent(GetNearestAwayIndex(owner.Position), "Målgård: motståndarboll");
                ApplyRestartPause();
                return;
            }

            ClampActor(owner);
            if (hasManualInput)
                RecordControlledVelocity(owner, previousOwnerPosition, dt);

            if (TrackBallCarrierHandling(owner, previousOwnerPosition, dt))
                return;

            if (_freeThrowCooldownTicks == 0 && TryHandleFrontalDefense(owner))
            {
                // event handled in helper
            }
        }

        // Supporting players
        int homeAttackFocusIndex = GetHomeAttackFocusIndex();
        int awayAttackFocusIndex = GetAwayAttackFocusIndex();
        bool homeDefendingFormation = (BallOwnerType == BallOwnershipType.Opponent)
            || (BallOwnerType == BallOwnershipType.Loose && !_passActive) || _shootActive;
        double homeDefenseBallY = awayAttackFocusIndex >= 0
            ? AwayPlayers[awayAttackFocusIndex].Position.Y
            : BallPos.Y;
        int homePressingDefenderIndex = homeDefendingFormation
            ? GetPressingDefenderIndex(HomePlayers, homeDefenseBallY, awayAttackFocusIndex, homeDefending: true)
            : -1;
        if (_retreatingFormerOwner)
        {
            _retreatingFormerOwner = false;
            _formerOwnerIndex = -1;
        }
        for (int i = 1; i < HomePlayers.Length; i++)
        {
            // Suspended players stay off-field
            if (HomePlayers[i].IsSuspended)
            {
                HomePlayers[i].Velocity = Point.Zero;
                HomePlayers[i].Position = new Point(20, 30); // bench area top-left
                continue;
            }
            if (BallOwnerType == BallOwnershipType.Player && i == BallOwnerPlayerIndex) continue;
            if (IsHomeDefending && i == ControlledDefenderIndex)
            {
                var hasManualDefenseInput = Math.Abs(ActiveMoveInput.X) > 0.1
                                            || Math.Abs(ActiveMoveInput.Y) > 0.1
                                            || _defenderAdvanceBoost
                                            || Math.Abs(_defenderSideBoostY) > 0.1
                                            || Math.Abs(_defenderDiagBoostY) > 0.1;
                if (hasManualDefenseInput)
                {
                    var c = HomePlayers[i];
                    var previousPosition = c.Position;
                    c.Velocity = Point.Zero;
                    const double defenderControlBoost = 1.7;
                    double forwardBoost = _defenderAdvanceBoost ? 180 : 0;
                    double sideBoost = _defenderSideBoostY;
                    double diagForwardBoost = Math.Abs(_defenderDiagBoostY) > 0.1 ? 140 : 0;
                    double diagSideBoost = _defenderDiagBoostY;
                    double sideForwardBoost = Math.Abs(_defenderSideBoostY) > 0.1 ? 120 : 0;
                    c.Position = new Point(
                        c.Position.X + (ActiveMoveInput.X * defenderControlBoost + forwardBoost + sideForwardBoost + diagForwardBoost) * dt,
                        c.Position.Y + (ActiveMoveInput.Y * defenderControlBoost + sideBoost + diagSideBoost) * dt);
                    ClampActor(c);
                    RecordControlledVelocity(c, previousPosition, dt);
                    continue;
                }
            }
            var p = HomePlayers[i];
            if (homeDefendingFormation)
            {
                var defensiveTarget = GetDefensiveTarget(
                    i, AwayPlayers, awayAttackFocusIndex, homeDefenseBallY, homePressingDefenderIndex, homeDefending: true);
                defensiveTarget = ApplyTacticalMovement(p, i, defensiveTarget, homeTeam: true, defending: true,
                    homeDefenseBallY, dt, suppressDrift: i == homePressingDefenderIndex);
                MoveActorTowardTarget(p, GetDefensiveMovementTarget(p.Position, defensiveTarget, homeDefending: true), dt);
                ClampActor(p);
                continue;
            }
            double movementSpeedMultiplier = (_passActive && i == _passTargetHomeIndex) ? 1.5 : 1.0;
            var attackTarget = GetAttackingPosition(i, homeAttacking: true);
            attackTarget = ApplyTacticalMovement(p, i, attackTarget, homeTeam: true, defending: false, BallPos.Y, dt,
                suppressDrift: (_passActive && i == _passTargetHomeIndex) || _homeFastBreakTicks > 0);
            MoveActorTowardTarget(p, GetOutfieldMovementTarget(p.Position, attackTarget), dt, movementSpeedMultiplier);
            ClampActor(p);
        }

        // Goalkeeper AI
        var homeGK = HomePlayers[0];
        double gkCenterY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        double gkMinY = gkCenterY - GoalMouthHalf;
        double gkMaxY = gkCenterY + GoalMouthHalf;

        // Home goalkeeper reacts to away shots
        bool homeGKHasBall = BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex == 0;
        if (!homeGKHasBall)
        {
            if (_awayShootActive)
            {
                double reactionNoise = Math.Sin(Environment.TickCount / 120.0) * 12;
                double targetY = Math.Clamp(_awayShootEnd.Y + reactionNoise, gkMinY, gkMaxY);
                homeGK.Position = new Point(homeGK.BaseX, Lerp(homeGK.Position.Y, targetY, 0.12));
            }
            else if (BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex >= 0)
            {
                // Opponent attacking: stay near goal and track ball carrier within goal mouth
                double targetY = Math.Clamp(AwayPlayers[BallOwnerAwayIndex].Position.Y, gkMinY, gkMaxY);
                homeGK.Position = new Point(homeGK.BaseX, Lerp(homeGK.Position.Y, targetY, 0.08));
            }
            else if (BallOwnerType == BallOwnershipType.Player)
            {
                // Home team attacking: advance forward to act as outlet pass option
                double advancedX = GoalCenterInset + GoalAreaRadius + GoalkeeperAdvanceOffset;
                var gSwing = Math.Sin(Environment.TickCount / 700.0) * 30;
                double targetY = Math.Clamp(gkCenterY + gSwing, gkMinY, gkMaxY);
                homeGK.Position = new Point(
                    Lerp(homeGK.Position.X, advancedX, 0.03),
                    Lerp(homeGK.Position.Y, targetY, 0.04));
            }
            else
            {
                // Neutral / loose ball: retreat toward goal
                var gSwing = Math.Sin(Environment.TickCount / 700.0) * 30;
                double targetY = Math.Clamp(gkCenterY + gSwing, gkMinY, gkMaxY);
                homeGK.Position = new Point(
                    Lerp(homeGK.Position.X, homeGK.BaseX, 0.06),
                    Lerp(homeGK.Position.Y, targetY, 0.05));
            }
        }
        ClampActor(homeGK);

        // Away goalkeeper reacts to home shots
        // (skip AI movement when GK has the ball — auto-throw handles transition)
        var awayGK = AwayPlayers[0];
        bool awayGKHasBall = BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex == 0;
        if (!awayGKHasBall)
        {
            if (_shootActive)
            {
                double reactionNoise = Math.Sin(Environment.TickCount / 120.0 + 2) * 12;
                double targetY = Math.Clamp(_shootEnd.Y + reactionNoise, gkMinY, gkMaxY);
                awayGK.Position = new Point(awayGK.BaseX, Lerp(awayGK.Position.Y, targetY, 0.12));
            }
            else if (BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex >= 0)
            {
                // Home team attacking: stay near goal and track ball carrier within goal mouth
                double targetY = Math.Clamp(HomePlayers[BallOwnerPlayerIndex].Position.Y, gkMinY, gkMaxY);
                awayGK.Position = new Point(awayGK.BaseX, Lerp(awayGK.Position.Y, targetY, 0.08));
            }
            else if (BallOwnerType == BallOwnershipType.Opponent)
            {
                // Away team attacking: advance forward from goal
                double advancedX = ViewSize.Width > 0
                    ? ViewSize.Width - GoalCenterInset - GoalAreaRadius - GoalkeeperAdvanceOffset
                    : awayGK.BaseX;
                var gSwing = Math.Sin(Environment.TickCount / 700.0 + 3) * 30;
                double targetY = Math.Clamp(gkCenterY + gSwing, gkMinY, gkMaxY);
                awayGK.Position = new Point(
                    Lerp(awayGK.Position.X, advancedX, 0.03),
                    Lerp(awayGK.Position.Y, targetY, 0.04));
            }
            else
            {
                // Neutral / loose ball: retreat toward goal
                var gSwing = Math.Sin(Environment.TickCount / 700.0 + 3) * 30;
                double targetY = Math.Clamp(gkCenterY + gSwing, gkMinY, gkMaxY);
                awayGK.Position = new Point(
                    Lerp(awayGK.Position.X, awayGK.BaseX, 0.06),
                    Lerp(awayGK.Position.Y, targetY, 0.05));
            }
        }
        ClampActor(awayGK);

        bool awayAttacking = (BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex >= 0) || _awayPassActive || _awayShootActive;
        double awayDefenseBallY = homeAttackFocusIndex >= 0
            ? HomePlayers[homeAttackFocusIndex].Position.Y
            : BallPos.Y;
        int awayPressingDefenderIndex = !awayAttacking
            ? GetPressingDefenderIndex(AwayPlayers, awayDefenseBallY, homeAttackFocusIndex, homeDefending: false)
            : -1;

        for (int i = 0; i < AwayPlayers.Length; i++)
        {
            var a = AwayPlayers[i];
            if (a.IsGoalkeeper)
            {
                // handled separately above
                ClampActor(a);
                continue;
            }

            if (a.IsSuspended)
            {
                a.Velocity = Point.Zero;
                a.Position = new Point(ViewSize.Width > 0 ? ViewSize.Width - 20 : 700, 30);
                continue;
            }

            if (!awayAttacking)
            {
                // In two-player mode, player 2 can control a specific defender
                if (Mode == GameMode.TwoPlayerLocal && i == ControlledAwayDefenderIndex)
                {
                    bool hasManualDefense2 = Math.Abs(AwayActiveMoveInput.X) > 0.1
                                              || Math.Abs(AwayActiveMoveInput.Y) > 0.1
                                              || _awayAdvanceBoost2;
                    if (hasManualDefense2)
                    {
                        var previousPosition = a.Position;
                        a.Velocity = Point.Zero;
                        const double defenderControlBoost = 1.7;
                        double forwardBoost = _awayAdvanceBoost2 ? -180 : 0; // negative = step out leftward to pressure home attackers
                        a.Position = new Point(
                            a.Position.X + (AwayActiveMoveInput.X * defenderControlBoost + forwardBoost) * dt,
                            a.Position.Y + AwayActiveMoveInput.Y * defenderControlBoost * dt);
                        ClampActor(a);
                        RecordControlledVelocity(a, previousPosition, dt);
                        continue;
                    }
                }

                var defensiveTarget = GetDefensiveTarget(
                    i, HomePlayers, homeAttackFocusIndex, awayDefenseBallY, awayPressingDefenderIndex, homeDefending: false);
                defensiveTarget = ApplyTacticalMovement(a, i, defensiveTarget, homeTeam: false, defending: true,
                    awayDefenseBallY, dt, suppressDrift: i == awayPressingDefenderIndex);
                MoveActorTowardTarget(a, GetDefensiveMovementTarget(a.Position, defensiveTarget, homeDefending: false), dt);
                ClampActor(a);
                continue;
            }

            if (awayAttacking && i == BallOwnerAwayIndex)
            {
                var previousAwayOwnerPosition = a.Position;
                if (RejectBallHandlingActionIfIllegal())
                    return;
                if (_freeThrowCooldownTicks > 0)
                {
                    a.Velocity = Point.Zero;
                    ClampActor(a);
                    continue;
                }
                double fastBreakMult = _awayFastBreakTicks > 0 ? FastBreakSpeedMultiplier : 1.0;

                if (Mode == GameMode.TwoPlayerLocal)
                {
                    // Player 2 direct control of away ball carrier
                    bool hasManualInput2 = Math.Abs(AwayActiveMoveInput.X) > CarrierMovementThreshold || Math.Abs(AwayActiveMoveInput.Y) > CarrierMovementThreshold || _awayAdvanceBoost2;
                    if (hasManualInput2)
                    {
                        a.Velocity = Point.Zero;
                        double forwardExtra = _awayAdvanceBoost2 ? -220 : 0; // negative = attacking left
                        var nextPos = new Point(
                            a.Position.X + (AwayActiveMoveInput.X + forwardExtra) * dt * fastBreakMult,
                            a.Position.Y + AwayActiveMoveInput.Y * dt * fastBreakMult);
                        a.Position = nextPos;
                    }
                    else
                    {
                        var target = GetAttackingPosition(i, homeAttacking: false);
                        MoveActorTowardTarget(a, GetOutfieldMovementTarget(a.Position, target), dt, fastBreakMult);
                    }

                    // In two-player mode, shooting is manual — no auto-shoot at attack stop line

                    if (IsInsideLeftGoalArea(a.Position))
                    {
                        GiveBallToPlayer(GetNearestHomeIndex(a.Position), "Målgård: motståndarboll");
                        ApplyRestartPause();
                        ClampActor(a);
                        return;
                    }
                    ClampActor(a);
                    if (hasManualInput2)
                        RecordControlledVelocity(a, previousAwayOwnerPosition, dt);
                    if (TrackBallCarrierHandling(a, previousAwayOwnerPosition, dt))
                        return;
                    continue;
                }

                if (_awayBreakthrough)
                {
                    // Preserve the breakthrough pace and each player's approach side.
                    double attackStopX = GoalCenterInset + GoalAreaRadius + 30;
                    // Varied breakthrough angles: wings go wide, backs cut inside
                    bool isWing = (i == 1 || i == 6); // top/bottom wing
                    double targetY;
                    if (isWing)
                    {
                        // Wing attacks from wide angle
                        double wingY = i == 1 ? ViewSize.Height * 0.2 : ViewSize.Height * 0.8;
                        targetY = Lerp(wingY, ViewSize.Height / 2, 0.3);
                    }
                    else
                    {
                        // Backs cut toward center with slight offset
                        double offset = i <= 3 ? -40 : 40;
                        targetY = ViewSize.Height / 2 + offset;
                    }
                    var target = new Point(attackStopX, targetY);
                    MoveActorTowardTarget(a, GetOutfieldMovementTarget(a.Position, target), dt,
                        AwayBreakthroughSpeed / AIOutfieldMaxSpeed * fastBreakMult);
                    ClampActor(a);
                    if (TrackBallCarrierHandling(a, previousAwayOwnerPosition, dt))
                        return;

                    var awayShootLineX = attackStopX + 4;
                    if (!_awayShootActive && a.Position.X <= awayShootLineX)
                        StartAwayShoot(a.Position);
                }
                else
                {
                    var arcPos = GetAttackingPosition(i, homeAttacking: false);
                    MoveActorTowardTarget(a, GetOutfieldMovementTarget(a.Position, arcPos), dt, fastBreakMult);
                    ClampActor(a);
                    if (TrackBallCarrierHandling(a, previousAwayOwnerPosition, dt))
                        return;

                    // Pass or breakthrough decision (only when near arc) — difficulty adjusted
                    if (!_awayPassActive && _awayPassCooldownTicks == 0 && _freeThrowCooldownTicks == 0 && a.Position.X <= arcPos.X + AwayPushForwardThreshold)
                    {
                        if (TryStartAwayDirectShot(i, a.Position, arcPos.X))
                        {
                            continue;
                        }

                        // After enough passes, chance to break through
                        double breakChance = _awayBuildupPasses >= 3 ? 0.015 * _diffBreakthroughMult : 0.0;
                        if (_awayBuildupPasses >= 6) breakChance = 0.04 * _diffBreakthroughMult;
                        // Fast break: higher breakthrough chance when on fast break
                        if (_awayFastBreakTicks > 0) breakChance = 0.08 * _diffBreakthroughMult;
                        if (_awayFreeThrowAttackTicks > 0) breakChance += 0.04 * _diffBreakthroughMult;
                        if (PassivePlayWarningActive) breakChance += 0.03 * _diffBreakthroughMult;

                        if (Random.Shared.NextDouble() < breakChance)
                        {
                            _awayBreakthrough = true;
                            if (_awayFastBreakTicks > 0)
                                SetStatusOverride("Kontring!", 50);
                            else
                                SetStatusOverride("Genombrott!", 50);
                        }
                        else
                        {
                            StartAwayPass(i);
                        }
                    }
                }
            }
            else
            {
                var target = GetAttackingPosition(i, homeAttacking: false);
                target = ApplyTacticalMovement(a, i, target, homeTeam: false, defending: false, BallPos.Y, dt,
                    suppressDrift: (_awayPassActive && i == _awayPassTargetIndex) || _awayFastBreakTicks > 0);
                MoveActorTowardTarget(a, GetOutfieldMovementTarget(a.Position, target), dt,
                    _awayPassActive && i == _awayPassTargetIndex
                        ? 1.5
                        : (_awayFastBreakTicks > 0 ? 1.4 : 1.0));
            }
            ClampActor(a);
        }

        // Tackle cooldown tick
        if (_tackleCooldownTicks > 0) _tackleCooldownTicks--;

        // Free throw cooldown tick
        if (_freeThrowCooldownTicks > 0)
        {
            EnforceFreeThrowSpacing();
            _freeThrowCooldownTicks--;
            if (_freeThrowCooldownTicks == 0)
                _freeThrowSpacingActive = false;
        }

        // Defensive tackle: home defenders can stop the away ball carrier
        if (BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex >= 1 && _tackleCooldownTicks == 0 && _freeThrowCooldownTicks == 0)
            TryHandleDefensiveTackle();
    }

    void UpdateBall(double dt)
    {
        if (_resettingAfterGoal) return;

        if (_dribbleActive)
        {
            var dribbleCarrier = _dribbleOwnerType == BallOwnershipType.Player
                && _dribbleOwnerIndex >= 0
                && _dribbleOwnerIndex < HomePlayers.Length
                ? HomePlayers[_dribbleOwnerIndex]
                : _dribbleOwnerType == BallOwnershipType.Opponent
                    && _dribbleOwnerIndex >= 0
                    && _dribbleOwnerIndex < AwayPlayers.Length
                    ? AwayPlayers[_dribbleOwnerIndex]
                    : null;

            if (dribbleCarrier is null || dribbleCarrier.IsSuspended)
            {
                ResetBallHandlingState();
                BallHeight = 0;
                return;
            }

            _dribbleTime = (_dribbleTime + dt) % DribbleDurationSeconds;
            BallPos = dribbleCarrier.Position;
            return;
        }

        if (_awayPassActive && _awayPassTargetIndex >= 0)
        {
            var target = AwayPlayers[_awayPassTargetIndex].Position;
            BallPos = LerpPoint(BallPos, target, 0.32);

            // Home defenders can intercept away passes — difficulty adjusted
            for (int i = 1; i < HomePlayers.Length; i++)
            {
                if (HomePlayers[i].IsSuspended) continue;
                double interceptDist = Distance(BallPos, HomePlayers[i].Position);
                if (interceptDist < PassInterceptDistance)
                {
                    double chance = PassInterceptChance;
                    if (IsHomeDefending && i == ControlledDefenderIndex)
                        chance += ControlledDefenderInterceptBonus;
                    // Difficulty: easier = lower chance for AI passes to be intercepted? No — this is
                    // the player intercepting AI passes, so easier = higher chance
                    chance += _diffTackleStealBonus * 0.5;
                    if (Random.Shared.NextDouble() < chance)
                    {
                        _awayPassActive = false;
                        _awayPassTargetIndex = -1;
                        GameEvent?.Invoke(GameEventType.Interception);
                        GiveBallToPlayer(i, "Passbrytning!");
                        return;
                    }
                }
            }

            if (Distance(BallPos, target) < 14)
            {
                BallOwnerType = BallOwnershipType.Opponent;
                BallOwnerAwayIndex = _awayPassTargetIndex;
                ControlledAwayAttackerIndex = _awayPassTargetIndex;
                BallOwnerPlayerIndex = -1;
                _awayPassActive = false;
                ResetBallHandlingState();
            }
            return;
        }

        if (_awayShootActive)
        {
            _awayShootTime += (float)dt;
            var t = Math.Clamp(_awayShootTime / 0.55f, 0f, 1f);
            var ease = t * t * (3 - 2 * t);
            BallPos = LerpPoint(_awayShootStart, _awayShootEnd, ease);
            if (t >= 1f)
            {
                _awayShootActive = false;
                bool onTarget = _leftGoal.Contains(BallPos);

                // GK save check — only applicable when the shot is on target
                if (onTarget)
                {
                var homeKeeper = HomePlayers[0];
                double awayShotDist = Distance(_awayShootStart, _awayShootEnd);
                double gkDist = DistanceToSegment(homeKeeper.Position, _awayShootStart, _awayShootEnd);
                if (gkDist < GoalkeeperSaveRadius)
                {
                    double distFactor = Math.Clamp(awayShotDist / MaxShotDistance, 0, 1);
                    double saveChance = OnTargetSaveBase + distFactor * OnTargetDistBonus + _diffHomeGkBonus;
                    saveChance -= (awayShotDist < 200 ? OnTargetCloseRangePenalty : 0);
                    double posBonus = Math.Clamp(1.0 - gkDist / GoalkeeperSaveRadius, 0, 1) * OnTargetPositionBonus;
                    saveChance += posBonus;
                    if (Random.Shared.NextDouble() < saveChance)
                    {
                        GameEvent?.Invoke(GameEventType.Save);
                        SavesHome++;
                        BallPos = homeKeeper.Position;
                        GiveBallToPlayer(0, "Målvaktsräddning!");
                        _homeKeeperHoldTicks = HomeGoalkeeperOutletHoldTicks; // hold briefly before fast-break throw
                        return;
                    }
                }
                }

                var interceptor = TryGetInterception(HomePlayers, 1, _awayShootStart, _awayShootEnd, ShotInterceptChance);
                if (interceptor >= 1)
                {
                    GameEvent?.Invoke(GameEventType.Interception);
                    GiveBallToPlayer(interceptor, "Brytning av försvarare!");
                    return;
                }

                if (onTarget)
                {
                    ScoreAway++;
                    SetStatusOverride("Borta gör mål!", 120);
                    GameEvent?.Invoke(GameEventType.GoalAway);
                    ResetAfterScore(homeScored: false);
                }
                else
                {
                    GiveBallToPlayer(GetNearestHomeIndex(BallPos), "Skott utanför");
                    ApplyRestartPause();
                }
            }
            return;
        }

        if (_shootActive)
        {
            _shootTime += (float)dt;
            var t = Math.Clamp(_shootTime / 0.6f, 0f, 1f);
            var ease = t * t * (3 - 2 * t);
            BallPos = LerpPoint(_shootStart, _shootEnd, ease);
            if (t >= 1f)
            {
                _shootActive = false;
                bool onTarget = _rightGoal.Contains(BallPos);

                // Away GK save check — only applicable when the shot is on target
                if (onTarget)
                {
                var awayKeeper = AwayPlayers[0];
                double homeShotDist = Distance(_shootStart, _shootEnd);
                double gkDist = DistanceToSegment(awayKeeper.Position, _shootStart, _shootEnd);
                if (gkDist < GoalkeeperSaveRadius)
                {
                    double distFactor = Math.Clamp(homeShotDist / MaxShotDistance, 0, 1);
                    double saveChance = OnTargetSaveBase + distFactor * OnTargetDistBonus + _diffAwayGkBonus;
                    saveChance -= (homeShotDist < 200 ? OnTargetCloseRangePenalty : 0);
                    double posBonus = Math.Clamp(1.0 - gkDist / GoalkeeperSaveRadius, 0, 1) * OnTargetPositionBonus;
                    saveChance += posBonus;
                    if (Random.Shared.NextDouble() < saveChance)
                    {
                        GameEvent?.Invoke(GameEventType.Save);
                        SavesAway++;
                        BallPos = awayKeeper.Position;
                        GiveBallToOpponent(0, "Målvaktsräddning");
                        _keeperHoldTicks = GoalkeeperOutletHoldTicks;
                        return;
                    }
                }
                }

                var interceptor = TryGetInterception(AwayPlayers, 1, _shootStart, _shootEnd, ShotInterceptChance);
                if (interceptor >= 1)
                {
                    GameEvent?.Invoke(GameEventType.Interception);
                    GiveBallToOpponent(interceptor, "Brytning av försvarare");
                    return;
                }

                if (onTarget)
                {
                    ScoreHome++;
                    SetStatusOverride("MÅL! 🎉", 120);
                    GameEvent?.Invoke(GameEventType.GoalHome);
                    ResetAfterScore(homeScored: true);
                }
                else
                {
                    GiveBallToOpponent(GetNearestAwayIndex(BallPos), "Skott utanför");
                    ApplyRestartPause();
                }
            }
            return;
        }

        if (_passActive)
        {
            var target = HomePlayers[_passTargetHomeIndex].Position;
            BallPos = LerpPoint(BallPos, target, 0.35);

            // Away defenders can intercept home passes — difficulty adjusted
            for (int i = 1; i < AwayPlayers.Length; i++)
            {
                if (AwayPlayers[i].IsSuspended) continue;
                double interceptDist = Distance(BallPos, AwayPlayers[i].Position);
                if (interceptDist < PassInterceptDistance)
                {
                    double chance = PassInterceptChance * _diffInterceptMult;
                    if (interceptDist < PassInterceptDistance * 0.6)
                        chance += 0.08 * _diffInterceptMult;
                    if (Random.Shared.NextDouble() < chance)
                    {
                        _passActive = false;
                        _passTargetHomeIndex = -1;
                        GameEvent?.Invoke(GameEventType.Interception);
                        GiveBallToOpponent(i, "Passbrytning!");
                        return;
                    }
                }
            }

            if (Distance(BallPos, target) < 14)
            {
                BallOwnerType = BallOwnershipType.Player;
                BallOwnerPlayerIndex = _passTargetHomeIndex;
                _passActive = false;
                ResetBallHandlingState();
            }
            return;
        }

        if (BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex >= 0)
        {
            BallPos = LerpPoint(BallPos, HomePlayers[BallOwnerPlayerIndex].Position, 0.25);
        }
        else if (BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex >= 0)
        {
            BallPos = LerpPoint(BallPos, AwayPlayers[BallOwnerAwayIndex].Position, 0.25);
        }
        else if (BallOwnerType == BallOwnershipType.Loose)
        {
            // Both teams compete for loose ball
            Actor? nearestHome = null; double bestHomeDist = double.MaxValue;
            int nearestHomeIdx = -1;
            for (int i = 1; i < HomePlayers.Length; i++)
            {
                if (HomePlayers[i].IsSuspended) continue;
                var d = Distance(BallPos, HomePlayers[i].Position);
                if (d < bestHomeDist) { bestHomeDist = d; nearestHome = HomePlayers[i]; nearestHomeIdx = i; }
            }

            Actor? nearestAway = null; double bestAwayDist = double.MaxValue;
            int nearestAwayIdx = -1;
            for (int i = 1; i < AwayPlayers.Length; i++)
            {
                if (AwayPlayers[i].IsSuspended) continue;
                var d = Distance(BallPos, AwayPlayers[i].Position);
                if (d < bestAwayDist) { bestAwayDist = d; nearestAway = AwayPlayers[i]; nearestAwayIdx = i; }
            }

            // Move ball toward whichever player is closer
            double pickupDist = 18;
            if (nearestHome != null && bestHomeDist <= bestAwayDist)
            {
                BallPos = LerpPoint(BallPos, nearestHome.Position, 0.08);
                if (bestHomeDist < pickupDist)
                {
                    BallOwnerType = BallOwnershipType.Player;
                    BallOwnerPlayerIndex = nearestHomeIdx;
                    ResetBallHandlingState();
                }
            }
            else if (nearestAway != null)
            {
                BallPos = LerpPoint(BallPos, nearestAway.Position, 0.08);
                if (bestAwayDist < pickupDist)
                {
                    BallOwnerType = BallOwnershipType.Opponent;
                    BallOwnerAwayIndex = nearestAwayIdx;
                    BallOwnerPlayerIndex = -1;
                    _awayPassCooldownTicks = _diffPassCooldownBase;
                    ResetBallHandlingState();
                }
            }
        }
    }

    void ResetAfterScore(bool homeScored)
    {
        _goalCelebrationTicks = 45;
        GoalCelebrationText = homeScored ? "MÅL! 🎉" : "Motståndarens mål!";

        // Spawn confetti from the goal area
        SpawnConfetti(homeScored);

        double homeFieldBase = GoalCenterInset + GoalAreaRadius + 30;
        double awayFieldBase = ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - GoalAreaRadius - 30 : 700;
        SetTeamBasePositions(HomePlayers, homeFieldBase, true);
        SetTeamBasePositions(AwayPlayers, awayFieldBase, false);
        ResetTacticalMovement();
        EnsureControlledDefenderIndices();
        ClearAllActiveActions();
        _viewInitialized = true;
        _resettingAfterGoal = true;
        _resetCountdown = GoalResetDurationTicks;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;

        double throwOffCenterX = ViewSize.Width > 0 ? ViewSize.Width / 2 : 350;
        double throwOffCenterY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        if (homeScored)
        {
            int awayThrowOffCarrierIndex = GetThrowOffCarrierIndex(AwayPlayers);
            BallOwnerType = BallOwnershipType.Opponent;
            BallOwnerAwayIndex = awayThrowOffCarrierIndex;
            BallOwnerPlayerIndex = -1;
            _awayBuildupPasses = 0;
            _awayBreakthrough = false;
            _awayPassCooldownTicks = 50;
            PositionForThrowOff(AwayPlayers[awayThrowOffCarrierIndex], throwOffCenterX, throwOffCenterY);
            for (int i = 1; i < AwayPlayers.Length; i++)
            {
                if (i == awayThrowOffCarrierIndex) continue;
                double staggerX = ViewSize.Width > 0 ? ViewSize.Width * 0.6 + i * 15 : 500;
                AwayPlayers[i].BaseX = Math.Min(staggerX, AwayPlayers[i].BaseX);
            }
            PrepareGoalResetTargets(false, throwOffCenterX, throwOffCenterY);
        }
        else
        {
            int homeThrowOffCarrierIndex = GetThrowOffCarrierIndex(HomePlayers);
            BallOwnerType = BallOwnershipType.Player;
            BallOwnerPlayerIndex = homeThrowOffCarrierIndex;
            BallOwnerAwayIndex = -1;
            PositionForThrowOff(HomePlayers[homeThrowOffCarrierIndex], throwOffCenterX, throwOffCenterY);
            for (int i = 1; i < HomePlayers.Length; i++)
            {
                if (i == homeThrowOffCarrierIndex) continue;
                double staggerX = ViewSize.Width > 0 ? ViewSize.Width * 0.4 - i * 15 : 200;
                HomePlayers[i].BaseX = Math.Max(staggerX, HomePlayers[i].BaseX);
            }
            PrepareGoalResetTargets(true, throwOffCenterX, throwOffCenterY);
        }
        SetStatusOverride("Avkast", 75);
    }

    void UpdateStatus()
    {
        if (_statusOverrideTicks > 0)
        {
            _statusOverrideTicks--;
            StatusText = _statusOverrideText;
            return;
        }

        if (IsMatchOver) { StatusText = ScoreHome > ScoreAway ? "Seger!" : ScoreHome < ScoreAway ? "Förlust" : "Oavgjort"; return; }
        if (IsHalfTime) { StatusText = "HALVTID"; return; }
        if (_penaltyActive) { StatusText = _penaltyIsHome ? "Straffskytte - Hemma" : "Straffskytte - Borta"; return; }
        if (_shootActive) { StatusText = "Skott!"; return; }
        if (_awayShootActive) { StatusText = "Motståndaren skjuter!"; return; }
        if (_passActive) { StatusText = "Pass i luften"; return; }
        if (_freeThrowCooldownTicks > 0)
        {
            StatusText = BallOwnerType == BallOwnershipType.Player
                ? "Frikast - Hemma startar"
                : BallOwnerType == BallOwnershipType.Opponent
                    ? "Frikast - Borta startar"
                    : "Frikast";
            return;
        }
        if (PassivePlayWarningActive)
        {
            bool awayHasEffectivePossession = BallOwnerType == BallOwnershipType.Opponent || _awayPassActive || _awayShootActive;
            StatusText = awayHasEffectivePossession
                ? "⚠ Passivt spel - avsluta!"
                : "⚠ Passivt spel - skjut!";
            return;
        }

        string fastBreakIndicator = _homeFastBreakTicks > 0 ? " ⚡ Kontring!" : "";
        StatusText = BallOwnerType switch
        {
            BallOwnershipType.Player => $"Boll: Hemma #{BallOwnerPlayerIndex}{fastBreakIndicator}",
            BallOwnershipType.Opponent => $"Försvarar med #{ControlledDefenderIndex} | Borta #{BallOwnerAwayIndex}" + (_awayFastBreakTicks > 0 ? " ⚡" : ""),
            _ => "Lös boll"
        };
    }

    void ResetAIOutfieldVelocities()
    {
        foreach (var team in new[] { HomePlayers, AwayPlayers })
            for (int i = 1; i < team.Length; i++)
                team[i].Velocity = Point.Zero;
    }

    static void RecordControlledVelocity(Actor actor, Point previousPosition, double dt)
    {
        if (actor.IsGoalkeeper || dt <= 0) return;
        // Direct input stays immediate; releasing it hands the actual speed back to the AI.
        actor.Velocity = new Point(
            (actor.Position.X - previousPosition.X) / dt,
            (actor.Position.Y - previousPosition.Y) / dt);
    }

    void MoveActorTowardTarget(Actor actor, Point target, double dt, double speedMultiplier = 1.0)
    {
        if (dt <= 0 || actor.IsGoalkeeper || actor.IsSuspended)
        {
            actor.Velocity = Point.Zero;
            return;
        }

        double dx = target.X - actor.Position.X;
        double dy = target.Y - actor.Position.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double currentSpeed = Math.Sqrt(
            actor.Velocity.X * actor.Velocity.X + actor.Velocity.Y * actor.Velocity.Y);
        if (distance < 0.5 && currentSpeed < 3)
        {
            actor.Position = target;
            actor.Velocity = Point.Zero;
            return;
        }

        double desiredSpeed = Math.Min(
            AIOutfieldMaxSpeed * speedMultiplier,
            Math.Sqrt(2 * AIOutfieldDeceleration * distance));
        double desiredVelocityX = distance > 0 ? dx / distance * desiredSpeed : 0;
        double desiredVelocityY = distance > 0 ? dy / distance * desiredSpeed : 0;
        double velocityDeltaX = desiredVelocityX - actor.Velocity.X;
        double velocityDeltaY = desiredVelocityY - actor.Velocity.Y;
        double velocityDelta = Math.Sqrt(velocityDeltaX * velocityDeltaX + velocityDeltaY * velocityDeltaY);
        double currentTowardTarget = actor.Velocity.X * desiredVelocityX + actor.Velocity.Y * desiredVelocityY;
        double maxVelocityChange = (desiredSpeed < currentSpeed || (currentSpeed > 0 && currentTowardTarget < 0)
            ? AIOutfieldDeceleration
            : AIOutfieldAcceleration) * dt;

        if (velocityDelta > maxVelocityChange && velocityDelta > 0)
        {
            double scale = maxVelocityChange / velocityDelta;
            velocityDeltaX *= scale;
            velocityDeltaY *= scale;
        }

        double nextVelocityX = actor.Velocity.X + velocityDeltaX;
        double nextVelocityY = actor.Velocity.Y + velocityDeltaY;
        double nextSpeed = Math.Sqrt(nextVelocityX * nextVelocityX + nextVelocityY * nextVelocityY);
        double maxSpeed = Math.Max(AIOutfieldMaxSpeed * speedMultiplier, currentSpeed);
        if (nextSpeed > maxSpeed)
        {
            nextVelocityX *= maxSpeed / nextSpeed;
            nextVelocityY *= maxSpeed / nextSpeed;
        }

        var nextPosition = new Point(
            actor.Position.X + (actor.Velocity.X + nextVelocityX) * 0.5 * dt,
            actor.Position.Y + (actor.Velocity.Y + nextVelocityY) * 0.5 * dt);
        double remainingX = target.X - nextPosition.X;
        double remainingY = target.Y - nextPosition.Y;
        if (dx * remainingX + dy * remainingY <= 0
            || (Math.Sqrt(remainingX * remainingX + remainingY * remainingY) < 0.5
                && nextSpeed < 3))
        {
            actor.Position = target;
            actor.Velocity = Point.Zero;
            return;
        }

        actor.Position = nextPosition;
        actor.Velocity = new Point(nextVelocityX, nextVelocityY);
        ClampActor(actor);
        if (Distance(actor.Position, nextPosition) > 0.01)
            actor.Velocity = Point.Zero;
    }

    void ClampActor(Actor a)
    {
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0) return;
        // Keep players inside the court boundaries (fieldMargin from each edge, accounting for player radius)
        const double PlayerRadius = 14;
        a.Position = new Point(
            Math.Clamp(a.Position.X, FieldMargin + PlayerRadius, ViewSize.Width - FieldMargin - PlayerRadius),
            Math.Clamp(a.Position.Y, FieldMargin + PlayerRadius, ViewSize.Height - FieldMargin - PlayerRadius));

        if (a.IsGoalkeeper)
        {
            // Keep goalkeeper vertically within the goal-mouth range
            double centerY = ViewSize.Height / 2;
            a.Position = new Point(a.Position.X, Math.Clamp(a.Position.Y, centerY - GoalMouthHalf, centerY + GoalMouthHalf));
        }
        else
        {
            var leftCenter = new Point(GoalCenterInset, ViewSize.Height / 2);
            var rightCenter = new Point(ViewSize.Width - GoalCenterInset, ViewSize.Height / 2);
            a.Position = PushOutsideGoalArea(a.Position, leftCenter, GoalAreaRadius + 2);
            a.Position = PushOutsideGoalArea(a.Position, rightCenter, GoalAreaRadius + 2);
        }
    }

    static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X)*(a.X - b.X) + (a.Y - b.Y)*(a.Y - b.Y));
    static Point LerpPoint(Point a, Point b, double t) => new(a.X + (b.X - a.X)*t, a.Y + (b.Y - a.Y)*t);
    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    void SetStatusOverride(string text, int ticks = 90)
    {
        _statusOverrideText = text;
        _statusOverrideTicks = ticks;
    }

    int GetNearestAwayIndex(Point position)
    {
        int bestIndex = -1;
        double best = double.MaxValue;
        for (int i = 1; i < AwayPlayers.Length; i++)
        {
            if (AwayPlayers[i].IsSuspended) continue;
            var d = Distance(position, AwayPlayers[i].Position);
            if (d < best)
            {
                best = d;
                bestIndex = i;
            }
        }
        if (bestIndex >= 0) return bestIndex;
        if (!AwayPlayers[0].IsSuspended) return 0;
        for (int i = 1; i < AwayPlayers.Length; i++)
            if (!AwayPlayers[i].IsSuspended) return i;
        return 0;
    }

    int GetNearestHomeIndex(Point position)
    {
        int bestIndex = -1;
        double best = double.MaxValue;
        for (int i = 1; i < HomePlayers.Length; i++)
        {
            if (HomePlayers[i].IsSuspended) continue;
            var d = Distance(position, HomePlayers[i].Position);
            if (d < best)
            {
                best = d;
                bestIndex = i;
            }
        }
        if (bestIndex >= 0) return bestIndex;
        if (!HomePlayers[0].IsSuspended) return 0;
        for (int i = 1; i < HomePlayers.Length; i++)
            if (!HomePlayers[i].IsSuspended) return i;
        return 0;
    }

    void GiveBallToOpponent(int awayIndex, string reason)
    {
        if (awayIndex < 0 || awayIndex >= AwayPlayers.Length || AwayPlayers[awayIndex].IsSuspended)
            awayIndex = GetNearestAwayIndex(BallPos);
        BallOwnerType = BallOwnershipType.Opponent;
        BallOwnerAwayIndex = awayIndex;
        ControlledAwayAttackerIndex = awayIndex;
        BallOwnerPlayerIndex = -1;
        _advanceBoost = false;
        _passActive = false;
        _awayPassActive = false;
        _awayPassTargetIndex = -1;
        _awayBuildupPasses = 0;
        _awayBreakthrough = false;
        _awayPassCooldownTicks = _diffPassCooldownBase + 10;
        _attackDiagonalBoostY = 0;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        _awayFreeThrowAttackTicks = 0;
        ResetBallHandlingState();
        // Fast break for away team on turnover
        _awayFastBreakTicks = FastBreakDurationTicks;
        _homeFastBreakTicks = 0;
        // Auto-switch to nearest non-suspended defender
        AutoSwitchDefender(AwayPlayers[awayIndex].Position);
        SetStatusOverride(reason);
        // Reset smoothed press line for opponent fast break
        if (ViewSize.Width > 0)
            _smoothedPressLineX = ViewSize.Width * 0.5;
    }

    void GiveBallToPlayer(int homeIndex, string reason)
    {
        if (homeIndex < 0 || homeIndex >= HomePlayers.Length || HomePlayers[homeIndex].IsSuspended)
            homeIndex = GetNearestHomeIndex(BallPos);
        BallOwnerType = BallOwnershipType.Player;
        BallOwnerPlayerIndex = homeIndex;
        BallOwnerAwayIndex = -1;
        _advanceBoost = false;
        _awayAdvanceBoost2 = false;
        _passActive = false;
        _awayPassActive = false;
        _awayPassTargetIndex = -1;
        _awayBuildupPasses = 0;
        _awayBreakthrough = false;
        _defenderSideBoostY = 0;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        _awayFreeThrowAttackTicks = 0;
        ResetBallHandlingState();
        // Fast break for home team on turnover
        _homeFastBreakTicks = FastBreakDurationTicks;
        _awayFastBreakTicks = 0;
        SetStatusOverride(reason);
        // Reset smoothed press line so ball carrier doesn't immediately push backward
        if (ViewSize.Width > 0)
            _smoothedPressLineX = ViewSize.Width * 0.5;
    }

    void AutoSwitchDefender(Point ballCarrierPos)
    {
        int bestIdx = -1;
        double bestDist = double.MaxValue;
        for (int i = 1; i < HomePlayers.Length; i++)
        {
            if (HomePlayers[i].IsSuspended) continue;
            var d = Distance(HomePlayers[i].Position, ballCarrierPos);
            if (d < bestDist) { bestDist = d; bestIdx = i; }
        }
        if (bestIdx > 0)
            ControlledDefenderIndex = bestIdx;
    }

    void EnsureControlledDefenderIndices()
    {
        ControlledDefenderIndex = GetActiveFieldIndex(HomePlayers, ControlledDefenderIndex, -1);
        ControlledAwayDefenderIndex = GetActiveFieldIndex(AwayPlayers, ControlledAwayDefenderIndex, -1);
    }

    void ApplyRestartPause(bool enforceFreeThrowSpacing = false)
    {
        _freeThrowCooldownTicks = FreeThrowCooldownDuration;
        _freeThrowSpacingActive = enforceFreeThrowSpacing;
        ResetInputState();
        InputResetRequested?.Invoke();
    }

    void StartAwayPass(int ownerIndex)
    {
        var candidates = Enumerable.Range(1, AwayPlayers.Length - 1)
            .Where(i => i != ownerIndex && !AwayPlayers[i].IsSuspended)
            .ToArray();
        if (candidates.Length == 0) return;

        // Score candidates based on proximity AND defender avoidance
        var ownerPos = AwayPlayers[ownerIndex].Position;
        double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        var scored = candidates.Select(i =>
        {
            double dist = Distance(ownerPos, AwayPlayers[i].Position);
            // Check if any home defender is between passer and target
            double interceptRisk = 0;
            for (int d = 1; d < HomePlayers.Length; d++)
            {
                if (HomePlayers[d].IsSuspended) continue;
                double distToLine = DistanceToSegment(HomePlayers[d].Position, ownerPos, AwayPlayers[i].Position);
                if (distToLine < 40) // defender close to passing lane
                    interceptRisk += (40 - distToLine) / 40.0; // higher risk = closer defender
            }
            // Lower score is better: prefer short passes through open lanes
            double score = dist + interceptRisk * 120;
            double forwardGain = Math.Max(0, ownerPos.X - AwayPlayers[i].Position.X);
            score -= forwardGain * 0.25;
            if (_awayFastBreakTicks > 0 && IsAwayWing(i))
                score -= 45;
            if (_awayFreeThrowAttackTicks > 0 && Math.Abs(AwayPlayers[i].Position.Y - centerY) < 110)
                score -= 25;
            if (PassivePlayWarningActive && forwardGain > 0)
                score -= 20;
            return (index: i, score);
        }).OrderBy(x => x.score).ToArray();

        // Weighted random: best candidate most likely, but allow variety
        double roll = Random.Shared.NextDouble();
        if (roll < AwayPassClosestChance || scored.Length == 1)
            _awayPassTargetIndex = scored[0].index;
        else if (roll < AwayPassSecondClosestChance && scored.Length >= 2)
            _awayPassTargetIndex = scored[1].index;
        else
            _awayPassTargetIndex = scored[Random.Shared.Next(scored.Length)].index;

        _awayPassActive = true;
        _awayPassCooldownTicks = _diffPassCooldownBase + Random.Shared.Next(_diffPassCooldownRange);
        _awayBuildupPasses++;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerAwayIndex = -1;
        BallOwnerPlayerIndex = -1;
        ResetBallHandlingState();
        PassesAway++;
        GameEvent?.Invoke(GameEventType.AwayPass);
    }

    /// <summary>
    /// Returns the attacking arc position for field player index i (1-6).
    /// Positions are spread in a semicircle to the left of the home goal.
    /// Wings cut inside when near the goal area for better shooting angles.
    /// </summary>
    Point GetArcPosition(int playerIndex, double arcCenterX, double arcRadius)
    {
        int fieldCount = AwayPlayers.Length - 1; // exclude GK
        int slot = playerIndex - 1; // 0-based field slot
        // Spread from ~-70° to +70° (top to bottom)
        double angleRange = 160.0;
        double startAngle = -angleRange / 2;
        double angleDeg = startAngle + slot * (angleRange / (fieldCount - 1));
        double angleRad = angleDeg * Math.PI / 180.0;

        double x = arcCenterX + arcRadius * Math.Cos(angleRad);
        double y = ViewSize.Height / 2 + arcRadius * Math.Sin(angleRad);

        // Wing cut-inside: when near the goal area, wings shift toward center
        double leftGoalAreaEdge = GoalCenterInset + GoalAreaRadius;
        bool nearGoalArea = x < leftGoalAreaEdge + 60;
        if (nearGoalArea)
        {
            double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
            if (playerIndex == 1) // Left wing (VY) — near top
                y = Lerp(y, centerY - 40, 0.2);
            else if (playerIndex == 6) // Right wing equivalent
                y = Lerp(y, centerY + 40, 0.2);
        }

        return new Point(x, y);
    }

    Point GetAttackingPosition(int playerIndex, bool homeAttacking)
    {
        if (!homeAttacking)
            return GetArcPosition(playerIndex, GoalCenterInset, FreeThrowRadius + 30);

        // Keep the existing blue wing/back/pivot identities, regardless of who has the ball.
        double angleDegrees = playerIndex switch
        {
            1 => -AttackWingAngle,
            2 => -AttackBackAngle,
            4 => AttackBackAngle,
            5 => AttackWingAngle,
            _ => 0
        };
        double radius = playerIndex is 1 or 5 or 6 ? DeepDefenseRadius : FreeThrowRadius + 30;
        double angle = angleDegrees * Math.PI / 180;
        var goalCenter = GetDefenseGoalCenter(homeDefending: false);
        return new Point(goalCenter.X - radius * Math.Cos(angle), goalCenter.Y + radius * Math.Sin(angle));
    }

    Point GetOutfieldMovementTarget(Point position, Point target)
    {
        var leftRoute = GetDefensiveMovementTarget(position, target, homeDefending: true);
        return leftRoute != target
            ? leftRoute
            : GetDefensiveMovementTarget(position, target, homeDefending: false);
    }

    Point GetDefenseGoalCenter(bool homeDefending)
    {
        return new Point(
            homeDefending ? GoalCenterInset : ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset : 700,
            ViewSize.Height > 0 ? ViewSize.Height / 2 : 300);
    }

    Point GetDefensivePosition(int playerIndex, double ballY, bool homeDefending)
    {
        var goalCenter = GetDefenseGoalCenter(homeDefending);
        double direction = homeDefending ? 1 : -1;
        // Fixed roles survive turnovers and suspensions: 1–3 deep, 4–6 advanced.
        double radius = playerIndex <= 3 ? DeepDefenseRadius : AdvancedDefenseRadius;
        int lane = (playerIndex - 1) % 3;
        double shiftAngle = Math.Clamp(
            (ballY - goalCenter.Y) / GoalAreaRadius * DefenseMaxShiftAngle,
            -DefenseMaxShiftAngle,
            DefenseMaxShiftAngle);
        double angle = ((lane - 1) * DefenseLaneAngle + shiftAngle) * Math.PI / 180;
        return PushOutsideGoalArea(new Point(
            goalCenter.X + direction * radius * Math.Cos(angle),
            goalCenter.Y + radius * Math.Sin(angle)), goalCenter, GoalAreaRadius + 2);
    }

    int GetPressingDefenderIndex(Actor[] defenders, double ballY, int focusIndex, bool homeDefending)
    {
        if (focusIndex < 1) return -1;
        int pressingIndex = -1;
        double nearestLaneDistance = double.MaxValue;
        for (int i = 4; i < defenders.Length; i++)
        {
            if (defenders[i].IsSuspended || defenders[i].IsGoalkeeper) continue;
            double laneDistance = Math.Abs(GetDefensivePosition(i, ballY, homeDefending).Y - ballY);
            if (laneDistance < nearestLaneDistance)
            {
                nearestLaneDistance = laneDistance;
                pressingIndex = i;
            }
        }
        return pressingIndex;
    }

    Point GetDefensiveTarget(int playerIndex, Actor[] attackers, int focusIndex, double ballY, int pressingIndex, bool homeDefending)
    {
        var target = GetDefensivePosition(playerIndex, ballY, homeDefending);
        if (playerIndex != pressingIndex) return target;
        var markedPos = GetMarkedDefensiveTarget(target, attackers, focusIndex, focusIndex, homeDefending);
        // Only the ball-side front player pressures, without abandoning their lane.
        return new Point(
            homeDefending
                ? Math.Clamp(markedPos.X, target.X, target.X + DefensePressureLimit)
                : Math.Clamp(markedPos.X, target.X - DefensePressureLimit, target.X),
            Math.Clamp(markedPos.Y, target.Y - DefensePressureLimit, target.Y + DefensePressureLimit));
    }

    Point GetDefensiveMovementTarget(Point position, Point target, bool homeDefending)
    {
        var goalCenter = GetDefenseGoalCenter(homeDefending);
        double direction = homeDefending ? 1 : -1;
        if (DistanceToSegment(goalCenter, position, target) >= DefenseRouteClearance)
            return target;

        // Route returning defenders around 6m rather than getting stuck on its clamp.
        double currentAngle = Math.Atan2(position.Y - goalCenter.Y, direction * (position.X - goalCenter.X));
        double targetAngle = Math.Atan2(target.Y - goalCenter.Y, direction * (target.X - goalCenter.X));
        double distance = Distance(position, goalCenter);
        double stepAngle = distance > DeepDefenseRadius + 1
            ? Math.Acos(DeepDefenseRadius / distance)
            : DefenseRouteStepAngle;
        double nextAngle = currentAngle + Math.Clamp(targetAngle - currentAngle, -stepAngle, stepAngle);
        double radius = DeepDefenseRadius;
        return new Point(
            goalCenter.X + direction * radius * Math.Cos(nextAngle),
            goalCenter.Y + radius * Math.Sin(nextAngle));
    }

    /// <summary>Returns true for the away team's wing positions (indices 1 and 6).</summary>
    static bool IsAwayWing(int playerIndex) => playerIndex == 1 || playerIndex == 6;

    /// <summary>
    /// Adds restrained, asynchronous off-ball repositioning around a field player's formation spot:
    /// defenders step out / shade on the ball side and tuck in on the help side, attackers make timed
    /// support runs, reset for run-up, vary width and the pivot slides along 6m. Each actor decides
    /// on its own randomized interval (with occasional holds) and the offset is smoothed
    /// frame-rate independently. Frozen during restart pauses and the match intro.
    /// </summary>
    Point ApplyTacticalMovement(Actor actor, int playerIndex, Point formationTarget, bool homeTeam, bool defending,
        double ballY, double dt, bool suppressDrift = false)
    {
        int phase = defending ? -1 : 1;
        if (actor.TacticalPhase != phase)
        {
            // New phase: drift back to the spot, then re-decide at a staggered moment.
            actor.TacticalPhase = phase;
            actor.TacticalOffsetTarget = Point.Zero;
            actor.TacticalBallSide = 0;
            actor.TacticalDecisionSeconds = TacticalMinDecisionSeconds * (0.4 + Random.Shared.NextDouble());
        }

        bool frozen = _freeThrowCooldownTicks > 0 || _matchIntroActive || dt <= 0;
        if (!frozen)
        {
            if (suppressDrift)
            {
                actor.TacticalOffsetTarget = Point.Zero;
            }
            else
            {
                var currentGoal = new Point(formationTarget.X + actor.TacticalOffset.X, formationTarget.Y + actor.TacticalOffset.Y);
                bool settled = Distance(actor.Position, currentGoal) <= TacticalSettleDistance;
                if (!settled)
                {
                    actor.TacticalOffsetTarget = Point.Zero;
                }
                else
                {
                    double toBall = ballY - formationTarget.Y;
                    int ballSide = Math.Abs(toBall) < TacticalBallSideLaneWidth ? 0 : Math.Sign(toBall);
                    if (ballSide != actor.TacticalBallSide)
                    {
                        // React to the ball switching sides soon, but each player at a slightly different moment.
                        actor.TacticalBallSide = ballSide;
                        actor.TacticalDecisionSeconds = Math.Min(actor.TacticalDecisionSeconds,
                            TacticalBallSideReactionSeconds * (1 + Random.Shared.NextDouble()));
                    }

                    actor.TacticalDecisionSeconds -= dt;
                    if (actor.TacticalDecisionSeconds <= 0)
                    {
                        if (Random.Shared.NextDouble() >= TacticalHoldChance)
                        {
                            var next = defending
                                ? ChooseDefensiveAdjustment(playerIndex, formationTarget, homeTeam, ballY)
                                : ChooseAttackingAdjustment(playerIndex, formationTarget, homeTeam, ballY);
                            if (Distance(next, actor.TacticalOffsetTarget) >= TacticalMinChange)
                                actor.TacticalOffsetTarget = next;
                        }
                        actor.TacticalDecisionSeconds = TacticalMinDecisionSeconds
                            + Random.Shared.NextDouble() * (TacticalMaxDecisionSeconds - TacticalMinDecisionSeconds);
                    }
                }
            }

            double blend = 1 - Math.Exp(-TacticalOffsetResponse * dt);
            actor.TacticalOffset = Distance(actor.TacticalOffset, actor.TacticalOffsetTarget) < 0.5
                ? actor.TacticalOffsetTarget // settle cleanly instead of creeping (avoids micro-jitter)
                : LerpPoint(actor.TacticalOffset, actor.TacticalOffsetTarget, blend);
        }

        if (Math.Abs(actor.TacticalOffset.X) < 0.05 && Math.Abs(actor.TacticalOffset.Y) < 0.05)
            return formationTarget; // no drift: keep the authoritative formation target untouched
        var result = new Point(formationTarget.X + actor.TacticalOffset.X, formationTarget.Y + actor.TacticalOffset.Y);
        return KeepTacticalTargetLegal(result);
    }

    Point ChooseDefensiveAdjustment(int playerIndex, Point spot, bool homeTeam, double ballY)
    {
        double outward = homeTeam ? 1 : -1; // away from own goal
        double toBall = ballY - spot.Y;
        double laneGap = Math.Abs(toBall);
        double x, y;
        if (laneGap < TacticalBallSideLaneWidth)
        {
            // Ball side: step out toward the shooter lane and shade toward the ball.
            double closeness = 1 - laneGap / TacticalBallSideLaneWidth;
            x = outward * DefenseBallSideStepOut * (0.4 + 0.6 * closeness) * (0.5 + 0.5 * Random.Shared.NextDouble());
            y = Math.Sign(toBall) * DefenseLateralShade * closeness * (0.3 + 0.7 * Random.Shared.NextDouble());
        }
        else
        {
            // Help side: tuck toward the middle and drop toward 6m to cover the pivot/cut.
            x = -outward * DefenseHelpSideTuck * (0.3 + 0.7 * Random.Shared.NextDouble());
            y = Math.Sign(toBall) * DefenseLateralShade * (0.5 + 0.5 * Random.Shared.NextDouble());
        }
        if (playerIndex >= 4)
            x += outward * (Random.Shared.NextDouble() - 0.4) * DefenseAdvancedDepthVariation;
        return ClampTacticalOffset(x, y);
    }

    Point ChooseAttackingAdjustment(int playerIndex, Point spot, bool homeTeam, double ballY)
    {
        double forward = homeTeam ? 1 : -1; // toward the opponent goal
        double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        bool isWing = homeTeam ? (playerIndex is 1 or 5) : IsAwayWing(playerIndex);
        bool isPivot = homeTeam && playerIndex == 6;
        double toBall = ballY - spot.Y;
        bool ballSide = Math.Abs(toBall) < TacticalBallSideLaneWidth;
        double x, y;
        if (isPivot)
        {
            // Pivot slides along 6m toward the ball side to offer a target / seal a defender.
            y = Math.Clamp(toBall * 0.35, -PivotSlideRange, PivotSlideRange) + (Random.Shared.NextDouble() - 0.5) * 10;
            x = (Random.Shared.NextDouble() - 0.5) * 8;
        }
        else if (isWing)
        {
            double sideline = spot.Y < centerY ? -1 : 1;
            y = (ballSide ? sideline : -sideline) * AttackWidthVariation * (0.3 + 0.7 * Random.Shared.NextDouble());
            x = -forward * AttackResetDepth * 0.5 * Random.Shared.NextDouble();
        }
        else if (ballSide && Random.Shared.NextDouble() < 0.6)
        {
            // Back near the ball: timed run into the gap to open a passing lane, without crowding the carrier.
            x = forward * AttackSupportRunDepth * (0.5 + 0.5 * Random.Shared.NextDouble());
            double lateral = AttackGapLateral * (0.3 + 0.7 * Random.Shared.NextDouble());
            y = Math.Sign(toBall) * Math.Min(lateral, Math.Abs(toBall) * 0.4);
        }
        else
        {
            // Reset for run-up depth with a small lateral adjustment.
            x = -forward * AttackResetDepth * (0.4 + 0.6 * Random.Shared.NextDouble());
            y = (Random.Shared.NextDouble() - 0.5) * 20;
        }
        return ClampTacticalOffset(x, y);
    }

    void ResetTacticalMovement()
    {
        // New formation/restart: drop any off-ball drift so no previous phase carries over.
        foreach (var team in new[] { HomePlayers, AwayPlayers })
            foreach (var a in team)
            {
                a.TacticalOffset = Point.Zero;
                a.TacticalOffsetTarget = Point.Zero;
                a.TacticalDecisionSeconds = 0;
                a.TacticalPhase = 0;
                a.TacticalBallSide = 0;
            }
    }

    static Point ClampTacticalOffset(double x, double y)
    {
        double length = Math.Sqrt(x * x + y * y);
        if (length > TacticalMaxOffset)
        {
            x *= TacticalMaxOffset / length;
            y *= TacticalMaxOffset / length;
        }
        return new Point(x, y);
    }

    Point KeepTacticalTargetLegal(Point target)
    {
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0) return target;
        // Stay outside both 6m areas with the same clearance the route planner uses, so
        // drifted targets never fight the goal-area clamp or the defensive routing.
        double centerY = ViewSize.Height / 2;
        target = PushOutsideGoalArea(target, new Point(GoalCenterInset, centerY), DefenseRouteClearance + 2);
        target = PushOutsideGoalArea(target, new Point(ViewSize.Width - GoalCenterInset, centerY), DefenseRouteClearance + 2);
        const double PlayerRadius = 14;
        return new Point(
            Math.Clamp(target.X, FieldMargin + PlayerRadius, ViewSize.Width - FieldMargin - PlayerRadius),
            Math.Clamp(target.Y, FieldMargin + PlayerRadius, ViewSize.Height - FieldMargin - PlayerRadius));
    }

    bool TryStartAwayDirectShot(int ownerIndex, Point from, double arcPosX)
    {
        if (Mode == GameMode.TwoPlayerLocal || ViewSize.Height <= 0) return false;

        double centerY = ViewSize.Height / 2;
        double distToGoalArea = Distance(from, new Point(GoalCenterInset, centerY)) - GoalAreaRadius;
        bool nearArc = from.X <= arcPosX + AwayPushForwardThreshold;
        bool wingLane = IsAwayWing(ownerIndex) && Math.Abs(from.Y - centerY) > 95;
        bool centralLane = !wingLane && Math.Abs(from.Y - centerY) < 90;
        bool hasAttackingOpportunity = nearArc || _awayFastBreakTicks > 0 || _awayFreeThrowAttackTicks > 0 || PassivePlayWarningActive;

        if (!hasAttackingOpportunity)
            return false;

        double shotChance = AwayBaseShotChance;
        if (centralLane) shotChance += AwayCentralShotBonus;
        if (wingLane) shotChance += AwayWingShotBonus;
        if (_awayFastBreakTicks > 0) shotChance += AwayFastBreakShotBonus;
        if (PassivePlayWarningActive) shotChance += AwayPassivePlayShotBonus;
        if (_awayFreeThrowAttackTicks > 0) shotChance += AwayFreeThrowShotBonus;
        if (_awayBuildupPasses >= 2) shotChance += 0.03;
        if (_awayBuildupPasses >= 5) shotChance += 0.04;
        if (distToGoalArea < 30) shotChance += 0.10;
        else if (distToGoalArea < 75) shotChance += 0.05;
        else if (distToGoalArea > 120) shotChance -= 0.03;

        shotChance = Math.Clamp(shotChance, AwayMinShotChance, AwayMaxShotChance);
        if (Random.Shared.NextDouble() >= shotChance)
            return false;

        _awayFreeThrowAttackTicks = 0;
        if (_awayFastBreakTicks > 0)
            SetStatusOverride("Kontringsavslut!", 55);
        else if (wingLane)
            SetStatusOverride("Kantavslut!", 55);
        else if (centralLane)
            SetStatusOverride("Distansskott!", 55);
        else
            SetStatusOverride("Snabbt avslut!", 55);

        StartAwayShoot(from);
        return true;
    }

    void StartAwayShoot(Point from)
    {
        _awayShootActive = true;
        _awayShootTime = 0f;
        _awayShootStart = from;
        _awayFreeThrowAttackTicks = 0;

        // Enhanced AI shooting: aim away from goalkeeper position (difficulty-adjusted)
        double centerY = ViewSize.Height / 2;
        double gkY = HomePlayers[0].Position.Y;

        // Determine which side has more space (opposite from GK)
        double gkOffsetFromCenter = gkY - centerY;

        // AI aims toward the larger opening, with some randomness
        double targetOffsetSign = gkOffsetFromCenter > 0 ? -1 : 1; // aim opposite side
        double aimVariance = (Random.Shared.NextDouble() - 0.3) * 80; // bias toward open side

        // Difficulty affects accuracy: harder = more precise placement
        double accuracyFactor = Difficulty switch
        {
            Difficulty.Hard => 0.9,  // very accurate
            Difficulty.Medium => 0.7,
            Difficulty.Easy => 0.5,  // less accurate
            _ => 0.7
        };

        double shootOffsetY = targetOffsetSign * 55 * accuracyFactor + aimVariance * (1.0 - accuracyFactor);
        shootOffsetY = Math.Clamp(shootOffsetY, -75, 75); // on-target range

        // Miss chance: AI can shoot wide/high (more likely on Easy difficulty)
        double aiMissChance = ShotMissChance + (Difficulty == Difficulty.Easy ? AIMissEasyBonus : 0);
        if (Random.Shared.NextDouble() < aiMissChance)
        {
            double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
            shootOffsetY = (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
        }

        _awayShootEnd = new Point(14, centerY + shootOffsetY);
        _awayPassActive = false;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerAwayIndex = -1;
        BallOwnerPlayerIndex = -1;
        ResetBallHandlingState();
        ShotsAway++;
        SetStatusOverride("Motståndaren skjuter!", 60);
        GameEvent?.Invoke(GameEventType.AwayShoot);
    }

    void StartAwayShootAt(Point from, double normalizedAimX)
    {
        _awayShootActive = true;
        _awayShootTime = 0f;
        _awayShootStart = from;
        _awayFreeThrowAttackTicks = 0;
        // Map normalized aim to actual goal Y position (away attacks left goal), with small miss jitter
        double centerY = ViewSize.Height / 2;
        double aimY = centerY - GoalMouthHalf + normalizedAimX * (GoalMouthHalf * 2);
        if (Random.Shared.NextDouble() < AimedShotMissChance)
        {
            double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
            aimY = centerY + (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
        }
        _awayShootEnd = new Point(14, aimY);
        _awayPassActive = false;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerAwayIndex = -1;
        BallOwnerPlayerIndex = -1;
        ResetBallHandlingState();
        ShotsAway++;
        SetStatusOverride("Borta skjuter!", 60);
        GameEvent?.Invoke(GameEventType.AwayShoot);
    }

    int TryGetInterception(Actor[] team, int startIndex, Point from, Point to, double chance)
    {
        for (int i = startIndex; i < team.Length; i++)
        {
            if (team[i].IsSuspended) continue;
            var d = DistanceToSegment(team[i].Position, from, to);
            if (d < 20 && Random.Shared.NextDouble() < chance)
                return i;
        }
        return -1;
    }

    bool IsShotNearKeeperLine(Point from, Point to, Point keeperPos) => DistanceToSegment(keeperPos, from, to) < GoalkeeperSaveRadius;

    static double DistanceToSegment(Point p, Point a, Point b)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var apx = p.X - a.X;
        var apy = p.Y - a.Y;
        var ab2 = abx * abx + aby * aby;
        if (ab2 <= 0.0001) return Distance(p, a);
        var t = Math.Clamp((apx * abx + apy * aby) / ab2, 0, 1);
        var cx = a.X + t * abx;
        var cy = a.Y + t * aby;
        return Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
    }

    bool IsInsideRightGoalArea(Point p)
    {
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0) return false;
        var center = new Point(ViewSize.Width - GoalCenterInset, ViewSize.Height / 2);
        return Distance(p, center) < GoalAreaRadius;
    }

    bool IsInsideLeftGoalArea(Point p)
    {
        if (ViewSize.Width <= 0 || ViewSize.Height <= 0) return false;
        var center = new Point(GoalCenterInset, ViewSize.Height / 2);
        return Distance(p, center) < GoalAreaRadius;
    }

    bool TryHandleFrontalDefense(Actor owner)
    {
        const double collisionRadius = 18;
        for (int i = 1; i < AwayPlayers.Length; i++)
        {
            var defender = AwayPlayers[i];
            if (defender.IsSuspended) continue;
            var dist = Distance(owner.Position, defender.Position);
            if (dist < collisionRadius)
            {
                // Cooldown to prevent consecutive collisions / free throws
                _freeThrowCooldownTicks = FreeThrowCooldownDuration;

                // Push attacker back out of collision
                if (dist > 0.001)
                {
                    var pushDx = owner.Position.X - defender.Position.X;
                    var pushDy = owner.Position.Y - defender.Position.Y;
                    var s = collisionRadius / dist;
                    owner.Position = new Point(defender.Position.X + pushDx * s, defender.Position.Y + pushDy * s);
                    ClampActor(owner);
                    BallPos = owner.Position;
                }

                // Check if foul is near goal area → 7-meter penalty
                var rightGoalCenter = new Point(ViewSize.Width - GoalCenterInset, ViewSize.Height / 2);
                double distToGoalArea = Distance(owner.Position, rightGoalCenter) - GoalAreaRadius;
                bool nearGoalArea = distToGoalArea < PenaltyFoulZoneRadius && distToGoalArea >= 0;

                if (nearGoalArea && Random.Shared.NextDouble() < PenaltyAwardChance)
                {
                    bool suspended = false;
                    if (Random.Shared.NextDouble() < SuspensionChance)
                    {
                        defender.SuspensionGameSecondsRemaining = SuspensionDurationGameSeconds;
                        EnsureControlledDefenderIndices();
                        suspended = true;
                    }
                    StartPenalty(isHome: true);
                    if (suspended)
                    {
                        SetStatusOverride("7-meterstraff + 2 min utvisning!", 120);
                        GameEvent?.Invoke(GameEventType.Suspension);
                    }
                    return true;
                }

                // Clear all boost states on collision
                _advanceBoost = false;
                _attackDiagonalBoostY = 0;

                if (Random.Shared.NextDouble() < SuspensionChance)
                {
                    defender.SuspensionGameSecondsRemaining = SuspensionDurationGameSeconds;
                    EnsureControlledDefenderIndices();
                    StartFreeThrowRestart(
                        true,
                        owner.Position,
                        "2 min utvisning + frikast!",
                        emitWhistle: false,
                        statusTicks: 120);
                    GameEvent?.Invoke(GameEventType.Suspension);
                    return true;
                }

                if (Random.Shared.NextDouble() < FrontalFoulFreeThrowChance)
                {
                    StartFreeThrowRestart(
                        true,
                        owner.Position,
                        "Frikast - snabbt uppspel!",
                        statusTicks: 90);
                }
                else
                {
                    GiveBallToOpponent(i, "Tappad boll: motståndarboll");
                }
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks if any home field player is close enough to the away ball carrier
    /// to attempt a tackle. Outcomes: clean steal, foul (free throw), or push.
    /// </summary>
    bool TryHandleDefensiveTackle()
    {
        if (BallOwnerType != BallOwnershipType.Opponent || BallOwnerAwayIndex < 1) return false;
        var carrier = AwayPlayers[BallOwnerAwayIndex];

        for (int i = 1; i < HomePlayers.Length; i++)
        {
            if (HomePlayers[i].IsSuspended) continue;
            var dist = Distance(HomePlayers[i].Position, carrier.Position);
            if (dist >= TackleDistance) continue;

            _tackleCooldownTicks = TackleCooldownDuration;

            var leftGoalCenter = new Point(GoalCenterInset, ViewSize.Height / 2);
            double distToGoalArea = Distance(carrier.Position, leftGoalCenter) - GoalAreaRadius;
            bool nearGoalArea = distToGoalArea < PenaltyFoulZoneRadius && distToGoalArea >= 0;

            if (nearGoalArea && Random.Shared.NextDouble() < PenaltyAwardChance)
            {
                bool suspended = false;
                if (Random.Shared.NextDouble() < SuspensionChance)
                {
                    HomePlayers[i].SuspensionGameSecondsRemaining = SuspensionDurationGameSeconds;
                    if (i == ControlledDefenderIndex)
                        AutoSwitchDefender(carrier.Position);
                    suspended = true;
                }
                StartPenalty(isHome: false);
                if (suspended)
                {
                    SetStatusOverride("7m + 2 min utvisning!", 120);
                    GameEvent?.Invoke(GameEventType.Suspension);
                }
                return true;
            }

            double roll = Random.Shared.NextDouble();
            double stealChance = TackleStealChance + _diffTackleStealBonus;
            if (i == ControlledDefenderIndex) stealChance += 0.12;

            if (roll < stealChance)
            {
                GameEvent?.Invoke(GameEventType.Interception);
                GiveBallToPlayer(i, "Boll vunnen!");
                return true;
            }
            else if (roll < stealChance + TackleFoulChance)
            {
                bool suspended = false;
                if (Random.Shared.NextDouble() < SuspensionChance)
                {
                    HomePlayers[i].SuspensionGameSecondsRemaining = SuspensionDurationGameSeconds;
                    if (i == ControlledDefenderIndex)
                        AutoSwitchDefender(carrier.Position);
                    suspended = true;
                }
                StartFreeThrowRestart(
                    false,
                    carrier.Position,
                    suspended ? "2 min utvisning + frikast!" : "Frikast - snabbt uppspel!",
                    emitWhistle: !suspended,
                    statusTicks: suspended ? 120 : 90);
                if (suspended)
                    GameEvent?.Invoke(GameEventType.Suspension);
                return true;
            }
            else
            {
                if (dist > 0.001)
                {
                    var pushDx = carrier.Position.X - HomePlayers[i].Position.X;
                    var pushDy = carrier.Position.Y - HomePlayers[i].Position.Y;
                    var s = TackleDistance / dist;
                    carrier.Position = new Point(
                        HomePlayers[i].Position.X + pushDx * s,
                        HomePlayers[i].Position.Y + pushDy * s);
                    ClampActor(carrier);
                    BallPos = carrier.Position;
                }
                return true;
            }
        }
        return false;
    }

    static Point PushOutsideGoalArea(Point p, Point center, double minRadius)
    {
        var dx = p.X - center.X;
        var dy = p.Y - center.Y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist >= minRadius) return p;

        if (dist < 0.001)
            return new Point(center.X + minRadius, center.Y);

        var s = minRadius / dist;
        return new Point(center.X + dx * s, center.Y + dy * s);
    }

    // ── Helper methods ──

    /// <summary>
    /// After a free throw is awarded, pushes all nearby defenders back to at least
    /// 3 meters (~45px) from the free throw position, per IHF rules.
    /// </summary>
    void PushDefendersBackFromFreeThrow(Point freeThrowPos, Actor[] defenders)
    {
        for (int j = 1; j < defenders.Length; j++)
        {
            if (defenders[j].IsSuspended) continue;
            var dist = Distance(defenders[j].Position, freeThrowPos);
            if (dist < FreeThrowMinDefenderDistance)
            {
                if (dist < 0.001)
                {
                    // Defender exactly on spot: push back toward their own goal
                    bool isHomeDefender = defenders == HomePlayers;
                    double pushX = isHomeDefender
                        ? freeThrowPos.X - FreeThrowMinDefenderDistance
                        : freeThrowPos.X + FreeThrowMinDefenderDistance;
                    defenders[j].Position = new Point(pushX, freeThrowPos.Y);
                }
                else
                {
                    var dx = defenders[j].Position.X - freeThrowPos.X;
                    var dy = defenders[j].Position.Y - freeThrowPos.Y;
                    var s = FreeThrowMinDefenderDistance / dist;
                    defenders[j].Position = new Point(freeThrowPos.X + dx * s, freeThrowPos.Y + dy * s);
                }
                ClampActor(defenders[j]);
            }
        }
    }

    void EnforceFreeThrowSpacing()
    {
        if (!_freeThrowSpacingActive || _freeThrowCooldownTicks <= 0)
            return;

        PushDefendersBackFromFreeThrow(
            _freeThrowRestartPosition,
            _freeThrowRestartForHome ? AwayPlayers : HomePlayers);
    }

    void ClearAllActiveActions()
    {
        ResetInputState();
        _passActive = false;
        _shootActive = false;
        _awayShootActive = false;
        _awayPassActive = false;
        _awayPassTargetIndex = -1;
        _awayBuildupPasses = 0;
        _awayBreakthrough = false;
        _retreatingFormerOwner = false;
        _formerOwnerIndex = -1;
        _penaltyActive = false;
        _possessionTimer = 0;
        PassivePlayWarningActive = false;
        BallHeight = 0;
        _keeperHoldTicks = 0;
        _homeKeeperHoldTicks = 0;
        _tackleCooldownTicks = 0;
        _freeThrowCooldownTicks = 0;
        _freeThrowSpacingActive = false;
        _awayFreeThrowAttackTicks = 0;
        ResetBallHandlingState();
        InputResetRequested?.Invoke();
    }

    /// <summary>Sets a player's base position to center court for a throw-off.</summary>
    static void PositionForThrowOff(Actor player, double centerX, double centerY)
    {
        player.BaseX = centerX;
        player.BaseY = centerY;
    }

    int GetHomeAttackFocusIndex()
    {
        if (BallOwnerType == BallOwnershipType.Player && BallOwnerPlayerIndex >= 0)
            return BallOwnerPlayerIndex;
        if (_passActive && _passTargetHomeIndex >= 0)
            return _passTargetHomeIndex;
        return -1;
    }

    int GetAwayAttackFocusIndex()
    {
        if (BallOwnerType == BallOwnershipType.Opponent && BallOwnerAwayIndex >= 0)
            return BallOwnerAwayIndex;
        if (_awayPassActive && _awayPassTargetIndex >= 0)
            return _awayPassTargetIndex;
        return -1;
    }

    Point GetMarkedDefensiveTarget(Point baseTarget, Actor[] attackers, int defenderIndex, int focusIndex, bool homeDefending)
    {
        int markedIndex = GetActiveFieldIndex(attackers, defenderIndex, focusIndex);
        if (markedIndex < 1)
            return baseTarget;

        var attacker = attackers[markedIndex];
        double markedX = homeDefending
            ? Math.Min(baseTarget.X + DefenderMarkingStepX, attacker.Position.X - DefenderMarkingGapX)
            : Math.Max(baseTarget.X - DefenderMarkingStepX, attacker.Position.X + DefenderMarkingGapX);
        double markedY = Lerp(baseTarget.Y, attacker.Position.Y, 0.28);
        return new Point(markedX, markedY);
    }

    static int GetActiveFieldIndex(Actor[] team, int preferredIndex, int fallbackIndex)
    {
        if (preferredIndex > 0 && preferredIndex < team.Length && !team[preferredIndex].IsGoalkeeper && !team[preferredIndex].IsSuspended)
            return preferredIndex;
        if (fallbackIndex > 0 && fallbackIndex < team.Length && !team[fallbackIndex].IsGoalkeeper && !team[fallbackIndex].IsSuspended)
            return fallbackIndex;

        for (int i = 1; i < team.Length; i++)
        {
            if (!team[i].IsGoalkeeper && !team[i].IsSuspended)
                return i;
        }

        return -1;
    }

    static int GetThrowOffCarrierIndex(Actor[] team)
    {
        int carrierIndex = GetActiveFieldIndex(team, ThrowOffCarrierIndex, -1);
        return carrierIndex >= 0
            ? carrierIndex
            : !team[0].IsSuspended
                ? 0
                : Enumerable.Range(1, team.Length - 1).FirstOrDefault(i => !team[i].IsSuspended, 0);
    }

    void PrepareGoalResetTargets(bool homeThrowOff, double centerX, double centerY)
    {
        for (int i = 0; i < HomePlayers.Length; i++)
        {
            _goalResetHomeTargets[i] = HomePlayers[i].IsGoalkeeper
                ? new Point(HomePlayers[i].BaseX, HomePlayers[i].BaseY)
                : new Point(centerX - GoalResetLineupOffsetX, HomePlayers[i].BaseY);
            _goalResetAwayTargets[i] = AwayPlayers[i].IsGoalkeeper
                ? new Point(AwayPlayers[i].BaseX, AwayPlayers[i].BaseY)
                : new Point(centerX + GoalResetLineupOffsetX, AwayPlayers[i].BaseY);
        }

        if (homeThrowOff)
            _goalResetHomeTargets[GetThrowOffCarrierIndex(HomePlayers)] = new Point(centerX, centerY);
        else
            _goalResetAwayTargets[GetThrowOffCarrierIndex(AwayPlayers)] = new Point(centerX, centerY);
    }

    void StartSecondHalf()
    {
        CurrentHalf = 2;
        MatchClockSeconds = 0;

        // Center throw-off for second half: away team starts
        double homeFieldBase = GoalCenterInset + GoalAreaRadius + 30;
        double awayFieldBase = ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - GoalAreaRadius - 30 : 700;
        SetTeamBasePositions(HomePlayers, homeFieldBase, true);
        SetTeamBasePositions(AwayPlayers, awayFieldBase, false);
        ResetTacticalMovement();

        // Place players at their base positions
        foreach (var team in new[] { HomePlayers, AwayPlayers })
            foreach (var a in team)
            {
                a.Position = new Point(a.BaseX, a.BaseY);
                if (!a.IsGoalkeeper)
                    a.Velocity = Point.Zero;
            }

        int awayThrowOffCarrierIndex = GetThrowOffCarrierIndex(AwayPlayers);
        BallOwnerType = BallOwnershipType.Opponent;
        BallOwnerAwayIndex = awayThrowOffCarrierIndex;
        BallOwnerPlayerIndex = -1;
        EnsureControlledDefenderIndices();
        ClearAllActiveActions();
        _awayPassCooldownTicks = _diffPassCooldownBase + 10;
        _viewInitialized = true;
        // Throw-off: away team starts at center
        double centerX = ViewSize.Width > 0 ? ViewSize.Width / 2 : 350;
        double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        PositionForThrowOff(AwayPlayers[awayThrowOffCarrierIndex], centerX, centerY);
        AwayPlayers[awayThrowOffCarrierIndex].Position = new Point(centerX, centerY);
        BallPos = AwayPlayers[awayThrowOffCarrierIndex].Position;
        SetStatusOverride("Avkast - Andra halvlek", 90);
    }

    /// <summary>Restart the match (e.g. after full time).</summary>
    public void RestartMatch()
    {
        ScoreHome = 0;
        ScoreAway = 0;
        HalfTimeScoreHome = 0;
        HalfTimeScoreAway = 0;
        CurrentHalf = 1;
        MatchClockSeconds = 0;
        IsHalfTime = false;
        IsMatchOver = false;
        IsPaused = false;
        _halfTimeCountdown = 0;
        ShowKeyboardHelp = false;
        _goalCelebrationTicks = 0;
        _homeFastBreakTicks = 0;
        _awayFastBreakTicks = 0;
        // Reset stats
        ShotsHome = 0; ShotsAway = 0;
        SavesHome = 0; SavesAway = 0;
        PassesHome = 0; PassesAway = 0;
        ConfettiCount = 0;

        double homeFieldBase = GoalCenterInset + GoalAreaRadius + 30;
        double awayFieldBase = ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - GoalAreaRadius - 30 : 700;
        SetTeamBasePositions(HomePlayers, homeFieldBase, true);
        SetTeamBasePositions(AwayPlayers, awayFieldBase, false);
        ResetTacticalMovement();
        foreach (var team in new[] { HomePlayers, AwayPlayers })
            foreach (var a in team)
            {
                a.Position = new Point(a.BaseX, a.BaseY);
                if (!a.IsGoalkeeper)
                    a.Velocity = Point.Zero;
                a.SuspensionGameSecondsRemaining = 0;
            }

        int homeThrowOffCarrierIndex = GetThrowOffCarrierIndex(HomePlayers);
        BallOwnerType = BallOwnershipType.Player;
        BallOwnerPlayerIndex = homeThrowOffCarrierIndex;
        BallOwnerAwayIndex = -1;
        ControlledDefenderIndex = 1;
        ClearAllActiveActions();
        _viewInitialized = true;
        // Center throw-off: home team starts at center
        double centerX = ViewSize.Width > 0 ? ViewSize.Width / 2 : 350;
        double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        PositionForThrowOff(HomePlayers[homeThrowOffCarrierIndex], centerX, centerY);
        HomePlayers[homeThrowOffCarrierIndex].Position = new Point(centerX, centerY);
        BallPos = HomePlayers[homeThrowOffCarrierIndex].Position;
        SetStatusOverride("Avkast - Ny match!", 90);
    }

    void StartPenalty(bool isHome)
    {
        int preferredShooterIndex = isHome ? BallOwnerPlayerIndex : BallOwnerAwayIndex;
        ClearAllActiveActions();
        _penaltyActive = true;
        _penaltyIsHome = isHome;
        _penaltyTime = 0f;

        double penaltyX, goalX;
        if (isHome)
        {
            // Home shoots at right goal
            penaltyX = ViewSize.Width - GoalCenterInset - GoalAreaRadius - 48;
            goalX = ViewSize.Width - 14;
            double shootOffsetY = (Random.Shared.NextDouble() - 0.5) * 140;
            if (Random.Shared.NextDouble() < PenaltyMissChance)
            {
                double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
                shootOffsetY = (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
            }
            _penaltyStart = new Point(penaltyX, ViewSize.Height / 2);
            _penaltyEnd = new Point(goalX, ViewSize.Height / 2 + shootOffsetY);
        }
        else
        {
            // Away shoots at left goal
            penaltyX = GoalCenterInset + GoalAreaRadius + 48;
            goalX = 14;
            double shootOffsetY = (Random.Shared.NextDouble() - 0.5) * 140;
            if (Random.Shared.NextDouble() < PenaltyMissChance)
            {
                double missRange = ShotMissRangeMin + Random.Shared.NextDouble() * (ShotMissRangeMax - ShotMissRangeMin);
                shootOffsetY = (Random.Shared.NextDouble() < 0.5 ? -1 : 1) * missRange;
            }
            _penaltyStart = new Point(penaltyX, ViewSize.Height / 2);
            _penaltyEnd = new Point(goalX, ViewSize.Height / 2 + shootOffsetY);
        }

        BallPos = _penaltyStart;
        BallOwnerType = BallOwnershipType.Loose;
        BallOwnerPlayerIndex = -1;
        BallOwnerAwayIndex = -1;
        if (isHome) ShotsHome++; else ShotsAway++;
        SetStatusOverride(_penaltyIsHome ? "7-meterstraff! Hemma skjuter" : "7-meterstraff! Borta skjuter", 90);
        GameEvent?.Invoke(GameEventType.PenaltyAwarded);

        // IHF rules: position all players correctly during a penalty.
        // - Shooter at 7m spot
        // - Defending GK on goal line
        // - All other players outside the free-throw (9m) line
        ResetAIOutfieldVelocities();
        PositionPlayersForPenalty(isHome, penaltyX, preferredShooterIndex);
    }

    /// <summary>
    /// Positions players for a 7-meter penalty according to IHF rules:
    /// shooter at the spot, defending GK on the goal line, everyone else
    /// behind the free-throw arc.
    /// </summary>
    void PositionPlayersForPenalty(bool isHome, double penaltyX, int preferredShooterIndex)
    {
        double centerY = ViewSize.Height > 0 ? ViewSize.Height / 2 : 300;
        double topY = 60;
        double bottomY = ViewSize.Height > 0 ? ViewSize.Height - 60 : 540;

        if (isHome)
        {
            // Home shoots at right goal
            int shooterIdx = GetActiveFieldIndex(HomePlayers, preferredShooterIndex, -1);
            if (shooterIdx < 1)
                return;
            HomePlayers[shooterIdx].Position = new Point(penaltyX, centerY);

            // Defending GK (away) on goal line
            AwayPlayers[0].Position = new Point(
                ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - 20 : 700,
                centerY);

            // All other players behind the right free-throw arc (to the left of it)
            double rightFreeThrowEdge = ViewSize.Width - GoalCenterInset - FreeThrowRadius - 12;
            double lineX = Math.Min(rightFreeThrowEdge, penaltyX - 40);
            int slot = 0;
            int totalOthers = 0;
            for (int i = 1; i < HomePlayers.Length; i++)
                if (i != shooterIdx && !HomePlayers[i].IsSuspended) totalOthers++;
            for (int i = 1; i < AwayPlayers.Length; i++)
                if (!AwayPlayers[i].IsSuspended) totalOthers++;
            for (int i = 0; i < HomePlayers.Length; i++)
            {
                if (i > 0 && HomePlayers[i].IsSuspended)
                {
                    HomePlayers[i].Position = new Point(20, 30);
                    continue;
                }
                if (i == 0) // Home GK goes back to own goal
                {
                    HomePlayers[0].Position = new Point(GoalCenterInset + 20, centerY);
                    continue;
                }
                if (i == shooterIdx) continue; // already positioned
                double slotY = topY + slot * ((bottomY - topY) / Math.Max(totalOthers - 1, 1));
                HomePlayers[i].Position = new Point(lineX, slotY);
                slot++;
            }
            for (int i = 0; i < AwayPlayers.Length; i++)
            {
                if (i == 0) continue; // GK already positioned
                if (AwayPlayers[i].IsSuspended)
                {
                    AwayPlayers[i].Position = new Point(ViewSize.Width > 0 ? ViewSize.Width - 20 : 700, 30);
                    continue;
                }
                double slotY = topY + slot * ((bottomY - topY) / Math.Max(totalOthers - 1, 1));
                AwayPlayers[i].Position = new Point(lineX, slotY);
                slot++;
            }
        }
        else
        {
            // Away shoots at left goal
            int shooterIdx = GetActiveFieldIndex(AwayPlayers, preferredShooterIndex, -1);
            if (shooterIdx < 1)
                return;
            AwayPlayers[shooterIdx].Position = new Point(penaltyX, centerY);

            // Defending GK (home) on goal line
            HomePlayers[0].Position = new Point(GoalCenterInset + 20, centerY);

            // All other players behind the left free-throw arc (to the right of it)
            double leftFreeThrowEdge = GoalCenterInset + FreeThrowRadius + 12;
            double lineX = Math.Max(leftFreeThrowEdge, penaltyX + 40);
            int slot = 0;
            int totalOthers = 0;
            for (int i = 1; i < AwayPlayers.Length; i++)
                if (i != shooterIdx && !AwayPlayers[i].IsSuspended) totalOthers++;
            for (int i = 1; i < HomePlayers.Length; i++)
                if (!HomePlayers[i].IsSuspended) totalOthers++;
            for (int i = 0; i < AwayPlayers.Length; i++)
            {
                if (i > 0 && AwayPlayers[i].IsSuspended)
                {
                    AwayPlayers[i].Position = new Point(ViewSize.Width > 0 ? ViewSize.Width - 20 : 700, 30);
                    continue;
                }
                if (i == 0) // Away GK goes back to own goal
                {
                    AwayPlayers[0].Position = new Point(
                        ViewSize.Width > 0 ? ViewSize.Width - GoalCenterInset - 20 : 700,
                        centerY);
                    continue;
                }
                if (i == shooterIdx) continue; // already positioned
                double slotY = topY + slot * ((bottomY - topY) / Math.Max(totalOthers - 1, 1));
                AwayPlayers[i].Position = new Point(lineX, slotY);
                slot++;
            }
            for (int i = 0; i < HomePlayers.Length; i++)
            {
                if (i == 0) continue; // GK already positioned
                if (HomePlayers[i].IsSuspended)
                {
                    HomePlayers[i].Position = new Point(20, 30);
                    continue;
                }
                double slotY = topY + slot * ((bottomY - topY) / Math.Max(totalOthers - 1, 1));
                HomePlayers[i].Position = new Point(lineX, slotY);
                slot++;
            }
        }
    }

    void UpdatePenalty(double dt)
    {
        _penaltyTime += (float)dt;

        // Short delay before shot fires
        if (_penaltyTime < 0.5f)
        {
            BallPos = _penaltyStart;
            return;
        }

        float shotProgress = (_penaltyTime - 0.5f) / (float)PenaltyShotDuration;
        shotProgress = Math.Clamp(shotProgress, 0f, 1f);
        var ease = shotProgress * shotProgress * (3 - 2 * shotProgress);
        BallPos = LerpPoint(_penaltyStart, _penaltyEnd, ease);
        BallHeight = Math.Sin(shotProgress * Math.PI) * 0.8;

        if (shotProgress >= 1f)
        {
            _penaltyActive = false;
            BallHeight = 0;

            if (_penaltyIsHome)
            {
                // Home shot at right goal
                if (_rightGoal.Contains(BallPos))
                {
                    bool keeperSave = Random.Shared.NextDouble() < PenaltySaveChance;
                    if (keeperSave)
                    {
                        GameEvent?.Invoke(GameEventType.Save);
                        SavesAway++;
                        BallPos = AwayPlayers[0].Position;
                        GiveBallToOpponent(0, "Straffskytte: Målvaktsräddning!");
                        _keeperHoldTicks = GoalkeeperOutletHoldTicks;
                    }
                    else
                    {
                        ScoreHome++;
                        SetStatusOverride("STRAFFMÅL! 🎉", 120);
                        GameEvent?.Invoke(GameEventType.GoalHome);
                        ResetAfterScore(homeScored: true);
                    }
                }
                else
                {
                    GiveBallToOpponent(GetNearestAwayIndex(BallPos), "Straff missat");
                    ApplyRestartPause();
                }
            }
            else
            {
                // Away shot at left goal
                if (_leftGoal.Contains(BallPos))
                {
                    bool keeperSave = Random.Shared.NextDouble() < PenaltySaveChance;
                    if (keeperSave)
                    {
                        GameEvent?.Invoke(GameEventType.Save);
                        SavesHome++;
                        BallPos = HomePlayers[0].Position;
                        GiveBallToPlayer(0, "Straffskytte: Målvaktsräddning!");
                    }
                    else
                    {
                        ScoreAway++;
                        SetStatusOverride("Borta straffmål!", 120);
                        GameEvent?.Invoke(GameEventType.GoalAway);
                        ResetAfterScore(homeScored: false);
                    }
                }
                else
                {
                    GiveBallToPlayer(GetNearestHomeIndex(BallPos), "Straff missat");
                    ApplyRestartPause();
                }
            }
        }
    }

    void UpdateBallHeight(double dt)
    {
        // Simulate ball height for visual arc during shots and passes
        if (_shootActive)
        {
            var t = Math.Clamp(_shootTime / 0.6f, 0f, 1f);
            BallHeight = Math.Sin(t * Math.PI) * 0.7;
        }
        else if (_awayShootActive)
        {
            var t = Math.Clamp(_awayShootTime / 0.55f, 0f, 1f);
            BallHeight = Math.Sin(t * Math.PI) * 0.7;
        }
        else if (_dribbleActive)
        {
            var t = Math.Clamp(_dribbleTime / DribbleDurationSeconds, 0, 1);
            BallHeight = Math.Sin(t * Math.PI) * (DribbleBounceHeight / 20.0);
        }
        else if (_passActive || _awayPassActive)
        {
            // Passes have a lower arc
            BallHeight = Math.Max(0, BallHeight - dt * 3);
            if (_passActive && _passTargetHomeIndex >= 0)
            {
                var target = HomePlayers[_passTargetHomeIndex].Position;
                var total = Distance(_passStartPos, target);
                if (total > 1)
                {
                    var current = Distance(BallPos, target);
                    var progress = 1.0 - (current / total);
                    BallHeight = Math.Sin(Math.Clamp(progress, 0, 1) * Math.PI) * 0.4;
                }
            }
            else if (_awayPassActive && _awayPassTargetIndex >= 0)
            {
                BallHeight = 0.3; // simpler arc for away passes
            }
        }
        else
        {
            // Decay height to 0 when ball is held
            BallHeight = Math.Max(0, BallHeight - dt * 5);
        }
    }

    // ── Confetti system ──

    void SpawnConfetti(bool homeScored)
    {
        float goalX = homeScored
            ? (float)(ViewSize.Width - GoalCenterInset - 10)
            : (float)(GoalCenterInset + 10);
        float centerY = ViewSize.Height > 0 ? (float)(ViewSize.Height / 2) : 300f;

        ConfettiCount = MaxConfetti;
        for (int i = 0; i < MaxConfetti; i++)
        {
            float angle = (float)(Random.Shared.NextDouble() * Math.PI * 2);
            float speed = 45f + (float)(Random.Shared.NextDouble() * 90);
            Confetti[i] = new ConfettiParticle
            {
                X = goalX + (float)(Random.Shared.NextDouble() - 0.5) * 28,
                Y = centerY + (float)(Random.Shared.NextDouble() - 0.5) * 70,
                VX = (float)Math.Cos(angle) * speed,
                VY = (float)Math.Sin(angle) * speed - 60f, // upward bias
                ColorIndex = Random.Shared.Next(5),
                LifeTicks = 28 + Random.Shared.Next(28)
            };
        }
    }

    void UpdateConfetti(double dt)
    {
        int alive = 0;
        for (int i = 0; i < ConfettiCount; i++)
        {
            if (Confetti[i].LifeTicks <= 0) continue;
            Confetti[i].LifeTicks--;
            Confetti[i].X += Confetti[i].VX * (float)dt;
            Confetti[i].Y += Confetti[i].VY * (float)dt;
            Confetti[i].VY += 120f * (float)dt; // gravity
            Confetti[i].VX *= 0.98f; // air resistance
            if (Confetti[i].LifeTicks > 0) alive++;
        }
        if (alive == 0) ConfettiCount = 0;
    }

    // ── Match intro system ──

    void StartMatchIntro()
    {
        _matchIntroActive = true;
        _matchIntroTicks = MatchIntroDuration;
        SpawnIntroParticles();
    }

    void SpawnIntroParticles()
    {
        float centerX = ViewSize.Width > 0 ? (float)(ViewSize.Width / 2) : 350f;
        float centerY = ViewSize.Height > 0 ? (float)(ViewSize.Height / 2) : 300f;

        IntroParticleCount = MaxIntroParticles;

        // Spawn particles in waves for dramatic effect
        for (int i = 0; i < MaxIntroParticles; i++)
        {
            int waveDelay = (i / 20) * 10; // shorter staggered waves
            float angle = (float)(Random.Shared.NextDouble() * Math.PI * 2);
            float speed = 60f + (float)(Random.Shared.NextDouble() * 140);

            // Mix of particle types: 50% fire, 30% sparks, 20% smoke
            double particleRoll = Random.Shared.NextDouble();
            int particleType = particleRoll < 0.5 ? 0 : particleRoll < 0.8 ? 1 : 2;

            IntroParticles[i] = new IntroParticle
            {
                X = centerX + (float)(Random.Shared.NextDouble() - 0.5) * 42,
                Y = centerY + (float)(Random.Shared.NextDouble() - 0.5) * 42,
                VX = (float)Math.Cos(angle) * speed,
                VY = (float)Math.Sin(angle) * speed - 40f, // slight upward bias
                ParticleType = particleType,
                LifeTicks = 38 + Random.Shared.Next(42) - waveDelay,
                Size = particleType == 0 ? 6f + (float)Random.Shared.NextDouble() * 6f : // fire
                       particleType == 1 ? 2f + (float)Random.Shared.NextDouble() * 3f : // spark
                       8f + (float)Random.Shared.NextDouble() * 8f, // smoke
                Rotation = (float)(Random.Shared.NextDouble() * Math.PI * 2)
            };
        }
    }

    void UpdateIntroParticles(double dt)
    {
        int alive = 0;
        for (int i = 0; i < IntroParticleCount; i++)
        {
            if (IntroParticles[i].LifeTicks <= 0) continue;
            IntroParticles[i].LifeTicks--;
            IntroParticles[i].X += IntroParticles[i].VX * (float)dt;
            IntroParticles[i].Y += IntroParticles[i].VY * (float)dt;

            // Physics varies by particle type
            if (IntroParticles[i].ParticleType == 0) // Fire — rises and expands
            {
                IntroParticles[i].VY -= 50f * (float)dt; // buoyant
                IntroParticles[i].VX *= 0.96f;
                IntroParticles[i].Size *= 1.02f; // grows
            }
            else if (IntroParticles[i].ParticleType == 1) // Spark — gravity affected
            {
                IntroParticles[i].VY += 180f * (float)dt; // gravity
                IntroParticles[i].VX *= 0.97f;
            }
            else // Smoke — slow drift upward
            {
                IntroParticles[i].VY -= 20f * (float)dt;
                IntroParticles[i].VX *= 0.94f;
                IntroParticles[i].Size *= 1.015f; // expands slowly
            }

            if (IntroParticles[i].LifeTicks > 0) alive++;
        }
        if (alive == 0) IntroParticleCount = 0;
    }

    // ── Motion trail system ──

    void SpawnMotionTrail(Point position, Color trailColor)
    {
        if (_trailSpawnCooldown > 0) return;

        // Find or recycle a trail slot
        int freeSlot = -1;
        for (int i = 0; i < MaxMotionTrails; i++)
        {
            if (MotionTrails[i].LifeTicks <= 0)
            {
                freeSlot = i;
                break;
            }
        }
        if (freeSlot < 0) return; // all slots occupied

        MotionTrails[freeSlot] = new MotionTrail
        {
            X = (float)position.X,
            Y = (float)position.Y,
            LifeTicks = 12, // ~0.2 seconds at 60fps
            TrailColor = trailColor
        };

        if (MotionTrailCount < MaxMotionTrails)
            MotionTrailCount++;

        _trailSpawnCooldown = 2; // spawn every few frames for smoother trails
    }

    void UpdateMotionTrails(double dt)
    {
        if (_trailSpawnCooldown > 0) _trailSpawnCooldown--;

        // Spawn trails for fast-moving ball during shots and fast breaks
        bool spawnBallTrail = IsShootActive || IsAwayShootActive || IsPenaltyActive
                              || IsHomeFastBreak || IsAwayFastBreak;
        if (spawnBallTrail)
            SpawnMotionTrail(BallPos, Colors.Orange.WithAlpha(0.5f));

        // Update existing trails
        int alive = 0;
        for (int i = 0; i < MotionTrailCount; i++)
        {
            if (MotionTrails[i].LifeTicks <= 0) continue;
            MotionTrails[i].LifeTicks--;
            if (MotionTrails[i].LifeTicks > 0) alive++;
        }
        if (alive == 0) MotionTrailCount = 0;
    }

    /// <summary>
    /// Returns the match clock formatted as MM:SS for display.
    /// </summary>
    public string GetMatchClockDisplay()
    {
        int totalSeconds = (int)((CurrentHalf - 1) * HalfDurationSeconds + MatchClockSeconds);
        int mins = totalSeconds / 60;
        int secs = totalSeconds % 60;
        return $"{mins:D2}:{secs:D2}";
    }

    /// <summary>Returns a short half indicator string.</summary>
    public string GetHalfDisplay() => CurrentHalf == 1 ? "1:a" : "2:a";

    /// <summary>Returns the difficulty label for display.</summary>
    public string GetDifficultyLabel() => Difficulty switch
    {
        Difficulty.Easy => "Lätt",
        Difficulty.Hard => "Svår",
        _ => "Normal"
    };

    // ── Goal-aim view helpers ──

    /// <summary>Returns away goalkeeper's normalized position within the goal mouth (0=top of court/left in front view, 1=bottom/right).</summary>
    public double GetAwayGkNormalizedX()
    {
        if (ViewSize.Height <= 0) return 0.5;
        double centerY = ViewSize.Height / 2;
        return Math.Clamp((AwayPlayers[0].Position.Y - (centerY - GoalMouthHalf)) / (GoalMouthHalf * 2), 0, 1);
    }

    /// <summary>Returns home goalkeeper's normalized position within the goal mouth (0=top/left, 1=bottom/right).</summary>
    public double GetHomeGkNormalizedX()
    {
        if (ViewSize.Height <= 0) return 0.5;
        double centerY = ViewSize.Height / 2;
        return Math.Clamp((HomePlayers[0].Position.Y - (centerY - GoalMouthHalf)) / (GoalMouthHalf * 2), 0, 1);
    }

    /// <summary>Returns the normalized aim position (0-1) for the current home shot in flight.</summary>
    public double GetShootAimNormalizedX()
    {
        if (ViewSize.Height <= 0) return 0.5;
        double centerY = ViewSize.Height / 2;
        return Math.Clamp((_shootEnd.Y - (centerY - GoalMouthHalf)) / (GoalMouthHalf * 2), 0, 1);
    }

    /// <summary>Returns the normalized aim position (0-1) for the current away shot in flight.</summary>
    public double GetAwayShootAimNormalizedX()
    {
        if (ViewSize.Height <= 0) return 0.5;
        double centerY = ViewSize.Height / 2;
        return Math.Clamp((_awayShootEnd.Y - (centerY - GoalMouthHalf)) / (GoalMouthHalf * 2), 0, 1);
    }
}

public class GameDrawable : IDrawable
{
    readonly GameState _state;
    readonly Color HomeColor;
    readonly Color HomeColorLight;
    readonly Color AwayColor;
    readonly Color AwayColorLight;
    readonly Color AranasWhite;

    // Frequently used colors extracted to avoid repeated allocation
    static readonly Color ArenaBackground = Color.FromArgb("#0D1928");
    static readonly Color SkinColor = Color.FromArgb("#FFDAB9");
    static readonly Color HairColor = Color.FromArgb("#3E2723");
    static readonly Color BallColor = Color.FromArgb("#E9A13B");
    static readonly Color ShadowColor = Color.FromArgb("#33000000");
    static readonly Color ShoesColor = Color.FromArgb("#333333");
    static readonly Color ShortsColor = Color.FromArgb("#1A237E");
    static readonly Color ScoreboardBg = Color.FromArgb("#F20D1928");
    static readonly Color OverlayBg = Color.FromArgb("#E60D1928");
    static readonly Color MapleFloor = Color.FromArgb("#D5B88A");
    static readonly Color FloorSeam = Color.FromArgb("#26755C38");
    static readonly Color FloorGrain = Color.FromArgb("#106F532D");
    static readonly Color PaintedGoalArea = Color.FromArgb("#416C7A");
    static readonly Color CourtWhite = Color.FromArgb("#F5F5EE");
    static readonly Color[] PlayerSkinTones =
    [
        Color.FromArgb("#EFC39E"), Color.FromArgb("#B87D55"),
        Color.FromArgb("#DCA479"), Color.FromArgb("#82563F")
    ];
    static readonly string[] JerseyNumbers = ["", "1", "2", "3", "4", "5", "6"];

    readonly Dictionary<(string Text, float MaxSize), (string Display, float Width)> _textMeasurements = new();

    // Measurements are reused across frames; widths can vary with camera/viewport size.
    void DrawFittedText(ICanvas canvas, string text, RectF bounds, float maxSize,
        G.HorizontalAlignment alignment = G.HorizontalAlignment.Center, bool fixedDirection = false)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || text.Length == 0) return;
        var key = (text, fixedDirection ? -maxSize : maxSize);
        if (!_textMeasurements.TryGetValue(key, out var measurement))
        {
            string display = fixedDirection ? L.LeftToRightRun(text) : L.CanvasParagraph(text);
            measurement = (display, canvas.GetStringSize(display, G.Font.Default, maxSize).Width);
            if (_textMeasurements.Count >= 512) _textMeasurements.Clear();
            _textMeasurements[key] = measurement;
        }
        float size = Math.Min(maxSize, bounds.Height * 0.78f);
        if (measurement.Width > 0) size = Math.Min(size, maxSize * (bounds.Width - 2) / measurement.Width);
        if (size <= 0) return;
        canvas.FontSize = size;
        canvas.DrawString(measurement.Display, bounds, alignment, G.VerticalAlignment.Center);
    }

    string ClockText()
    {
        int elapsed = (int)((_state.CurrentHalf - 1) * GameState.HalfDurationSeconds + _state.MatchClockSeconds);
        return L.LeftToRightRun(L.Format("Clock", elapsed / 60, elapsed % 60));
    }

    string HalfText() => L.Text(_state.CurrentHalf == 1 ? "FirstHalf" : "SecondHalf");
    static readonly float[] FreeThrowDash = [10, 6];
    static readonly Color TorsoHighlight = Colors.White.WithAlpha(0.2f);
    static readonly Color GoalkeeperTorsoHighlight = Colors.White.WithAlpha(0.16f);
    static readonly Color TorsoShade = Colors.Black.WithAlpha(0.12f);
    static readonly Color TorsoOutline = Colors.Black.WithAlpha(0.25f);
    static readonly Color HeadOutline = Colors.Black.WithAlpha(0.15f);
    readonly int[] _playerDrawOrder = new int[14];
    readonly PathF _courtScreenClip = new();
    readonly PathF _goalRoof = new();
    CourtCamera _camera;
    Size _canvasScale = new(1, 1);
#if ANDROID
    readonly Android.Graphics.Matrix _androidCourtTransform = new();
    readonly float[] _androidCourtTransformValues = [1, 0, 0, 0, 1, 0, 0, 0, 1];
#endif
    public Func<Size>? GetCanvasPixelSize { get; set; }
    Point _cameraFocus = new(GameState.CourtWidth / 2, GameState.CourtHeight / 2);
    double _lastCameraSimulationSeconds;
    float _followZoom = 1.55f;
    CourtCameraMode _cameraMode;
    public CourtCameraMode CameraMode
    {
        get => _cameraMode;
        set
        {
            _cameraMode = value;
            _cameraFocus = _state.BallPos;
            _followZoom = 1.55f;
            _lastCameraSimulationSeconds = _state.SimulationSeconds;
        }
    }
    public float CourtTopInset { get; set; } = 100;

    // Confetti colors (updated per-game based on team colors)
    readonly Color[] _confettiColors;

    public GameDrawable(GameState state, TeamColorOption? homeColors = null, TeamColorOption? awayColors = null)
    {
        _state = state;
        _courtScreenClip.MoveTo(0, 0);
        _courtScreenClip.LineTo(1, 0);
        _courtScreenClip.LineTo(1, 1);
        _courtScreenClip.LineTo(0, 1);
        _courtScreenClip.Close();
        _goalRoof.MoveTo(0, 0);
        _goalRoof.LineTo(1, 0);
        _goalRoof.LineTo(1, 1);
        _goalRoof.LineTo(0, 1);
        _goalRoof.Close();

        // Home team colors
        if (homeColors != null)
        {
            HomeColor = Color.FromArgb(homeColors.Primary);
            HomeColorLight = Color.FromArgb(homeColors.Light);
        }
        else
        {
            HomeColor = ControlsApplication.Current?.Resources.TryGetValue("AranasBlue", out var b) == true ? (Color)b : Color.FromArgb("#003DA5");
            HomeColorLight = ControlsApplication.Current?.Resources.TryGetValue("AranasBlueLight", out var bl) == true ? (Color)bl : Color.FromArgb("#2E7CF6");
        }

        // Away team colors
        if (awayColors != null)
        {
            AwayColor = Color.FromArgb(awayColors.Primary);
            AwayColorLight = Color.FromArgb(awayColors.Light);
        }
        else
        {
            AwayColor = Colors.Crimson;
            AwayColorLight = Color.FromArgb("#FF5555");
        }

        AranasWhite = ControlsApplication.Current?.Resources.TryGetValue("AranasWhite", out var w) == true ? (Color)w : Colors.White;

        _confettiColors =
        [
            Colors.Gold,
            HomeColor,
            Colors.White,
            AwayColor,
            HomeColorLight
        ];
    }

    // Color accessors for goal-aim views
    public Color GetAwayGkColor() => AwayColorLight;
    public Color GetAwayColor() => AwayColor;
    public Color GetHomeGkColor() => HomeColorLight;
    public Color GetHomeColor() => HomeColor;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        // Native resize/close callbacks can temporarily have no room for the score/clock.
        if (!float.IsFinite(dirtyRect.Width) || !float.IsFinite(dirtyRect.Height)
            || dirtyRect.Width < 120 || dirtyRect.Height < 80)
            return;

        _canvasScale = new Size(1, 1);
        if (canvas is ScalingCanvas scalingCanvas)
        {
            var pixels = GetCanvasPixelSize?.Invoke() ?? default;
            _canvasScale = pixels.Width > 0 && pixels.Height > 0 && dirtyRect.Width > 0 && dirtyRect.Height > 0
                ? new Size(pixels.Width / dirtyRect.Width, pixels.Height / dirtyRect.Height)
                : new Size(scalingCanvas.GetScale(), scalingCanvas.GetScale());
        }
        double cameraElapsed = Math.Max(0, _state.SimulationSeconds - _lastCameraSimulationSeconds);
        _lastCameraSimulationSeconds = _state.SimulationSeconds;
        if (CameraMode == CourtCameraMode.BroadcastFollow)
        {
            var controlled = _state.HomePlayers[_state.IsHomeDefending
                ? _state.ControlledDefenderIndex : Math.Max(0, _state.BallOwnerPlayerIndex)].Position;
            double minX = Math.Min(controlled.X, _state.BallPos.X);
            double maxX = Math.Max(controlled.X, _state.BallPos.X);
            double minY = Math.Min(controlled.Y, _state.BallPos.Y);
            double maxY = Math.Max(controlled.Y, _state.BallPos.Y);
            Point? awayControlled = null;
            if (_state.Mode == GameMode.TwoPlayerLocal)
            {
                var away = _state.AwayPlayers[_state.BallOwnerType == BallOwnershipType.Opponent
                    ? _state.ControlledAwayAttackerIndex : _state.ControlledAwayDefenderIndex].Position;
                awayControlled = away;
                minX = Math.Min(minX, away.X);
                maxX = Math.Max(maxX, away.X);
                minY = Math.Min(minY, away.Y);
                maxY = Math.Max(maxY, away.Y);
            }
            var focus = new Point((minX + maxX) / 2, (minY + maxY) / 2);
            var viewport = GetCourtViewport(new Size(dirtyRect.Width, dirtyRect.Height));
            var wideCamera = new CourtCamera(viewport, true);
            float zoomX = viewport.Width / ((float)(maxX - minX + 100
                + Math.Abs(CourtCamera.ArenaShear) * (maxY - minY)) * wideCamera.Scale);
            float zoomY = viewport.Height / ((float)(maxY - minY + 140)
                * CourtCamera.ArenaVerticalScale * wideCamera.Scale);
            float desiredZoom = Math.Clamp(Math.Min(zoomX, zoomY), 1, 1.55f);
            double blend = 1 - Math.Exp(-cameraElapsed * 3.5);
            _followZoom = desiredZoom < _followZoom ? desiredZoom
                : _followZoom + (desiredZoom - _followZoom) * (float)blend;
            _cameraFocus = new Point(
                _cameraFocus.X + (focus.X - _cameraFocus.X) * blend,
                _cameraFocus.Y + (focus.Y - _cameraFocus.Y) * blend);
            var followedCamera = new CourtCamera(viewport, true, _followZoom, _cameraFocus);
            if (!IsVisibleInViewport(followedCamera, viewport, controlled)
                || !IsVisibleInViewport(followedCamera, viewport, _state.BallPos)
                || awayControlled is Point awayPoint && !IsVisibleInViewport(followedCamera, viewport, awayPoint))
                _cameraFocus = focus;
        }
        _camera = CreateCamera(new Size(dirtyRect.Width, dirtyRect.Height));
        var courtRect = new RectF(0, 0, (float)GameState.CourtWidth, (float)GameState.CourtHeight);

        // Paint the full arena background in screen coordinates before tilting the court
        canvas.FillColor = ArenaBackground;
        canvas.FillRectangle(dirtyRect);

        var gameplayViewport = GetCourtViewport(new Size(dirtyRect.Width, dirtyRect.Height));
        float clipTop = Math.Max(0, CourtTopInset - 36);
        canvas.SaveState();
        canvas.ClipRectangle(0, clipTop, dirtyRect.Width, Math.Max(1, gameplayViewport.Bottom - clipTop));
        canvas.SaveState();
        ConcatenateCourtTransform(canvas, _camera.Transform);
        DrawField(canvas, courtRect);
        DrawMotionTrails(canvas);
        DrawShotTrail(canvas);
        DrawPassIndicator(canvas);
        DrawPenaltySpotIndicator(canvas, courtRect);
        DrawConfetti(canvas);
        canvas.RestoreState();

        DrawPlayers(canvas);
        DrawBall(canvas);
        canvas.RestoreState();
        DrawIntroEffects(canvas, dirtyRect);
        DrawScore(canvas, dirtyRect);
        DrawSuspensionIndicator(canvas, dirtyRect);
        DrawPassivePlayIndicator(canvas, dirtyRect);
        DrawGoalCelebration(canvas, dirtyRect);
        DrawMatchOverlay(canvas, dirtyRect);
        DrawPauseOverlay(canvas, dirtyRect);
        DrawKeyboardHelp(canvas, dirtyRect);
    }

    static bool IsVisibleInViewport(CourtCamera camera, RectF viewport, Point world)
    {
        var screen = camera.Project(world);
        return screen.X >= viewport.Left && screen.X <= viewport.Right
            && screen.Y >= viewport.Top && screen.Y <= viewport.Bottom;
    }

    RectF GetCourtViewport(Size viewSize)
    {
        // Controls overlay play; only the HUD and a small edge margin reserve space.
        float width = Math.Max(1, (float)viewSize.Width - 24);
        float height = Math.Max(1, (float)viewSize.Height - CourtTopInset - 12);
        return new RectF(12, CourtTopInset, width, height);
    }

    CourtCamera CreateCamera(Size viewSize) => new(GetCourtViewport(viewSize),
        CameraMode != CourtCameraMode.Tactical,
        CameraMode == CourtCameraMode.BroadcastFollow ? _followZoom : 1,
        CameraMode == CourtCameraMode.BroadcastFollow ? _cameraFocus : null);

    public Point ScreenToCourt(Point screen, Size viewSize) => CreateCamera(viewSize).Unproject(screen);

    void ConcatenateCourtTransform(ICanvas canvas, System.Numerics.Matrix3x2 transform)
    {
        // Android's ScalingCanvas pre-scales primitives and paths, but also decomposes
        // concatenated matrices into another scale. Apply the density-conjugated
        // camera to its parent instead, leaving that existing DIP scale untouched.
        if (canvas is ScalingCanvas scalingCanvas)
        {
            var density = System.Numerics.Matrix3x2.CreateScale((float)_canvasScale.Width, (float)_canvasScale.Height);
            System.Numerics.Matrix3x2.Invert(density, out var inverseDensity);
            var pixelTransform = inverseDensity * transform * density;
#if ANDROID
            if (scalingCanvas.ParentCanvas is Microsoft.Maui.Graphics.Platform.PlatformCanvas platformCanvas)
            {
                // MAUI 10.0.110 AsMatrix swaps M31/M32. Native Concat also preserves
                // the view's existing transform instead of replacing its matrix.
                _androidCourtTransformValues[0] = pixelTransform.M11;
                _androidCourtTransformValues[1] = pixelTransform.M21;
                _androidCourtTransformValues[2] = pixelTransform.M31;
                _androidCourtTransformValues[3] = pixelTransform.M12;
                _androidCourtTransformValues[4] = pixelTransform.M22;
                _androidCourtTransformValues[5] = pixelTransform.M32;
                _androidCourtTransform.SetValues(_androidCourtTransformValues);
                platformCanvas.Canvas.Concat(_androidCourtTransform);
                return;
            }
#endif
            scalingCanvas.ParentCanvas.ConcatenateTransform(pixelTransform);
        }
        else
            canvas.ConcatenateTransform(transform);
    }

    void DrawField(ICanvas canvas, RectF dirtyRect)
    {
        var fieldMargin = (float)GameState.FieldMargin;
        var courtLeft = fieldMargin;
        var courtTop = fieldMargin;
        var courtW = dirtyRect.Width - fieldMargin * 2;
        var courtH = dirtyRect.Height - fieldMargin * 2;
        var centerX = dirtyRect.Center.X;
        var centerY = dirtyRect.Center.Y;

        // Spectator dots along the sidelines for atmosphere
        DrawSpectators(canvas, dirtyRect, fieldMargin);

        canvas.FillColor = ShadowColor;
        canvas.FillRoundedRectangle(courtLeft - 3, courtTop + 5, courtW + 6, courtH + 2, 5);
        canvas.SaveState();
        // Win2D intersects clip paths with screen bounds before applying transforms.
        // Establish the projected clip in screen space, then return to court space.
        var corner = _camera.Project(new Point(courtLeft, courtTop));
        _courtScreenClip.SetPoint(0, (float)corner.X, (float)corner.Y);
        corner = _camera.Project(new Point(courtLeft + courtW, courtTop));
        _courtScreenClip.SetPoint(1, (float)corner.X, (float)corner.Y);
        corner = _camera.Project(new Point(courtLeft + courtW, courtTop + courtH));
        _courtScreenClip.SetPoint(2, (float)corner.X, (float)corner.Y);
        corner = _camera.Project(new Point(courtLeft, courtTop + courtH));
        _courtScreenClip.SetPoint(3, (float)corner.X, (float)corner.Y);
        System.Numerics.Matrix3x2.Invert(_camera.Transform, out var inverse);
        ConcatenateCourtTransform(canvas, inverse);
        canvas.ClipPath(_courtScreenClip);
        ConcatenateCourtTransform(canvas, _camera.Transform);

        // Maple boards under a matte sports-floor finish.
        canvas.FillColor = MapleFloor;
        canvas.FillRoundedRectangle(courtLeft, courtTop, courtW, courtH, 4);

        // Wood plank lines (horizontal grain)
        canvas.StrokeColor = FloorSeam;
        canvas.StrokeSize = 0.6f;
        float plankHeight = 22f;
        for (float py = courtTop + plankHeight; py < courtTop + courtH; py += plankHeight)
        {
            canvas.DrawLine(courtLeft, py, courtLeft + courtW, py);
        }

        // Slight color variation on alternating planks — alternate between warm/cool tones
        for (float py = courtTop; py < courtTop + courtH; py += plankHeight * 2)
        {
            float h = Math.Min(plankHeight, courtTop + courtH - py);
            canvas.FillColor = Colors.White.WithAlpha(0.045f);
            canvas.FillRectangle(courtLeft, py, courtW, h);
        }
        // Secondary grain: faint vertical stagger marks for realism
        canvas.StrokeColor = FloorGrain;
        canvas.StrokeSize = 0.5f;
        for (float px = courtLeft + 60; px < courtLeft + courtW; px += 120)
        {
            float stagger = ((int)(px / 120) % 2 == 0) ? plankHeight * 0.5f : 0;
            for (float py = courtTop + stagger; py < courtTop + courtH; py += plankHeight)
            {
                canvas.DrawLine(px, py, px, Math.Min(py + plankHeight, courtTop + courtH));
                canvas.DrawLine(px - 50, py + 7, px - 12, py + 7.5f);
                canvas.DrawLine(px + 8, py + 15, px + 65, py + 14.5f);
            }
        }

        // Court boundary (thick line)
        canvas.StrokeColor = Color.FromArgb("#DDFFFFFF");
        canvas.StrokeSize = 3;
        canvas.DrawRoundedRectangle(courtLeft, courtTop, courtW, courtH, 4);

        // Center line
        canvas.StrokeColor = Color.FromArgb("#CCFFFFFF");
        canvas.StrokeSize = 2;
        canvas.DrawLine(centerX, courtTop, centerX, courtTop + courtH);

        // Substitution area markers (short lines at center on both sides)
        canvas.StrokeColor = Color.FromArgb("#88FFFFFF");
        canvas.StrokeSize = 2;
        float subLineLen = 8;
        // Home substitution zone (bottom sideline, left of center)
        canvas.DrawLine(centerX - 60, courtTop + courtH, centerX - 60, courtTop + courtH - subLineLen);
        // Shared center mark
        canvas.DrawLine(centerX, courtTop + courtH, centerX, courtTop + courtH - subLineLen);
        // Away substitution zone (bottom sideline, right of center)
        canvas.DrawLine(centerX + 60, courtTop + courtH, centerX + 60, courtTop + courtH - subLineLen);

        // Center circle (substitution area)
        canvas.StrokeColor = Color.FromArgb("#99FFFFFF");
        canvas.StrokeSize = 2;
        canvas.DrawCircle(centerX, centerY, 34);
        canvas.FillColor = Color.FromArgb("#44FFFFFF");
        canvas.FillCircle(centerX, centerY, 4);

        // Goal area (6m) — solid, colored fill + line
        var goalAreaRadius = (float)GameState.GoalAreaRadius;
        var freeThrowRadius = (float)GameState.FreeThrowRadius;
        var leftGoalCenterX = (float)GameState.GoalCenterInset;
        var rightGoalCenterX = dirtyRect.Width - (float)GameState.GoalCenterInset;

        // The painted six-metre areas stay neutral so every kit remains legible.
        canvas.FillColor = PaintedGoalArea;
        canvas.FillCircle(leftGoalCenterX, centerY, goalAreaRadius);
        canvas.FillCircle(rightGoalCenterX, centerY, goalAreaRadius);

        canvas.StrokeColor = Colors.White.WithAlpha(0.045f);
        canvas.StrokeSize = 1;
        for (float py = courtTop + plankHeight; py < courtTop + courtH; py += plankHeight)
        {
            float dy = py - centerY;
            if (Math.Abs(dy) >= goalAreaRadius) continue;
            float span = MathF.Sqrt(goalAreaRadius * goalAreaRadius - dy * dy);
            canvas.DrawLine(courtLeft, py, leftGoalCenterX + span, py);
            canvas.DrawLine(rightGoalCenterX - span, py, courtLeft + courtW, py);
        }

        // Goal area line (solid)
        canvas.StrokeColor = CourtWhite;
        canvas.StrokeSize = 2.5f;
        canvas.DrawCircle(leftGoalCenterX, centerY, goalAreaRadius);
        canvas.DrawCircle(rightGoalCenterX, centerY, goalAreaRadius);

        // Free throw line (9m, dashed)
        canvas.StrokeDashPattern = FreeThrowDash;
        canvas.StrokeColor = CourtWhite.WithAlpha(0.85f);
        canvas.StrokeSize = 2;
        canvas.DrawCircle(leftGoalCenterX, centerY, freeThrowRadius);
        canvas.DrawCircle(rightGoalCenterX, centerY, freeThrowRadius);
        canvas.StrokeDashPattern = null;

        // 7-meter penalty marks
        float penaltyLeftX = leftGoalCenterX + goalAreaRadius + 48;
        float penaltyRightX = rightGoalCenterX - goalAreaRadius - 48;
        canvas.StrokeColor = Color.FromArgb("#CCFFFFFF");
        canvas.StrokeSize = 3;
        canvas.DrawLine(penaltyLeftX, centerY - 8, penaltyLeftX, centerY + 8);
        canvas.DrawLine(penaltyRightX, centerY - 8, penaltyRightX, centerY + 8);

        // Vignette effect — darker edges for arena atmosphere
        DrawVignette(canvas, dirtyRect);

        // Dynamic arena lighting effects based on game state
        DrawDynamicLighting(canvas, dirtyRect);
        canvas.RestoreState();

        canvas.StrokeColor = CourtWhite;
        canvas.StrokeSize = 2.5f;
        canvas.DrawRectangle(courtLeft, courtTop, courtW, courtH);

        // Goals (nets with depth)
        DrawGoal(canvas, new RectF(4, centerY - 80, 16, 160), HomeColor);
        DrawGoal(canvas, new RectF(dirtyRect.Width - 20, centerY - 80, 16, 160), AwayColor);
    }

    // Pre-computed spectator positions for consistent rendering across frames
    static readonly float[] _spectatorOffsets;
    static readonly int[] _spectatorColorIndices;
    const int SpectatorCount = 100; // max spectator slots

    const int SpectatorRandomSeed = 42;

    static GameDrawable()
    {
        var rand = new Random(SpectatorRandomSeed);
        _spectatorOffsets = new float[SpectatorCount * 4]; // jitterX, topJitter, bottomJitter, spacing per slot
        _spectatorColorIndices = new int[SpectatorCount * 2]; // top + bottom color indices
        for (int i = 0; i < SpectatorCount; i++)
        {
            _spectatorOffsets[i * 4] = (float)(rand.NextDouble() - 0.5) * 4; // jitterX
            _spectatorOffsets[i * 4 + 1] = (float)(rand.NextDouble() * 4);    // topY jitter
            _spectatorOffsets[i * 4 + 2] = (float)(rand.NextDouble() * 4);    // bottomY jitter
            _spectatorOffsets[i * 4 + 3] = 0; // reserved
            _spectatorColorIndices[i * 2] = rand.Next(6);     // top color
            _spectatorColorIndices[i * 2 + 1] = rand.Next(6); // bottom color
        }
    }

    // Spectator crowd colors (static to avoid per-frame allocation)
    static readonly Color[] CrowdColors =
    [
        Color.FromArgb("#554488AA"), Color.FromArgb("#55AA6644"),
        Color.FromArgb("#55886644"), Color.FromArgb("#55667788"),
        Color.FromArgb("#55998866"), Color.FromArgb("#55AA5555")
    ];

    void DrawSpectators(ICanvas canvas, RectF dirtyRect, float margin)
    {
        canvas.FillColor = Color.FromArgb("#20344B");
        canvas.FillRectangle(margin, margin * 0.12f, dirtyRect.Width - margin * 2, 8);
        canvas.FillRectangle(margin, dirtyRect.Height - margin * 0.42f, dirtyRect.Width - margin * 2, 8);
        canvas.StrokeColor = Color.FromArgb("#51667B");
        canvas.StrokeSize = 1;
        canvas.DrawLine(margin, margin * 0.64f, dirtyRect.Width - margin, margin * 0.64f);
        canvas.DrawLine(margin, dirtyRect.Height - margin * 0.64f, dirtyRect.Width - margin, dirtyRect.Height - margin * 0.64f);
        float topY = margin * 0.3f;
        float bottomY = dirtyRect.Height - margin * 0.3f;

        int slot = 0;
        for (float sx = margin + 20; sx < dirtyRect.Width - margin - 20 && slot < SpectatorCount; sx += 12, slot++)
        {
            float jitter = _spectatorOffsets[slot * 4];
            // Top spectators
            canvas.FillColor = CrowdColors[_spectatorColorIndices[slot * 2] % CrowdColors.Length];
            canvas.FillCircle(sx + jitter, topY + _spectatorOffsets[slot * 4 + 1], 2.5f);
            // Bottom spectators
            canvas.FillColor = CrowdColors[_spectatorColorIndices[slot * 2 + 1] % CrowdColors.Length];
            canvas.FillCircle(sx + jitter, bottomY - _spectatorOffsets[slot * 4 + 2], 2.5f);
        }
    }

    void DrawVignette(ICanvas canvas, RectF dirtyRect)
    {
        // Smooth vignette: concentric edge overlays with decreasing alpha for soft arena lighting
        float maxSize = 80f;
        int layers = 4;
        for (int i = 0; i < layers; i++)
        {
            float size = maxSize - i * (maxSize / layers);
            float alpha = 0.04f + i * 0.03f; // inner layers are darker
            canvas.FillColor = Colors.Black.WithAlpha(alpha);
            // Top edge
            canvas.FillRectangle(0, 0, dirtyRect.Width, size * 0.15f);
            // Bottom edge
            float bottomH = size * 0.12f;
            canvas.FillRectangle(0, dirtyRect.Height - bottomH, dirtyRect.Width, bottomH);
            // Left edge
            float leftW = size * 0.25f;
            canvas.FillRectangle(0, 0, leftW, dirtyRect.Height);
            // Right edge
            float rightW = size * 0.25f;
            canvas.FillRectangle(dirtyRect.Width - rightW, 0, rightW, dirtyRect.Height);
        }
    }

    void DrawDynamicLighting(ICanvas canvas, RectF dirtyRect)
    {
        // Broad fixed light reflections, not moving spotlights that obscure play.
        canvas.FillColor = Colors.White.WithAlpha(0.035f);
        for (int i = 1; i <= 3; i++)
        {
            float x = dirtyRect.Width * i / 4;
            canvas.FillEllipse(x - 80, dirtyRect.Height * 0.16f, 160, dirtyRect.Height * 0.68f);
        }

        // Pulsing ambient light during goal celebrations
        if (_state.IsGoalCelebration)
        {
            float pulse = (float)(0.02 + 0.02 * Math.Sin(Environment.TickCount / 100.0));
            canvas.FillColor = Colors.Gold.WithAlpha(pulse);
            canvas.FillRectangle(dirtyRect);
        }

    }

    void DrawPlayers(ICanvas canvas)
    {
        // Sort a reusable index buffer by court depth; nearer players occlude farther players.
        int count = _state.HomePlayers.Length + _state.AwayPlayers.Length;
        for (int i = 0; i < count; i++)
        {
            int j = i;
            while (j > 0 && GetDrawActor(_playerDrawOrder[j - 1]).Position.Y > GetDrawActor(i).Position.Y)
            {
                _playerDrawOrder[j] = _playerDrawOrder[j - 1];
                j--;
            }
            _playerDrawOrder[j] = i;
        }
        bool awayAttacking = _state.BallOwnerType == BallOwnershipType.Opponent && _state.BallOwnerAwayIndex >= 0;
        float figureScale = _camera.Scale;
        for (int slot = 0; slot < count; slot++)
        {
            int index = _playerDrawOrder[slot];
            bool away = index >= _state.HomePlayers.Length;
            int i = away ? index - _state.HomePlayers.Length : index;
            var actor = GetDrawActor(index);
            bool isActive = away
                ? awayAttacking && (_state.BallOwnerAwayIndex == i
                    || (_state.Mode == GameMode.TwoPlayerLocal && _state.ControlledAwayAttackerIndex == i))
                : _state.BallOwnerType == BallOwnershipType.Player && _state.BallOwnerPlayerIndex == i;
            bool isDefender = away
                ? _state.Mode == GameMode.TwoPlayerLocal && !awayAttacking && i == _state.ControlledAwayDefenderIndex
                : _state.IsHomeDefending && i == _state.ControlledDefenderIndex;
            var jerseyColor = away ? (i == 0 ? AwayColorLight : AwayColor) : (i == 0 ? HomeColorLight : HomeColor);
            var screen = _camera.Project(actor.Position);
            canvas.SaveState();
            canvas.Translate((float)screen.X, (float)screen.Y);
            canvas.Scale(figureScale, figureScale);
            DrawPlayerFigure(canvas, new Point(0, actor.IsGoalkeeper ? -20.5 : -20), jerseyColor, i, isActive, isDefender,
                actor.IsGoalkeeper, away, actor.IsSuspended);
            canvas.RestoreState();
        }
    }

    Actor GetDrawActor(int index) => index < _state.HomePlayers.Length
        ? _state.HomePlayers[index] : _state.AwayPlayers[index - _state.HomePlayers.Length];

    void DrawPlayerFigure(ICanvas canvas, Point pos, Color jerseyColor, int number,
        bool isActive, bool isDefender, bool isGoalkeeper, bool isAwayPlayer = false, bool isSuspended = false)
    {
        // Suspended players are drawn faded at bench position
        if (isSuspended)
        {
            float sx = (float)pos.X;
            float sy = (float)pos.Y;
            canvas.FillColor = jerseyColor.WithAlpha(0.3f);
            canvas.FillRoundedRectangle(sx - 12, sy - 6, 24, 12, 3);
            canvas.FontColor = CourtWhite;
            DrawFittedText(canvas, L.Text("Suspended"), new RectF(sx - 12, sy - 6, 24, 12), 8);
            return;
        }

        float x = (float)pos.X;
        float y = (float)pos.Y;
        float bodyW = isGoalkeeper ? 20f : 18f;
        float bodyH = isGoalkeeper ? 25f : 24f;
        float headR = 4.5f;
        var skin = PlayerSkinTones[(number + (isAwayPlayer ? 2 : 0)) % PlayerSkinTones.Length];
        var jerseyInk = jerseyColor.Red * 0.299f + jerseyColor.Green * 0.587f
            + jerseyColor.Blue * 0.114f > 0.65f ? ArenaBackground : Colors.White;

        var actor = isAwayPlayer ? _state.AwayPlayers[number] : _state.HomePlayers[number];
        float movementAmount = Math.Clamp((float)(actor.MovementSpeed - 5) / 105, 0, 1);
        float stride = (float)Math.Sin(actor.StridePhase) * movementAmount;
        float legSway = stride * 3f;
        bool isMoving = actor.MovementSpeed > 5;

        // Enhanced shadow with motion blur effect when moving fast
        float shadowStretch = isMoving ? 1.25f : 1f;
        float shadowAlpha = isMoving ? 0.25f : 0.2f;
        float groundY = y + bodyH / 2 + 8;
        canvas.FillColor = Colors.Black.WithAlpha(shadowAlpha);
        canvas.FillEllipse(x - bodyW / 2 * shadowStretch + 4, groundY - 3, bodyW * shadowStretch + 6, 8);
        canvas.FillColor = Colors.Black.WithAlpha(0.08f);
        canvas.FillEllipse(x - bodyW / 2 + 2, groundY - 4, bodyW + 12, 10);

        // Additional motion blur shadow when active and moving
        if (isActive && isMoving)
        {
            float blurAlpha = 0.08f;
            canvas.FillColor = jerseyColor.WithAlpha(blurAlpha);
            var moveInput = isAwayPlayer ? _state.AwayActiveMoveInput : _state.ActiveMoveInput;
            double len = Math.Sqrt(moveInput.X * moveInput.X + moveInput.Y * moveInput.Y);
            if (len > 5)
            {
                float blurDist = 4f;
                float blurX = x - (float)(moveInput.X / len) * blurDist;
                float blurY = y - (float)(moveInput.Y / len) * blurDist;
                canvas.FillEllipse(blurX - bodyW / 2, blurY - bodyH / 2, bodyW, bodyH);
            }
        }

        // Legs (shorts + shoes) — drawn behind body
        float legY = y + bodyH / 2 - 1;
        float leftLegX = x - 4;
        float rightLegX = x + 4;
        float legOffset = isMoving ? legSway : 0;

        // Shorts
        canvas.FillColor = isAwayPlayer ? Color.FromArgb("#302D36") : ShortsColor;
        canvas.FillRoundedRectangle(x - bodyW / 2 + 1, legY - 2, bodyW - 2, 5, 2);

        // Leg lines
        canvas.StrokeColor = isGoalkeeper ? ShoesColor : skin;
        canvas.StrokeSize = isGoalkeeper ? 3.5f : 3;
        canvas.DrawLine(leftLegX, legY + 2, leftLegX + legOffset, legY + 7);
        canvas.DrawLine(rightLegX, legY + 2, rightLegX - legOffset, legY + 7);

        // Shoes
        canvas.FillColor = ShoesColor;
        canvas.FillRoundedRectangle(leftLegX + legOffset - 2.5f, legY + 6, 5, 3, 1.5f);
        canvas.FillRoundedRectangle(rightLegX - legOffset - 2.5f, legY + 6, 5, 3, 1.5f);
        canvas.StrokeColor = CourtWhite;
        canvas.StrokeSize = 1;
        canvas.DrawLine(leftLegX + legOffset - 2, legY + 8.5f, leftLegX + legOffset + 2, legY + 8.5f);
        canvas.DrawLine(rightLegX - legOffset - 2, legY + 8.5f, rightLegX - legOffset + 2, legY + 8.5f);

        // Body (jersey torso)
        canvas.FillColor = jerseyColor;
        canvas.FillRoundedRectangle(x - bodyW / 2, y - bodyH / 2 + 2, bodyW, bodyH, 4);

        // Torso shading and highlights for extra depth
        canvas.FillColor = isGoalkeeper ? GoalkeeperTorsoHighlight : TorsoHighlight;
        canvas.FillRoundedRectangle(x - bodyW / 2 + 1, y - bodyH / 2 + 3, bodyW - 2, bodyH * 0.42f, 3);
        canvas.FillColor = TorsoShade;
        canvas.FillRoundedRectangle(x - bodyW / 2 + 1, y + 1, bodyW - 2, bodyH * 0.36f, 3);
        canvas.StrokeColor = TorsoOutline;
        canvas.StrokeSize = 0.9f;
        canvas.DrawRoundedRectangle(x - bodyW / 2, y - bodyH / 2 + 2, bodyW, bodyH, 4);

        // Jersey collar (V-neck detail)
        canvas.StrokeColor = Colors.White.WithAlpha(0.5f);
        canvas.StrokeSize = 1;
        canvas.DrawLine(x - 3, y - bodyH / 2 + 2, x, y - bodyH / 2 + 6);
        canvas.DrawLine(x + 3, y - bodyH / 2 + 2, x, y - bodyH / 2 + 6);

        // Jersey side stripe for goalkeepers
        if (isGoalkeeper)
        {
            canvas.FillColor = Colors.White.WithAlpha(0.3f);
            canvas.FillRoundedRectangle(x - bodyW / 2 + 2, y + 1, bodyW - 4, 5, 2);
        }

        // Running field players keep bent elbows below the shoulders; only a
        // settled defender or goalkeeper uses the raised blocking stance.
        float armY = y - bodyH / 2 + 6;
        float armSway = isMoving ? stride * (isGoalkeeper ? 7 : 3)
            : (float)Math.Sin(_state.SimulationSeconds * 2 + number) * 0.6f;
        bool defending = isAwayPlayer
            ? _state.BallOwnerType == BallOwnershipType.Player
            : _state.BallOwnerType == BallOwnershipType.Opponent;
        float guard = isGoalkeeper ? 10 : defending ? 6 * (1 - movementAmount) : 0;
        float reach = isGoalkeeper ? 9 : defending ? 5 + 2 * (1 - movementAmount) : 5;
        float leftShoulderX = x - bodyW / 2;
        float rightShoulderX = x + bodyW / 2;
        float leftElbowX = leftShoulderX - reach;
        float rightElbowX = rightShoulderX + reach;
        float elbowDrop = isGoalkeeper ? 5 : 8;
        float leftElbowY = armY + elbowDrop - guard - armSway;
        float rightElbowY = armY + elbowDrop - guard + armSway;
        float leftHandX = leftElbowX + (defending || isGoalkeeper ? -2 : 3);
        float rightHandX = rightElbowX + (defending || isGoalkeeper ? 2 : -3);
        float forearmLift = isGoalkeeper ? 5 : 4;
        float leftHandY = leftElbowY - forearmLift - (isGoalkeeper ? Math.Max(0, armSway * 0.4f) : 0);
        float rightHandY = rightElbowY - forearmLift + (isGoalkeeper ? Math.Min(0, armSway * 0.4f) : 0);
        bool carryingBall = isAwayPlayer
            ? _state.BallOwnerType == BallOwnershipType.Opponent && _state.BallOwnerAwayIndex == number
            : _state.BallOwnerType == BallOwnershipType.Player && _state.BallOwnerPlayerIndex == number;
        if (carryingBall)
        {
            rightHandX = x + 3;
            rightHandY = _state.IsDribbleActive ? y + 6 - (float)_state.BallHeight * 12 : y - 3;
        }
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeColor = jerseyColor;
        canvas.StrokeSize = 4;
        canvas.DrawLine(leftShoulderX, armY, leftElbowX, leftElbowY);
        canvas.DrawLine(rightShoulderX, armY, rightElbowX, rightElbowY);
        canvas.StrokeColor = skin;
        canvas.StrokeSize = 3;
        canvas.DrawLine(leftElbowX, leftElbowY, leftHandX, leftHandY);
        canvas.DrawLine(rightElbowX, rightElbowY, rightHandX, rightHandY);
        canvas.FillColor = skin;
        canvas.FillCircle(leftHandX, leftHandY, 1.8f);
        canvas.FillCircle(rightHandX, rightHandY, 1.8f);
        canvas.StrokeLineCap = LineCap.Butt;

        // Head
        canvas.FillColor = skin;
        canvas.FillCircle(x, y - bodyH / 2 - headR + 4, headR);
        canvas.StrokeColor = HeadOutline;
        canvas.StrokeSize = 0.8f;
        canvas.DrawCircle(x, y - bodyH / 2 - headR + 4, headR);

        float headY = y - bodyH / 2 - headR + 4;
        canvas.FillColor = HairColor;
        canvas.FillEllipse(x - headR, headY - headR, headR * 2, headR * 1.05f);
        canvas.FillColor = HeadOutline;
        canvas.FillCircle(x - 1.6f, headY + 0.8f, 0.55f);
        canvas.FillCircle(x + 1.6f, headY + 0.8f, 0.55f);

        // Number on jersey
        canvas.FontColor = jerseyInk;
        float numberFontSize = Math.Min(12, Math.Max(8, 4 / _camera.Scale));
        float numberHeight = Math.Max(10, numberFontSize + 2);
        canvas.FontSize = numberFontSize;
        if (number == 0)
            DrawFittedText(canvas, L.Text("PositionGK"), new RectF(x - 9, y + 4 - numberHeight / 2, 18, numberHeight), numberFontSize);
        else
            canvas.DrawString(JerseyNumbers[number], x - 5, y + 4 - numberHeight / 2, 10, numberHeight,
                G.HorizontalAlignment.Center, G.VerticalAlignment.Center);

        // Position label below player
        if (isActive || isDefender || isGoalkeeper)
        {
            string posLabel = GetPositionLabel(number, isGoalkeeper);
            canvas.FillColor = ArenaBackground.WithAlpha(0.72f);
            canvas.FillRoundedRectangle(x - 13, y + bodyH / 2 + 10, 26, 12, 3);
            canvas.FontColor = CourtWhite;
            DrawFittedText(canvas, posLabel, new RectF(x - 13, y + bodyH / 2 + 10, 26, 12), 8);
        }

        // Selection ring — pulsing for active player
        float ringR = bodyW / 2 + 5;
        if (isActive)
        {
            float pulse = (float)(0.7 + 0.3 * Math.Sin(Environment.TickCount / 150.0));
            canvas.StrokeColor = Colors.White.WithAlpha(pulse);
            canvas.StrokeSize = 2.5f;
            canvas.DrawEllipse(x - ringR, y + bodyH / 2 + 3, ringR * 2, 9);
            canvas.StrokeColor = CourtWhite;
            canvas.StrokeSize = 2.5f;
            canvas.DrawLine(x - 4, headY - 12, x, headY - 8);
            canvas.DrawLine(x + 4, headY - 12, x, headY - 8);

            // Direction arrow showing movement input (use away input for away players)
            var moveInput = isAwayPlayer ? _state.AwayActiveMoveInput : _state.ActiveMoveInput;
            if (Math.Abs(moveInput.X) > 5 || Math.Abs(moveInput.Y) > 5)
            {
                double len = Math.Sqrt(moveInput.X * moveInput.X + moveInput.Y * moveInput.Y);
                if (len > 0)
                {
                    float arrowLen = 18f;
                    float ax = x + (float)(moveInput.X / len) * arrowLen;
                    float ay = y + 2 + (float)(moveInput.Y / len) * arrowLen;
                    canvas.StrokeColor = Colors.Yellow.WithAlpha(0.8f);
                    canvas.StrokeSize = 2.5f;
                    canvas.DrawLine(x, y + 2, ax, ay);
                    // Arrowhead drawn with lines (avoids per-frame PathF allocation)
                    float aheadLen = 5f;
                    float perpX = -(float)(moveInput.Y / len) * aheadLen;
                    float perpY = (float)(moveInput.X / len) * aheadLen;
                    float backX = ax - (float)(moveInput.X / len) * aheadLen;
                    float backY = ay - (float)(moveInput.Y / len) * aheadLen;
                    canvas.FillColor = Colors.Yellow.WithAlpha(0.8f);
                    canvas.StrokeColor = Colors.Yellow.WithAlpha(0.8f);
                    canvas.StrokeSize = 2;
                    canvas.DrawLine(ax, ay, backX + perpX, backY + perpY);
                    canvas.DrawLine(ax, ay, backX - perpX, backY - perpY);
                    canvas.DrawLine(backX + perpX, backY + perpY, backX - perpX, backY - perpY);
                }
            }
        }
        else if (isDefender)
        {
            float pulse = (float)(0.7 + 0.3 * Math.Sin(Environment.TickCount / 200.0));
            canvas.StrokeColor = Colors.Gold.WithAlpha(pulse);
            canvas.StrokeSize = 3;
            canvas.DrawEllipse(x - ringR, y + bodyH / 2 + 3, ringR * 2, 9);
            canvas.DrawLine(x - 4, headY - 12, x, headY - 8);
            canvas.DrawLine(x + 4, headY - 12, x, headY - 8);
        }
    }

    static string GetPositionLabel(int number, bool isGoalkeeper)
    {
        if (isGoalkeeper) return L.Text("PositionGK");
        return number is >= 1 and <= 6 ? L.Text(number switch
        {
            1 => "PositionLW",
            2 => "PositionLB",
            3 => "PositionCB",
            4 => "PositionRB",
            5 => "PositionRW",
            _ => "PositionPivot"
        }) : "";
    }

    void DrawBall(ICanvas canvas)
    {
        var screen = _camera.Project(_state.BallPos);
        canvas.SaveState();
        canvas.Translate((float)screen.X, (float)screen.Y);
        float ballScale = _camera.Scale;
        canvas.Scale(ballScale, ballScale);
        float bx = 0;
        float by = 0;
        float height = (float)_state.BallHeight;

        // Ball shadow on ground (offset increases with height)
        float shadowOffset = height * 12;
        float shadowScale = 1f + height * 0.3f;
        canvas.FillColor = ShadowColor;
        canvas.FillEllipse(bx - 5 * shadowScale + 1, by + 2 + shadowOffset, 10 * shadowScale, 6 * shadowScale);

        // Lift ball visually based on height
        bool held = !_state.IsDribbleActive
            && _state.BallOwnerType is BallOwnershipType.Player or BallOwnershipType.Opponent;
        float visualBy = by - (held ? 22 : height * 20);
        float ballRadius = 5.5f + height;

        // Ball body
        canvas.FillColor = BallColor;
        canvas.FillCircle(bx, visualBy, ballRadius);
        canvas.StrokeColor = Color.FromArgb("#7B4B22");
        canvas.StrokeSize = 1;
        canvas.DrawCircle(bx, visualBy, ballRadius);
        canvas.FillColor = Colors.Black.WithAlpha(0.12f);
        canvas.FillEllipse(bx - ballRadius * 0.5f, visualBy + ballRadius * 0.25f,
            ballRadius * 1.25f, ballRadius * 0.5f);

        // Ball panel pattern (spinning seam lines for realism)
        float spinAngle = _state.IsDribbleActive || _state.BallOwnerType == BallOwnershipType.Loose
            ? (float)(_state.SimulationSeconds * 12.5) : 0.6f;
        canvas.StrokeColor = Color.FromArgb("#44000000");
        canvas.StrokeSize = 0.8f;
        // Horizontal seam
        float seamLen = ballRadius * 0.6f;
        float seamCos = (float)Math.Cos(spinAngle) * seamLen;
        float seamSin = (float)Math.Sin(spinAngle) * seamLen * 0.4f;
        canvas.DrawLine(bx - seamCos, visualBy - seamSin, bx + seamCos, visualBy + seamSin);
        // Perpendicular seam
        float crossCos = (float)Math.Cos(spinAngle + Math.PI / 2) * seamLen * 0.7f;
        float crossSin = (float)Math.Sin(spinAngle + Math.PI / 2) * seamLen * 0.3f;
        canvas.DrawLine(bx - crossCos, visualBy - crossSin, bx + crossCos, visualBy + crossSin);

        // Highlight (specular)
        canvas.FillColor = Colors.White.WithAlpha(0.45f);
        canvas.FillCircle(bx - 2, visualBy - 2, 2.5f);
        // Secondary highlight
        canvas.FillColor = Colors.White.WithAlpha(0.15f);
        canvas.FillCircle(bx + 1, visualBy + 1, 1.5f);
        canvas.RestoreState();
    }

    void DrawPassIndicator(ICanvas canvas)
    {
        if (!_state.IsPassActive || _state.PassTargetTeammateIndex < 0) return;

        var target = _state.HomePlayers[_state.PassTargetTeammateIndex].Position;
        float bx = (float)_state.BallPos.X;
        float by = (float)_state.BallPos.Y;
        float tx = (float)target.X;
        float ty = (float)target.Y;

        // Dashed line from ball to target
        canvas.StrokeColor = Color.FromArgb("#AAFFFFFF");
        canvas.StrokeSize = 2;
        canvas.StrokeDashPattern = [4, 4];
        canvas.DrawLine(bx, by, tx, ty);
        canvas.StrokeDashPattern = null;

        // Target indicator ring on receiving player
        float pulse = (float)(0.5 + 0.5 * Math.Sin(Environment.TickCount / 120.0));
        canvas.StrokeColor = Colors.LimeGreen.WithAlpha(pulse);
        canvas.StrokeSize = 2;
        canvas.DrawCircle(tx, ty + 2, 16);
    }

    const float ScoreboardTop = 6;
    const float ScoreboardHeight = 56;

    void DrawScore(ICanvas canvas, RectF dirtyRect)
    {
        float pillW = Math.Min(292, dirtyRect.Width - 24), pillH = ScoreboardHeight;
        float pillX = dirtyRect.Center.X - pillW / 2;
        float pillY = ScoreboardTop;

        // Soft drop shadow so the pill lifts off the busy court background
        canvas.FillColor = Color.FromArgb("#33000000");
        canvas.FillRoundedRectangle(pillX, pillY + 3, pillW, pillH, 20);

        // Background with gradient-like effect
        canvas.FillColor = ScoreboardBg;
        canvas.FillRoundedRectangle(pillX, pillY, pillW, pillH, 20);

        // Subtle inner highlight
        canvas.FillColor = Color.FromArgb("#08FFFFFF");
        canvas.FillRoundedRectangle(pillX + 1, pillY + 1, pillW - 2, pillH * 0.5f, 20);

        // Subtle border
        canvas.StrokeColor = Color.FromArgb("#33FFFFFF");
        canvas.StrokeSize = 1;
        canvas.DrawRoundedRectangle(pillX, pillY, pillW, pillH, 20);

        // Team colour tabs on each end so the sides read at a glance, even for dark kits
        float tabY = pillY + 9, tabH = pillH - 18;
        canvas.FillColor = HomeColor;
        canvas.FillRoundedRectangle(pillX + 9, tabY, 5, tabH, 2.5f);
        canvas.StrokeColor = Colors.White.WithAlpha(0.55f);
        canvas.StrokeSize = 1;
        canvas.DrawRoundedRectangle(pillX + 9, tabY, 5, tabH, 2.5f);

        canvas.FillColor = AwayColor;
        canvas.FillRoundedRectangle(pillX + pillW - 14, tabY, 5, tabH, 2.5f);
        canvas.StrokeColor = Colors.White.WithAlpha(0.55f);
        canvas.DrawRoundedRectangle(pillX + pillW - 14, tabY, 5, tabH, 2.5f);

        // Team names
        canvas.FontColor = CourtWhite;
        float teamW = Math.Max(0, (pillW - 84) / 2 - 24);
        DrawFittedText(canvas, L.Text("Home"), new RectF(pillX + 18, pillY + 6, teamW, 20), 11);
        DrawFittedText(canvas, L.Text("Away"), new RectF(pillX + pillW - teamW - 18, pillY + 6, teamW, 20), 11);

        // Score in its own recessed plate so it is the first thing the eye lands on
        float plateW = 84, plateH = 28;
        float plateX = pillX + (pillW - plateW) / 2;
        canvas.FillColor = Color.FromArgb("#55000000");
        canvas.FillRoundedRectangle(plateX, pillY + 4, plateW, plateH, 10);
        canvas.FontColor = AranasWhite;
        DrawFittedText(canvas, L.Format("Score", _state.ScoreHome, _state.ScoreAway),
            new RectF(plateX, pillY + 4, plateW, plateH), 24, fixedDirection: true);

        string clockText = L.Format("ScoreboardDetails", ClockText(), HalfText(), L.DifficultyName(_state.Difficulty));
        float clockChipW = pillW - 78;
        float clockChipX = pillX + (pillW - clockChipW) / 2;
        float clockChipY = pillY + 34;
        canvas.FillColor = Color.FromArgb("#42000000");
        canvas.FillRoundedRectangle(clockChipX, clockChipY, clockChipW, 18, 9);
        canvas.StrokeColor = Color.FromArgb("#22FFFFFF");
        canvas.StrokeSize = 1;
        canvas.DrawRoundedRectangle(clockChipX, clockChipY, clockChipW, 18, 9);

        // Match clock and difficulty below score
        canvas.FontColor = Color.FromArgb("#E6FFFFFF");
        DrawFittedText(canvas, clockText, new RectF(clockChipX, clockChipY, clockChipW, 18), 11);

        // Fast break lightning bolt indicator
        if (_state.IsHomeFastBreak)
        {
            canvas.FontColor = Colors.Cyan;
            canvas.FontSize = 12;
            canvas.DrawString("⚡",
                new RectF(pillX + 20, pillY + 26, 16, 14),
                G.HorizontalAlignment.Left, G.VerticalAlignment.Center);
        }
        if (_state.IsAwayFastBreak)
        {
            canvas.FontColor = Colors.Cyan;
            canvas.FontSize = 12;
            canvas.DrawString("⚡",
                new RectF(pillX + pillW - 36, pillY + 26, 16, 14),
                G.HorizontalAlignment.Right, G.VerticalAlignment.Center);
        }
    }

    void DrawPassivePlayIndicator(ICanvas canvas, RectF dirtyRect)
    {
        if (!_state.PassivePlayWarningActive) return;

        // Flashing warning border
        float alpha = (float)(0.3 + 0.3 * Math.Sin(Environment.TickCount / 200.0));
        canvas.StrokeColor = Colors.Orange.WithAlpha(alpha);
        canvas.StrokeSize = 4;
        canvas.DrawRoundedRectangle(16, 16, dirtyRect.Width - 32, dirtyRect.Height - 32, 4);
    }

    void DrawGoalCelebration(ICanvas canvas, RectF dirtyRect)
    {
        if (!_state.IsGoalCelebration) return;

        // Screen shake effect via subtle offset
        float shakeX = (float)(Math.Sin(Environment.TickCount / 30.0) * 2);
        float shakeY = (float)(Math.Cos(Environment.TickCount / 25.0) * 1.5);
        canvas.SaveState();
        canvas.Translate(shakeX, shakeY);

        // Semi-transparent overlay flash — pulsing gold
        float flashAlpha = (float)(0.08 + 0.06 * Math.Sin(Environment.TickCount / 80.0));
        canvas.FillColor = Colors.Gold.WithAlpha(flashAlpha);
        canvas.FillRectangle(dirtyRect);

        // Radial light burst from center
        float burstAlpha = (float)(0.05 + 0.04 * Math.Sin(Environment.TickCount / 60.0));
        canvas.FillColor = Colors.White.WithAlpha(burstAlpha);
        canvas.FillCircle(dirtyRect.Center.X, dirtyRect.Center.Y, dirtyRect.Width * 0.3f);

        // Large celebration text with shadow and glow
        float textY = dirtyRect.Height * 0.35f;
        string celebration = L.Text(_state.GoalCelebrationText == "MÅL! 🎉" ? "CelebrateHomeGoal" : "CelebrateAwayGoal");
        // Glow behind text
        canvas.FontColor = Colors.Gold.WithAlpha(0.3f);
        DrawFittedText(canvas, celebration, new RectF(8, textY - 1, dirtyRect.Width - 16, 54), 42);

        // Shadow
        canvas.FontColor = Color.FromArgb("#88000000");
        DrawFittedText(canvas, celebration, new RectF(10, textY + 2, dirtyRect.Width - 16, 50), 38);

        // Main text
        canvas.FontColor = Colors.Gold;
        DrawFittedText(canvas, celebration, new RectF(8, textY, dirtyRect.Width - 16, 50), 38);

        // Restore canvas state (undo translation)
        canvas.RestoreState();
    }

    void DrawConfetti(ICanvas canvas)
    {
        if (_state.ConfettiCount == 0) return;
        for (int i = 0; i < _state.ConfettiCount; i++)
        {
            ref readonly var p = ref _state.Confetti[i];
            if (p.LifeTicks <= 0) continue;

            float alpha = Math.Clamp(p.LifeTicks / 40f, 0f, 1f);
            var color = _confettiColors[p.ColorIndex % _confettiColors.Length].WithAlpha(alpha);
            canvas.FillColor = color;

            // Rotate confetti pieces slightly based on position
            float w = 4f + (p.ColorIndex % 3) * 2f;
            float h = 3f + (p.ColorIndex % 2) * 2f;
            canvas.FillRoundedRectangle(p.X - w / 2, p.Y - h / 2, w, h, 1);
        }
    }

    void DrawIntroEffects(ICanvas canvas, RectF dirtyRect)
    {
        if (!_state.IsMatchIntro) return;

        int ticksRemaining = _state.IntroParticleCount > 0 ?
            _state.IntroParticles[0].LifeTicks : 0;
        if (ticksRemaining > 60)
        {
            float alpha = Math.Clamp(Math.Min((180 - ticksRemaining) / 30f,
                (ticksRemaining - 60) / 30f), 0, 1);
            float w = Math.Min(220, dirtyRect.Width - 32);
            float x = dirtyRect.Center.X - w / 2;
            canvas.FillColor = ArenaBackground.WithAlpha(alpha * 0.9f);
            canvas.FillRoundedRectangle(x, 106, w, 36, 12);
            canvas.FontColor = CourtWhite.WithAlpha(alpha);
            DrawFittedText(canvas, L.Text("ReadyForThrowOff"), new RectF(x + 6, 106, w - 12, 36), 16);
        }
    }

    void DrawMotionTrails(ICanvas canvas)
    {
        if (_state.MotionTrailCount == 0) return;

        for (int i = 0; i < _state.MotionTrailCount; i++)
        {
            ref readonly var trail = ref _state.MotionTrails[i];
            if (trail.LifeTicks <= 0) continue;

            float alpha = Math.Clamp(trail.LifeTicks / 12f, 0f, 1f);
            float size = 6f + (1f - alpha) * 4f; // trails expand as they fade

            canvas.FillColor = trail.TrailColor.WithAlpha(alpha * 0.4f);
            canvas.FillCircle(trail.X, trail.Y, size);
        }
    }

    RectF DrawOverlayCard(ICanvas canvas, RectF dirtyRect, bool hasActions, float preferredHeight, Color accent)
    {
        float cardW = Math.Min(dirtyRect.Width - 24, 560);
        float cardX = dirtyRect.Center.X - cardW / 2;
        float availableHeight = Math.Max(1, dirtyRect.Height - (hasActions ? 96 : 32));
        float cardH = Math.Min(preferredHeight, availableHeight);
        float cardY = 16 + (availableHeight - cardH) / 2;

        canvas.FillColor = Color.FromArgb("#55000000");
        canvas.FillRoundedRectangle(cardX, cardY + 6, cardW, cardH, 24);
        canvas.FillColor = Color.FromArgb("#F2142338");
        canvas.FillRoundedRectangle(cardX, cardY, cardW, cardH, 24);
        canvas.StrokeColor = Color.FromArgb("#4B6682");
        canvas.StrokeSize = 1.5f;
        canvas.DrawRoundedRectangle(cardX, cardY, cardW, cardH, 24);

        canvas.FillColor = accent;
        canvas.FillRoundedRectangle(cardX + cardW / 2 - 36, cardY + 8, 72, 4, 2);
        return new RectF(cardX, cardY, cardW, cardH);
    }

    void DrawOverlayScore(ICanvas canvas, RectF card, float top, float fontSize)
    {
        canvas.FontColor = CourtWhite;
        float halfWidth = (card.Width - 32) / 2;
        DrawFittedText(canvas, L.Text("Home"), new RectF(card.X + 16, top, halfWidth, 18), 11);
        DrawFittedText(canvas, L.Text("Away"), new RectF(card.Center.X, top, halfWidth, 18), 11);
        canvas.FillColor = HomeColor;
        canvas.FillRoundedRectangle(card.Center.X - card.Width * 0.25f - 18, top + 20, 36, 3, 1.5f);
        canvas.FillColor = AwayColor;
        canvas.FillRoundedRectangle(card.Center.X + card.Width * 0.25f - 18, top + 20, 36, 3, 1.5f);
        canvas.FontColor = AranasWhite;
        DrawFittedText(canvas, L.Format("Score", _state.ScoreHome, _state.ScoreAway),
            new RectF(card.X + 12, top + 26, card.Width - 24, fontSize + 10), fontSize, fixedDirection: true);

        // Handball results are conventionally written with the half-time score in parentheses.
        if (_state.CurrentHalf == 2)
        {
            canvas.FontColor = Color.FromArgb("#C5D6E8");
            DrawFittedText(canvas,
                $"({L.Format("Score", _state.HalfTimeScoreHome, _state.HalfTimeScoreAway)})",
                new RectF(card.X + 12, top + 36 + fontSize, card.Width - 24, 16), 13, fixedDirection: true);
        }
    }

    void DrawMatchOverlay(ICanvas canvas, RectF dirtyRect)
    {
        if (_state.IsPaused || (!_state.IsHalfTime && !_state.IsMatchOver)) return;
        canvas.FillColor = OverlayBg;
        canvas.FillRectangle(dirtyRect);

        if (_state.IsHalfTime)
        {
            var card = DrawOverlayCard(canvas, dirtyRect, false, 280, Colors.Gold);
            canvas.FontColor = Colors.Gold;
            DrawFittedText(canvas, L.Text("HalfTime"), new RectF(card.X + 12, card.Y + 24, card.Width - 24, 36), 28);
            DrawOverlayScore(canvas, card, card.Y + 76, 40);
            canvas.FontColor = Color.FromArgb("#C5D6E8");
            DrawFittedText(canvas, L.Format("ShotsScore", _state.ShotsHome, _state.ShotsAway),
                new RectF(card.X + 12, card.Y + 166, card.Width - 24, 18), 12);
            DrawFittedText(canvas, L.Text("HalfTimeNext"),
                new RectF(card.X + 12, card.Y + 204, card.Width - 24, 24), 14);
            return;
        }

        var resultCard = DrawOverlayCard(canvas, dirtyRect, true, 320, Color.FromArgb("#E9C46A"));
        bool compact = resultCard.Height < 270;
        float top = resultCard.Y + (compact ? 14 : 22);
        canvas.FontColor = Color.FromArgb("#E9C46A");
        DrawFittedText(canvas, L.Text("FullTime"), new RectF(resultCard.X + 12, top, resultCard.Width - 24, 16), 11);
        string result = _state.ScoreHome == _state.ScoreAway ? "Draw"
            : _state.Mode == GameMode.TwoPlayerLocal
                ? (_state.ScoreHome > _state.ScoreAway ? "HomeWins" : "AwayWins")
                : (_state.ScoreHome > _state.ScoreAway ? "Win" : "Loss");
        canvas.FontColor = AranasWhite;
        DrawFittedText(canvas, L.Text(result),
            new RectF(resultCard.X + 12, top + 22, resultCard.Width - 24, 34), compact ? 22 : 28);
        DrawOverlayScore(canvas, resultCard, top + 62, compact ? 36 : 44);

        float statsY = top + (compact ? 150 : 174);
        float columnWidth = resultCard.Width * 0.22f;
        float labelWidth = resultCard.Width * 0.44f;
        float leftX = resultCard.X + resultCard.Width * 0.06f;
        float centerX = resultCard.X + resultCard.Width * 0.28f;
        float rightX = resultCard.X + resultCard.Width * 0.72f;
        float rowHeight = compact ? 18 : 22;
        DrawStatRow(canvas, leftX, centerX, rightX, columnWidth, labelWidth, ref statsY, rowHeight,
            L.Text("Shots"), _state.ShotsHome, _state.ShotsAway, HomeColor, AwayColor);
        DrawStatRow(canvas, leftX, centerX, rightX, columnWidth, labelWidth, ref statsY, rowHeight,
            L.Text("Saves"), _state.SavesHome, _state.SavesAway, HomeColor, AwayColor);
        DrawStatRow(canvas, leftX, centerX, rightX, columnWidth, labelWidth, ref statsY, rowHeight,
            L.Text("Passes"), _state.PassesHome, _state.PassesAway, HomeColor, AwayColor);
    }

    void DrawPauseOverlay(ICanvas canvas, RectF dirtyRect)
    {
        if (!_state.IsPaused) return;

        canvas.FillColor = OverlayBg;
        canvas.FillRectangle(dirtyRect);
        var card = DrawOverlayCard(canvas, dirtyRect, true, 292, Color.FromArgb("#83C5FF"));
        bool compact = card.Height < 250;
        float titleTop = card.Y + (compact ? 20 : 62);
        if (!compact)
        {
            canvas.FillColor = Color.FromArgb("#83C5FF");
            canvas.FillRoundedRectangle(card.Center.X - 12, card.Y + 26, 8, 24, 3);
            canvas.FillRoundedRectangle(card.Center.X + 4, card.Y + 26, 8, 24, 3);
        }
        canvas.FontColor = AranasWhite;
        DrawFittedText(canvas, L.Text("Pause"), new RectF(card.X + 12, titleTop, card.Width - 24, 36), 28);
        DrawOverlayScore(canvas, card, titleTop + 50, 36);
        canvas.FontColor = Color.FromArgb("#C5D6E8");
        DrawFittedText(canvas, L.Format("PauseDetails", ClockText(), HalfText()),
            new RectF(card.X + 12, titleTop + 136, card.Width - 24, 18), 12);
    }

    void DrawStatRow(ICanvas canvas, float leftX, float centerX, float rightX, float colW, float labelW,
        ref float y, float h, string label, int homeVal, int awayVal, Color homeColor, Color awayColor)
    {
        canvas.FontSize = 12;

        // Home value
        canvas.FontColor = Color.FromArgb("#DDFFFFFF");
        canvas.DrawString(homeVal.ToString(),
            new RectF(leftX, y, colW, h),
            G.HorizontalAlignment.Center, G.VerticalAlignment.Center);

        // Label
        canvas.FontColor = Color.FromArgb("#AAFFFFFF");
        DrawFittedText(canvas, label, new RectF(centerX, y, labelW, h), 12);

        // Away value
        canvas.FontSize = 12;
        canvas.FontColor = Color.FromArgb("#DDFFFFFF");
        canvas.DrawString(awayVal.ToString(),
            new RectF(rightX, y, colW, h),
            G.HorizontalAlignment.Center, G.VerticalAlignment.Center);

        // Stat comparison bar
        float barY = y + h - 4;
        float barMaxW = colW * 0.9f;
        int total = homeVal + awayVal;
        if (total > 0)
        {
            float homePct = (float)homeVal / total;
            float awayPct = (float)awayVal / total;
            canvas.FillColor = homeColor.WithAlpha(0.5f);
            canvas.FillRoundedRectangle(leftX + (colW - barMaxW) / 2, barY, barMaxW * homePct, 3, 1.5f);
            canvas.FillColor = awayColor.WithAlpha(0.5f);
            canvas.FillRoundedRectangle(rightX + (colW - barMaxW) / 2, barY, barMaxW * awayPct, 3, 1.5f);
        }

        y += h + 2;
    }

    void DrawGoal(ICanvas canvas, RectF rect, Color color)
    {
        if (CameraMode != CourtCameraMode.Tactical)
        {
            DrawBroadcastGoal(canvas, rect);
            return;
        }
        // Goal depth/net background — deeper shadow for 3D effect
        canvas.FillColor = Color.FromArgb("#66000000");
        canvas.FillRoundedRectangle(rect.X - 3, rect.Y + 3, rect.Width + 6, rect.Height - 6, 3);

        canvas.FillColor = Color.FromArgb("#44000000");
        canvas.FillRoundedRectangle(rect, 2);

        // Net pattern (horizontal + vertical lines for mesh effect) — finer mesh
        canvas.StrokeColor = Colors.White.WithAlpha(0.2f);
        canvas.StrokeSize = 0.8f;
        for (float ny = rect.Top + 8; ny < rect.Bottom; ny += 8)
        {
            canvas.DrawLine(rect.Left + 1, ny, rect.Right - 1, ny);
        }
        for (float nx = rect.Left + 4; nx < rect.Right; nx += 5)
        {
            canvas.DrawLine(nx, rect.Top + 1, nx, rect.Bottom - 1);
        }

        // Diagonal net lines for more realistic mesh
        canvas.StrokeColor = Colors.White.WithAlpha(0.08f);
        canvas.StrokeSize = 0.5f;
        for (float nd = rect.Top - rect.Width; nd < rect.Bottom; nd += 12)
        {
            canvas.DrawLine(rect.Left + 1, nd, rect.Right - 1, nd + rect.Width);
        }

        // Goal celebration flash (net shakes on goal)
        if (_state.IsGoalCelebration)
        {
            float flash = (float)(0.3 + 0.3 * Math.Sin(Environment.TickCount / 60.0));
            canvas.FillColor = Colors.Gold.WithAlpha(flash);
            canvas.FillRoundedRectangle(rect, 2);
        }

        // Goal frame (posts + crossbar) — thicker with shadow
        canvas.StrokeColor = Color.FromArgb("#44000000");
        canvas.StrokeSize = 6;
        canvas.DrawRoundedRectangle(rect.X + 1, rect.Y + 1, rect.Width, rect.Height, 2);

        canvas.StrokeColor = CourtWhite;
        canvas.StrokeSize = 4;
        canvas.DrawRoundedRectangle(rect, 2);
        canvas.StrokeColor = Color.FromArgb("#A52B3A");
        for (float y = rect.Top + 10; y < rect.Bottom - 4; y += 20)
        {
            canvas.DrawLine(rect.Left, y, rect.Left, Math.Min(y + 10, rect.Bottom));
            canvas.DrawLine(rect.Right, y, rect.Right, Math.Min(y + 10, rect.Bottom));
        }

        // Inner frame highlight (sheen)
        canvas.StrokeColor = Colors.White.WithAlpha(0.2f);
        canvas.StrokeSize = 1;
        canvas.DrawRoundedRectangle(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height - 4, 1);
    }

    void DrawBroadcastGoal(ICanvas canvas, RectF rect)
    {
        bool leftGoal = rect.Center.X < GameState.CourtWidth / 2;
        float frontX = leftGoal ? rect.Right : rect.Left;
        float backX = leftGoal ? rect.Left : rect.Right;
        var frontA = _camera.Project(new Point(frontX, rect.Top));
        var frontB = _camera.Project(new Point(frontX, rect.Bottom));
        var backA = _camera.Project(new Point(backX, rect.Top));
        var backB = _camera.Project(new Point(backX, rect.Bottom));
        float scale = _camera.Scale;
        float height = scale * 48;
        canvas.SaveState();
        System.Numerics.Matrix3x2.Invert(_camera.Transform, out var inverse);
        ConcatenateCourtTransform(canvas, inverse);

        _goalRoof.SetPoint(0, (float)frontA.X, (float)frontA.Y - height);
        _goalRoof.SetPoint(1, (float)frontB.X, (float)frontB.Y - height);
        _goalRoof.SetPoint(2, (float)backB.X, (float)backB.Y - height);
        _goalRoof.SetPoint(3, (float)backA.X, (float)backA.Y - height);
        canvas.FillColor = CourtWhite.WithAlpha(0.10f);
        canvas.FillPath(_goalRoof);

        canvas.StrokeColor = CourtWhite.WithAlpha(0.32f);
        canvas.StrokeSize = 0.8f * scale;
        for (int i = 0; i <= 12; i++)
        {
            float t = i / 12f;
            float fx = (float)(frontA.X + (frontB.X - frontA.X) * t);
            float fy = (float)(frontA.Y + (frontB.Y - frontA.Y) * t);
            float bx = (float)(backA.X + (backB.X - backA.X) * t);
            float by = (float)(backA.Y + (backB.Y - backA.Y) * t);
            canvas.DrawLine(fx, fy - height, bx, by - height);
            canvas.DrawLine(bx, by - height, bx, by);
        }
        for (int i = 0; i <= 5; i++)
        {
            float lift = height * i / 5;
            canvas.DrawLine((float)backA.X, (float)backA.Y - lift,
                (float)backB.X, (float)backB.Y - lift);
        }

        canvas.StrokeColor = CourtWhite;
        canvas.StrokeSize = 3 * scale;
        canvas.DrawLine((float)frontA.X, (float)frontA.Y, (float)frontA.X, (float)frontA.Y - height);
        canvas.DrawLine((float)frontB.X, (float)frontB.Y, (float)frontB.X, (float)frontB.Y - height);
        canvas.DrawLine((float)frontA.X, (float)frontA.Y - height, (float)frontB.X, (float)frontB.Y - height);
        canvas.StrokeColor = Color.FromArgb("#A52B3A");
        for (float lift = 4 * scale; lift < height; lift += 12 * scale)
        {
            float end = Math.Min(height, lift + 6 * scale);
            canvas.DrawLine((float)frontA.X, (float)frontA.Y - lift, (float)frontA.X, (float)frontA.Y - end);
            canvas.DrawLine((float)frontB.X, (float)frontB.Y - lift, (float)frontB.X, (float)frontB.Y - end);
        }
        canvas.RestoreState();
    }

    void DrawShotTrail(ICanvas canvas)
    {
        // Draw trail behind ball during shots
        if (!_state.IsShootActive && !_state.IsAwayShootActive && !_state.IsPenaltyActive) return;

        Point end;
        if (_state.IsShootActive)
        {
            end = _state.ShootEnd;
        }
        else if (_state.IsAwayShootActive)
        {
            end = _state.AwayShootEnd;
        }
        else return;

        // Trailing dots behind ball
        float bx = (float)_state.BallPos.X;
        float by = (float)_state.BallPos.Y;
        float ex = (float)end.X;
        float ey = (float)end.Y;

        // Direction from ball to target
        float dx = ex - bx;
        float dy = ey - by;
        float dist = (float)Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1) return;

        // Motion blur line
        canvas.StrokeColor = BallColor.WithAlpha(0.15f);
        canvas.StrokeSize = 8;
        float blurLen = Math.Min(40, dist * 0.5f);
        canvas.DrawLine(bx, by, bx - (dx / dist) * blurLen, by - (dy / dist) * blurLen);

        // Draw 6 trailing dots behind the ball with decreasing size
        for (int t = 1; t <= 6; t++)
        {
            float trailX = bx - (dx / dist) * t * 6;
            float trailY = by - (dy / dist) * t * 6;
            float alpha = 0.4f - t * 0.06f;
            float radius = 5f - t * 0.7f;
            if (alpha <= 0 || radius <= 0) break;
            canvas.FillColor = BallColor.WithAlpha(alpha);
            canvas.FillCircle(trailX, trailY, radius);
        }
    }

    void DrawSuspensionIndicator(ICanvas canvas, RectF dirtyRect)
    {
        int homeSus = _state.HomeSuspensionCount;
        int awaySus = _state.AwaySuspensionCount;
        if (homeSus == 0 && awaySus == 0) return;

        float indicatorY = ScoreboardTop + ScoreboardHeight + 4;
        float pillW = Math.Min(248, dirtyRect.Width - 24), pillH = 18;
        if (pillW <= 24) return;
        float pillX = dirtyRect.Center.X - pillW / 2;

        float halfW = (pillW - 8) / 2;
        if (homeSus > 0)
            DrawSuspensionPill(canvas, new RectF(pillX, indicatorY, halfW, pillH), HomeColor,
                $"{L.Format("HomeSuspensions", homeSus)} · {CountdownText(_state.HomeNextReturnSeconds)}");
        if (awaySus > 0)
            DrawSuspensionPill(canvas, new RectF(pillX + halfW + 8, indicatorY, halfW, pillH), AwayColor,
                $"{L.Format("AwaySuspensions", awaySus)} · {CountdownText(_state.AwayNextReturnSeconds)}");
    }

    // Rounded up so the countdown never shows 0:00 while a player is still off court.
    static string CountdownText(double matchSeconds)
    {
        int seconds = (int)Math.Ceiling(matchSeconds);
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    void DrawSuspensionPill(ICanvas canvas, RectF bounds, Color teamColor, string text)
    {
        canvas.FillColor = ScoreboardBg;
        canvas.FillRoundedRectangle(bounds, 8);
        canvas.FillColor = teamColor;
        canvas.FillRoundedRectangle(bounds.X + 6, bounds.Y + 4, 4, bounds.Height - 8, 2);
        canvas.StrokeColor = Colors.White.WithAlpha(0.55f);
        canvas.StrokeSize = 1;
        canvas.DrawRoundedRectangle(bounds.X + 6, bounds.Y + 4, 4, bounds.Height - 8, 2);
        canvas.FontColor = CourtWhite;
        DrawFittedText(canvas, text, new RectF(bounds.X + 12, bounds.Y, bounds.Width - 16, bounds.Height), 11);
    }

    void DrawPenaltySpotIndicator(ICanvas canvas, RectF dirtyRect)
    {
        if (!_state.IsPenaltyActive) return;

        float centerY = dirtyRect.Center.Y;

        // Animate the penalty spot with a pulsing ring
        float pulse = (float)(8 + 4 * Math.Sin(Environment.TickCount / 150.0));
        float spotX;
        if (_state.PenaltyIsHome)
        {
            // Right penalty spot
            float rightGoalCenterX = dirtyRect.Width - (float)GameState.GoalCenterInset;
            spotX = rightGoalCenterX - (float)GameState.GoalAreaRadius - 48;
        }
        else
        {
            // Left penalty spot
            float leftGoalCenterX = (float)GameState.GoalCenterInset;
            spotX = leftGoalCenterX + (float)GameState.GoalAreaRadius + 48;
        }

        canvas.StrokeColor = Colors.Yellow.WithAlpha(0.6f);
        canvas.StrokeSize = 2;
        canvas.DrawCircle(spotX, centerY, pulse);

        canvas.FillColor = Colors.Yellow.WithAlpha(0.3f);
        canvas.FillCircle(spotX, centerY, 6);
    }

    void DrawKeyboardHelp(ICanvas canvas, RectF dirtyRect)
    {
#if WINDOWS
        if (!_state.ShowKeyboardHelp) return;

        // Semi-transparent backdrop
        canvas.FillColor = Color.FromArgb("#CC1A1A2E");
        canvas.FillRectangle(dirtyRect);

        float panelW = Math.Min(410, dirtyRect.Width - 20);
        float panelH = Math.Min(340, dirtyRect.Height - 12);
        if (panelW < 64 || panelH < 80) return;
        float px = dirtyRect.Center.X - panelW / 2;
        float py = dirtyRect.Center.Y - panelH / 2;

        // Panel background
        canvas.FillColor = Color.FromArgb("#EE1E1E3A");
        canvas.FillRoundedRectangle(px, py, panelW, panelH, 16);

        // Panel border
        canvas.StrokeColor = Colors.Gold.WithAlpha(0.6f);
        canvas.StrokeSize = 2;
        canvas.DrawRoundedRectangle(px, py, panelW, panelH, 16);

        // Title
        canvas.FontColor = Colors.Gold;
        DrawFittedText(canvas, L.Text("Keyboard"), new RectF(px + 12, py + 10, panelW - 24, 28), 20);

        float lineY = py + 48;
        float lineH = Math.Min(22, (panelH - 100) / 11);
        if (lineH <= 0) return;
        float keyW = panelW * 0.26f;
        float descW = panelW - keyW - 46;
        float keyX = L.IsRightToLeft ? px + panelW - keyW - 18 : px + 18;
        float descX = L.IsRightToLeft ? px + 18 : px + 28 + keyW;
        var align = L.IsRightToLeft ? G.HorizontalAlignment.Right : G.HorizontalAlignment.Left;

        // Section: Alla lägen
        canvas.FontColor = Colors.CornflowerBlue;
        DrawFittedText(canvas, L.Text("HelpAllModes"), new RectF(px + 18, lineY, panelW - 36, lineH), 12, align);
        lineY += lineH + 2;

        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, L.LeftToRightRun("W A S D"), L.Text("HelpMove"));
        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, L.Text("KeyArrows"), L.Text("HelpMoveAlt"));
        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, L.Text("KeySpace"), L.Text("HelpAdvance"));
        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, "H", L.Text("HelpToggle"));

        lineY += 8;

        // Section: Anfall
        canvas.FontColor = Colors.LimeGreen;
        DrawFittedText(canvas, L.Text("HelpAttack"), new RectF(px + 18, lineY, panelW - 36, lineH), 12, align);
        lineY += lineH + 2;

        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, "Q", L.Text("PassUp"));
        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, "E", L.Text("PassDown"));
        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, "F", L.Text("HelpShoot"));

        lineY += 8;

        // Section: Försvar
        canvas.FontColor = Colors.Orange;
        DrawFittedText(canvas, L.Text("HelpDefense"), new RectF(px + 18, lineY, panelW - 36, lineH), 12, align);
        lineY += lineH + 2;

        DrawHelpLine(canvas, keyX, descX, ref lineY, lineH, keyW, descW, "R", L.Text("SwitchDefender"));

        // Footer
        canvas.FontColor = Color.FromArgb("#AAFFFFFF");
        DrawFittedText(canvas, L.Text("HelpClose"), new RectF(px + 12, py + panelH - 28, panelW - 24, 20), 11);
#endif
    }

    void DrawHelpLine(ICanvas canvas, float keyX, float descX, ref float y, float h, float keyW, float descW, string key, string desc)
    {
        // Key badge
        canvas.FillColor = Color.FromArgb("#44FFFFFF");
        canvas.FillRoundedRectangle(keyX, y + 2, keyW, Math.Max(0, h - 4), 6);

        canvas.FontColor = Colors.White;
        DrawFittedText(canvas, key, new RectF(keyX + 4, y, keyW - 8, h), 11);

        // Description
        canvas.FontColor = Color.FromArgb("#DDFFFFFF");
        DrawFittedText(canvas, desc, new RectF(descX, y, descW, h), 11,
            L.IsRightToLeft ? G.HorizontalAlignment.Right : G.HorizontalAlignment.Left);

        y += h;
    }

}
