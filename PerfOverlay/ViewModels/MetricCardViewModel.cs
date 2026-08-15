using System.Windows;
using System.Windows.Media;

namespace PerfOverlay.ViewModels;

/// <summary>单张监控卡片的视图模型。</summary>
public sealed class MetricCardViewModel : ObservableObject
{
    public string Title { get; init; } = "";
    public Brush AccentBrush { get; init; } = Brushes.White;

    private string _value = "--";
    public string Value { get => _value; set => SetProperty(ref _value, value); }

    private string _subValue = "";
    public string SubValue { get => _subValue; set => SetProperty(ref _subValue, value); }

    private bool _showSubValue = true;
    public bool ShowSubValue
    {
        get => _showSubValue;
        set
        {
            if (SetProperty(ref _showSubValue, value))
                OnPropertyChanged(nameof(SubValueVisibility));
        }
    }

    public Visibility SubValueVisibility => ShowSubValue ? Visibility.Visible : Visibility.Collapsed;

    private double _progress;
    public double Progress { get => _progress; set => SetProperty(ref _progress, value); }

    private bool _showProgress;
    public bool ShowProgress
    {
        get => _showProgress;
        set
        {
            if (SetProperty(ref _showProgress, value))
                OnPropertyChanged(nameof(ProgressVisibility));
        }
    }

    public Visibility ProgressVisibility => ShowProgress ? Visibility.Visible : Visibility.Collapsed;

    private bool _isVisible = true;
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value))
                OnPropertyChanged(nameof(Visibility));
        }
    }

    public Visibility Visibility => IsVisible ? Visibility.Visible : Visibility.Collapsed;
}
