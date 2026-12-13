using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using OwlAI.Audio;
using OwlAI.Installer;
using OwlAI.Models;
using OwlAI.Native;
using OwlAI.Services;

if (args.Contains("--wasapi-diag"))
{
    Console.WriteLine("Testing WASAPI loopback (Meeting) and mic (You) initialization...");
    int loopPackets = 0, micPackets = 0;
    string? errLoop = null;
    double maxLoop = 0;
    using var loop = new WasapiCaptureService(TranscriptSpeaker.Meeting, isLoopback: true);
    loop.CaptureError += e => errLoop = e;
    loop.LevelUpdated += (_, lvl) => { loopPackets++; if (lvl > maxLoop) maxLoop = lvl; };
    loop.Start();

    string? errMic = null;
    double maxMic = 0;
    using var mic = new WasapiCaptureService(TranscriptSpeaker.You, isLoopback: false);
    mic.CaptureError += e => errMic = e;
    mic.LevelUpdated += (_, lvl) => { micPackets++; if (lvl > maxMic) maxMic = lvl; };
    mic.Start();

    Thread.Sleep(1500);
    loop.Stop();
    mic.Stop();

    Console.WriteLine($"Loopback: err={errLoop ?? "NONE"}, callbacks={loopPackets}, maxLevel={maxLoop:0.0000}, format={loop.ActiveFormatSummary}");
    Console.WriteLine($"Mic:      err={errMic ?? "NONE"}, callbacks={micPackets}, maxLevel={maxMic:0.0000}, format={mic.ActiveFormatSummary}");
    return (errLoop is null && errMic is null) ? 0 : 1;
}

int passed = 0;
int failed = 0;

void AssertTrue(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"[FAIL] {name}");
    }
}

void AssertEqual<T>(T expected, T actual, string name)
{
    if (EqualityComparer<T>.Default.Equals(expected, actual))
    {
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"[FAIL] {name} (expected: {expected}, actual: {actual})");
    }
}

// 1. AudioResampler tests
{
    int srcRate = 48000;
    int frames = srcRate;
    byte[] raw = new byte[frames * 2 * 4];
    for (int i = 0; i < frames; i++)
    {
        float sample = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / srcRate);
        int offset = i * 8;
        BitConverter.TryWriteBytes(raw.AsSpan(offset, 4), sample);
        BitConverter.TryWriteBytes(raw.AsSpan(offset + 4, 4), sample);
    }

    var format = new AudioFormatInfo(srcRate, 2, 32, IsFloat: true);
    float[] mono = AudioResampler.DecodeToMonoFloat(raw, frames, format);
    AssertEqual(frames, mono.Length, "DecodeToMonoFloat frame count matches 48kHz input");

    short[] pcm16k = AudioResampler.ResampleTo16kPcm16(mono, srcRate);
    AssertEqual(16000, pcm16k.Length, "ResampleTo16kPcm16 produces 16000 samples for 1s");

    double rms = AudioResampler.ComputeRms(pcm16k);
    AssertTrue(rms > 0.30 && rms < 0.42, $"Resampled sine wave RMS in expected range ({rms:0.000})");

    byte[] wav = AudioResampler.EncodeWav16kMono(pcm16k);
    AssertEqual(44 + 32000, wav.Length, "WAV length is 44 header + 32000 PCM bytes");
    AssertEqual("RIFF", Encoding.ASCII.GetString(wav, 0, 4), "WAV RIFF header");
    AssertEqual("WAVE", Encoding.ASCII.GetString(wav, 8, 4), "WAV WAVE header");
    AssertEqual(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)), "WAV sample rate 16000");
}

