using ManagedBass;
using ManagedBass.Mix;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Playout.Engine;

/// <summary>Finds the start of the first sustained vocal in the original mix.</summary>
static class VocalIntro
{
    const int SampleRate = 16000;
    const int WindowSamples = 12864; // 75 frames at a 160-sample hop and a 1024-sample Hann window
    const int HopSamples = 3840;
    const int RefineHopSamples = 960;
    const int MaxConfirmationWindows = 28;
    const int ClearPhraseWindows = 16;
    const int ContextWindows = 40;
    const int OpeningSamples = 18 * SampleRate;
    const int PickupLookbackSamples = 21 * SampleRate / 2;
    const float PossibleVoice = 0.65f;
    const float ClearVoice = 0.80f;
    const float MinimumPeak = 0.003f;

    static readonly Lazy<InferenceSession?> Model = new(OpenModel);
    static readonly object InferenceLock = new();

    static InferenceSession? OpenModel()
    {
        try
        {
            using var resource = typeof(VocalIntro).Assembly.GetManifestResourceStream("Aertonn.VocalIntro.onnx");
            if (resource == null) return null;
            var weights = new byte[resource.Length];
            resource.ReadExactly(weights);
            // Convolutions benefit from two threads. Keep one inference in flight and
            // leave smaller machines on one thread so playout has CPU time.
            int threads = Environment.ProcessorCount >= 4 ? 2 : 1;
            using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            return new InferenceSession(weights, options);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException
            or TypeInitializationException or BadImageFormatException)
        {
            // The other auto cues can still be generated if the classifier isn't available on this computer.
            return null;
        }
    }

    public static double? Find(string path, double start, double end)
    {
        if (end <= start || !double.IsFinite(end) || Model.Value is not { } model) return null;

        int source = Bass.CreateStream(SharedPaths.ToLocal(path), 0, 0, BassFlags.Decode | BassFlags.Float);
        if (source == 0) return null;
        int mixer = 0;
        try
        {
            if (start > 0 && !Bass.ChannelSetPosition(source, Bass.ChannelSeconds2Bytes(source, start))) return null;
            mixer = BassMix.CreateMixerStream(SampleRate, 1, BassFlags.Decode | BassFlags.Float);
            if (mixer == 0 || !BassMix.MixerAddChannel(mixer, source, BassFlags.MixerChanDownMix)) return null;
            return Analyze(mixer, source, model, start, end);
        }
        catch (OnnxRuntimeException)
        {
            return null;
        }
        finally
        {
            if (mixer != 0) Bass.StreamFree(mixer);
            Bass.StreamFree(source);
        }
    }

    static double? Analyze(int mixer, int source, InferenceSession model, double start, double end)
    {
        var samples = new float[WindowSamples];
        NamedOnnxValue[] input = [NamedOnnxValue.CreateFromTensor("audio", new DenseTensor<float>(samples, [1, WindowSamples, 1]))];
        long length = (long)Math.Ceiling((end - start) * SampleRate);
        // Full songs get about seven seconds of corroboration. Short IDs and jingles need a shorter lookahead.
        int confirmationWindows = (int)Math.Clamp(length / (4L * HopSamples), 5, MaxConfirmationWindows);
        Span<float> recent = stackalloc float[MaxConfirmationWindows + ContextWindows];
        int count = 0, buffered = 0;
        for (long offset = 0; offset + WindowSamples <= length; offset += HopSamples)
        {
            buffered += ReadSamples(mixer, samples, buffered, samples.Length - buffered);
            if (buffered < samples.Length) break;

            recent[count++] = samples.Any(sample => Math.Abs(sample) >= MinimumPeak) ? Score(model, input) : 0;
            long first = -1;
            if (HasClearEntry(recent[..count]))
                first = offset - (ClearPhraseWindows - 1) * HopSamples;
            if (count >= confirmationWindows && HasSustainedVoice(recent[(count - confirmationWindows)..count]))
                first = offset - (confirmationWindows - 1) * HopSamples;

            if (first >= 0)
            {
                first = OpeningPickup(mixer, source, model, start, first);
                if (first == 0) return start;
                // The score describes the whole window, so place the cue near its center.
                double windowStart = RefineOnset(mixer, source, model, start, length, first) ?? start + (double)first / SampleRate;
                double position = Math.Round(windowStart + WindowSamples / (2.0 * SampleRate), 2);
                return position < end ? position : null;
            }
            if (count == recent.Length)
            {
                recent[1..].CopyTo(recent);
                count--;
            }
            buffered -= HopSamples;
            Array.Copy(samples, HopSamples, samples, 0, buffered);
        }
        return null;
    }

