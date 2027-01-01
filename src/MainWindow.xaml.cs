using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using Microsoft.Win32;

namespace LineArt;

public partial class MainWindow : Window
{
    const string Hint = "PNG or WebP with a transparent background.\nSeveral files at once, or a whole folder.\nDrop a finished SVG to edit its lines.";

    static readonly Dictionary<string, string> StyleNotes = new()
    {
        ["outline"] = "Outer contour only. Runs without a GPU.",
        ["simple"] = "The contour and the main inner lines.",
        ["detail"] = "Every visible part: pockets, buttons, leaf veins.",
    };

    readonly ObservableCollection<Photo> queue = [];
    readonly Settings settings = Settings.Load();
    Engine? engine;
    int lastId;

    public MainWindow()
    {
        InitializeComponent();
        QueueList.ItemsSource = queue;
        EmptyNote.Text = Hint;
        var choices = StyleChoices.Children.Cast<RadioButton>();
        (choices.FirstOrDefault(c => (string)c.Tag == settings.Style) ?? StyleDetail).IsChecked = true;
        KeepText.IsChecked = settings.Text;
        ShowOutput();
    }

    public void Add(IEnumerable<string> paths)
    {
        var photos = new List<string>();
        var drawings = paths.Where(p => Path.GetExtension(p).Equals(".svg", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var svg in drawings) Edit(svg);
        paths = paths.Except(drawings).ToList();
        if (drawings.Count > 0 && !paths.Any()) return;
        try
        {
            foreach (var p in paths)
                if (Directory.Exists(p)) photos.AddRange(PhotosIn(p));
                else photos.Add(p);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Tell("The folder cannot be read", e.Message);
            return;
        }
        if (photos.Count == 0)
        {
            Tell("No photos in there", "Only PNG and WebP files directly inside the folder are read, not its subfolders.");
            return;
        }

        if (engine is null)
        {
            queue.Clear();
            Picture.Source = null;
            try { StartEngine(); }
            catch (Exception e) when (e is Win32Exception or IOException)
            {
                Tell("The engine is missing", "The \"engine\" folder must sit next to this app. Run the installer again.");
                return;
            }
        }
        foreach (var p in photos)
        {
            var photo = new Photo(++lastId, p);
            queue.Add(photo);
            engine!.Send(photo, settings.Style, settings.Text, settings.Output);
        }
        if (queue.Count == 1) ShowPhoto(queue[0]);
        Refresh();
    }

    static IEnumerable<string> PhotosIn(string folder) => Directory.EnumerateFiles(folder)
        .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".webp")
        .Order(StringComparer.CurrentCultureIgnoreCase);

    void StartEngine()
    {
        Engine? self = null;
        // A cancelled engine can still deliver late reports, so the sender is checked.
        self = engine = new Engine(
            r => Dispatcher.BeginInvoke(() => { if (engine == self) Receive(r); }),
            error => Dispatcher.BeginInvoke(() => { if (engine == self) Finish(p => p.Fail("The engine stopped unexpectedly. " + error)); }));
    }

    void Receive(Report r)
    {
        var photo = queue.First(p => p.Id == r.Id);
        if (r.Svg is not null) photo.Complete(r.Svg, r.Lines ?? 0, r.Match);
        else if (r.Error is not null) photo.Fail(r.Error);
        else photo.Advance(r.Percent ?? 0, r.Stage ?? "");

        if (queue.Count == 1 && photo.Svg is not null)
        {
            Picture.Source = Preview.FromSvg(photo.Svg);
            Picture.Opacity = 1;
        }
        if (queue.All(p => p.Finished))
        {
            engine!.Close();
            engine = null;
        }
        Refresh();
    }

    void Finish(Action<Photo> mark)
    {
        engine = null;
        foreach (var p in queue.Where(p => !p.Finished)) mark(p);
        Refresh();
    }

