using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DynamicNetworkProj.Shared.ViewModels;

/// <summary>
/// Minimal MVVM base class. Views subscribe to <see cref="PropertyChanged"/> and redraw when it fires
/// (in Blazor the page calls StateHasChanged; in XAML the binding engine does it automatically).
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raises PropertyChanged. An empty name means "everything may have changed".</summary>
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Sets a backing field and raises PropertyChanged if the value actually changed.</summary>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
