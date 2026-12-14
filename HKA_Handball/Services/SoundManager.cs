using Plugin.Maui.Audio;
using Microsoft.Extensions.Logging;

namespace HKA_Handball.Services;

/// <summary>
/// Manages game sound effects using Plugin.Maui.Audio.
/// Preloads short audio clips and exposes fire-and-forget Play methods.
/// </summary>
public sealed class SoundManager : IDisposable
{
    static readonly string[] SoundNames =
        ["whistle", "halftime", "fulltime", "goal", "shoot", "pass", "save", "interception", "crowd", "click"];
    readonly IAudioManager _audioManager;
    readonly ILogger<SoundManager> _logger;
    readonly Dictionary<string, Voice?[]> _voices = new();
    readonly object _gate = new();
    // Kept alive so concurrent preload callers can safely release it after disposal.
    readonly SemaphoreSlim _preloadLock = new(1, 1);
    bool _enabled = true;
    bool _preloaded;
    bool _disposed;

    sealed record Voice(IAudioPlayer Player, Stream Stream);
    enum Playback { Restart, Overlap, Arena, Stoppage, PeriodEnd }

    /// <summary>Whether sound effects are enabled.</summary>
    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set
        {
            lock (_gate)
            {
                _enabled = value;
                if (!value) StopAllCore();
            }
        }
    }

    public SoundManager(IAudioManager audioManager, ILogger<SoundManager> logger)
    {
        _audioManager = audioManager;
        _logger = logger;
        foreach (var name in SoundNames)
            _voices.Add(name, new Voice?[name is "pass" or "shoot" or "save" ? 2 : 1]);
    }

    /// <summary>
    /// Preloads all game sound effects from the Raw/Sounds folder.
    /// Call once during app startup.
    /// </summary>
    public async Task PreloadAsync()
    {
        await _preloadLock.WaitAsync();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_preloaded) return;
            }

            bool complete = true;
            foreach (var name in SoundNames)
            {
                // The dictionary shape is fixed at construction, even when disposed.
                var voices = _voices[name];
                for (int i = 0; i < voices.Length; i++)
                {
                    lock (_gate)
                    {
                        if (_disposed) return;
                        if (voices[i] is not null) continue;
                    }

                    Stream? stream = null;
                    try
                    {
                        stream = await FileSystem.OpenAppPackageFileAsync($"Sounds/{name}.wav");
                        lock (_gate)
                        {
                            if (_disposed) return;
                            // Each player has its own stream, kept alive for lazy readers.
                            voices[i] = new Voice(_audioManager.CreatePlayer(stream), stream);
                            stream = null;
                        }
                    }
                    catch (Exception ex)
                    {
                        complete = false;
                        _logger.LogError(ex, "Failed to load packaged sound Sounds/{SoundName}.wav", name);
                    }
                    finally
                    {
                        if (stream is not null) DisposeStream(name, stream);
                    }
                }
            }
            // A failed voice remains retryable on the next preload call.
            lock (_gate)
                _preloaded = !_disposed && complete;
        }
        finally
        {
            _preloadLock.Release();
        }
    }

    /// <summary>
    /// Play a named sound effect at the caller's gain, restarting it if active.
    /// Use the event wrappers for the match mix.
    /// </summary>
    public void Play(string name, double volume = 1.0) => PlayCue(name, volume, Playback.Restart);

    void PlayCue(string name, double volume, Playback playback)
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return;
            if (!_voices.TryGetValue(name, out var voices))
            {
                _logger.LogWarning("Sound {SoundName} is not loaded", name);
                return;
            }
            var firstLoaded = voices[0]?.Player ?? (voices.Length == 2 ? voices[1]?.Player : null);
            if (firstLoaded is null)
            {
                _logger.LogWarning("Sound {SoundName} is not loaded", name);
                return;
            }
            try
            {
                IAudioPlayer? player;
                if (playback == Playback.Overlap)
                {
                    // Let existing transients decay, dropping the event if both slots are busy.
                    player = null;
                    foreach (var voice in voices)
                        if (voice is not null && !voice.Player.IsPlaying)
                        {
                            player = voice.Player;
                            break;
                        }
                }
                else
                {
                    player = firstLoaded;
                    if (playback == Playback.Arena)
                    {
                        // A goal already includes a stand response. It takes priority
                        // over standalone applause, but repeated requests never restart it.
                        if (IsPlaying("goal") || (name == "crowd" && IsPlaying("crowd"))) return;
                        if (name == "goal") StopIfPlaying("crowd");
                    }
                    else if (playback == Playback.Stoppage)
                    {
                        if (IsPlaying("halftime") || IsPlaying("fulltime") || IsPlaying("whistle")) return;
                    }
                    else if (playback == Playback.PeriodEnd)
                    {
                        if (player.IsPlaying) return;
                        StopIfPlaying("whistle");
                        StopIfPlaying(name == "halftime" ? "fulltime" : "halftime");
                    }
                    else
                    {
                        foreach (var voice in voices)
                            if (voice is not null && voice.Player.IsPlaying) voice.Player.Stop();
                    }
                }
                if (player is null) return;
                player.Seek(0);
                player.Volume = double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : 0.0;
                player.Play();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to play sound {SoundName}", name);
            }
        }
    }

    bool IsPlaying(string name) => _voices[name][0]?.Player.IsPlaying == true;

    void StopIfPlaying(string name)
    {
        var player = _voices[name][0]?.Player;
        if (player?.IsPlaying == true) Stop(name, player);
    }

    /// <summary>Immediately stops all active effects without changing the mute preference.</summary>
    public void StopAll()
    {
        lock (_gate)
            StopAllCore();
    }

    void StopAllCore()
    {
        foreach (var (name, voices) in _voices)
            foreach (var voice in voices)
                if (voice is not null) Stop(name, voice.Player);
    }

    void Stop(string name, IAudioPlayer player)
    {
        try { player.Stop(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to stop sound {SoundName}", name);
        }
    }

    void DisposeStream(string name, Stream stream)
    {
        try { stream.Dispose(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose input stream for sound {SoundName}", name);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (name, voices) in _voices)
                for (int i = 0; i < voices.Length; i++)
                {
                    var voice = voices[i];
                    if (voice is null) continue;
                    voices[i] = null;
                    try { voice.Player.Dispose(); }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to dispose sound {SoundName}", name);
                    }
                    finally { DisposeStream(name, voice.Stream); }
                }
        }
    }

    public void PlayGoal() => PlayCue("goal", 0.67, Playback.Arena);
    public void PlayShoot() => PlayCue("shoot", 0.65, Playback.Overlap);
    public void PlayPass() => PlayCue("pass", 0.53, Playback.Overlap);
    public void PlaySave() => PlayCue("save", 0.59, Playback.Overlap);
    public void PlayInterception() => PlayCue("interception", 0.58, Playback.Restart);
    public void PlayWhistle() => PlayCue("whistle", 0.36, Playback.Stoppage);
    public void PlayHalfTime() => PlayCue("halftime", 0.33, Playback.PeriodEnd);
    public void PlayFullTime() => PlayCue("fulltime", 0.36, Playback.PeriodEnd);
    public void PlaySuspension() => PlayWhistle();
    public void PlayCrowd() => PlayCue("crowd", 0.38, Playback.Arena);
    public void PlayClick() => PlayCue("click", 0.43, Playback.Restart);
}
