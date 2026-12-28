using System.Windows.Input;

namespace AndroidMirror.Controls;

/// <summary>Comando simple para enlazar clics desde plantillas (DataTemplate) a código.</summary>
public sealed class RelayCommand(Action<object?> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run(parameter);
}