// 2. VadSegmenter tests
{
    var vad = new VadSegmenter
    {
        VadThreshold = 0.004,
        SilenceDurationMs = 400,
        MaxChunkSeconds = 5
    };

    var capturedWavs = new List<byte[]>();
    vad.UtteranceReady += wav => capturedWavs.Add(wav);

    vad.PushSamples(new short[16000]);
    AssertEqual(0, capturedWavs.Count, "VAD ignores pure silence");

    short[] click = new short[3200];
    Array.Fill(click, (short)12000);
    vad.PushSamples(click);
    vad.PushSamples(new short[9600]);
    AssertEqual(0, capturedWavs.Count, "VAD ignores < 400ms transient click");

    short[] speech = new short[12800];
    for (int i = 0; i < speech.Length; i++)
        speech[i] = (short)(8000 * Math.Sin(2 * Math.PI * 300 * i / 16000.0));
    vad.PushSamples(speech);
    vad.PushSamples(new short[8000]);
    AssertEqual(1, capturedWavs.Count, "VAD emits utterance after speech + silence pause");

    // Loopback idle-flush test: speaker talks then audio stream stops delivering packets (PushSilenceMs)
    vad.PushSamples(speech);
    for (int step = 0; step < 25; step++)
        vad.PushSilenceMs(20); // 500ms >= 400ms SilenceDurationMs
    AssertEqual(2, capturedWavs.Count, "VAD flushes loopback utterance via PushSilenceMs when audio playback stops");

    // Interim live preview test + instant Flush()
    int interimCount = 0;
    vad.InterimIntervalMs = 800;
    vad.EmitInterimSnapshots = true;
    vad.InterimUtteranceReady += _ => interimCount++;
    short[] longSpeech = new short[16000]; // 1.0s
    for (int i = 0; i < longSpeech.Length; i++)
        longSpeech[i] = (short)(8000 * Math.Sin(2 * Math.PI * 300 * i / 16000.0));
    vad.PushSamples(longSpeech);
    AssertTrue(interimCount >= 1, "VAD emits live interim snapshot during continuous speech");
    vad.Flush();
    AssertEqual(3, capturedWavs.Count, "VAD Flush() emits buffered speech immediately without waiting for silence");
}

// 3. QuestionDetector & ShouldAutoAnswer tests
{
    AssertTrue(QuestionDetector.IsFillerOrNoise("Okay"), "Filler 'Okay' ignored");
    AssertTrue(QuestionDetector.IsFillerOrNoise("Sounds good."), "Filler 'Sounds good.' ignored");
    AssertEqual(string.Empty, QuestionDetector.SanitizeTranscript("[BLANK_AUDIO]"), "Sanitize removes [BLANK_AUDIO]");

    AssertTrue(QuestionDetector.LooksLikeQuestionOrPrompt("What is eventual consistency?"), "Detects question mark");
    AssertTrue(QuestionDetector.LooksLikeQuestionOrPrompt("Introduce yourself"), "Detects 'Introduce' prompt");
    AssertTrue(QuestionDetector.LooksLikeQuestionOrPrompt("Tell us about your recent backend work"), "Detects 'Tell us' prompt");
    AssertTrue(QuestionDetector.LooksLikeQuestionOrPrompt("Let us review the caching strategy for sessions"), "Detects >=7 word substantive prompt");
    AssertTrue(!QuestionDetector.LooksLikeQuestionOrPrompt("Yeah, sounds good"), "Does not trigger auto-answer on backchannel");

    var defaultSettings = new AppSettings();
    AssertTrue(QuestionDetector.ShouldAutoAnswer(TranscriptSpeaker.Meeting, "Tell us about your architecture", defaultSettings),
        "ShouldAutoAnswer triggers on Meeting prompt");
    AssertTrue(!QuestionDetector.ShouldAutoAnswer(TranscriptSpeaker.You, "Tell us about your architecture", defaultSettings),
        "ShouldAutoAnswer skips Mic when system audio is active and AutoAnswerOnMic is false");

    var soloMicSettings = new AppSettings { CaptureSystemAudio = false, CaptureMicrophone = true };
    AssertTrue(QuestionDetector.ShouldAutoAnswer(TranscriptSpeaker.You, "Explain dependency injection", soloMicSettings),
        "ShouldAutoAnswer allows Mic when testing solo without system audio");

    var allSpeechSettings = new AppSettings { AutoAnswerMode = AutoAnswerMode.AllMeetingSpeech };
    AssertTrue(QuestionDetector.ShouldAutoAnswer(TranscriptSpeaker.Meeting, "Redis cache", allSpeechSettings),
        "AllMeetingSpeech mode triggers on short non-filler phrases");
}

