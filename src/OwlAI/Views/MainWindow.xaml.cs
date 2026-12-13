using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OwlAI.Audio;
using OwlAI.Models;
using OwlAI.Native;
using OwlAI.Services;

namespace OwlAI.Views;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService = new();
    private readonly AiService _aiService = new();
    private readonly ObservableCollection<TranscriptEntry> _transcript = [];
    private readonly ObservableCollection<AiAnswerEntry> _answers = [];

    private AppSettings _settings;
    private WasapiCaptureService? _loopbackCapture;
    private WasapiCaptureService? _commsLoopbackCapture;
    private WasapiCaptureService? _micCapture;
    private double _meetingLevel;
    private double _micLevel;
    private HwndSource? _hwndSource;
    private CancellationTokenSource? _answerCts;

    private bool _isListening;
    private bool _isClickThrough;
    private bool _isCompactMode;
    private DateTimeOffset _lastAutoAnswerAt = DateTimeOffset.MinValue;
    private string _lastAutoAnsweredText = string.Empty;
    private readonly Dictionary<TranscriptSpeaker, TranscriptEntry> _activeInterimEntries = [];
    private readonly Dictionary<TranscriptSpeaker, CancellationTokenSource> _interimCts = [];
    private int _interimMeetingInFlight;
    private int _interimMicInFlight;

    private static readonly string[] DemoQuestions =
    [
        "Can you walk me through how you'd design a rate limiter for a distributed API gateway?",
        "Tell me about a time you resolved a tough production incident under tight time pressure.",
        "What is the difference between optimistic and pessimistic locking, and when would you pick each?"
    ];
    private int _demoIndex;

    public MainWindow()
    {
        InitializeComponent();

        _settings = _settingsService.Load();
        RestoreWindowBounds();

        TranscriptList.ItemsSource = _transcript;
        AnswersItemsControl.ItemsSource = _answers;

        AnswerCardControl.CardActionRequested += OnCardActionRequested;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwndSource = HwndSource.FromHwnd(Win32Stealth.GetHandle(this));
        _hwndSource?.AddHook(WndProc);

        ApplyStealthFlags();
        Win32Stealth.RegisterGlobalHotkeys(Win32Stealth.GetHandle(this));
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyUiFromSettings();
        if (_settings.ScreenZone != ScreenZone.Free)
        {
            SnapToZone(_settings.ScreenZone, save: false);
        }
        AddSystemTranscript("Owl AI ready. Click Listen for live meeting auto-answers, or Scan Screen (Ctrl+Shift+A) to solve what is on screen.");
        AddWelcomeAnswerCard();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        AnswerCardControl.CardActionRequested -= OnCardActionRequested;
        StopListening();
        _answerCts?.Cancel();

        var hwnd = Win32Stealth.GetHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            Win32Stealth.UnregisterGlobalHotkeys(hwnd);
        }
        _hwndSource?.RemoveHook(WndProc);

        SaveWindowBounds();
        _settingsService.Save(_settings);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Stealth.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            switch (id)
            {
                case Win32Stealth.HOTKEY_TOGGLE_VISIBILITY:
                    ToggleVisibility();
                    handled = true;
                    break;
                case Win32Stealth.HOTKEY_ANSWER_NOW:
                    _ = TriggerManualAnswerAsync(null, null);
                    handled = true;
                    break;
                case Win32Stealth.HOTKEY_TOGGLE_LISTEN:
                    ToggleListening();
                    handled = true;
                    break;
                case Win32Stealth.HOTKEY_TOGGLE_CLICKTHROUGH:
                    ToggleClickThrough();
                    handled = true;
                    break;
                case Win32Stealth.HOTKEY_TOGGLE_STEALTH:
                    ToggleStealthCaptureProtection();
                    handled = true;
                    break;
                case Win32Stealth.HOTKEY_ANALYZE_SCREEN:
                    _ = AnalyzeScreenAsync(null);
                    handled = true;
                    break;
                case >= Win32Stealth.HOTKEY_ZONE_1 and <= Win32Stealth.HOTKEY_ZONE_6:
                    var zone = (ScreenZone)(id - Win32Stealth.HOTKEY_ZONE_1 + 1);
                    SnapToZone(zone, save: true);
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    private void ApplyStealthFlags()
    {
        var captureStatus = Win32Stealth.ApplyCaptureExclusion(this, _settings.ExcludeFromCapture);
        Win32Stealth.SetHideFromAltTabAndTaskbar(this, _settings.HideFromTaskbarAndAltTab);
        Topmost = _settings.AlwaysOnTop;

        if (captureStatus.IsProtected)
        {
            StealthDot.Fill = (Brush)FindResource("AccentGreen");
            StealthStatusText.Text = "STEALTH ON";
            StealthStatusText.Foreground = (Brush)FindResource("AccentGreen");
        }
        else
        {
            StealthDot.Fill = (Brush)FindResource("AccentAmber");
            StealthStatusText.Text = "VISIBLE";
            StealthStatusText.Foreground = (Brush)FindResource("AccentAmber");
        }

        StatusFooterText.Text = $"{captureStatus.Description} · Model: {_aiService.GetActiveLlmModelDisplay(_settings)}";
    }

    private void ApplyUiFromSettings()
    {
        OpacitySlider.Value = Math.Clamp(_settings.WindowOpacity, 0.45, 1.0);
        RootBorder.Opacity = OpacitySlider.Value;
        UpdateAutoAnswerUi();
        UpdateMicToggleUi();
        UpdateAccountBadgeUi();
        UpdateZoneButtonsHighlight();
        ApplyStealthFlags();
    }

    private void UpdateAccountBadgeUi()
    {
        if (!_settings.UseManagedCloudAi)
        {
            AccountBadgeText.Text = "BYOK";
            AccountBadgeText.Foreground = (Brush)FindResource("AccentBlue");
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.CloudAuthToken))
        {
            AccountBadgeText.Text = "Sign In";
            AccountBadgeText.Foreground = (Brush)FindResource("AccentAmber");
        }
        else
        {
            AccountBadgeText.Text = string.IsNullOrWhiteSpace(_settings.CloudPlanName) ? "Subscribed" : _settings.CloudPlanName;
            AccountBadgeText.Foreground = (Brush)FindResource("AccentGreen");
        }
    }

    private void RestoreWindowBounds()
    {
        if (_settings.WindowWidth >= MinWidth) Width = _settings.WindowWidth;
        if (_settings.WindowHeight >= MinHeight) Height = _settings.WindowHeight;
        if (_settings.WindowLeft >= 0 && _settings.WindowLeft < SystemParameters.VirtualScreenWidth - 80)
            Left = _settings.WindowLeft;
        if (_settings.WindowTop >= 0 && _settings.WindowTop < SystemParameters.VirtualScreenHeight - 80)
            Top = _settings.WindowTop;
    }

    private void SaveWindowBounds()
    {
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
    }

    private void SnapToZone(ScreenZone zone, bool save)
    {
        WindowState = WindowState.Normal;
        var bounds = ScreenLayoutService.CalculateZoneBounds(SystemParameters.WorkArea, zone);
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;

        _settings.ScreenZone = zone;
        if (zone != ScreenZone.Free && bounds.Width < 500 && !_isCompactMode)
        {
            SetCompactMode(true);
        }

        UpdateZoneButtonsHighlight();
        StatusFooterText.Text = $"Window snapped to {ScreenLayoutService.GetZoneLabel(zone)}.";

        if (save)
        {
            SaveWindowBounds();
            _settingsService.Save(_settings);
        }
    }

    private void UpdateZoneButtonsHighlight()
    {
        Button[] zoneButtons = [Zone1Btn, Zone2Btn, Zone3Btn, Zone4Btn, Zone5Btn, Zone6Btn];
        for (int i = 0; i < zoneButtons.Length; i++)
        {
            bool active = (int)_settings.ScreenZone == i + 1;
            zoneButtons[i].BorderBrush = active
                ? (Brush)FindResource("AccentBlue")
                : (Brush)FindResource("BorderSubtle");
            zoneButtons[i].Background = active
                ? new SolidColorBrush(Color.FromArgb(0x55, 0x25, 0x63, 0xEB))
                : new SolidColorBrush(Color.FromArgb(0x26, 0x33, 0x41, 0x55));
        }

        GridPositionLabel.Text = _settings.ScreenZone == ScreenZone.Free
            ? "Grid 6"
            : $"Zone {(int)_settings.ScreenZone}/6";
    }

    private void ToggleListening()
    {
        if (_isListening)
            StopListening();
        else
            StartListening();
    }

    private void StartListening()
    {
        if (_isListening) return;

        if (!_aiService.HasSttCredentials(_settings))
        {
            StatusFooterText.Text = $"Missing {_settings.SttProvider} API key for speech-to-text. Open Settings to configure.";
            OpenSettings();
            return;
        }

        if (!_settings.CaptureSystemAudio && !_settings.CaptureMicrophone)
        {
            StatusFooterText.Text = "Both System Audio and Microphone are disabled in Settings.";
            return;
        }

        if (_settings.CaptureSystemAudio)
        {
            _loopbackCapture = new WasapiCaptureService(TranscriptSpeaker.Meeting, isLoopback: true, WasapiConstants.eMultimedia);
            _loopbackCapture.UpdateVadSettings(_settings.VadThreshold, _settings.SilenceDurationMs, _settings.MaxChunkSeconds, _settings.LiveInterimTranscript);
            _loopbackCapture.UtteranceCaptured += OnUtteranceCaptured;
            _loopbackCapture.InterimUtteranceCaptured += OnInterimUtteranceCaptured;
            _loopbackCapture.LevelUpdated += OnAudioLevelUpdated;
            _loopbackCapture.SpeechActivityChanged += OnSpeechActivityChanged;
            _loopbackCapture.CaptureError += OnCaptureError;
            _loopbackCapture.Start();

            // Also capture Default Communications endpoint if the user's call app routes audio to a separate headset.
            string? multiId = WasapiCaptureService.TryGetDefaultDeviceId(true, WasapiConstants.eMultimedia);
            string? commsId = WasapiCaptureService.TryGetDefaultDeviceId(true, WasapiConstants.eCommunications);
            if (!string.IsNullOrEmpty(commsId) && !string.Equals(multiId, commsId, StringComparison.OrdinalIgnoreCase))
            {
                _commsLoopbackCapture = new WasapiCaptureService(TranscriptSpeaker.Meeting, isLoopback: true, WasapiConstants.eCommunications);
                _commsLoopbackCapture.UpdateVadSettings(_settings.VadThreshold, _settings.SilenceDurationMs, _settings.MaxChunkSeconds, _settings.LiveInterimTranscript);
                _commsLoopbackCapture.UtteranceCaptured += OnUtteranceCaptured;
                _commsLoopbackCapture.InterimUtteranceCaptured += OnInterimUtteranceCaptured;
                _commsLoopbackCapture.LevelUpdated += OnAudioLevelUpdated;
                _commsLoopbackCapture.SpeechActivityChanged += OnSpeechActivityChanged;
                _commsLoopbackCapture.CaptureError += OnCaptureError;
                _commsLoopbackCapture.Start();
            }
        }

        if (_settings.CaptureMicrophone)
        {
            _micCapture = new WasapiCaptureService(TranscriptSpeaker.You, isLoopback: false, WasapiConstants.eCommunications);
            _micCapture.UpdateVadSettings(_settings.VadThreshold, _settings.SilenceDurationMs, _settings.MaxChunkSeconds, _settings.LiveInterimTranscript);
            _micCapture.UtteranceCaptured += OnUtteranceCaptured;
            _micCapture.InterimUtteranceCaptured += OnInterimUtteranceCaptured;
            _micCapture.LevelUpdated += OnAudioLevelUpdated;
            _micCapture.SpeechActivityChanged += OnSpeechActivityChanged;
            _micCapture.CaptureError += OnCaptureError;
            _micCapture.Start();
        }

        _isListening = true;
        ListenButtonText.Text = "Stop";
        ListenButton.Background = new SolidColorBrush(Color.FromArgb(0x55, 0xEF, 0x44, 0x44));
        StatusFooterText.Text = $"Listening ({(_settings.CaptureSystemAudio ? "Meeting Audio" : "")}{(_settings.CaptureSystemAudio && _settings.CaptureMicrophone ? " + " : "")}{(_settings.CaptureMicrophone ? "Mic" : "")}) · Auto-Answer {(_settings.AutoAnswerEnabled ? _settings.AutoAnswerMode.ToString() : "OFF")}";
    }

    private void StopListening()
    {
        if (!_isListening) return;

        _loopbackCapture?.Dispose();
        _loopbackCapture = null;

        _commsLoopbackCapture?.Dispose();
        _commsLoopbackCapture = null;

        _micCapture?.Dispose();
        _micCapture = null;

        _meetingLevel = 0;
        _micLevel = 0;
        _isListening = false;
        ListenButtonText.Text = "Listen";
        ListenButton.ClearValue(BackgroundProperty);
        AudioLevelBar.Width = 2;
        StatusFooterText.Text = "Paused listening.";
    }

    private void OnAudioLevelUpdated(TranscriptSpeaker speaker, double level)
    {
        if (speaker == TranscriptSpeaker.You)
            _micLevel = level;
        else
            _meetingLevel = level;

        double combined = Math.Max(_meetingLevel, _micLevel);
        Dispatcher.BeginInvoke(() =>
        {
            AudioLevelBar.Width = Math.Max(2, combined * 40.0);
        });
    }

    private void OnSpeechActivityChanged(TranscriptSpeaker speaker, bool speaking)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isListening) return;
            StatusFooterText.Text = speaking
                ? $"Hearing {speaker} speech..."
                : "Listening for next question...";
        });
    }

    private void OnCaptureError(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            AddSystemTranscript(message);
            StatusFooterText.Text = message;
        });
    }

    private async void OnInterimUtteranceCaptured(TranscriptSpeaker speaker, byte[] wavBytes)
    {
        if (!_settings.LiveInterimTranscript || !_isListening) return;

        bool isMic = speaker == TranscriptSpeaker.You;
        int alreadyRunning = isMic
            ? Interlocked.CompareExchange(ref _interimMicInFlight, 1, 0)
            : Interlocked.CompareExchange(ref _interimMeetingInFlight, 1, 0);
        if (alreadyRunning == 1) return;

        CancellationTokenSource cts;
        lock (_interimCts)
        {
            if (_interimCts.TryGetValue(speaker, out var oldCts))
            {
                oldCts.Cancel();
                oldCts.Dispose();
            }
            cts = new CancellationTokenSource();
            _interimCts[speaker] = cts;
        }

        try
        {
            string partial = await _aiService.TranscribeAsync(wavBytes, _settings, cts.Token);
            if (string.IsNullOrWhiteSpace(partial) || cts.IsCancellationRequested)
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (cts.IsCancellationRequested) return;
                if (_activeInterimEntries.TryGetValue(speaker, out var existing))
                {
                    existing.Text = partial;
                }
                else
                {
                    var entry = new TranscriptEntry
                    {
                        Speaker = speaker,
                        Text = partial,
                        IsInterim = true
                    };
                    _activeInterimEntries[speaker] = entry;
                    _transcript.Add(entry);
                    if (TranscriptList.Items.Count > 0)
                        TranscriptList.ScrollIntoView(TranscriptList.Items[^1]);
                }
            });
        }
        catch
        {
            // Interim previews are best-effort; final utterance handles errors visibly.
        }
        finally
        {
            if (isMic)
                Interlocked.Exchange(ref _interimMicInFlight, 0);
            else
                Interlocked.Exchange(ref _interimMeetingInFlight, 0);
        }
    }

    private async void OnUtteranceCaptured(TranscriptSpeaker speaker, byte[] wavBytes)
    {
        lock (_interimCts)
        {
            if (_interimCts.TryGetValue(speaker, out var oldCts))
            {
                oldCts.Cancel();
                oldCts.Dispose();
                _interimCts.Remove(speaker);
            }
        }

        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (_isListening) StatusFooterText.Text = $"Transcribing {speaker} audio...";
            });

            string text = await _aiService.TranscribeAsync(wavBytes, _settings, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(text))
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_activeInterimEntries.Remove(speaker, out var staleInterim))
                        _transcript.Remove(staleInterim);
                    if (_isListening) StatusFooterText.Text = "Listening (silence / non-speech skipped)...";
                });
                return;
            }

            bool shouldAnswer = QuestionDetector.ShouldAutoAnswer(speaker, text, _settings);

            await Dispatcher.InvokeAsync(() =>
            {
                if (_activeInterimEntries.Remove(speaker, out var interimEntry))
                {
                    interimEntry.Text = text;
                    interimEntry.IsInterim = false;
                    interimEntry.IsQuestion = shouldAnswer;
                }
                else
                {
                    AddTranscriptEntry(speaker, text, shouldAnswer);
                }

                if (!shouldAnswer && _settings.AutoAnswerEnabled && _isListening)
                {
                    StatusFooterText.Text = $"Heard [{speaker}]: \"{Truncate(text, 48)}\" (skipped auto-answer; click Answer or switch Mode).";
                }
            });

            if (shouldAnswer)
            {
                var now = DateTimeOffset.UtcNow;
                bool isDuplicate = string.Equals(text, _lastAutoAnsweredText, StringComparison.OrdinalIgnoreCase) &&
                                   (now - _lastAutoAnswerAt).TotalMilliseconds < 4000;
                bool cooldownElapsed = (now - _lastAutoAnswerAt).TotalMilliseconds >= _settings.AutoAnswerCooldownMs;

                if (!isDuplicate && cooldownElapsed)
                {
                    _lastAutoAnswerAt = now;
                    _lastAutoAnsweredText = text;
                    await Dispatcher.InvokeAsync(() => _ = TriggerManualAnswerAsync(text, null));
                }
            }
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                AddSystemTranscript($"STT Error ({_settings.SttProvider}): {ex.Message}");
                StatusFooterText.Text = $"Transcription error: {ex.Message}";
            });
        }
    }

    private async Task AnalyzeScreenAsync(string? customInstruction, AiAnswerEntry? existingTarget = null)
    {
        if (!_aiService.HasLlmCredentials(_settings))
        {
            StatusFooterText.Text = $"Missing {_settings.LlmProvider} API key. Open Settings to configure.";
            OpenSettings();
            return;
        }

        StatusFooterText.Text = "Capturing screen (Owl AI excluded)...";

        ScreenSnapshot snapshot;
        try
        {
            snapshot = ScreenCaptureService.CapturePrimaryScreenPng(maxWidth: 1600);
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Screen capture failed: {ex.Message}";
            return;
        }

        await StreamScreenSnapshotAsync(snapshot.PngBytes, snapshot.Width, snapshot.Height, customInstruction, existingTarget);
    }

    private async Task StreamScreenSnapshotAsync(
        byte[] pngBytes,
        int width,
        int height,
        string? customInstruction,
        AiAnswerEntry? existingTarget = null)
    {
        _answerCts?.Cancel();
        _answerCts?.Dispose();
        _answerCts = new CancellationTokenSource();
        var ct = _answerCts.Token;

        string label = string.IsNullOrWhiteSpace(customInstruction)
            ? $"Screen Analysis ({width}x{height})"
            : $"Screen: {customInstruction.Trim()}";

        AiAnswerEntry entry = existingTarget ?? new AiAnswerEntry
        {
            QuestionContext = label,
            ModelName = _aiService.GetActiveLlmModelDisplay(_settings),
            IsScreenAnalysis = true,
            CapturedScreenPng = pngBytes,
            IsStreaming = true,
            StatusBadge = "Analyzing screen..."
        };

        if (existingTarget is null)
        {
            InsertAnswerRespectingPins(entry);
            AnswersScrollViewer.ScrollToTop();
        }
        else
        {
            entry.Answer = string.Empty;
            entry.IsStreaming = true;
            entry.StatusBadge = "Re-analyzing screen...";
        }

        var transcriptContext = _transcript
            .Where(t => t.Speaker != TranscriptSpeaker.System)
            .TakeLast(6)
            .ToList();

        var sw = Stopwatch.StartNew();
        StatusFooterText.Text = $"Analyzing screen with {_aiService.GetActiveLlmModelDisplay(_settings)}...";

        try
        {
            await _aiService.StreamScreenAnalysisAsync(
                pngBytes,
                transcriptContext,
                customInstruction,
                _settings,
                delta => Dispatcher.BeginInvoke(() => entry.Answer += delta),
                ct);

            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = string.IsNullOrWhiteSpace(entry.Answer) ? "Empty response" : "Ready";
            StatusFooterText.Text = $"Screen analyzed in {entry.ElapsedMs}ms.";
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = "Superseded";
        }
        catch (Exception ex)
        {
            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = "Error";
            entry.Answer = $"Error: {ex.Message}\n\nTip: Vision screen analysis works best with Gemini (`gemini-2.5-flash`), OpenAI (`gpt-4o-mini` / `gpt-4o`), OpenRouter vision models, or Groq vision (`meta-llama/llama-4-scout-17b-16e-instruct`).";
            StatusFooterText.Text = $"Screen analysis error: {ex.Message}";
        }
    }

    private async Task TriggerManualAnswerAsync(string? explicitPrompt, string? followUpInstruction, AiAnswerEntry? replaceTarget = null)
    {
        if (!_aiService.HasLlmCredentials(_settings))
        {
            StatusFooterText.Text = $"Missing {_settings.LlmProvider} API key. Open Settings to configure.";
            OpenSettings();
            return;
        }

        _answerCts?.Cancel();
        _answerCts?.Dispose();
        _answerCts = new CancellationTokenSource();
        var ct = _answerCts.Token;

        string promptLabel = !string.IsNullOrWhiteSpace(explicitPrompt)
            ? explicitPrompt.Trim()
            : !string.IsNullOrWhiteSpace(followUpInstruction)
                ? $"Follow-up: {followUpInstruction}"
                : GetLatestMeetingPromptSummary();

        AiAnswerEntry entry = replaceTarget ?? new AiAnswerEntry
        {
            QuestionContext = promptLabel,
            ModelName = _aiService.GetActiveLlmModelDisplay(_settings),
            IsStreaming = true,
            StatusBadge = "Streaming..."
        };

        if (replaceTarget is null)
        {
            InsertAnswerRespectingPins(entry);
            AnswersScrollViewer.ScrollToTop();
        }
        else
        {
            entry.Answer = string.Empty;
            entry.IsStreaming = true;
            entry.StatusBadge = "Updating...";
        }

        var snapshot = _transcript
            .Where(t => t.Speaker != TranscriptSpeaker.System)
            .TakeLast(14)
            .ToList();

        var sw = Stopwatch.StartNew();
        StatusFooterText.Text = $"Generating answer ({_aiService.GetActiveLlmModelDisplay(_settings)})...";

        try
        {
            await _aiService.StreamAnswerAsync(
                snapshot,
                explicitPrompt,
                followUpInstruction,
                _settings,
                delta => Dispatcher.BeginInvoke(() => entry.Answer += delta),
                ct);

            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = string.IsNullOrWhiteSpace(entry.Answer) ? "Empty response" : "Ready";
            StatusFooterText.Text = $"Answered in {entry.ElapsedMs}ms.";
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = "Superseded";
        }
        catch (Exception ex)
        {
            sw.Stop();
            entry.ElapsedMs = sw.ElapsedMilliseconds;
            entry.IsStreaming = false;
            entry.StatusBadge = "Error";
            entry.Answer = $"Error: {ex.Message}";
            StatusFooterText.Text = $"AI error: {ex.Message}";
        }
    }

    private void InsertAnswerRespectingPins(AiAnswerEntry entry)
    {
        int insertIndex = 0;
        while (insertIndex < _answers.Count && _answers[insertIndex].IsPinned)
        {
            insertIndex++;
        }
        _answers.Insert(insertIndex, entry);
    }

    private void OnCardActionRequested(CardActionRequest request)
    {
        var entry = request.Entry;
        switch (request.Action)
        {
            case "Dismiss":
                _answers.Remove(entry);
                break;

            case "Pin":
                _answers.Remove(entry);
                if (entry.IsPinned)
                    _answers.Insert(0, entry);
                else
                    InsertAnswerRespectingPins(entry);
                break;

            case "Regenerate":
                if (entry.IsScreenAnalysis && entry.CapturedScreenPng is { Length: > 0 })
                    _ = StreamScreenSnapshotAsync(entry.CapturedScreenPng, 1600, 900, null, entry);
                else
                    _ = TriggerManualAnswerAsync(entry.QuestionContext, null, entry);
                break;

            case "Refine":
                if (entry.IsScreenAnalysis && entry.CapturedScreenPng is { Length: > 0 })
                    _ = StreamScreenSnapshotAsync(entry.CapturedScreenPng, 1600, 900, request.Instruction, entry);
                else
                    _ = TriggerManualAnswerAsync(entry.QuestionContext, request.Instruction, entry);
                break;

            case "FollowUp":
                string followPrompt = $"Regarding:\n{entry.QuestionContext}\n\nPrevious answer:\n{entry.Answer}\n\nUser follow-up: {request.Instruction}";
                _ = TriggerManualAnswerAsync(followPrompt, null);
                break;
        }
    }

    private string GetLatestMeetingPromptSummary()
    {
        var lastMeeting = _transcript.LastOrDefault(t => t.Speaker == TranscriptSpeaker.Meeting);
        if (lastMeeting is not null)
            return lastMeeting.Text;

        var lastAny = _transcript.LastOrDefault(t => t.Speaker != TranscriptSpeaker.System);
        return lastAny?.Text ?? "General assistance";
    }

    private void AddTranscriptEntry(TranscriptSpeaker speaker, string text, bool isQuestion)
    {
        _transcript.Add(new TranscriptEntry
        {
            Speaker = speaker,
            Text = text,
            IsQuestion = isQuestion
        });

        while (_transcript.Count > 200)
            _transcript.RemoveAt(0);

        if (TranscriptList.Items.Count > 0)
        {
            TranscriptList.ScrollIntoView(TranscriptList.Items[^1]);
        }
    }

    private void AddSystemTranscript(string message)
        => AddTranscriptEntry(TranscriptSpeaker.System, message, false);

    private void AddWelcomeAnswerCard()
    {
        _answers.Add(new AiAnswerEntry
        {
            QuestionContext = "Owl AI Stealth Copilot Ready",
            ModelName = _aiService.GetActiveLlmModelDisplay(_settings),
            IsStreaming = false,
            ElapsedMs = 0,
            StatusBadge = "Stealth Active",
            Answer =
                "### Quick Capabilities\n" +
                "- **Screen-Share Stealth**: Protected via Win32 `WDA_EXCLUDEFROMCAPTURE` so Zoom, Meet, Teams, Discord, and OBS cannot capture this window.\n" +
                "- **Auto-Answer Listening**: Click **Listen** (`Ctrl+Shift+L`) to transcribe meeting audio and auto-answer questions.\n" +
                "- **Analyze Screen**: Click **Scan Screen** (`Ctrl+Shift+A`) to capture what's on your screen (coding challenges, quizzes, slides, errors) and get instant answers.\n" +
                "- **6-Zone Window Grid**: Click **Grid 6** or press `Ctrl+Alt+1` through `Ctrl+Alt+6` to snap Owl AI to any 1/6th sector of your screen.\n" +
                "- **Interactive Cards**: Click any bullet to copy it, copy code blocks in 1 click, or use **Shorter / Deeper / Code / Retry / Follow-up** on each answer."
        });
    }

    private void ToggleVisibility()
    {
        if (Visibility == Visibility.Visible)
        {
            Hide();
        }
        else
        {
            Show();
            ApplyStealthFlags();
        }
    }

    private void ToggleClickThrough()
    {
        _isClickThrough = !_isClickThrough;
        Win32Stealth.SetClickThrough(this, _isClickThrough);
        ClickThroughButton.Background = _isClickThrough
            ? new SolidColorBrush(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8))
            : new SolidColorBrush(Color.FromArgb(0x26, 0x33, 0x41, 0x55));
        StatusFooterText.Text = _isClickThrough
            ? "Ghost Click-Through ON — mouse passes through overlay. Press Ctrl+Shift+T to restore."
            : "Ghost Click-Through OFF.";
    }

    private void ToggleStealthCaptureProtection()
    {
        _settings.ExcludeFromCapture = !_settings.ExcludeFromCapture;
        _settingsService.Save(_settings);
        ApplyStealthFlags();
    }

    private void UpdateAutoAnswerUi()
    {
        AutoAnswerText.Text = _settings.AutoAnswerEnabled ? "Auto: ON" : "Auto: OFF";
        AutoAnswerText.Foreground = (Brush)FindResource(_settings.AutoAnswerEnabled ? "AccentGreen" : "TextSecondary");
    }

    private void UpdateMicToggleUi()
    {
        MicToggleText.Text = _settings.CaptureMicrophone ? "Mic: ON" : "Mic: OFF";
        MicToggleText.Foreground = (Brush)FindResource(_settings.CaptureMicrophone ? "AccentGreen" : "TextSecondary");
    }

    private void MicToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.CaptureMicrophone = !_settings.CaptureMicrophone;
        if (_settings.CaptureMicrophone)
        {
            _settings.AutoAnswerOnMic = true;
        }
        _settingsService.Save(_settings);
        UpdateMicToggleUi();

        if (_isListening)
        {
            StopListening();
            StartListening();
        }
        else
        {
            StatusFooterText.Text = _settings.CaptureMicrophone
                ? "Microphone capture + auto-answer enabled. Click Listen to start."
                : "Microphone capture disabled (System Meeting Audio only).";
        }
    }

    private void SetCompactMode(bool compact)
    {
        _isCompactMode = compact;
        if (_isCompactMode)
        {
            TranscriptPanel.Visibility = Visibility.Collapsed;
            PaneSplitter.Visibility = Visibility.Collapsed;
            TranscriptColumn.MinWidth = 0;
            TranscriptColumn.Width = new GridLength(0);
            SplitterColumn.Width = new GridLength(0);
            CompactButtonText.Text = "Expand";
        }
        else
        {
            TranscriptPanel.Visibility = Visibility.Visible;
            PaneSplitter.Visibility = Visibility.Visible;
            TranscriptColumn.MinWidth = 150;
            TranscriptColumn.Width = new GridLength(0.36, GridUnitType.Star);
            SplitterColumn.Width = new GridLength(8);
            CompactButtonText.Text = "Compact";
        }
    }

    private void OpenSettings(int initialTabIndex = 0)
    {
        var dialog = new SettingsWindow(_settings, _aiService, initialTabIndex)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            var previousZone = _settings.ScreenZone;
            _settings = dialog.UpdatedSettings;
            _settingsService.Save(_settings);
            ApplyUiFromSettings();

            if (_settings.ScreenZone != previousZone && _settings.ScreenZone != ScreenZone.Free)
            {
                SnapToZone(_settings.ScreenZone, save: true);
            }

            if (_isListening)
            {
                StopListening();
                StartListening();
            }
        }
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : $"{s[..max]}...";

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void StealthBadgeButton_Click(object sender, RoutedEventArgs e) => ToggleStealthCaptureProtection();
    private void ListenButton_Click(object sender, RoutedEventArgs e) => ToggleListening();

    private void AutoAnswerButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoAnswerEnabled = !_settings.AutoAnswerEnabled;
        _settingsService.Save(_settings);
        UpdateAutoAnswerUi();
    }

    private void AnswerNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isListening)
        {
            _loopbackCapture?.FlushNow();
            _commsLoopbackCapture?.FlushNow();
            _micCapture?.FlushNow();
        }
        _ = TriggerManualAnswerAsync(null, null);
    }

    private void AnalyzeScreenButton_Click(object sender, RoutedEventArgs e)
        => _ = AnalyzeScreenAsync(string.IsNullOrWhiteSpace(ManualAskBox.Text) ? null : ManualAskBox.Text);

    private void GridPositionButton_Click(object sender, RoutedEventArgs e)
        => GridPopup.IsOpen = !GridPopup.IsOpen;

    private void ZoneButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int zoneInt))
        {
            GridPopup.IsOpen = false;
            SnapToZone((ScreenZone)zoneInt, save: true);
        }
    }

    private void CompactButton_Click(object sender, RoutedEventArgs e) => SetCompactMode(!_isCompactMode);
    private void ClickThroughButton_Click(object sender, RoutedEventArgs e) => ToggleClickThrough();

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        _settings.WindowOpacity = e.NewValue;
        RootBorder.Opacity = e.NewValue;
    }

    private void AccountBadgeButton_Click(object sender, RoutedEventArgs e) => OpenSettings(0);
    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings(1);
    private void HideButton_Click(object sender, RoutedEventArgs e) => ToggleVisibility();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ClearTranscriptButton_Click(object sender, RoutedEventArgs e)
    {
        _activeInterimEntries.Clear();
        _transcript.Clear();
    }

    private void ClearAnswersButton_Click(object sender, RoutedEventArgs e)
    {
        for (int i = _answers.Count - 1; i >= 0; i--)
        {
            if (!_answers[i].IsPinned)
                _answers.RemoveAt(i);
        }
    }

    private async void DemoQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        string q = DemoQuestions[_demoIndex % DemoQuestions.Length];
        _demoIndex++;

        bool shouldAnswer = QuestionDetector.ShouldAutoAnswer(TranscriptSpeaker.Meeting, q, _settings);
        AddTranscriptEntry(TranscriptSpeaker.Meeting, q, isQuestion: shouldAnswer);
        if (shouldAnswer)
        {
            await TriggerManualAnswerAsync(q, null);
        }
    }

    private void TranscriptList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TranscriptList.SelectedItem is TranscriptEntry entry)
        {
            _ = TriggerManualAnswerAsync(entry.Text, null);
        }
    }

    private void ManualAskBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            SendManualPrompt();
        }
    }

    private void SendManualAsk_Click(object sender, RoutedEventArgs e) => SendManualPrompt();

    private void SendManualPrompt()
    {
        string prompt = ManualAskBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt)) return;

        ManualAskBox.Clear();
        _ = TriggerManualAnswerAsync(prompt, null);
    }
}