    static bool HasClearEntry(ReadOnlySpan<float> scores)
    {
        if (scores.Length < ClearPhraseWindows) return false;
        var phrase = scores[^ClearPhraseWindows..];
        if (phrase[0] < PossibleVoice || phrase[1] < PossibleVoice) return false;
        int clear = 0;
        foreach (float score in phrase)
            if (score >= ClearVoice) clear++;
        if (clear < 13) return false;
        var before = scores[Math.Max(0, scores.Length - ClearPhraseWindows - ContextWindows)..^ClearPhraseWindows];
        float sum = 0;
        foreach (float score in before) sum += score;
        return sum <= before.Length * 0.4f;
    }

    static long OpeningPickup(int mixer, int source, InferenceSession model, double start, long phrase)
    {
        const int pickupHop = 2 * RefineHopSamples;
        if (phrase >= OpeningSamples || phrase < 4 * HopSamples) return phrase;
        long from = Math.Max(0, phrase - PickupLookbackSamples);
        // Anchor the finer scan to the actual file so a small Cue In change doesn't shift every window.
        long startSample = (long)Math.Round(start * SampleRate);
        long remainder = (startSample + from) % pickupHop;
        if (remainder != 0) from += pickupHop - remainder;
        if (!BassMix.ChannelSetPosition(source, Bass.ChannelSeconds2Bytes(source, start + (double)from / SampleRate),
                PositionFlags.Bytes | PositionFlags.MixerReset))
            return phrase;
        var samples = new float[WindowSamples];
        NamedOnnxValue[] input = [NamedOnnxValue.CreateFromTensor("audio", new DenseTensor<float>(samples, [1, WindowSamples, 1]))];
        var peaks = new Queue<long>();
        int buffered = 0;
        bool previousWasStrong = false;
        // A pickup can be followed directly by the confirmed phrase. Use its first
        // windows to corroborate the pickup, but only nominate earlier windows.
        for (long at = from; at <= phrase + HopSamples; at += pickupHop)
        {
            buffered += ReadSamples(mixer, samples, buffered, samples.Length - buffered);
            if (buffered < samples.Length) break;
            bool strong = Score(model, input) >= 0.85f;
            if (strong)
            {
                while (peaks.TryPeek(out long oldest) && at - oldest > 2 * SampleRate) peaks.Dequeue();
                if (peaks.TryPeek(out long first) && at - first >= 3 * HopSamples) return first;
                long onset = at - pickupHop;
                if (previousWasStrong && onset <= phrase - 2 * HopSamples)
                    peaks.Enqueue(onset);
            }
            previousWasStrong = strong;
            buffered -= pickupHop;
            Array.Copy(samples, pickupHop, samples, 0, buffered);
        }
        return phrase;
    }

    static bool HasSustainedVoice(ReadOnlySpan<float> confidence)
    {
        // Instruments can score near 1 over several consecutive windows. Require a mostly vocal phrase,
        // with room for short gaps between words.
        if (confidence[0] < PossibleVoice || confidence[1] < ClearVoice) return false;
        int clear = 0;
        foreach (float score in confidence)
            if (score >= ClearVoice) clear++;
        return clear * 4 >= confidence.Length * 3;
    }

    static double? RefineOnset(int mixer, int source, InferenceSession model, double start, long length, long first)
    {
        long from = Math.Max(0, first - HopSamples);
        double at = start + (double)from / SampleRate;
        if (!BassMix.ChannelSetPosition(source, Bass.ChannelSeconds2Bytes(source, at), PositionFlags.Bytes | PositionFlags.MixerReset))
            return null;

        var samples = new float[WindowSamples + 4 * HopSamples];
        int read = ReadSamples(mixer, samples, 0, (int)Math.Min(samples.Length, length - from));
        int clearWindows = 0;
        for (int offset = 0; offset + WindowSamples <= read; offset += RefineHopSamples)
        {
            var input = new DenseTensor<float>(samples.AsMemory(offset, WindowSamples), [1, WindowSamples, 1]);
            bool clear = Score(model, [NamedOnnxValue.CreateFromTensor("audio", input)]) >= ClearVoice;
            clearWindows = clear ? clearWindows + 1 : 0;
            if (clearWindows == 3) return at + (double)(offset - 2 * RefineHopSamples) / SampleRate;
        }
        return null;
    }

    static float Score(InferenceSession model, NamedOnnxValue[] input)
    {
        lock (InferenceLock)
        {
            using var output = model.Run(input);
            return output.First().AsTensor<float>()[0];
        }
    }

    static unsafe int ReadSamples(int mixer, float[] samples, int offset, int wanted)
    {
        if (wanted <= 0) return 0;
        fixed (float* first = &samples[offset])
        {
            int read = 0;
            while (read < wanted)
            {
                int bytes = Bass.ChannelGetData(mixer, (nint)(first + read), (wanted - read) * sizeof(float));
                if (bytes <= 0) break;
                read += bytes / sizeof(float);
            }
            return read;
        }
    }
}
