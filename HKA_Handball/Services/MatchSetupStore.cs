namespace HKA_Handball.Services;

/// <summary>Remembers the last match setup on this device (offline, app-private preferences).</summary>
public static class MatchSetupStore
{
    const string DifficultyKey = "setup.difficulty";
    const string HomeColorKey = "setup.homeColor";
    const string AwayColorKey = "setup.awayColor";
    const string SoundKey = "setup.sound";

    public static (Difficulty Difficulty, int HomeColor, int AwayColor) Load(int colorCount)
    {
        var difficulty = (Difficulty)Preferences.Default.Get(DifficultyKey, (int)Difficulty.Medium);
        if (!Enum.IsDefined(difficulty)) difficulty = Difficulty.Medium;
        int home = Preferences.Default.Get(HomeColorKey, 0);
        int away = Preferences.Default.Get(AwayColorKey, 1);
        // Fall back to the default kits if the stored pair is out of range or identical.
        if (home < 0 || home >= colorCount || away < 0 || away >= colorCount || home == away)
            (home, away) = (0, 1);
        return (difficulty, home, away);
    }

    public static void Save(Difficulty difficulty, int homeColor, int awayColor)
    {
        Preferences.Default.Set(DifficultyKey, (int)difficulty);
        Preferences.Default.Set(HomeColorKey, homeColor);
        Preferences.Default.Set(AwayColorKey, awayColor);
    }

    public static bool SoundEnabled
    {
        get => Preferences.Default.Get(SoundKey, true);
        set => Preferences.Default.Set(SoundKey, value);
    }
}
