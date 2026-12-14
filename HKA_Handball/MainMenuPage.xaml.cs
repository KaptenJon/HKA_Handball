using HKA_Handball.Services;
using L = HKA_Handball.Services.Localization;

namespace HKA_Handball;

public partial class MainMenuPage : ContentPage
{
    readonly SoundManager _soundManager;
    bool _initialized;
    bool _isNavigating; // guards against double-push when a start button is tapped rapidly
    bool _changingLanguage;
    bool? _sideDock;
    Difficulty _selectedDifficulty;

    // Available team color presets
    static readonly TeamColorOption[] ColorPresets =
    [
        new("Blå",    "#003DA5", "#2E7CF6"),
        new("Röd",    "#DC143C", "#FF5555"),
        new("Grön",   "#1B5E20", "#43A047"),
        new("Gul",    "#F9A825", "#FDD835"),
        new("Lila",   "#6A1B9A", "#AB47BC"),
        new("Orange", "#E65100", "#FF8C00"),
        new("Svart",  "#212121", "#616161"),
        new("Vit",    "#CFD8DC", "#FFFFFF"),
    ];

    int _selectedHomeColorIndex;
    int _selectedAwayColorIndex;

    public MainMenuPage(SoundManager soundManager) : this(soundManager, MatchSetupStore.Load(ColorPresets.Length))
    {
    }

    MainMenuPage(SoundManager soundManager, (Difficulty Difficulty, int HomeColor, int AwayColor) setup)
        : this(soundManager, setup.Difficulty, setup.HomeColor, setup.AwayColor)
    {
        soundManager.Enabled = MatchSetupStore.SoundEnabled;
        SoundSwitch.IsToggled = soundManager.Enabled;
    }

    MainMenuPage(SoundManager soundManager, Difficulty difficulty, int homeColor, int awayColor)
    {
        _soundManager = soundManager;
        _selectedDifficulty = difficulty;
        _selectedHomeColorIndex = homeColor;
        _selectedAwayColorIndex = awayColor;
        InitializeComponent();
        FlowDirection = L.TextDirection;

        VersionLabel.Text = L.Format("AboutFooter", AppInfo.Current.VersionString);
        LanguagePicker.Items.Add(L.Text("LanguageSystem"));
        foreach (var language in L.Languages)
            LanguagePicker.Items.Add(language.NativeName);
        LanguagePicker.SelectedIndex = 0;
        for (int i = 0; i < L.Languages.Count; i++)
            if (L.Languages[i].Code == L.OverrideCode) LanguagePicker.SelectedIndex = i + 1;
        LanguagePicker.SelectedIndexChanged += OnLanguageChanged;

        SoundSwitch.IsToggled = _soundManager.Enabled;
        SoundSwitch.Toggled += OnSoundToggled;
        Loaded += OnPageLoaded;
        UpdateDifficultyButtons();
        BuildColorSwatches();
        // Explicit width (never wider than the viewport) keeps the setup from clipping horizontally;
        // the left margin centres it when the scroll area is wider than the 560 DIP reading width.
        MenuScroll.SizeChanged += (_, _) =>
        {
            if (MenuScroll.Width <= 0) return;
            double width = Math.Min(560, MenuScroll.Width);
            MenuContent.WidthRequest = width;
            double inset = Math.Floor((MenuScroll.Width - width) / 2);
            MenuContent.Margin = L.IsRightToLeft ? new Thickness(0, 0, inset, 0) : new Thickness(inset, 0, 0, 0);
        };
        HomeColorStack.SizeChanged += (_, _) => ResizePalette(HomeColorStack);
        AwayColorStack.SizeChanged += (_, _) => ResizePalette(AwayColorStack);
    }

    void OnLanguageChanged(object? sender, EventArgs e)
    {
        int index = LanguagePicker.SelectedIndex;
        if (_isNavigating || _changingLanguage || index < 0 || Window is not { } window) return;
        string? code = index == 0 ? null : L.Languages[index - 1].Code;
        if (code == L.OverrideCode) return;

        _changingLanguage = true;
        // Let the native picker close before replacing its root; do not allow a match push meanwhile.
        Dispatcher.Dispatch(() =>
        {
            L.Select(code);
            window.Title = L.Text("AppTitle");
            window.Page = App.CreateNavigation(new MainMenuPage(_soundManager,
                _selectedDifficulty, _selectedHomeColorIndex, _selectedAwayColorIndex));
        });
    }