// 4. AiService prompt & vision prompt checks
{
    var settings = new AppSettings
    {
        AnswerStyle = AnswerStyle.InterviewStar,
        UserContext = "Senior Backend Engineer, C# and distributed systems",
        CustomSystemPrompt = "Keep code snippets in C#.",
        GeminiApiKey = "test-key"
    };

    string sysPrompt = AiService.BuildSystemPrompt(settings, null);
    AssertTrue(sysPrompt.Contains("STAR"), "System prompt includes STAR style");
    AssertTrue(sysPrompt.Contains("Senior Backend Engineer"), "System prompt includes user resume context");

    var transcript = new List<TranscriptEntry>
    {
        new() { Speaker = TranscriptSpeaker.Meeting, Text = "Tell me about a time you handled a race condition." }
    };
    string screenPrompt = AiService.BuildScreenUserPrompt(transcript, "Solve the LeetCode problem");
    AssertTrue(screenPrompt.Contains("Solve the LeetCode problem"), "Screen prompt includes custom instruction");
    AssertTrue(screenPrompt.Contains("race condition"), "Screen prompt includes recent meeting context");

    string flash25Json = System.Text.Json.JsonSerializer.Serialize(
        AiService.BuildGeminiGenerationConfig("gemini-2.5-flash", 0.0, 256, disableThinking: true));
    AssertTrue(flash25Json.Contains("\"thinkingBudget\":0"), "Gemini 2.5 Flash disables thinking budget for low latency");

    string flash20Json = System.Text.Json.JsonSerializer.Serialize(
        AiService.BuildGeminiGenerationConfig("gemini-2.0-flash", 0.0, 256, disableThinking: true));
    AssertTrue(!flash20Json.Contains("thinkingConfig"), "Gemini 2.0 Flash omits thinkingConfig cleanly");

    // Cloud Subscription credentials & parser checks
    var cloudSettings = new AppSettings { UseManagedCloudAi = true, CloudAuthToken = "", CloudPlanName = "" };
    var aiSvc = new AiService();
    AssertTrue(!aiSvc.HasSttCredentials(cloudSettings), "Cloud STT requires sign-in token");
    AssertTrue(!aiSvc.HasLlmCredentials(cloudSettings), "Cloud LLM requires sign-in token");

    cloudSettings.CloudAuthToken = "jwt.token.here";
    cloudSettings.CloudPlanName = "Owl Pro";
    AssertTrue(aiSvc.HasSttCredentials(cloudSettings), "Cloud STT enabled when signed in");
    AssertEqual("Owl Cloud (Owl Pro)", aiSvc.GetActiveLlmModelDisplay(cloudSettings), "Cloud display shows plan name");

    string sampleAccJson = """
        {
          "token": "tok_abc",
          "user": { "email": "u@example.com", "name": "U", "role": "user" },
          "subscription": { "plan_id": "pro", "plan_name": "Owl Pro", "status": "active", "current_period_end": "2027-01-01T00:00:00Z", "audio_minutes_limit": 600, "ai_requests_limit": 1500, "screen_scans_limit": 300 },
          "usage": { "audio_seconds": 120, "ai_requests": 5, "screen_scans": 2 }
        }
        """;
    var parsedAcc = CloudAuthService.ParseAccount(sampleAccJson, "");
    AssertEqual("Owl Pro", parsedAcc.PlanName, "CloudAuthService parses subscription plan");
    AssertEqual(120, parsedAcc.AudioSecondsUsed, "CloudAuthService parses monthly audio seconds");
}

