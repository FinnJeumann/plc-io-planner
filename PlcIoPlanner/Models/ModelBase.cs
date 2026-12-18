using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PlcIoPlanner.Models;

/// <summary>
/// Base class for model objects the UI binds to directly.
/// Calling <see cref="Set"/> in a property setter tells WPF the value changed,
/// so bound controls (e.g. a tree node's name) update on their own.
/// </summary>
public abstract class ModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Tells bound controls that a (usually computed) property changed.</summary>
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