    static string ColorName(int index) => L.Text(index switch
    {
        0 => "ColorBlue", 1 => "ColorRed", 2 => "ColorGreen", 3 => "ColorYellow",
        4 => "ColorPurple", 5 => "ColorOrange", 6 => "ColorBlack", _ => "ColorWhite"
    });

    // Each palette is full card width: 8 swatches on one row when there is room (landscape),
    // otherwise wraps; every swatch keeps a >=44 DIP touch target.
    static void ResizePalette(Grid palette)
    {
        if (palette.Width <= 0) return;
        int columns = Math.Clamp((int)((palette.Width + 6) / 50), 1, ColorPresets.Length);
        if (columns > 4 && columns < ColorPresets.Length)
            columns = (int)Math.Ceiling(ColorPresets.Length / Math.Ceiling(ColorPresets.Length / (double)columns));
        if (palette.ColumnDefinitions.Count == columns) return;
        palette.ColumnDefinitions.Clear();
        palette.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++)
            palette.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        int rows = (int)Math.Ceiling(ColorPresets.Length / (double)columns);
        for (int i = 0; i < rows; i++)
            palette.RowDefinitions.Add(new RowDefinition(44));
        for (int i = 0; i < palette.Children.Count; i++)
        {
            palette.SetColumn(palette.Children[i], i % columns);
            palette.SetRow(palette.Children[i], i / columns);
        }
    }

    async void OnPageLoaded(object? sender, EventArgs e)
    {
        // Guard against multiple Loaded fires (hot reload, reattachment)
        if (_initialized)
            return;
        _initialized = true;
        Loaded -= OnPageLoaded;

        // Preload sounds while a short entrance plays. No infinite motion: a looping bounce is
        // distracting and keeps Android's UI Automator from ever reaching an idle hierarchy.
        await Task.WhenAll(_soundManager.PreloadAsync(), AnimateEntranceAsync());
    }

    async Task AnimateEntranceAsync()
    {
        BallFrame.Opacity = 0;
        BallFrame.Scale = 0.6;
        await Task.WhenAll(
            BallFrame.FadeToAsync(1, 300, Easing.CubicOut),
            BallFrame.ScaleToAsync(1, 420, Easing.SpringOut)
        );
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isNavigating = false;
        SoundSwitch.IsToggled = _soundManager.Enabled;
#if ANDROID
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is Android.App.Activity activity)
            activity.RequestedOrientation = Android.Content.PM.ScreenOrientation.Unspecified;
