using HKA_Handball.Services;

namespace HKA_Handball
{
    public partial class App : Application
    {
        public App(SoundManager soundManager)
        {
            Localization.Initialize();
            InitializeComponent();
            _soundManager = soundManager;
        }

        readonly SoundManager _soundManager;

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(CreateNavigation(new MainMenuPage(_soundManager)))
            { Title = Localization.Text("AppTitle") };
        }

        internal static NavigationPage CreateNavigation(MainMenuPage menu) => new(menu)
        {
            BarBackgroundColor = Color.FromArgb("#0D1928"),
            BarTextColor = Colors.White
        };
    }
}
