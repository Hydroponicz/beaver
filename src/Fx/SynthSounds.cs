using System;
using Godot;

namespace Beaver.Fx;

/// <summary>
/// PLACEHOLDER sounds generated in code so chopping isn't silent before we have real audio.
/// Replace with recorded/licensed sounds later (see docs/CHOPPING.md). Kept deliberately simple.
/// </summary>
public static class SynthSounds
{
    private const int Rate = 44100;
    private static readonly Random Rng = new(1234);

    private static AudioStreamWav? _chop, _whoosh, _creak, _crack, _thud, _cash;

    /// <summary>Axe biting wood: a woody "thock" (pitched knock + short filtered noise).</summary>
    public static AudioStreamWav Chop => _chop ??= Make(0.22f, t =>
    {
        float knock = MathF.Sin(MathF.Tau * 165f * t * (1f - 0.6f * t)) * MathF.Exp(-t * 26f);
        float body = MathF.Sin(MathF.Tau * 330f * t) * MathF.Exp(-t * 40f) * 0.35f;
        return knock * 0.9f + body;
    }, noise: 0.85f, noiseDecay: 55f, lowpass: 0.35f);

    /// <summary>Axe cutting air on a miss.</summary>
    public static AudioStreamWav Whoosh => _whoosh ??= Make(0.26f, t => 0f, noise: 0.5f, noiseDecay: 0f, lowpass: 0.12f,
        envelope: t => MathF.Sin(MathF.PI * Math.Clamp(t / 0.26f, 0f, 1f)) * 0.6f);

    /// <summary>Wood fibres straining before the fall.</summary>
    public static AudioStreamWav Creak => _creak ??= Make(1.4f, t =>
    {
        float f = 70f - 25f * t + 6f * MathF.Sin(t * 9f);
        float saw = 2f * ((t * f) % 1f) - 1f;
        float stick = MathF.Pow(MathF.Max(0, MathF.Sin(MathF.Tau * 28f * t)), 8f); // stick-slip pulses
        float env = MathF.Min(1f, t * 3f) * MathF.Exp(-MathF.Max(0, t - 0.9f) * 6f);
        return saw * stick * env * 0.8f;
    }, noise: 0f, noiseDecay: 0f, lowpass: 0.25f);

    /// <summary>Sharp wood snap.</summary>
    public static AudioStreamWav Crack => _crack ??= Make(0.25f, t =>
        MathF.Sin(MathF.Tau * 900f * t) * MathF.Exp(-t * 60f) * 0.4f, noise: 1f, noiseDecay: 30f, lowpass: 0.7f);

    /// <summary>"Ka-ching" for a sale: two bright bell blips.</summary>
    public static AudioStreamWav Cash => _cash ??= Make(0.5f, t =>
    {
        float a = MathF.Sin(MathF.Tau * 1318f * t) * MathF.Exp(-t * 18f);
        float t2 = MathF.Max(0f, t - 0.09f);
        float b = t < 0.09f ? 0f : (MathF.Sin(MathF.Tau * 1760f * t2) + 0.4f * MathF.Sin(MathF.Tau * 3520f * t2)) * MathF.Exp(-t2 * 9f);
        return (a * 0.5f + b * 0.6f) * 0.8f;
    }, noise: 0.3f, noiseDecay: 80f, lowpass: 0.6f);

    /// <summary>Heavy trunk hitting the ground.</summary>
    public static AudioStreamWav Thud => _thud ??= Make(0.9f, t =>
        MathF.Sin(MathF.Tau * (52f - 14f * t) * t) * MathF.Exp(-t * 5.5f) * 1.1f, noise: 0.6f, noiseDecay: 10f, lowpass: 0.08f);

    private static AudioStreamWav? _engine;
    /// <summary>Two-stroke engine drone, seamlessly looping (play with pitch for idle / rev / cutting).</summary>
    public static AudioStreamWav EngineLoop => _engine ??= MakeEngine();

    private static AudioStreamWav MakeEngine()
    {
        const float seconds = 0.5f, f0 = 62f; // 31 whole cycles, so the loop has no seam
        int n = (int)(seconds * Rate);
        var data = new byte[n * 2];
        float lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / Rate;
            float phase = (t * f0) % 1f;
            float saw = phase * 2f - 1f;                            // buzzy firing pulses
            float body = MathF.Sin(MathF.Tau * f0 * 2f * t) * 0.35f + MathF.Sin(MathF.Tau * f0 * 3f * t) * 0.2f;
            float white = (float)(Rng.NextDouble() * 2 - 1);
            lp += 0.25f * (white - lp);
            float pulse = MathF.Exp(-phase * 6f);                    // each stroke a little louder at its start
            float sample = (saw * 0.35f + body) * (0.6f + 0.4f * pulse) + lp * 0.18f * pulse;
            short v = (short)(Math.Clamp(sample * 0.6f, -1f, 1f) * 30000);
            data[i * 2] = (byte)(v & 0xff);
            data[i * 2 + 1] = (byte)((v >> 8) & 0xff);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false, Data = data,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward, LoopBegin = 0, LoopEnd = n,
        };
    }

    private static AudioStreamWav Make(float seconds, Func<float, float> tone, float noise, float noiseDecay, float lowpass,
        Func<float, float>? envelope = null)
    {
        int n = (int)(seconds * Rate);
        var data = new byte[n * 2];
        float lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / Rate;
            float white = (float)(Rng.NextDouble() * 2 - 1);
            lp += lowpass * (white - lp);
            float noisePart = noise > 0 ? lp * noise * (noiseDecay > 0 ? MathF.Exp(-t * noiseDecay) : 1f) : 0f;
            float sample = tone(t) + noisePart;
            if (envelope != null) sample *= envelope(t);
            float fadeOut = MathF.Min(1f, (seconds - t) * 50f); // avoid end click
            short v = (short)(Math.Clamp(sample * fadeOut, -1f, 1f) * 30000);
            data[i * 2] = (byte)(v & 0xff);
            data[i * 2 + 1] = (byte)((v >> 8) & 0xff);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false, Data = data };
    }
}
