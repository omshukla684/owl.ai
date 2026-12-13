using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OwlAI.Models;

public sealed class AiAnswerEntry : INotifyPropertyChanged
{
    private string _answer = string.Empty;
    private bool _isStreaming;
    private long _elapsedMs;
    private string _statusBadge = "Thinking...";
    private bool _isCollapsed;
    private bool _isPinned;
    private bool _isRawSelectMode;

    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public string QuestionContext { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public bool IsScreenAnalysis { get; init; }
    public byte[]? CapturedScreenPng { get; init; }

    public string Answer
    {
        get => _answer;
        set
        {
            if (_answer != value)
            {
                _answer = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        set
        {
            if (_isStreaming != value)
            {
                _isStreaming = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MetaLabel));
            }
        }
    }

    public long ElapsedMs
    {
        get => _elapsedMs;
        set
        {
            if (_elapsedMs != value)
            {
                _elapsedMs = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MetaLabel));
            }
        }
    }

    public string StatusBadge
    {
        get => _statusBadge;
        set
        {
            if (_statusBadge != value)
            {
                _statusBadge = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (_isCollapsed != value)
            {
                _isCollapsed = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned != value)
            {
                _isPinned = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsRawSelectMode
    {
        get => _isRawSelectMode;
        set
        {
            if (_isRawSelectMode != value)
            {
                _isRawSelectMode = value;
                OnPropertyChanged();
            }
        }
    }

    public string SourceTag => IsScreenAnalysis ? "SCREEN" : "AUDIO";

    public string MetaLabel => IsStreaming
        ? $"{ModelName} · streaming"
        : $"{ModelName} · {ElapsedMs}ms · {Timestamp:HH:mm:ss}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
