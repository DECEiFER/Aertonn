using ManagedBass;
using ManagedBass.Mix;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Playout.Engine;

/// <summary>Finds the first confident vocal in short sections of the original mix.</summary>
static class VocalIntro
{
    const int SampleRate = 16000;
    const int WindowSamples = 12864; // 75 frames at a 160-sample hop and a 1024-sample Hann window
    const int HopSamples = 3840;
    const int PickupShiftSamples = 960; // 60 ms before the regular window
    const float PossibleVoice = 0.60f;
    const float ClearVoice = 0.80f;
    const float PickupVoice = 0.90f;
    const float StrongVoice = 0.97f;
    const float MinimumPeak = 0.003f;
    const int PickupLookbackSamples = 5 * SampleRate;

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
            using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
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
        var samples = new float[WindowSamples + PickupShiftSamples];
        NamedOnnxValue[] Input(int shift) =>
            [NamedOnnxValue.CreateFromTensor("audio", new DenseTensor<float>(samples.AsMemory(shift, WindowSamples), [1, WindowSamples, 1]))];
        var input = Input(PickupShiftSamples);
        var earlierInput = Input(0);
        long length = (long)Math.Ceiling((end - start) * SampleRate);
        int buffered = PickupShiftSamples;
        int clearWindows = 0, strongWindows = 0, missedWindows = 2;
        long first = 0;
        var pickups = new Queue<long>();
        float previous = 0, twoBack = 0;
        for (long offset = 0; offset < length; offset += HopSamples)
        {
            int wanted = (int)Math.Min(samples.Length - buffered, length - offset + PickupShiftSamples - buffered);
            int read = ReadSamples(mixer, samples, buffered, wanted);
            if (read == 0) break;
            buffered += read;
            Array.Clear(samples, buffered, samples.Length - buffered);

            // Near-silence is below the model's useful range and does not need an inference pass.
            float confidence = samples.Any(sample => Math.Abs(sample) >= MinimumPeak) ? Score(model, input) : 0;
            // A short pickup sometimes has a dip between syllables or ends before it can confirm itself.
            // Keep it near a later confirmed phrase without lowering the threshold for instrumental tracks.
            while (pickups.TryPeek(out long oldest) && offset - oldest > PickupLookbackSamples + 3 * HopSamples)
                pickups.Dequeue();
            if (confidence >= ClearVoice)
            {
                if (twoBack >= ClearVoice && Math.Max(twoBack, confidence) >= PickupVoice)
                    pickups.Enqueue(offset - 2 * HopSamples);
                else if (previous >= ClearVoice && Math.Max(previous, confidence) >= PickupVoice)
                    pickups.Enqueue(offset - HopSamples);
                else if (confidence >= StrongVoice && offset > 0 && Score(model, earlierInput) >= PickupVoice)
                    pickups.Enqueue(offset);
            }
            twoBack = previous;
            previous = confidence;
            // Once confirmed, keep the earlier pickup even if a single window dipped between syllables.
            if (confidence >= PossibleVoice)
            {
                if (missedWindows >= 2) first = offset;
                missedWindows = 0;
            }
            else missedWindows++;

            // Corroboration avoids treating a brief resemblance to a voice as a cue.
            clearWindows = confidence >= ClearVoice ? clearWindows + 1 : 0;
            strongWindows = confidence >= StrongVoice ? strongWindows + 1 : 0;
            if (clearWindows >= 4 || strongWindows >= 2)
            {
                long confirmed = first;
                foreach (long pickup in pickups)
                    if (pickup < first && first - pickup <= PickupLookbackSamples) first = pickup;
                if (first == 0) return start;
                // Keep the placement of isolated pickups. For a sustained phrase, resolve the onset between the
                // coarse scan windows without having to process the whole track at the finer interval.
                double? refined = first == confirmed ? RefineOnset(mixer, source, model, start, length, first) : null;
                double lead = first < confirmed ? HopSamples : HopSamples / 2.0;
                double position = Math.Round(refined ?? start + (first + lead) / SampleRate, 2);
                return position < end ? Math.Max(start, position) : null;
            }
            if (buffered < samples.Length) break;
            buffered -= HopSamples;
            Array.Copy(samples, HopSamples, samples, 0, buffered);
        }
        return null;
    }

    static double? RefineOnset(int mixer, int source, InferenceSession model, double start, long length, long first)
    {
        long from = Math.Max(0, first - HopSamples);
        double at = start + (double)from / SampleRate;
        if (!BassMix.ChannelSetPosition(source, Bass.ChannelSeconds2Bytes(source, at), PositionFlags.Bytes | PositionFlags.MixerReset))
            return null;

        var samples = new float[WindowSamples + 2 * HopSamples];
        int read = ReadSamples(mixer, samples, 0, (int)Math.Min(samples.Length, length - from));
        bool previousWasClear = false;
        for (int offset = 0; offset + WindowSamples <= read; offset += PickupShiftSamples)
        {
            var input = new DenseTensor<float>(samples.AsMemory(offset, WindowSamples), [1, WindowSamples, 1]);
            bool clear = Score(model, [NamedOnnxValue.CreateFromTensor("audio", input)]) >= ClearVoice;
            if (clear && previousWasClear) return at + (double)(offset - PickupShiftSamples) / SampleRate;
            previousWasClear = clear;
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
