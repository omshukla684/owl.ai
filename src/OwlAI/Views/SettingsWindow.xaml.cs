using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OwlAI.Models;
using OwlAI.Native;
using OwlAI.Services;

namespace OwlAI.Views;

public partial class SettingsWindow : Window
{
    private readonly AiService _aiService;
    private readonly CloudAuthService _cloudAuth = new();
    public AppSettings UpdatedSettings { get; private set; }

    public SettingsWindow(AppSettings current, AiService aiService, int initialTabIndex = 0)
    {
        InitializeComponent();
        _aiService = aiService;
        UpdatedSettings = CloneSettings(current);

        SttProviderCombo.ItemsSource = Enum.GetValues<SttProviderType>();
        LlmProviderCombo.ItemsSource = Enum.GetValues<LlmProviderType>();
        AutoAnswerModeCombo.ItemsSource = Enum.GetValues<AutoAnswerMode>();
        AnswerStyleCombo.ItemsSource = Enum.GetValues<AnswerStyle>();
        ScreenZoneCombo.ItemsSource = Enum.GetValues<ScreenZone>();

        LoadIntoUi(UpdatedSettings);
        SettingsTabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, SettingsTabs.Items.Count - 1);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Protect Settings dialog from screen sharing as well.
        Win32Stealth.ApplyCaptureExclusion(this, UpdatedSettings.ExcludeFromCapture);
        Win32Stealth.SetHideFromAltTabAndTaskbar(this, UpdatedSettings.HideFromTaskbarAndAltTab);
    }

    private void LoadIntoUi(AppSettings s)
    {
        UseManagedCloudCheck.IsChecked = s.UseManagedCloudAi;
        CloudServerUrlBox.Text = s.CloudServerUrl;
        CloudPortalUrlBox.Text = s.CloudPortalUrl;
        CloudEmailBox.Text = s.CloudUserEmail;
        RefreshAccountSummaryUi(s);

        SttProviderCombo.SelectedItem = s.SttProvider;
        LlmProviderCombo.SelectedItem = s.LlmProvider;

        GeminiKeyBox.Text = s.GeminiApiKey;
        GeminiModelBox.Text = s.GeminiLlmModel;

        GroqKeyBox.Text = s.GroqApiKey;
        GroqLlmModelBox.Text = s.GroqLlmModel;
        GroqSttModelBox.Text = s.GroqSttModel;

        OpenAiKeyBox.Text = s.OpenAiApiKey;
        OpenAiLlmModelBox.Text = s.OpenAiLlmModel;
        OpenAiSttModelBox.Text = s.OpenAiSttModel;

        OpenRouterKeyBox.Text = s.OpenRouterApiKey;
        OpenRouterModelBox.Text = s.OpenRouterModel;

        CustomLlmUrlBox.Text = s.CustomLlmUrl;
        CustomLlmModelBox.Text = s.CustomLlmModel;

        CaptureSystemCheck.IsChecked = s.CaptureSystemAudio;
        CaptureMicCheck.IsChecked = s.CaptureMicrophone;
        AutoAnswerOnMicCheck.IsChecked = s.AutoAnswerOnMic;
        LiveInterimCheck.IsChecked = s.LiveInterimTranscript;
        FastLowLatencyCheck.IsChecked = s.FastLowLatencyMode;
        VadSlider.Value = s.VadThreshold;
        VadValueText.Text = s.VadThreshold.ToString("0.000");
        SilenceSlider.Value = s.SilenceDurationMs;
        SilenceValueText.Text = $"{s.SilenceDurationMs} ms";
        LanguageBox.Text = s.MeetingLanguage;
        AutoAnswerCheck.IsChecked = s.AutoAnswerEnabled;
        AutoAnswerModeCombo.SelectedItem = s.AutoAnswerMode;
        AnswerStyleCombo.SelectedItem = s.AnswerStyle;

        UserContextBox.Text = s.UserContext;
        CustomPromptBox.Text = s.CustomSystemPrompt;

        ExcludeCaptureCheck.IsChecked = s.ExcludeFromCapture;
        HideTaskbarCheck.IsChecked = s.HideFromTaskbarAndAltTab;
        AlwaysOnTopCheck.IsChecked = s.AlwaysOnTop;
        ScreenZoneCombo.SelectedItem = s.ScreenZone;
    }

    private void ReadFromUiInto(AppSettings s)
    {
        s.UseManagedCloudAi = UseManagedCloudCheck.IsChecked == true;
        s.CloudServerUrl = string.IsNullOrWhiteSpace(CloudServerUrlBox.Text) ? "http://localhost:4000" : CloudServerUrlBox.Text.Trim();
        s.CloudPortalUrl = string.IsNullOrWhiteSpace(CloudPortalUrlBox.Text) ? "http://localhost:5173" : CloudPortalUrlBox.Text.Trim();

        if (SttProviderCombo.SelectedItem is SttProviderType stt)
            s.SttProvider = stt;
        if (LlmProviderCombo.SelectedItem is LlmProviderType llm)
            s.LlmProvider = llm;

        s.GeminiApiKey = GeminiKeyBox.Text.Trim();
        s.GeminiSttModel = string.IsNullOrWhiteSpace(GeminiModelBox.Text) ? "gemini-2.5-flash" : GeminiModelBox.Text.Trim();
        s.GeminiLlmModel = s.GeminiSttModel;

        s.GroqApiKey = GroqKeyBox.Text.Trim();
        s.GroqLlmModel = string.IsNullOrWhiteSpace(GroqLlmModelBox.Text) ? "llama-3.3-70b-versatile" : GroqLlmModelBox.Text.Trim();
        s.GroqSttModel = string.IsNullOrWhiteSpace(GroqSttModelBox.Text) ? "whisper-large-v3-turbo" : GroqSttModelBox.Text.Trim();

        s.OpenAiApiKey = OpenAiKeyBox.Text.Trim();
        s.OpenAiLlmModel = string.IsNullOrWhiteSpace(OpenAiLlmModelBox.Text) ? "gpt-4o-mini" : OpenAiLlmModelBox.Text.Trim();
        s.OpenAiSttModel = string.IsNullOrWhiteSpace(OpenAiSttModelBox.Text) ? "whisper-1" : OpenAiSttModelBox.Text.Trim();

        s.OpenRouterApiKey = OpenRouterKeyBox.Text.Trim();
        s.OpenRouterModel = string.IsNullOrWhiteSpace(OpenRouterModelBox.Text) ? "openai/gpt-4o-mini" : OpenRouterModelBox.Text.Trim();

        s.CustomLlmUrl = string.IsNullOrWhiteSpace(CustomLlmUrlBox.Text) ? "http://localhost:11434/v1" : CustomLlmUrlBox.Text.Trim();
        s.CustomLlmModel = string.IsNullOrWhiteSpace(CustomLlmModelBox.Text) ? "llama3.2" : CustomLlmModelBox.Text.Trim();

        s.CaptureSystemAudio = CaptureSystemCheck.IsChecked == true;
        s.CaptureMicrophone = CaptureMicCheck.IsChecked == true;
        s.AutoAnswerOnMic = AutoAnswerOnMicCheck.IsChecked == true;
        s.LiveInterimTranscript = LiveInterimCheck.IsChecked == true;
        s.FastLowLatencyMode = FastLowLatencyCheck.IsChecked == true;
        s.VadThreshold = VadSlider.Value;
        s.SilenceDurationMs = (int)Math.Round(SilenceSlider.Value);
        s.MeetingLanguage = string.IsNullOrWhiteSpace(LanguageBox.Text) ? "en" : LanguageBox.Text.Trim();
        s.AutoAnswerEnabled = AutoAnswerCheck.IsChecked == true;
        if (AutoAnswerModeCombo.SelectedItem is AutoAnswerMode mode)
            s.AutoAnswerMode = mode;
        if (AnswerStyleCombo.SelectedItem is AnswerStyle style)
            s.AnswerStyle = style;

        s.UserContext = UserContextBox.Text;
        s.CustomSystemPrompt = CustomPromptBox.Text;

        s.ExcludeFromCapture = ExcludeCaptureCheck.IsChecked == true;
        s.HideFromTaskbarAndAltTab = HideTaskbarCheck.IsChecked == true;
        s.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true;
        if (ScreenZoneCombo.SelectedItem is ScreenZone zone)
            s.ScreenZone = zone;
    }

    private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        var temp = CloneSettings(UpdatedSettings);
        ReadFromUiInto(temp);

        TestConnectionButton.IsEnabled = false;
        TestConnectionResult.Foreground = (Brush)FindResource("TextSecondary");
        TestConnectionResult.Text = $"Testing {temp.LlmProvider}...";

        try
        {
            string reply = await _aiService.TestConnectionAsync(temp, CancellationToken.None);
            TestConnectionResult.Foreground = (Brush)FindResource("AccentGreen");
            TestConnectionResult.Text = string.IsNullOrWhiteSpace(reply) ? "Connected (empty reply)." : reply;
        }
        catch (Exception ex)
        {
            TestConnectionResult.Foreground = (Brush)FindResource("AccentRed");
            TestConnectionResult.Text = ex.Message;
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void VerifyStealthButton_Click(object sender, RoutedEventArgs e)
    {
        bool wantExclude = ExcludeCaptureCheck.IsChecked == true;
        var status = Win32Stealth.ApplyCaptureExclusion(this, wantExclude);
        StealthVerifyResult.Foreground = (Brush)FindResource(status.IsProtected ? "AccentGreen" : "AccentAmber");
        StealthVerifyResult.Text = status.Description;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
    }

    private void VadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VadValueText is not null)
            VadValueText.Text = e.NewValue.ToString("0.000");
    }

    private void SilenceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SilenceValueText is not null)
            SilenceValueText.Text = $"{Math.Round(e.NewValue)} ms";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ReadFromUiInto(UpdatedSettings);
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void RefreshAccountSummaryUi(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.CloudAuthToken))
        {
            AccountPlanHeader.Text = "Not signed in";
            AccountPlanHeader.Foreground = (Brush)FindResource("AccentAmber");
            AccountUsageSummary.Text = "Sign in or create a 14-day free trial account to use Owl AI Cloud.";
        }
        else
        {
            AccountPlanHeader.Text = $"{s.CloudPlanName} ({s.CloudSubscriptionStatus})";
            AccountPlanHeader.Foreground = (Brush)FindResource("AccentGreen");
            AccountUsageSummary.Text = $"Signed in as {s.CloudUserEmail}";
        }
    }

    private void ApplyCloudAccountResult(CloudAccountInfo info)
    {
        UpdatedSettings.CloudAuthToken = info.Token;
        UpdatedSettings.CloudUserEmail = info.Email;
        UpdatedSettings.CloudPlanName = info.PlanName;
        UpdatedSettings.CloudSubscriptionStatus = info.Status;
        UpdatedSettings.UseManagedCloudAi = UseManagedCloudCheck.IsChecked == true;
        UpdatedSettings.CloudServerUrl = string.IsNullOrWhiteSpace(CloudServerUrlBox.Text) ? "http://localhost:4000" : CloudServerUrlBox.Text.Trim();

        AccountPlanHeader.Text = $"{info.PlanName} ({info.Status.ToUpperInvariant()})";
        AccountPlanHeader.Foreground = (Brush)FindResource("AccentGreen");

        string audioLim = info.AudioMinutesLimit < 0 ? "Unlimited" : $"{info.AudioMinutesLimit}m";
        string aiLim = info.AiRequestsLimit < 0 ? "Unlimited" : $"{info.AiRequestsLimit}";
        string scanLim = info.ScreenScansLimit < 0 ? "Unlimited" : $"{info.ScreenScansLimit}";
        AccountUsageSummary.Text = $"{info.Email} · Audio: {info.AudioSecondsUsed / 60}m/{audioLim} · AI: {info.AiRequestsUsed}/{aiLim} · Scans: {info.ScreenScansUsed}/{scanLim}";
    }

    private async void CloudLoginButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CloudActionStatus.Foreground = (Brush)FindResource("TextSecondary");
            CloudActionStatus.Text = "Signing in...";
            var info = await _cloudAuth.LoginAsync(CloudServerUrlBox.Text.Trim(), CloudEmailBox.Text.Trim(), CloudPasswordBox.Password);
            ApplyCloudAccountResult(info);
            CloudActionStatus.Foreground = (Brush)FindResource("AccentGreen");
            CloudActionStatus.Text = $"Signed in to {info.PlanName}. Click Save & Apply to use immediately.";
        }
        catch (Exception ex)
        {
            CloudActionStatus.Foreground = (Brush)FindResource("AccentRed");
            CloudActionStatus.Text = ex.Message;
        }
    }

    private async void CloudRegisterButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CloudActionStatus.Foreground = (Brush)FindResource("TextSecondary");
            CloudActionStatus.Text = "Creating 14-day trial account...";
            string email = CloudEmailBox.Text.Trim();
            string name = email.Contains('@') ? email.Split('@')[0] : "User";
            var info = await _cloudAuth.RegisterAsync(CloudServerUrlBox.Text.Trim(), email, name, CloudPasswordBox.Password);
            ApplyCloudAccountResult(info);
            CloudActionStatus.Foreground = (Brush)FindResource("AccentGreen");
            CloudActionStatus.Text = "Account created with 14-day Free Trial! Click Save & Apply.";
        }
        catch (Exception ex)
        {
            CloudActionStatus.Foreground = (Brush)FindResource("AccentRed");
            CloudActionStatus.Text = ex.Message;
        }
    }

    private async void CloudRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(UpdatedSettings.CloudAuthToken))
        {
            CloudActionStatus.Text = "Sign in first.";
            return;
        }
        try
        {
            var info = await _cloudAuth.GetAccountAsync(CloudServerUrlBox.Text.Trim(), UpdatedSettings.CloudAuthToken);
            ApplyCloudAccountResult(info);
            CloudActionStatus.Foreground = (Brush)FindResource("AccentGreen");
            CloudActionStatus.Text = "Subscription & usage refreshed.";
        }
        catch (Exception ex)
        {
            CloudActionStatus.Foreground = (Brush)FindResource("AccentRed");
            CloudActionStatus.Text = ex.Message;
        }
    }

    private void CloudLogoutButton_Click(object sender, RoutedEventArgs e)
    {
        UpdatedSettings.CloudAuthToken = string.Empty;
        UpdatedSettings.CloudPlanName = string.Empty;
        UpdatedSettings.CloudSubscriptionStatus = string.Empty;
        CloudPasswordBox.Clear();
        RefreshAccountSummaryUi(UpdatedSettings);
        CloudActionStatus.Text = "Signed out.";
    }

    private async void RedeemLicenseButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(UpdatedSettings.CloudAuthToken))
        {
            CloudActionStatus.Foreground = (Brush)FindResource("AccentRed");
            CloudActionStatus.Text = "Sign in first before redeeming a license key.";
            return;
        }
        try
        {
            var info = await _cloudAuth.RedeemLicenseAsync(CloudServerUrlBox.Text.Trim(), UpdatedSettings.CloudAuthToken, LicenseKeyBox.Text.Trim());
            ApplyCloudAccountResult(info);
            LicenseKeyBox.Clear();
            CloudActionStatus.Foreground = (Brush)FindResource("AccentGreen");
            CloudActionStatus.Text = $"License activated! Plan is now {info.PlanName}.";
        }
        catch (Exception ex)
        {
            CloudActionStatus.Foreground = (Brush)FindResource("AccentRed");
            CloudActionStatus.Text = ex.Message;
        }
    }

    private void OpenPortalButton_Click(object sender, RoutedEventArgs e)
    {
        string url = string.IsNullOrWhiteSpace(CloudPortalUrlBox.Text) ? "http://localhost:5173" : CloudPortalUrlBox.Text.Trim();
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static AppSettings CloneSettings(AppSettings s) => new()
    {
        UseManagedCloudAi = s.UseManagedCloudAi,
        CloudServerUrl = s.CloudServerUrl,
        CloudPortalUrl = s.CloudPortalUrl,
        CloudAuthToken = s.CloudAuthToken,
        CloudUserEmail = s.CloudUserEmail,
        CloudPlanName = s.CloudPlanName,
        CloudSubscriptionStatus = s.CloudSubscriptionStatus,
        ExcludeFromCapture = s.ExcludeFromCapture,
        HideFromTaskbarAndAltTab = s.HideFromTaskbarAndAltTab,
        AlwaysOnTop = s.AlwaysOnTop,
        WindowOpacity = s.WindowOpacity,
        WindowLeft = s.WindowLeft,
        WindowTop = s.WindowTop,
        WindowWidth = s.WindowWidth,
        WindowHeight = s.WindowHeight,
        ScreenZone = s.ScreenZone,
        CaptureSystemAudio = s.CaptureSystemAudio,
        CaptureMicrophone = s.CaptureMicrophone,
        AutoAnswerOnMic = s.AutoAnswerOnMic,
        LiveInterimTranscript = s.LiveInterimTranscript,
        FastLowLatencyMode = s.FastLowLatencyMode,
        VadThreshold = s.VadThreshold,
        SilenceDurationMs = s.SilenceDurationMs,
        MaxChunkSeconds = s.MaxChunkSeconds,
        SttProvider = s.SttProvider,
        LlmProvider = s.LlmProvider,
        GeminiApiKey = s.GeminiApiKey,
        GeminiSttModel = s.GeminiSttModel,
        GeminiLlmModel = s.GeminiLlmModel,
        GroqApiKey = s.GroqApiKey,
        GroqSttModel = s.GroqSttModel,
        GroqLlmModel = s.GroqLlmModel,
        OpenAiApiKey = s.OpenAiApiKey,
        OpenAiSttModel = s.OpenAiSttModel,
        OpenAiLlmModel = s.OpenAiLlmModel,
        OpenRouterApiKey = s.OpenRouterApiKey,
        OpenRouterModel = s.OpenRouterModel,
        CustomSttUrl = s.CustomSttUrl,
        CustomSttApiKey = s.CustomSttApiKey,
        CustomSttModel = s.CustomSttModel,
        CustomLlmUrl = s.CustomLlmUrl,
        CustomLlmApiKey = s.CustomLlmApiKey,
        CustomLlmModel = s.CustomLlmModel,
        AutoAnswerEnabled = s.AutoAnswerEnabled,
        AutoAnswerMode = s.AutoAnswerMode,
        AutoAnswerCooldownMs = s.AutoAnswerCooldownMs,
        AnswerStyle = s.AnswerStyle,
        MeetingLanguage = s.MeetingLanguage,
        UserContext = s.UserContext,
        CustomSystemPrompt = s.CustomSystemPrompt
    };
}
