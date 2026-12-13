using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OwlAI.Models;

public enum TranscriptSpeaker
{
    Meeting,
    You,
    System
}

public sealed class TranscriptEntry : INotifyPropertyChanged
{
    private string _text = string.Empty;
    private bool _isInterim;
    private bool _isQuestion;

    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public TranscriptSpeaker Speaker { get; init; }

    public string Text
    {
        get => _text;
        set
        {
            if (_text != value)
            {
                _text = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsInterim
    {
        get => _isInterim;
        set
        {
            if (_isInterim != value)
            {
                _isInterim = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SpeakerLabel));
            }
        }
    }

    public bool IsQuestion
    {
        get => _isQuestion;
        set
        {
            if (_isQuestion != value)
            {
                _isQuestion = value;
                OnPropertyChanged();
            }
        }
    }

    public string SpeakerLabel => Speaker switch
    {
        TranscriptSpeaker.Meeting => IsInterim ? "Meeting (live...)" : "Meeting",
        TranscriptSpeaker.You => IsInterim ? "You (live...)" : "You",
        _ => "System"
    };

    public string TimeLabel => Timestamp.ToString("HH:mm:ss");

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
