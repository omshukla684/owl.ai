using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using OwlAI.Models;
using OwlAI.Services;

namespace OwlAI.Views;

public sealed record CardActionRequest(AiAnswerEntry Entry, string Action, string? Instruction = null);

public partial class AnswerCardControl : UserControl
{
    public static event Action<CardActionRequest>? CardActionRequested;

    private AiAnswerEntry? _entry;

    public AnswerCardControl()
    {
        InitializeComponent();
        DataContextChanged += AnswerCardControl_DataContextChanged;
    }

    private void AnswerCardControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_entry is not null)
            _entry.PropertyChanged -= Entry_PropertyChanged;

        _entry = DataContext as AiAnswerEntry;
        if (_entry is not null)
        {
            _entry.PropertyChanged += Entry_PropertyChanged;
            RefreshAll();
        }
    }

    private void Entry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshAll);
            return;
        }

        if (e.PropertyName is nameof(AiAnswerEntry.Answer) or nameof(AiAnswerEntry.IsRawSelectMode))
        {
            RenderBody();
        }
        else
        {
            RefreshHeaderAndMeta();
        }
    }

    private void RefreshAll()
    {
        RefreshHeaderAndMeta();
        RenderBody();
    }

    private void RefreshHeaderAndMeta()
    {
        if (_entry is null) return;

        QuestionTitle.Text = _entry.QuestionContext;
        SourceBadgeText.Text = _entry.SourceTag;
        SourceBadgeBorder.Background = _entry.IsScreenAnalysis
            ? new SolidColorBrush(Color.FromArgb(0x33, 0xA7, 0x8B, 0xFA))
            : new SolidColorBrush(Color.FromArgb(0x26, 0x38, 0xBD, 0xF8));

        StatusText.Text = _entry.StatusBadge;
        StatusText.Foreground = _entry.StatusBadge == "Error"
            ? (Brush)FindResource("AccentRed")
            : (Brush)FindResource("AccentGreen");
        MetaText.Text = _entry.MetaLabel;

        CardBody.Visibility = _entry.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseGlyph.Text = _entry.IsCollapsed ? ">" : "v";

        PinButtonText.Text = _entry.IsPinned ? "Pinned" : "Pin";
        PinButtonText.Foreground = _entry.IsPinned
            ? (Brush)FindResource("AccentAmber")
            : (Brush)FindResource("TextPrimary");
        CardBorder.BorderBrush = _entry.IsPinned
            ? new SolidColorBrush(Color.FromArgb(0x88, 0xFB, 0xBF, 0x24))
            : new SolidColorBrush(Color.FromArgb(0x38, 0x60, 0xA5, 0xFA));

        RawToggleText.Text = _entry.IsRawSelectMode ? "Rich" : "Select";
    }

    private void RenderBody()
    {
        if (_entry is null) return;

        if (_entry.IsRawSelectMode)
        {
            RichBlocksHost.Visibility = Visibility.Collapsed;
            RawAnswerBox.Visibility = Visibility.Visible;
            RawAnswerBox.Text = _entry.Answer;
            return;
        }

        RawAnswerBox.Visibility = Visibility.Collapsed;
        RichBlocksHost.Visibility = Visibility.Visible;
        RichBlocksHost.Children.Clear();

        if (string.IsNullOrWhiteSpace(_entry.Answer))
        {
            RichBlocksHost.Children.Add(new TextBlock
            {
                Text = _entry.IsStreaming ? "Thinking..." : string.Empty,
                Foreground = (Brush)FindResource("TextSecondary"),
                FontSize = 13
            });
            return;
        }

        var blocks = AnswerBlockParser.Parse(_entry.Answer);
        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case AnswerBlockKind.Heading:
                    RichBlocksHost.Children.Add(CreateHeadingElement(block.Text));
                    break;
                case AnswerBlockKind.Bullet:
                    RichBlocksHost.Children.Add(CreateBulletElement(block.Text));
                    break;
                case AnswerBlockKind.Code:
                    RichBlocksHost.Children.Add(CreateCodeBlockElement(block.Text, block.Language));
                    break;
                default:
                    RichBlocksHost.Children.Add(CreateParagraphElement(block.Text));
                    break;
            }
        }
    }

    private UIElement CreateHeadingElement(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentBlue"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4)
        };
        return tb;
    }

    private UIElement CreateParagraphElement(string text)
    {
        var tb = CreateFormattedTextBlock(text, 13.2);
        tb.Margin = new Thickness(0, 0, 0, 5);
        return MakeClickableLineWrapper(tb, text);
    }

    private UIElement CreateBulletElement(string text)
    {
        var grid = new Grid { Margin = new Thickness(2, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new TextBlock
        {
            Text = "•",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentBlue"),
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetColumn(dot, 0);

        var content = CreateFormattedTextBlock(text, 13.2);
        Grid.SetColumn(content, 1);

        grid.Children.Add(dot);
        grid.Children.Add(content);

        return MakeClickableLineWrapper(grid, text);
    }

    private UIElement MakeClickableLineWrapper(UIElement child, string copyText)
    {
        var border = new Border
        {
            Child = child,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(4, 2, 4, 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = "Click to copy this point"
        };

        border.MouseEnter += (_, _) => border.Background = new SolidColorBrush(Color.FromArgb(0x18, 0x38, 0xBD, 0xF8));
        border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        border.MouseLeftButtonUp += (_, _) =>
        {
            Clipboard.SetText(copyText);
            StatusText.Text = "Copied line";
        };
        return border;
    }

    private TextBlock CreateFormattedTextBlock(string text, double fontSize)
    {
        var tb = new TextBlock
        {
            FontSize = fontSize,
            LineHeight = 19.5,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap
        };

        foreach (var span in AnswerBlockParser.ParseInlines(text))
        {
            switch (span.Kind)
            {
                case InlineSpanKind.Bold:
                    tb.Inlines.Add(new Run(span.Text)
                    {
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White
                    });
                    break;
                case InlineSpanKind.Code:
                    tb.Inlines.Add(new Run($" {span.Text} ")
                    {
                        FontFamily = new FontFamily("Consolas"),
                        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x33, 0x41, 0x55)),
                        Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC))
                    });
                    break;
                default:
                    tb.Inlines.Add(new Run(span.Text));
                    break;
            }
        }

        return tb;
    }

    private UIElement CreateCodeBlockElement(string code, string? language)
    {
        var container = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x09, 0x0D, 0x16)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x64, 0x74, 0x8B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 8),
            Margin = new Thickness(0, 4, 0, 7)
        };

        var stack = new StackPanel();
        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };

        var langText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(language) ? "code" : language.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentBlue"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(langText, Dock.Left);

        var copyBtnText = new TextBlock { Text = "Copy Code" };
        var copyCodeBtn = new Button
        {
            Content = copyBtnText,
            Style = (Style)FindResource("HudPillButton"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 10.5,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(copyCodeBtn, Dock.Right);
        copyCodeBtn.Click += async (_, _) =>
        {
            Clipboard.SetText(code);
            copyBtnText.Text = "Copied!";
            await Task.Delay(1400);
            copyBtnText.Text = "Copy Code";
        };

        topBar.Children.Add(langText);
        topBar.Children.Add(copyCodeBtn);

        var codeBox = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.2,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0)
        };

        stack.Children.Add(topBar);
        stack.Children.Add(codeBox);
        container.Child = stack;
        return container;
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null) _entry.IsCollapsed = !_entry.IsCollapsed;
    }

    private void QuestionTitle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_entry is not null) _entry.IsCollapsed = !_entry.IsCollapsed;
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is null) return;
        _entry.IsPinned = !_entry.IsPinned;
        CardActionRequested?.Invoke(new CardActionRequest(_entry, "Pin"));
    }

    private void RawToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null) _entry.IsRawSelectMode = !_entry.IsRawSelectMode;
    }

    private void DismissButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null)
            CardActionRequested?.Invoke(new CardActionRequest(_entry, "Dismiss"));
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is null || string.IsNullOrWhiteSpace(_entry.Answer)) return;
        Clipboard.SetText(_entry.Answer);
        CopyButtonText.Text = "Copied!";
        await Task.Delay(1400);
        CopyButtonText.Text = "Copy";
    }

    private void ShorterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null)
            CardActionRequested?.Invoke(new CardActionRequest(_entry, "Refine", "Make this answer much shorter: 3 crisp bullet points I can say in 15 seconds."));
    }

    private void DeeperButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null)
            CardActionRequested?.Invoke(new CardActionRequest(_entry, "Refine", "Expand on this answer with deeper technical trade-offs, edge cases, and examples."));
    }

    private void CodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null)
            CardActionRequested?.Invoke(new CardActionRequest(_entry, "Refine", "Provide complete, clean, production-ready code with time and space complexity."));
    }

    private void RegenerateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entry is not null)
            CardActionRequested?.Invoke(new CardActionRequest(_entry, "Regenerate"));
    }

    private void FollowUpToggle_Click(object sender, RoutedEventArgs e)
    {
        InlineFollowUpRow.Visibility = InlineFollowUpRow.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (InlineFollowUpRow.Visibility == Visibility.Visible)
            InlineFollowUpBox.Focus();
    }

    private void InlineFollowUpBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SendInlineFollowUp();
        }
    }

    private void SendInlineFollowUp_Click(object sender, RoutedEventArgs e) => SendInlineFollowUp();

    private void SendInlineFollowUp()
    {
        if (_entry is null) return;
        string text = InlineFollowUpBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        InlineFollowUpBox.Clear();
        InlineFollowUpRow.Visibility = Visibility.Collapsed;
        CardActionRequested?.Invoke(new CardActionRequest(_entry, "FollowUp", text));
    }
}

