namespace Playout.Engine;

public enum DynamicsPreset { Soft, Medium, Hard }

public sealed record ProgramProcessingSettings
{
    public bool Enabled { get; init; }
    public bool AutomaticGain { get; init; }
    public DynamicsPreset GainPreset { get; init; } = DynamicsPreset.Medium;
    public bool Compressor { get; init; }
    public DynamicsPreset CompressorPreset { get; init; } = DynamicsPreset.Medium;
    public bool Limiter { get; init; } = true;
    public bool Equalizer { get; init; }
    public double BassDb { get; init; }
    public double MidDb { get; init; }
    public double TrebleDb { get; init; }

    public ProgramProcessingSettings Normalize() => this with
    {
        GainPreset = Enum.IsDefined(GainPreset) ? GainPreset : DynamicsPreset.Medium,
        CompressorPreset = Enum.IsDefined(CompressorPreset) ? CompressorPreset : DynamicsPreset.Medium,
        BassDb = EqGain(BassDb), MidDb = EqGain(MidDb), TrebleDb = EqGain(TrebleDb),
    };

    static double EqGain(double db) => double.IsFinite(db) ? Math.Clamp(db, -9, 9) : 0;
}

/// <summary>Linked-stereo processing on the software Program bus. One audio callback owns its filter and gain state.</summary>
internal sealed class ProgramProcessor
{
    readonly ProgramProcessingSettings _settings;
    readonly double _bass, _mid, _treble, _lowBandSpeed, _highBandSpeed;
    readonly double _levelSpeed, _gainUp, _gainDown, _maxGain, _targetLevel;
    readonly double _compressAt, _compression, _compressAttack, _compressRelease, _limitRelease;
    static readonly double NoiseFloor = Amplitude(-45);
    static readonly double Ceiling = Amplitude(-1);
    double _leftLow, _leftHigh, _rightLow, _rightHigh;
    double _rmsSquared, _agc = 1, _compressor = 1, _limiter = 1;

    internal ProgramProcessor(ProgramProcessingSettings settings, int sampleRate)
    {
        _settings = settings.Normalize();
        _bass = Amplitude(_settings.BassDb) - 1;
        _mid = Amplitude(_settings.MidDb) - 1;
        _treble = Amplitude(_settings.TrebleDb) - 1;
        _lowBandSpeed = 1 - Math.Exp(-2 * Math.PI * 200 / sampleRate);
        _highBandSpeed = 1 - Math.Exp(-2 * Math.PI * 3200 / sampleRate);

        var (boost, target, riseSeconds) = _settings.GainPreset switch
        {
            DynamicsPreset.Soft => (4, -20, 4.0),
            DynamicsPreset.Hard => (12, -16, 1.5),
            _ => (8, -18, 2.5),
        };
        _maxGain = Amplitude(boost);
        _targetLevel = Amplitude(target);
        _levelSpeed = Rate(sampleRate, 0.35);
        _gainUp = Rate(sampleRate, riseSeconds);
        _gainDown = Rate(sampleRate, 0.2);

        var (threshold, ratio, attack, release) = _settings.CompressorPreset switch
        {
            DynamicsPreset.Soft => (-10, 2.0, 0.018, 0.25),
            DynamicsPreset.Hard => (-20, 5.0, 0.004, 0.11),
            _ => (-15, 3.0, 0.009, 0.17),
        };
        _compressAt = Amplitude(threshold);
        _compression = 1 / ratio - 1;
        _compressAttack = Rate(sampleRate, attack);
        _compressRelease = Rate(sampleRate, release);
        _limitRelease = Rate(sampleRate, 0.08);
    }

    static double Amplitude(double db) => Math.Pow(10, db / 20);
    static double Rate(int sampleRate, double seconds) => 1 - Math.Exp(-1 / (sampleRate * seconds));
    static double Approach(double current, double target, double rate) => current + (target - current) * rate;

    /// <summary>Processes interleaved floats in place, without allocation or synchronization.</summary>
    internal void Process(Span<float> pcm)
    {
        if (!_settings.Enabled) return;
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            double left = float.IsFinite(pcm[i]) ? pcm[i] : 0;
            double right = float.IsFinite(pcm[i + 1]) ? pcm[i + 1] : 0;
            if (_settings.Equalizer)
            {
                left = Eq(left, ref _leftLow, ref _leftHigh);
                right = Eq(right, ref _rightLow, ref _rightHigh);
            }
            if (_settings.AutomaticGain)
            {
                _rmsSquared = Approach(_rmsSquared, (left * left + right * right) * 0.5, _levelSpeed);
                double rms = Math.Sqrt(_rmsSquared);
                double wanted = rms < NoiseFloor ? 1 : Math.Clamp(_targetLevel / rms, 0.25, _maxGain);
                _agc = Approach(_agc, wanted, wanted < _agc ? _gainDown : _gainUp);
                left *= _agc;
                right *= _agc;
            }
            if (_settings.Compressor)
            {
                double peak = Math.Max(Math.Abs(left), Math.Abs(right));
                double wanted = peak > _compressAt ? Math.Pow(peak / _compressAt, _compression) : 1;
                _compressor = Approach(_compressor, wanted, wanted < _compressor ? _compressAttack : _compressRelease);
                left *= _compressor;
                right *= _compressor;
            }
            if (_settings.Limiter)
            {
                double peak = Math.Max(Math.Abs(left), Math.Abs(right));
                double wanted = peak > Ceiling ? Ceiling / peak : 1;
                _limiter = Math.Min(wanted, Approach(_limiter, 1, _limitRelease));
                left *= _limiter;
                right *= _limiter;
            }
            pcm[i] = (float)left;
            pcm[i + 1] = (float)right;
        }
    }

    double Eq(double sample, ref double low, ref double belowTreble)
    {
        low = Approach(low, sample, _lowBandSpeed);
        belowTreble = Approach(belowTreble, sample, _highBandSpeed);
        return sample + _bass * low + _mid * (belowTreble - low) + _treble * (sample - belowTreble);
    }
}
