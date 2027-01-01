using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace LineArt;

public partial class EditorWindow : Window
{
    readonly LineDrawing drawing;
    readonly string svg;
    bool ready, saving;

    public event Action? Saved;

    /// <exception cref="FormatException">The SVG was not made by this app.</exception>
    public EditorWindow(string svg)
    {
        drawing = new(svg);
        this.svg = svg;
        InitializeComponent();
        Title = "Edit " + Path.GetFileName(svg);
        View.SelectionChanged += Refresh;
        View.Drawing = drawing;
        DetailPanel.Visibility = drawing.HasDetail ? Visibility.Visible : Visibility.Collapsed;
        ready = true;
        OnTool(this, new());
        ShowWidths();
        Refresh();
    }

    public bool Shows(string path) => string.Equals(svg, path, StringComparison.OrdinalIgnoreCase);

    void ShowWidths()
    {
        ready = false;
        (OutlineWidth.Value, DetailWidth.Value) = (drawing.OutlineWidth, drawing.DetailWidth);
        ready = true;
    }

    void Refresh()
    {
        DeleteButton.IsEnabled = drawing.HasSelection;
        UndoButton.IsEnabled = drawing.CanUndo;
        RedoButton.IsEnabled = drawing.CanRedo;
        SaveButton.IsEnabled = drawing.Changed && !saving;
        if (!saving && drawing.Changed) StatusText.Text = "Not saved yet.";
    }

    void AfterChange()
    {
        ShowWidths();
        View.Redraw();
        Refresh();
    }

    void OnTool(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        View.BrushMode = BrushTool.IsChecked == true;
        BrushPanel.Visibility = View.BrushMode ? Visibility.Visible : Visibility.Collapsed;
        ToolNote.Text = View.BrushMode
            ? "Paint over lines to select the parts you touch. Hold Alt to unselect."
            : "Click a line, or drag a box around whole lines. Hold Shift to add more.";
    }

    void OnBrushSize(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ready) View.BrushSize = e.NewValue;
    }

    void OnSkipOutline(object sender, RoutedEventArgs e) => View.SkipOutline = SkipOutline.IsChecked == true;

    void OnWidth(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        // The other slider may be rounded to its ticks, so only the one that moved counts.
        drawing.SetWidths(sender == OutlineWidth ? Math.Round(e.NewValue, 1) : drawing.OutlineWidth,
                          sender == DetailWidth ? Math.Round(e.NewValue, 1) : drawing.DetailWidth);
        View.Redraw();
        Refresh();
    }

    void OnDelete(object sender, RoutedEventArgs e)
    {
        drawing.DeleteSelected();
        AfterChange();
    }

    void OnUndo(object sender, RoutedEventArgs e)
    {
        drawing.Undo();
        AfterChange();
    }

    void OnRedo(object sender, RoutedEventArgs e)
    {
        drawing.Redo();
        AfterChange();
    }

    void OnFit(object sender, RoutedEventArgs e) => View.Fit();

    async void OnSave(object sender, RoutedEventArgs e) => await Save();

    async Task<bool> Save()
    {
        if (saving || !drawing.Changed) return !saving;
        saving = true;
        StatusText.Text = "Saving";
        Refresh();
        var done = false;
        try
        {
            StatusText.Text = await drawing.Save() ? "Saved." : "Saved the SVG. There is no DXF next to it to update.";
            done = true;
            Saved?.Invoke();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Win32Exception)
        {
            StatusText.Text = "Not saved. " + x.Message;
        }
        saving = false;
        // Refresh would replace the reason of a failed save.
        if (done) Refresh();
        else SaveButton.IsEnabled = true;
        return done;
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (saving) e.Cancel = true;
        if (saving || !drawing.Changed) return;
        var answer = MessageBox.Show(this, $"Save the changes to {Path.GetFileName(svg)}?", "DID Line Art", MessageBoxButton.YesNoCancel);
        e.Cancel = answer != MessageBoxResult.No;
        if (answer == MessageBoxResult.Yes && await Save()) Close();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        Action? action = (e.Key, ctrl) switch
        {
            (Key.Delete or Key.Back, false) => () => OnDelete(this, e),
            (Key.Z, true) when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) => () => OnRedo(this, e),
            (Key.Z, true) => () => OnUndo(this, e),
            (Key.Y, true) => () => OnRedo(this, e),
            (Key.S, true) => () => OnSave(this, e),
            (Key.D0 or Key.NumPad0, true) => View.Fit,
            (Key.OemPlus or Key.Add, true) => () => View.Zoom(1.25),
            (Key.OemMinus or Key.Subtract, true) => () => View.Zoom(.8),
            (Key.V, false) => () => SelectTool.IsChecked = true,
            (Key.B, false) => () => BrushTool.IsChecked = true,
            (Key.OemOpenBrackets, false) => () => BrushSize.Value -= 6,
            (Key.OemCloseBrackets, false) => () => BrushSize.Value += 6,
            (Key.Escape, false) => () =>
            {
                drawing.ClearSelection();
                AfterChange();
            },
            _ => null,
        };
        if (action is null) return;
        action();
        e.Handled = true;
    }
}
