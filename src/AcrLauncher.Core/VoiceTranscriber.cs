using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;

namespace AcrLauncher.Core;

/// <summary>Whisper (whisper.cpp through Whisper.net) on the CPU, English, one clip at a time.</summary>
public sealed partial class VoiceTranscriber : IDisposable
{
    readonly WhisperFactory _factory;
    readonly WhisperProcessor _processor;
    readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Below this loudness a clip is taken as silence: Whisper makes up words ("Thank you.") on silence.</summary>
    public const float Silence = 0.02f;

    /// <summary>Whisper reads a 30 s window (1500); a call is 20 s at most, so a shorter window is enough and faster.</summary>
    public static int AudioContext = 1024;

    public VoiceTranscriber(string modelPath, string? prompt)
    {
        _factory = WhisperFactory.FromPath(modelPath);
        var b = _factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
            .WithNoContext()
            .WithSingleSegment()
            .WithTemperatureInc(0) // no retries at higher temperature: they take seconds and make up words
            .WithAudioContextSize(AudioContext);
        if (!string.IsNullOrWhiteSpace(prompt)) b = b.WithPrompt(prompt);
        _processor = b.Build();
    }

    /// <summary>The text said in a 16 kHz mono clip; "" for silence.</summary>
    public async Task<string> TranscribeAsync(float[] samples, CancellationToken ct = default)
    {
        if (samples.Length < Microphone.Rate / 4 || Microphone.LevelOf(samples) < Silence) return "";
        // Whisper reads 1 s at least; pad short clips with silence
        if (samples.Length < Microphone.Rate + Microphone.Rate / 2)
        {
            var padded = new float[Microphone.Rate + Microphone.Rate / 2];
            samples.CopyTo(padded, 0);
            samples = padded;
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false); // never waits for the caller's thread: Dispose may be blocking it
        try
        {
            var sb = new StringBuilder();
            await foreach (var seg in _processor.ProcessAsync(samples, ct).ConfigureAwait(false))
                sb.Append(seg.Text);
            return Clean(sb.ToString());
        }
        finally { _gate.Release(); }
    }

    /// <summary>Drops Whisper's non-speech marks: [BLANK_AUDIO], (wind blowing), *music*.</summary>
    public static string Clean(string text) => Spaces().Replace(Marks().Replace(text, " "), " ").Trim();

    /// <summary>Waits for the clip being read, which can take seconds: not for the window's thread.</summary>
    public void Dispose()
    {
        _gate.Wait();
        _processor.Dispose();
        _factory.Dispose();
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}

/// <summary>A dictation: records until stopped and transcribes again every ~0.6 s, so the words show up as they
/// are said. <see cref="Heard"/> fires with the text so far; <see cref="StopAsync"/> returns the final one.</summary>
public sealed class VoiceDictation : IDisposable
{
    readonly VoiceTranscriber _whisper;
    readonly Microphone _mic = new();
    readonly CancellationTokenSource _cts = new();
    Task? _loop;

    /// <summary>The longest a call can be; Whisper reads 30 s at most.</summary>
    public const int MaxSeconds = 20;

    public VoiceDictation(VoiceTranscriber whisper) => _whisper = whisper;

    public event Action<string>? Heard;
    /// <summary>The longest a call can be was reached: nothing more is read, the owner stops the dictation.</summary>
    public event Action? Full;
    public float Level
    {
        get
        {
            if (_fake == null) return _mic.Level;
            var clip = Snapshot();
            return Microphone.LevelOf(clip.AsSpan(Math.Max(0, clip.Length - Microphone.Rate / 10)));
        }
    }
    public bool TooLong { get; private set; }

    /// <summary>Tests only: ACRL_VOICE_WAV (a 16 kHz mono 16-bit wav) is played in place of the microphone, at speaking speed.</summary>
    float[]? _fake;
    long _fakeStart;

    float[] Snapshot()
    {
        if (_fake == null) return _mic.Snapshot();
        var n = (int)Math.Min(_fake.Length, (Environment.TickCount64 - _fakeStart) * Microphone.Rate / 1000);
        return _fake[..n];
    }

    public static float[] ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var at = 12;
        while (at + 8 < bytes.Length && Encoding.ASCII.GetString(bytes, at, 4) != "data") at += 8 + BitConverter.ToInt32(bytes, at + 4);
        var samples = new float[(bytes.Length - at - 8) / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, at + 8 + i * 2) / 32768f;
        return samples;
    }

    public string? Start(int device = -1)
    {
        if (Environment.GetEnvironmentVariable("ACRL_VOICE_WAV") is { Length: > 0 } wav && File.Exists(wav))
        {
            _fake = ReadWav(wav);
            _fakeStart = Environment.TickCount64;
            _loop = Task.Run(LoopAsync);
            return null;
        }
        var err = _mic.Start(device);
        if (err != null) return err;
        _loop = Task.Run(LoopAsync);
        return null;
    }

    async Task LoopAsync()
    {
        var done = 0;
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(600, _cts.Token); } catch (OperationCanceledException) { break; }
            var clip = Snapshot();
            if (clip.Length >= MaxSeconds * Microphone.Rate) { TooLong = true; Full?.Invoke(); break; }
            if (clip.Length - done < Microphone.Rate / 5) continue;
            done = clip.Length;
            try
            {
                var text = await _whisper.TranscribeAsync(clip, _cts.Token);
                if (!_cts.IsCancellationRequested) Heard?.Invoke(text);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { } // only the preview: the loop goes on for the time limit, the final reading tells the error
        }
    }

    /// <summary>Stops recording and returns the final text.</summary>
    public async Task<string> StopAsync()
    {
        _cts.Cancel();
        if (_loop != null) { try { await _loop.ConfigureAwait(false); } catch { } }
        var clip = _fake != null ? Snapshot() : _mic.Stop();
        if (clip.Length > MaxSeconds * Microphone.Rate) clip = clip[..(MaxSeconds * Microphone.Rate)];
        return await _whisper.TranscribeAsync(clip).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _mic.Dispose();
    }
}
