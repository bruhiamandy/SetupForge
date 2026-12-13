using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Forge.Core;

namespace Forge.App;

internal sealed class EditorDocument : ObservableObject
{
    private sealed record Change(Action Apply, Action Revert, long Revision, object? Group);
    private readonly Stack<Change> undo = [];
    private readonly Stack<Change> redo = [];
    private long revision;
    private long savedRevision;
    private bool unsavedProject;

    internal SetupProject? Project { get; private set; }
    internal string? FilePath { get; private set; }
    internal bool IsDirty => Project is not null && (unsavedProject || savedRevision != ActiveRevision);
    internal string Folder => FilePath is null ? Directory.GetCurrentDirectory() : Path.GetDirectoryName(FilePath)!;
    internal RelayCommand UndoCommand { get; }
    internal RelayCommand RedoCommand { get; }
    internal event Action? StateChanged;
    internal event Action? HistoryApplied;
    private long ActiveRevision => undo.TryPeek(out var change) ? change.Revision : 0;

    internal EditorDocument()
    {
        UndoCommand = new(Undo, () => undo.Count != 0);
        RedoCommand = new(Redo, () => redo.Count != 0);
    }

    internal void Open(SetupProject project, string? path)
    {
        Project = project;
        FilePath = path;
        unsavedProject = path is null;
        undo.Clear();
        redo.Clear();
        savedRevision = 0;
        Notify();
    }

    internal async Task SaveAsync(string path)
    {
        var project = Project!;
        long writtenRevision = ActiveRevision;
        string snapshot = ProjectFile.Serialize(project);
        await Task.Run(() => ProjectFile.SaveSnapshot(path, snapshot));

        if (ReferenceEquals(Project, project))
        {
            FilePath = path;
            unsavedProject = false;
            savedRevision = writtenRevision;
            Notify();
        }
    }

    internal void Apply(Action apply, Action revert, object? group = null)
    {
        if (group is not null && ActiveRevision != savedRevision && undo.TryPeek(out var current)
            && ReferenceEquals(current.Group, group))
        {
            undo.Pop();
            revert = current.Revert;
        }

        apply();
        undo.Push(new Change(apply, revert, ++revision, group));
        redo.Clear();
        Notify();
    }

    internal void Set<T>(T before, T after, Action<T> assign, object? group = null)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
            Apply(() => assign(after), () => assign(before), group);
    }

    private void Undo()
    {
        if (!undo.TryPop(out var change))
            return;
        change.Revert();
        redo.Push(change);
        Notify();
        HistoryApplied?.Invoke();
    }

    private void Redo()
    {
        if (!redo.TryPop(out var change))
            return;
        change.Apply();
        undo.Push(change);
        Notify();
        HistoryApplied?.Invoke();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsDirty));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        StateChanged?.Invoke();
    }
}