// 5. ScreenLayoutService 6-part grid geometry tests
{
    var workArea = new Rect(0, 0, 1920, 1040);
    var zones = new List<ZoneBounds>();
    for (int z = 1; z <= 6; z++)
    {
        var b = ScreenLayoutService.CalculateZoneBounds(workArea, (ScreenZone)z, gap: 8);
        zones.Add(b);
        AssertTrue(b.Left >= 0 && b.Top >= 0 && b.Left + b.Width <= workArea.Width && b.Top + b.Height <= workArea.Height,
            $"Zone {z} fits cleanly inside 1920x1040 work area");
    }

    AssertTrue(zones[0].Left < zones[1].Left && zones[1].Left < zones[2].Left, "Top row zones ordered Left < Center < Right");
    AssertTrue(zones[0].Top < zones[3].Top, "Top row sits cleanly above Bottom row");
    AssertTrue(zones[0].Left + zones[0].Width <= zones[1].Left, "Top-Left and Top-Center do not overlap");
}

// 6. AnswerBlockParser tests
{
    string sampleMd = """
        ### Key Approach
        - Use **sliding window** with `O(n)` time.
        - Avoid nested loops.

        ```csharp
        int Solve(int[] nums) => nums.Length;
        ```
        """;

    var blocks = AnswerBlockParser.Parse(sampleMd);
    AssertEqual(4, blocks.Count, "AnswerBlockParser parses heading, 2 bullets, and 1 code block");
    AssertEqual(AnswerBlockKind.Heading, blocks[0].Kind, "Block 0 is Heading");
    AssertEqual(AnswerBlockKind.Bullet, blocks[1].Kind, "Block 1 is Bullet");
    AssertEqual(AnswerBlockKind.Code, blocks[3].Kind, "Block 3 is Code");
    AssertEqual("csharp", blocks[3].Language, "Code block preserves language tag");

    var inlines = AnswerBlockParser.ParseInlines("Use **sliding window** with `O(n)` time.");
    AssertTrue(inlines.Any(s => s.Kind == InlineSpanKind.Bold && s.Text == "sliding window"), "Inline parser detects bold");
    AssertTrue(inlines.Any(s => s.Kind == InlineSpanKind.Code && s.Text == "O(n)"), "Inline parser detects inline code");
}

// 7. SettingsService round-trip
{
    string tempFile = Path.Combine(Path.GetTempPath(), $"owlai_test_{Guid.NewGuid():N}.json");
    try
    {
        var svc = new SettingsService(tempFile);
        var original = new AppSettings
        {
            ExcludeFromCapture = true,
            ScreenZone = ScreenZone.TopRight,
            AutoAnswerMode = AutoAnswerMode.AllMeetingSpeech,
            LlmProvider = LlmProviderType.Groq,
            GroqApiKey = "gsk_demo_123"
        };
        svc.Save(original);

        var loaded = svc.Load();
        AssertEqual(ScreenZone.TopRight, loaded.ScreenZone, "Settings preserves ScreenZone");
        AssertEqual(AutoAnswerMode.AllMeetingSpeech, loaded.AutoAnswerMode, "Settings preserves AutoAnswerMode");
        AssertEqual(LlmProviderType.Groq, loaded.LlmProvider, "Settings preserves LlmProvider");
    }
    finally
    {
        if (File.Exists(tempFile)) File.Delete(tempFile);
    }
}

