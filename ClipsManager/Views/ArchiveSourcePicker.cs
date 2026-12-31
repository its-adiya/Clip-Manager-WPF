using Microsoft.Win32;
using System.Windows.Automation;

namespace VideoTrayApp;

/// <summary>Editable roots. One folder on each line, with multi-select browsing and Explorer drop.</summary>
internal sealed class ArchiveSourcePicker : UserControl
{
    private readonly TextBox input = Ui.Input();
    private readonly TextBlock count = Ui.Text("", 13, "Muted");
    internal event Action? PathsChanged;

    public List<string> Paths
    {
        get => input.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Trim('"').Trim()).Where(line => line.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        set => input.Text = string.Join(Environment.NewLine, value);
    }

    public ArchiveSourcePicker()
    {
        input.AcceptsReturn = true;
        input.TextWrapping = TextWrapping.NoWrap;
        input.VerticalContentAlignment = VerticalAlignment.Top;
        input.Height = 86;
        input.HorizontalScrollBarVisibility = input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.Margin = new Thickness(0, 0, 0, 8);
        input.ToolTip = "Paste one folder per line, or drop folders here from Explorer.";
        AutomationProperties.SetName(input, "Folders, one per line");
        input.TextChanged += (_, _) => { UpdateCount(); PathsChanged?.Invoke(); };
        input.AllowDrop = true;
        input.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        input.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            if (paths.All(Directory.Exists)) Append(paths);
            else Ui.Error("Drop folders here. Individual files can't be added.");
        };
        count.Margin = new Thickness(4, 7, 0, 4);
        Content = Ui.Stack(input, Ui.Row(Ui.Button("Add folders…", Browse), Ui.Button("Remove line", RemoveLines), count));
        UpdateCount();
    }

    private void UpdateCount() => count.Text = Paths.Count switch
    {
        0 => "Paste or drop folders here",
        1 => "1 folder",
        int total => $"{total:N0} folders"
    };

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Add folders" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Append(dialog.FolderNames);
    }

    private void Append(IEnumerable<string> additions)
    {
        Paths = Paths.Concat(additions).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        input.CaretIndex = input.Text.Length;
        input.ScrollToEnd();
        input.Focus();
    }

    private void RemoveLines()
    {
        if (input.Text.Length == 0) return;
        int first = input.GetLineIndexFromCharacterIndex(input.SelectionStart);
        int last = input.GetLineIndexFromCharacterIndex(input.SelectionStart + Math.Max(0, input.SelectionLength - 1));
        if (first < 0 || last < first) return;
        int start = input.GetCharacterIndexFromLineIndex(first);
        int end = last + 1 == input.LineCount ? input.Text.Length : input.GetCharacterIndexFromLineIndex(last + 1);
        if (end == input.Text.Length && start > 0)
            while (start > 0 && input.Text[start - 1] is '\r' or '\n') start--;
        input.Select(start, end - start);
        input.SelectedText = "";
        input.Focus();
    }
}