    void Refresh()
    {
        bool running = engine is not null, batch = queue.Count > 1, cancelled = queue.Any(p => p.Status == Status.Cancelled);
        int done = queue.Count(p => p.Status == Status.Done), failed = queue.Count(p => p.Status == Status.Failed);
        // While running, a failed photo counts as finished so the total still reaches 100%. Afterwards the line shows the share that worked.
        var total = queue.Average(p => p.Status == Status.Done || running && p.Finished ? 100 : running || cancelled ? p.Percent : 0);

        EmptyPanel.Visibility = Shown(false);
        WorkPanel.Visibility = Shown(true);
        QueueList.Visibility = Shown(batch);
        Picture.Visibility = Shown(!batch);

        PercentText.Text = running ? $"{(int)total}%" : cancelled ? "Cancelled" : done > 0 ? "Done" : "Failed";
        CountText.Text = batch ? $"{done} of {queue.Count} photos" : queue[0].Name;
        StageText.Text = batch ? $"{failed} {(failed == 1 ? "photo" : "photos")} failed. The reason is in the list." : queue[0].Note;
        StageText.Visibility = Shown(batch ? failed > 0 : !cancelled);
        TotalLine.Value = total;
        Taskbar.ProgressState = running ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.None;
        Taskbar.ProgressValue = total / 100;

        CancelButton.Visibility = Shown(running);
        PickButtons.Visibility = Shown(!running);
        ResultsButton.Visibility = Shown(done > 0);
        EditButton.Visibility = Shown(!batch && done > 0);
        FilesButton.Style = (Style)FindResource(done > 0 ? "PlainButton" : "MainButton");
        StyleChoices.IsEnabled = !running;
        KeepText.IsEnabled = !running && settings.Style != "outline";
    }

    /// <summary>Start screen with a message. Ignored while the queue runs, so progress stays visible.</summary>
    void Tell(string title, string note)
    {
        if (engine is not null) return;
        (EmptyTitle.Text, EmptyNote.Text) = (title, note);
        EmptyPanel.Visibility = Shown(true);
        WorkPanel.Visibility = Shown(false);
    }

    async void ShowPhoto(Photo photo)
    {
        var image = await Task.Run(() => Preview.FromPhoto(photo.FilePath));
        if (queue.Count != 1 || queue[0] != photo || photo.Svg is not null) return;
        Picture.Source = image;
        Picture.Opacity = .35;
    }

    void ShowOutput()
    {
        OutputText.Text = settings.Output ?? "a \"vector\" folder next to the photo";
        OutputText.ToolTip = settings.Output;
        DefaultOutputButton.Visibility = Shown(settings.Output is not null);
    }

    static Visibility Shown(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        MarkDrop(ok);
    }

    void OnDragLeave(object sender, DragEventArgs e) => MarkDrop(false);

    void OnDrop(object sender, DragEventArgs e)
    {
        MarkDrop(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Add(paths);
    }

    void MarkDrop(bool active)
    {
        DropFrame.Stroke = (System.Windows.Media.Brush)FindResource(active ? "Ink" : "Edge");
        DropFrame.StrokeThickness = active ? 3 : 1.5;
    }

    void OnChooseFiles(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Choose photos, or a drawing to edit", Filter = "Transparent photos and finished drawings|*.png;*.webp;*.svg", Multiselect = true };
        if (d.ShowDialog(this) == true) Add(d.FileNames);
    }

    void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose a folder of photos" };
        if (d.ShowDialog(this) == true) Add([d.FolderName]);
    }

    void OnCancel(object sender, RoutedEventArgs e)
    {
        var current = engine;
        Finish(p => p.Cancel());
        current?.Close();
    }

    void OnStyle(object sender, RoutedEventArgs e)
    {
        settings.Style = (string)((RadioButton)sender).Tag;
        settings.Save();
        StyleNote.Text = StyleNotes[settings.Style];
        KeepText.IsEnabled = settings.Style != "outline";
    }

    void OnKeepText(object sender, RoutedEventArgs e)
    {
        settings.Text = KeepText.IsChecked == true;
        settings.Save();
    }

    void Edit(string svg)
    {
        if (Application.Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => w.Shows(svg)) is { } open)
        {
            open.Activate();
            return;
        }
        try
        {
            var editor = new EditorWindow(svg);
            editor.Saved += () =>
            {
                if (queue.Count == 1 && queue[0].Svg == svg) Picture.Source = Preview.FromSvg(svg);
            };
            editor.Show();
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, e.Message, "This drawing cannot be edited");
        }
    }

    void OnEditSingle(object sender, RoutedEventArgs e) => Edit(queue[0].Svg!);

    void OnEditResult(object sender, RoutedEventArgs e) => Edit(((Photo)((Button)sender).DataContext).Svg!);

    void OnChangeOutput(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Save results to", InitialDirectory = settings.Output ?? "" };
        if (d.ShowDialog(this) == true) SetOutput(d.FolderName);
    }

    void OnDefaultOutput(object sender, RoutedEventArgs e) => SetOutput(null);

    void SetOutput(string? folder)
    {
        settings.Output = folder;
        settings.Save();
        ShowOutput();
    }

    void OnShowResult(object sender, RoutedEventArgs e) => RevealInExplorer(((Photo)((Button)sender).DataContext).Svg!);

    void OnOpenResults(object sender, RoutedEventArgs e) => RevealInExplorer(queue.Last(p => p.Svg is not null).Svg!);

    static void RevealInExplorer(string svg) => Process.Start("explorer.exe", $"/select,\"{svg}\"");
}
