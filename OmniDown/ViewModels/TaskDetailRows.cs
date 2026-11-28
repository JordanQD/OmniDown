using Microsoft.UI.Xaml;
using System.Collections.Generic;
using System.ComponentModel;

namespace OmniDown.ViewModels;

public sealed class TaskDetailFileRow(string name, string details, double progress, Visibility progressVisibility,
    int index = 0, string priority = "", Visibility priorityVisibility = Visibility.Collapsed) : INotifyPropertyChanged
{
    private string _details = details;
    private double _progress = progress;
    private Visibility _progressVisibility = progressVisibility;
    private string _priority = priority;
    private Visibility _priorityVisibility = priorityVisibility;

    public string Name { get; } = name;
    public int Index { get; } = index;
    public string Details => _details;
    public double Progress => _progress;
    public Visibility ProgressVisibility => _progressVisibility;
    public string Priority => _priority;
    public Visibility PriorityVisibility => _priorityVisibility;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal bool TryUpdate(TaskDetailFileRow updated)
    {
        if (Index != updated.Index || Name != updated.Name)
        {
            return false;
        }

        SetProperty(ref _details, updated.Details, nameof(Details));
        SetProperty(ref _progress, updated.Progress, nameof(Progress));
        SetProperty(ref _progressVisibility, updated.ProgressVisibility, nameof(ProgressVisibility));
        SetProperty(ref _priority, updated.Priority, nameof(Priority));
        SetProperty(ref _priorityVisibility, updated.PriorityVisibility, nameof(PriorityVisibility));
        return true;
    }

    private void SetProperty<T>(ref T field, T value, string propertyName)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

public sealed record TaskDetailSourceRow(string FileIndex, string Url, string Status, Visibility StatusVisibility);

public sealed record TaskDetailBtRow(string Title, string Details);
