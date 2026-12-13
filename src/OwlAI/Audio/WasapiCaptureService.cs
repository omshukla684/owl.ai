using System.Diagnostics;
using System.Runtime.InteropServices;
using OwlAI.Models;
using OwlAI.Native;

namespace OwlAI.Audio;

public sealed class WasapiCaptureService : IDisposable
{
    private const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);

    private readonly TranscriptSpeaker _speaker;
    private readonly bool _isLoopback;
    private readonly int _role;
    private readonly VadSegmenter _vad = new();
    private readonly object _vadLock = new();

    private CancellationTokenSource? _cts;
    private Thread? _captureThread;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public string ActiveFormatSummary { get; private set; } = "uninitialized";
    public string? DeviceId { get; private set; }

    public event Action<TranscriptSpeaker, byte[]>? UtteranceCaptured;
    public event Action<TranscriptSpeaker, byte[]>? InterimUtteranceCaptured;
    public event Action<TranscriptSpeaker, double>? LevelUpdated;
    public event Action<TranscriptSpeaker, bool>? SpeechActivityChanged;
    public event Action<string>? CaptureError;

    public WasapiCaptureService(TranscriptSpeaker speaker, bool isLoopback, int role = WasapiConstants.eMultimedia)
    {
        _speaker = speaker;
        _isLoopback = isLoopback;
        _role = role;

        _vad.UtteranceReady += wav => UtteranceCaptured?.Invoke(_speaker, wav);
        _vad.InterimUtteranceReady += wav => InterimUtteranceCaptured?.Invoke(_speaker, wav);
        _vad.AudioLevelChanged += level => LevelUpdated?.Invoke(_speaker, level);
        _vad.SpeechStateChanged += speaking => SpeechActivityChanged?.Invoke(_speaker, speaking);
    }

    public static string? TryGetDefaultDeviceId(bool isLoopback, int role)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            var enumType = Type.GetTypeFromCLSID(WasapiGuids.CLSID_MMDeviceEnumerator);
            if (enumType is null) return null;
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;
            int dataFlow = isLoopback ? WasapiConstants.eRender : WasapiConstants.eCapture;
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, role, out device) == 0 && device is not null)
            {
                if (device.GetId(out string id) == 0)
                    return id;
            }
        }
        catch
        {
        }
        finally
        {
            if (device is not null) Marshal.FinalReleaseComObject(device);
            if (enumerator is not null) Marshal.FinalReleaseComObject(enumerator);
        }

        return null;
    }

    public void UpdateVadSettings(double threshold, int silenceMs, int maxChunkSeconds, bool emitInterim = true)
    {
        lock (_vadLock)
        {
            _vad.VadThreshold = threshold;
            _vad.SilenceDurationMs = silenceMs;
            _vad.MaxChunkSeconds = maxChunkSeconds;
            _vad.EmitInterimSnapshots = emitInterim;
        }
    }

    public void FlushNow()
    {
        lock (_vadLock)
        {
            _vad.Flush();
        }
    }

    public void Start()
    {
        if (IsRunning || _disposed) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsRunning = true;

        _captureThread = new Thread(() => CaptureLoopWithRecovery(token))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = $"OwlAI-WASAPI-{_speaker}-{_role}"
        };
        _captureThread.SetApartmentState(ApartmentState.MTA);
        _captureThread.Start();
    }

    public void Stop()
    {
        if (!IsRunning) return;

        _cts?.Cancel();
        _captureThread?.Join(1200);
        FlushNow();
        LevelUpdated?.Invoke(_speaker, 0);

        _cts?.Dispose();
        _cts = null;
        _captureThread = null;
        IsRunning = false;
    }

    private void CaptureLoopWithRecovery(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool shouldRetry = RunCaptureSession(ct);
            if (!shouldRetry || ct.IsCancellationRequested)
                break;

            Thread.Sleep(400);
        }
    }

    private bool RunCaptureSession(CancellationToken ct)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        IntPtr mixFormatPtr = IntPtr.Zero;
        bool started = false;

        try
        {
            var enumType = Type.GetTypeFromCLSID(WasapiGuids.CLSID_MMDeviceEnumerator)
                ?? throw new InvalidOperationException("Could not resolve MMDeviceEnumerator CLSID.");
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;

            int dataFlow = _isLoopback ? WasapiConstants.eRender : WasapiConstants.eCapture;
            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, _role, out device);
            if (hr != 0)
            {
                hr = enumerator.GetDefaultAudioEndpoint(dataFlow, WasapiConstants.eConsole, out device);
            }
            Marshal.ThrowExceptionForHR(hr);

            if (device.GetId(out string devId) == 0)
                DeviceId = devId;

            var iidAudioClient = WasapiGuids.IID_IAudioClient;
            Marshal.ThrowExceptionForHR(device.Activate(ref iidAudioClient, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out object clientObj));
            audioClient = (IAudioClient)clientObj;

            Marshal.ThrowExceptionForHR(audioClient.GetMixFormat(out mixFormatPtr));
            var format = ParseFormat(mixFormatPtr);
            ActiveFormatSummary = $"{format.SampleRate}Hz {format.Channels}ch {format.BitsPerSample}bit {(format.IsFloat ? "Float" : "PCM")}";

            // Low-latency 40ms shared buffer
            long bufferDuration = 400_000;
            uint flags = _isLoopback ? WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK : 0;

            Marshal.ThrowExceptionForHR(audioClient.Initialize(
                WasapiConstants.AUDCLNT_SHAREMODE_SHARED,
                flags,
                bufferDuration,
                0,
                mixFormatPtr,
                IntPtr.Zero));

            var iidCapture = WasapiGuids.IID_IAudioCaptureClient;
            Marshal.ThrowExceptionForHR(audioClient.GetService(ref iidCapture, out object captureObj));
            captureClient = (IAudioCaptureClient)captureObj;

            Marshal.ThrowExceptionForHR(audioClient.Start());
            started = true;

            int bytesPerFrame = format.Channels * (format.BitsPerSample / 8);
            var idleClock = Stopwatch.StartNew();

            while (!ct.IsCancellationRequested)
            {
                Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out uint packetLength));

                if (packetLength == 0)
                {
                    Thread.Sleep(10);
                    int elapsedMs = (int)idleClock.ElapsedMilliseconds;
                    if (elapsedMs >= 15)
                    {
                        idleClock.Restart();
                        lock (_vadLock)
                        {
                            _vad.PushSilenceMs(elapsedMs);
                        }
                    }
                    continue;
                }

                idleClock.Restart();

                while (packetLength > 0 && !ct.IsCancellationRequested)
                {
                    Marshal.ThrowExceptionForHR(captureClient.GetBuffer(
                        out IntPtr dataPtr,
                        out uint framesAvailable,
                        out uint bufferFlags,
                        out _,
                        out _));

                    try
                    {
                        if (framesAvailable > 0)
                        {
                            if ((bufferFlags & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                            {
                                int targetSamples = Math.Max(1, (int)(framesAvailable * AudioResampler.TargetSampleRate / (double)format.SampleRate));
                                lock (_vadLock)
                                {
                                    _vad.PushSamples(new short[targetSamples]);
                                }
                            }
                            else
                            {
                                int totalBytes = checked((int)framesAvailable * bytesPerFrame);
                                byte[] managed = new byte[totalBytes];
                                Marshal.Copy(dataPtr, managed, 0, totalBytes);

                                float[] mono = AudioResampler.DecodeToMonoFloat(managed, (int)framesAvailable, format);
                                short[] resampled = AudioResampler.ResampleTo16kPcm16(mono, format.SampleRate);
                                lock (_vadLock)
                                {
                                    _vad.PushSamples(resampled);
                                }
                            }
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(framesAvailable);
                    }

                    Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out packetLength));
                }
            }

            return false;
        }
        catch (COMException comEx) when (!ct.IsCancellationRequested && comEx.HResult == AUDCLNT_E_DEVICE_INVALIDATED)
        {
            FlushNow();
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            CaptureError?.Invoke($"{_speaker} audio capture error: {ex.Message}");
            return false;
        }
        finally
        {
            if (started && audioClient is not null)
            {
                try { audioClient.Stop(); } catch { }
            }

            if (mixFormatPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(mixFormatPtr);

            if (captureClient is not null) Marshal.FinalReleaseComObject(captureClient);
            if (audioClient is not null) Marshal.FinalReleaseComObject(audioClient);
            if (device is not null) Marshal.FinalReleaseComObject(device);
            if (enumerator is not null) Marshal.FinalReleaseComObject(enumerator);
        }
    }

    private static AudioFormatInfo ParseFormat(IntPtr formatPtr)
    {
        var wfx = Marshal.PtrToStructure<WaveFormatEx>(formatPtr);
        bool isFloat = wfx.wFormatTag == WasapiConstants.WAVE_FORMAT_IEEE_FLOAT;

        if (wfx.wFormatTag == WasapiConstants.WAVE_FORMAT_EXTENSIBLE)
        {
            var ext = Marshal.PtrToStructure<WaveFormatExtensible>(formatPtr);
            isFloat = ext.SubFormat == WasapiGuids.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
        }

        return new AudioFormatInfo(
            (int)wfx.nSamplesPerSec,
            wfx.nChannels,
            wfx.wBitsPerSample,
            isFloat);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