#endif
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        BallFrame.CancelAnimations();
        BallFrame.Opacity = 1;
        BallFrame.Scale = 1;
    }

    void OnSelectEasy(object? sender, EventArgs e)
    {
        _selectedDifficulty = Difficulty.Easy;
        SaveSetup();
        _soundManager.PlayClick();
        UpdateDifficultyButtons();
    }

    void OnSelectMedium(object? sender, EventArgs e)
    {
        _selectedDifficulty = Difficulty.Medium;
        SaveSetup();
        _soundManager.PlayClick();
        UpdateDifficultyButtons();
    }

    void OnSelectHard(object? sender, EventArgs e)
    {
        _selectedDifficulty = Difficulty.Hard;
        SaveSetup();
        _soundManager.PlayClick();
        UpdateDifficultyButtons();
    }

    void UpdateDifficultyButtons()
    {
        UpdateDifficultyButton(EasyButton, _selectedDifficulty == Difficulty.Easy, "#2E7D32");
        UpdateDifficultyButton(MediumButton, _selectedDifficulty == Difficulty.Medium, "#003DA5");
        UpdateDifficultyButton(HardButton, _selectedDifficulty == Difficulty.Hard, "#B71C1C");
        DifficultyHintLabel.Text = L.Text(_selectedDifficulty switch
        {
            Difficulty.Easy => "DifficultyEasyHint",
            Difficulty.Hard => "DifficultyHardHint",
            _ => "DifficultyMediumHint"
        });
        UpdateMatchSummary();
    }

    void UpdateMatchSummary()
    {
        if (HomeSummaryLabel is null) return;
        var home = ColorPresets[_selectedHomeColorIndex];
        var away = ColorPresets[_selectedAwayColorIndex];
        string difficulty = L.DifficultyName(_selectedDifficulty);
        string homeName = ColorName(_selectedHomeColorIndex);
        string awayName = ColorName(_selectedAwayColorIndex);
        HomeKitIcon.Fill = new SolidColorBrush(Color.FromArgb(home.Primary));
        AwayKitIcon.Fill = new SolidColorBrush(Color.FromArgb(away.Primary));
        HomeSummaryLabel.Text = HomeColorNameLabel.Text = homeName;
        AwaySummaryLabel.Text = AwayColorNameLabel.Text = awayName;
        DifficultySummaryLabel.Text = L.Format("DifficultySummary", difficulty);
        SemanticProperties.SetDescription(MatchSummary, L.Format("MatchPreview", homeName, awayName, difficulty));
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        ApplyLayoutMode(width, height);
    }

    // Wide landscape: setup scrolls on the left and the start panel sits in a right-hand column so
    // both stay on screen without the dock eating a compact screen's height.
    void ApplyLayoutMode(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        bool sideDock = width >= 640 && width > height * 1.25;
        ModeHintLabel.IsVisible = sideDock ? height >= 390 : height >= 600;
        StartDock.Padding = sideDock && height < 320
            ? new Thickness(16, 8)
            : new Thickness(20, 14, 20, 16);
        SinglePlayerButton.HeightRequest = sideDock && height < 300 ? 48 : 56;
        TwoPlayerButton.HeightRequest = sideDock && height < 300 ? 48 : 56;
        if (sideDock == _sideDock) return;
        _sideDock = sideDock;

        if (sideDock)
        {
            Grid.SetRow(MenuScroll, 0);
            Grid.SetRowSpan(MenuScroll, 2);
            Grid.SetColumnSpan(MenuScroll, 1);
            Grid.SetRow(StartDock, 0);
            Grid.SetRowSpan(StartDock, 2);
            Grid.SetColumn(StartDock, 1);
            Grid.SetColumnSpan(StartDock, 1);
            StartDock.WidthRequest = 300;
            StartDock.VerticalOptions = LayoutOptions.Center;
            StartDock.Margin = L.IsRightToLeft ? new Thickness(20, 12, 0, 12) : new Thickness(0, 12, 20, 12);
            StartDock.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(24) };
            StartButtons.ColumnDefinitions = [new ColumnDefinition(GridLength.Star)];
            StartButtons.RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)];
            Grid.SetColumn(TwoPlayerButton, 0);
            Grid.SetRow(TwoPlayerButton, 1);
        }
        else
        {
            Grid.SetRow(MenuScroll, 0);
            Grid.SetRowSpan(MenuScroll, 1);
            Grid.SetColumnSpan(MenuScroll, 2);
            Grid.SetRow(StartDock, 1);
            Grid.SetRowSpan(StartDock, 1);
            Grid.SetColumn(StartDock, 0);
            Grid.SetColumnSpan(StartDock, 2);
            StartDock.WidthRequest = -1;
            StartDock.VerticalOptions = LayoutOptions.Fill;
            StartDock.Margin = new Thickness(0);
            StartDock.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(24, 24, 0, 0) };
            StartButtons.ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)];
            StartButtons.RowDefinitions = [];
            Grid.SetColumn(TwoPlayerButton, 1);
            Grid.SetRow(TwoPlayerButton, 0);
        }
    }

    static void UpdateDifficultyButton(Button button, bool selected, string selectedBackground)
    {
        // Segmented control: the selected segment fills with its level colour, the rest sit flat
        // on the track with muted text, so the choice reads at a glance.
        button.BackgroundColor = selected ? Color.FromArgb(selectedBackground) : Colors.Transparent;
        button.TextColor = selected ? Colors.White : Color.FromArgb("#ACBED1");
        button.BorderColor = selected ? Color.FromArgb("#83C5FF") : Colors.Transparent;
        button.BorderWidth = selected ? 1 : 0;
        button.Opacity = 1;
        button.Scale = 1;
        SemanticProperties.SetDescription(button, L.Format(selected ? "DifficultySelected" : "DifficultyOption", button.Text));
    }

    async void OnSinglePlayer(object? sender, EventArgs e) => await StartMatchAsync(GameMode.SinglePlayer);

    async void OnTwoPlayerLocal(object? sender, EventArgs e) => await StartMatchAsync(GameMode.TwoPlayerLocal);

    async Task StartMatchAsync(GameMode mode)
    {
        // Rapid double taps used to push two GamePages; ignore taps until we're back on the menu.
        if (_isNavigating || _changingLanguage) return;
        _isNavigating = true;
        _soundManager.PlayClick();
        try
        {
            await Navigation.PushAsync(new GamePage(mode, _selectedDifficulty, _soundManager,
                ColorPresets[_selectedHomeColorIndex], ColorPresets[_selectedAwayColorIndex]));
        }
        catch
        {
            _isNavigating = false;
            throw;
        }
    }

    void OnSoundToggled(object? sender, ToggledEventArgs e)
    {
        _soundManager.Enabled = e.Value;
        MatchSetupStore.SoundEnabled = e.Value;
    }

    void BuildColorSwatches()
    {
        HomeColorStack.Children.Clear();
        AwayColorStack.Children.Clear();
        for (int i = 0; i < ColorPresets.Length; i++)
        {
            var home = CreateSwatch(i, isHome: true);
            var away = CreateSwatch(i, isHome: false);
            Grid.SetColumn(home, i % 4);
            Grid.SetRow(home, i / 4);
            Grid.SetColumn(away, i % 4);
            Grid.SetRow(away, i / 4);
            HomeColorStack.Children.Add(home);
            AwayColorStack.Children.Add(away);
        }
        UpdateColorSwatches();
    }

    // Swatches are real Buttons so they are focusable, keyboard-activatable and exposed to
    // TalkBack/Narrator as actions (a Border + TapGesture is not).
    Button CreateSwatch(int index, bool isHome)
    {
        var swatch = new Button
        {
            HeightRequest = 44,
            MinimumHeightRequest = 44,
            MinimumWidthRequest = 44,
            Padding = 0,
            CornerRadius = 10,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            BackgroundColor = Color.FromArgb(ColorPresets[index].Primary),
        };
        int capturedIndex = index;
        bool capturedIsHome = isHome;
        swatch.Clicked += (_, _) => SelectColor(capturedIndex, capturedIsHome);
        return swatch;
    }

    void SelectColor(int index, bool isHome)
    {
        _soundManager.PlayClick();
        // Teams can never share a kit: picking the opponent's colour swaps the two.
        if (isHome)
        {
            if (index == _selectedAwayColorIndex)
                _selectedAwayColorIndex = _selectedHomeColorIndex;
            _selectedHomeColorIndex = index;
        }
        else
        {
            if (index == _selectedHomeColorIndex)
                _selectedHomeColorIndex = _selectedAwayColorIndex;
            _selectedAwayColorIndex = index;
        }
        SaveSetup();
        UpdateColorSwatches();
    }

    void SaveSetup() =>
        MatchSetupStore.Save(_selectedDifficulty, _selectedHomeColorIndex, _selectedAwayColorIndex);

    void UpdateColorSwatches()
    {
        UpdatePalette(HomeColorStack, _selectedHomeColorIndex, _selectedAwayColorIndex, L.Text("Home"));
        UpdatePalette(AwayColorStack, _selectedAwayColorIndex, _selectedHomeColorIndex, L.Text("Away"));
        UpdateMatchSummary();
    }

    static void UpdatePalette(Grid palette, int selectedIndex, int opponentIndex, string team)
    {
        for (int i = 0; i < palette.Children.Count; i++)
        {
            if (palette.Children[i] is not Button b) continue;
            var option = ColorPresets[i];
            bool selected = i == selectedIndex;
            bool taken = i == opponentIndex;
            bool lightKit = i is 3 or 7; // Gul / Vit need dark ink
            var baseColor = Color.FromArgb(option.Primary);

            // Dim the opponent's colour by alpha instead of Opacity (Opacity changes made swatches jump).
            b.BackgroundColor = taken ? baseColor.WithAlpha(0.3f) : baseColor;
            b.Text = selected ? "✓" : string.Empty;
            b.TextColor = lightKit ? Color.FromArgb("#0D1928") : Colors.White;
            b.BorderColor = selected ? Colors.White : Color.FromArgb(taken ? "#33FFFFFF" : "#40FFFFFF");
            b.BorderWidth = selected ? 3 : 1;
            SemanticProperties.SetDescription(b,
                L.Format(selected ? "KitSelected" : taken ? "KitTaken" : "KitOption", team, ColorName(i)));
        }
    }
}