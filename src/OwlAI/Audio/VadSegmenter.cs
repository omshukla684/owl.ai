namespace OwlAI.Audio;

/// <summary>
/// Energy-based Voice Activity Detector and utterance chunker operating on 16kHz PCM16 samples.
/// Emits progressive interim snapshots while speech is ongoing plus final utterances on pause.
/// </summary>
public sealed class VadSegmenter
{
    private const int SampleRate = AudioResampler.TargetSampleRate;
    private const int PreRollSamples = SampleRate * 300 / 1000; // 300ms pre-roll
    private const int MinSpeechSamples = SampleRate * 320 / 1000; // ignore < 320ms clicks

    private readonly Queue<short> _preRoll = new(PreRollSamples);
    private readonly List<short> _utterance = new(SampleRate * 10);
    private bool _inSpeech;
    private int _silenceSamples;
    private int _speechSamples;
    private int _samplesSinceInterim;

    public double VadThreshold { get; set; } = 0.004;
    public int SilenceDurationMs { get; set; } = 450;
    public int MaxChunkSeconds { get; set; } = 7;
    public int InterimIntervalMs { get; set; } = 1500;
    public bool EmitInterimSnapshots { get; set; } = true;

    public event Action<byte[]>? UtteranceReady;
    public event Action<byte[]>? InterimUtteranceReady;
    public event Action<double>? AudioLevelChanged;
    public event Action<bool>? SpeechStateChanged;

    public void PushSamples(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty) return;

        double rms = AudioResampler.ComputeRms(samples);
        AudioLevelChanged?.Invoke(Math.Clamp(rms * 10.0, 0.0, 1.0));

        bool isSpeech = rms >= VadThreshold;

        if (!_inSpeech)
        {
            if (isSpeech)
            {
                _inSpeech = true;
                _silenceSamples = 0;
                _speechSamples = samples.Length;
                _samplesSinceInterim = samples.Length;
                SpeechStateChanged?.Invoke(true);

                while (_preRoll.Count > 0)
                {
                    _utterance.Add(_preRoll.Dequeue());
                }

                AddToUtterance(samples);
            }
            else
            {
                foreach (short s in samples)
                {
                    if (_preRoll.Count >= PreRollSamples)
                        _preRoll.Dequeue();
                    _preRoll.Enqueue(s);
                }
                return;
            }
        }
        else
        {
            AddToUtterance(samples);
            _samplesSinceInterim += samples.Length;

            if (isSpeech)
            {
                _silenceSamples = 0;
                _speechSamples += samples.Length;
            }
            else
            {
                _silenceSamples += samples.Length;
            }
        }

        int maxSilenceSamples = SampleRate * Math.Max(250, SilenceDurationMs) / 1000;
        int maxTotalSamples = SampleRate * Math.Max(3, MaxChunkSeconds);

        if (_silenceSamples >= maxSilenceSamples || _utterance.Count >= maxTotalSamples)
        {
            Flush();
            return;
        }

        if (EmitInterimSnapshots && InterimUtteranceReady is not null)
        {
            int interimThreshold = SampleRate * Math.Max(800, InterimIntervalMs) / 1000;
            if (_samplesSinceInterim >= interimThreshold && _speechSamples >= MinSpeechSamples)
            {
                _samplesSinceInterim = 0;
                byte[] interimWav = AudioResampler.EncodeWav16kMono(_utterance.ToArray());
                InterimUtteranceReady.Invoke(interimWav);
            }
        }
    }

    /// <summary>
    /// Advances silence tracking when WASAPI loopback pauses delivering packets (no active audio stream).
    /// </summary>
    public void PushSilenceMs(int elapsedMs)
    {
        if (elapsedMs <= 0) return;

        int silentSampleCount = Math.Min(SampleRate, elapsedMs * SampleRate / 1000);
        if (silentSampleCount <= 0) return;

        if (!_inSpeech)
        {
            AudioLevelChanged?.Invoke(0);
            if (_preRoll.Count > 0)
            {
                for (int i = 0; i < Math.Min(silentSampleCount, PreRollSamples); i++)
                {
                    if (_preRoll.Count >= PreRollSamples)
                        _preRoll.Dequeue();
                    _preRoll.Enqueue(0);
                }
            }
            return;
        }

        AudioLevelChanged?.Invoke(0);
        _silenceSamples += silentSampleCount;

        int maxSilenceSamples = SampleRate * Math.Max(250, SilenceDurationMs) / 1000;
        if (_silenceSamples >= maxSilenceSamples)
        {
            Flush();
        }
    }

    public void Flush()
    {
        bool wasInSpeech = _inSpeech;
        if (_inSpeech && _speechSamples >= MinSpeechSamples && _utterance.Count > 0)
        {
            byte[] wav = AudioResampler.EncodeWav16kMono(_utterance.ToArray());
            UtteranceReady?.Invoke(wav);
        }

        _utterance.Clear();
        _preRoll.Clear();
        _inSpeech = false;
        _silenceSamples = 0;
        _speechSamples = 0;
        _samplesSinceInterim = 0;

        if (wasInSpeech)
        {
            SpeechStateChanged?.Invoke(false);
        }
    }

    private void AddToUtterance(ReadOnlySpan<short> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            _utterance.Add(samples[i]);
        }
    }
}
