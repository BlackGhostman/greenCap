namespace GreenCap.Core.History;

public interface IEditorCommand
{
    string Description { get; }
    void Execute();
    void Undo();
}

/// <summary>
/// Gestor genérico de Deshacer / Rehacer con límite configurable de historial.
/// </summary>
public sealed class UndoRedoManager
{
    private readonly LinkedList<IEditorCommand> _undoStack = new();
    private readonly Stack<IEditorCommand> _redoStack = new();
    private readonly int _maxCapacity;

    public event EventHandler? StateChanged;

    public UndoRedoManager(int maxCapacity = 100)
    {
        _maxCapacity = Math.Max(1, maxCapacity);
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public void Execute(IEditorCommand command)
    {
        command.Execute();
        _undoStack.AddLast(command);
        while (_undoStack.Count > _maxCapacity)
        {
            var dropped = _undoStack.First!.Value;
            _undoStack.RemoveFirst();
            (dropped as IDisposable)?.Dispose();
        }
        foreach (var redoCmd in _redoStack)
        {
            (redoCmd as IDisposable)?.Dispose();
        }
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;

        var cmd = _undoStack.Last!.Value;
        _undoStack.RemoveLast();
        cmd.Undo();
        _redoStack.Push(cmd);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;

        var cmd = _redoStack.Pop();
        cmd.Execute();
        _undoStack.AddLast(cmd);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        foreach (var cmd in _undoStack)
        {
            (cmd as IDisposable)?.Dispose();
        }
        foreach (var cmd in _redoStack)
        {
            (cmd as IDisposable)?.Dispose();
        }
        _undoStack.Clear();
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