// 8. Win32Stealth + ScreenCaptureService live check on STA thread
{
    CaptureProtectionStatus? status = null;
    ScreenSnapshot? snap = null;
    Exception? staEx = null;

    var thread = new Thread(() =>
    {
        try
        {
            var win = new Window
            {
                Width = 100,
                Height = 100,
                Left = -20000,
                Top = -20000,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            win.Show();
            status = Win32Stealth.ApplyCaptureExclusion(win, true);
            win.Close();

            snap = ScreenCaptureService.CapturePrimaryScreenPng(maxWidth: 800);
        }
        catch (Exception ex)
        {
            staEx = ex;
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join(5000);

    AssertTrue(staEx is null, $"Win32 stealth & screen capture ran cleanly ({staEx?.Message})");
    AssertTrue(status is { IsProtected: true } && status.Value.AffinityValue == Win32Stealth.WDA_EXCLUDEFROMCAPTURE,
        $"Win32 GetWindowDisplayAffinity verified WDA_EXCLUDEFROMCAPTURE (0x{status?.AffinityValue:X})");
    AssertTrue(snap is { PngBytes.Length: > 100 } &&
               snap.Value.PngBytes[0] == 0x89 && snap.Value.PngBytes[1] == 0x50 &&
               snap.Value.PngBytes[2] == 0x4E && snap.Value.PngBytes[3] == 0x47,
        $"ScreenCaptureService captured valid PNG ({snap?.Width}x{snap?.Height}, {snap?.PngBytes.Length} bytes)");
}

// 9. Installer & Uninstaller end-to-end test in isolated temp directories
{
    string tempRoot = Path.Combine(Path.GetTempPath(), $"owlai_install_test_{Guid.NewGuid():N}");
    string installDir = Path.Combine(tempRoot, "Programs", "OwlAI");
    string desktopDir = Path.Combine(tempRoot, "Desktop");
    string startMenuDir = Path.Combine(tempRoot, "StartMenu");
    string payloadZipPath = Path.Combine(tempRoot, "payload.zip");

    try
    {
        Directory.CreateDirectory(tempRoot);
        string srcApp = Path.Combine(AppContext.BaseDirectory);
        string stageDir = Path.Combine(tempRoot, "stage");
        Directory.CreateDirectory(stageDir);
        File.WriteAllText(Path.Combine(stageDir, "OwlAI.exe"), "stub");
        File.WriteAllText(Path.Combine(stageDir, "OwlAI.dll"), "stub");
        ZipFile.CreateFromDirectory(stageDir, payloadZipPath);

        using var zipStream = File.OpenRead(payloadZipPath);
        var result = InstallEngine.Install(
            zipStream,
            new InstallOptions(
                InstallDir: installDir,
                CreateDesktopShortcut: true,
                CreateStartMenuShortcut: true,
                RunAtStartup: false,
                RegisterWindowsApps: false),
            desktopFolderOverride: desktopDir,
            startMenuFolderOverride: startMenuDir);

        AssertTrue(File.Exists(result.ExecutablePath), "Installer extracts OwlAI.exe into target folder");
        AssertTrue(File.Exists(result.DesktopShortcutPath), "Installer creates Desktop .lnk shortcut");
        AssertTrue(File.Exists(result.StartMenuShortcutPath), "Installer creates Start Menu .lnk shortcut");

        // Verify the compiled OwlAI-Setup.dll actually embeds OwlAI.Payload.zip
        using var embeddedStream = typeof(InstallEngine).Assembly.GetManifestResourceStream("OwlAI.Payload.zip");
        AssertTrue(embeddedStream is not null && embeddedStream.Length > 1000,
            $"Installer assembly embeds OwlAI.Payload.zip ({embeddedStream?.Length ?? 0} bytes)");

        InstallEngine.Uninstall(
            installDir,
            removeUserSettings: false,
            desktopFolderOverride: desktopDir,
            startMenuFolderOverride: startMenuDir,
            modifyRegistry: false);

        AssertTrue(!Directory.Exists(installDir), "Uninstaller removes installation directory");
        AssertTrue(!File.Exists(result.DesktopShortcutPath), "Uninstaller removes Desktop shortcut");
        AssertTrue(!Directory.Exists(Path.Combine(startMenuDir, InstallEngine.AppName)), "Uninstaller removes Start Menu folder");
    }
    finally
    {
        if (Directory.Exists(tempRoot))
            Directory.Delete(tempRoot, recursive: true);
    }
}

Console.WriteLine();
Console.WriteLine($"Summary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
