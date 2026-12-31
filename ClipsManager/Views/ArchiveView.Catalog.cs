using System.Windows.Automation;
using System.Windows.Threading;

namespace VideoTrayApp;

internal sealed partial class ArchiveView
{
    private const int PageSize = 1000;
    private readonly ComboBox month = Choice("Catalog month", 155);
    private readonly TextBox catalogFilter = Ui.Input("", 225);
    private readonly TextBlock pageInfo = Ui.Text("", 13, "Muted");
    private readonly DataGrid catalog = Ui.Table();
    private readonly DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(240) };
    private Button previous = null!, next = null!, load = null!;
    private CatalogClip[] locations = [], matches = [];
    private int page, catalogVersion;

    private sealed record CatalogClip(ArchiveEntry Entry, string Path, string Month)
    {
        public string File => System.IO.Path.GetFileName(Path);
        public string Origin => string.Join(", ", Entry.Sources.Select(s => s.OriginalName).Distinct());
        public string Duration => Ui.Duration(Entry.Identity.Duration);
        public string Size => Ui.FormatSize(Entry.Identity.Size);
        public string Created => Entry.EmbeddedCreatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "Unknown";
        internal bool Contains(string term) => Path.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Entry.Sources.Any(s => s.Path.Contains(term, StringComparison.OrdinalIgnoreCase))
            || Entry.Identity.Hash.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private FrameworkElement BuildCatalog()
    {
        load = Ui.Button("Load catalog", async () => await LoadCatalogAsync(), true);
        load.Margin = new Thickness(0, 22, 14, 0);
        previous = Ui.Button("Previous", () => { page--; ShowPage(); });
        next = Ui.Button("Next", () => { page++; ShowPage(); });
        month.SelectionChanged += (_, _) => FilterCatalog();
        filterTimer.Tick += (_, _) => { filterTimer.Stop(); FilterCatalog(); };
        catalogFilter.TextChanged += (_, _) =>
        {
            filterTimer.Stop();
            filterTimer.Start();
        };
        AutomationProperties.SetName(catalog, "Archived clips");
        catalog.Columns.Add(Ui.Column("Month", "Month", 105));
        catalog.Columns.Add(Ui.Column("Archived file", "File"));
        catalog.Columns.Add(Ui.Column("Original name", "Origin"));
        catalog.Columns.Add(Ui.Column("Duration", "Duration", 98));
        catalog.Columns.Add(Ui.Column("Size", "Size", 103));
        catalog.Columns.Add(Ui.Column("Created locally", "Created", 170));
        catalog.Height = 275;
        var tools = Ui.Row(load, Ui.Field("Catalog month", month), Ui.Field("Path, original name or hash", catalogFilter));
        return Ui.Scroll(Ui.Card(Ui.Stack(tools, Ui.Row(previous, next, pageInfo), FilePanel(catalog, 168, row =>
        {
            var clip = (CatalogClip)row;
            return (clip.Path, $"{clip.Path}\n{ArchiveIndex.OriginDetails(clip.Entry)}\nSHA-256   {clip.Entry.Identity.Hash}");
        }))));
    }

    private void ClearCatalog()
    {
        catalogVersion++;
        locations = matches = [];
        page = 0;
        month.Items.Clear();
        catalogFilter.Clear();
        filterTimer.Stop();
        catalog.ItemsSource = null;
        month.IsEnabled = catalogFilter.IsEnabled = previous.IsEnabled = next.IsEnabled = false;
        load.IsEnabled = true;
        load.Content = "Load catalog";
        pageInfo.Text = "Load a snapshot of the saved archive index.";
    }

    internal async Task LoadCatalogAsync()
    {
        string path = Destination;
        if (!Path.IsPathFullyQualified(path)) { pageInfo.Text = "Choose an archive destination in Setup."; return; }
        int version = ++catalogVersion;
        load.IsEnabled = false;
        pageInfo.Text = "Reading the archive index…";
        try
        {
            string indexPath = ArchiveIndex.IndexPath(host.DataFolder, path);
            var result = await Task.Run(() => ArchiveIndex.Load(indexPath, path).CatalogLocations()
                .Select(item => new CatalogClip(item.Entry, item.Location, item.Month)).ToArray());
            if (version != catalogVersion) return;

            string? selected = month.SelectedItem as string;
            locations = result;
            month.Items.Clear();
            month.Items.Add("All months");
            foreach (var name in result.Select(item => item.Month).Distinct()
                         .OrderBy(m => m == ArchivePaths.UnknownMonth).ThenByDescending(m => m, StringComparer.Ordinal))
                month.Items.Add(name);
            month.IsEnabled = catalogFilter.IsEnabled = result.Length != 0;
            load.Content = "Reload catalog";
            month.SelectedIndex = selected == null ? 0 : Math.Max(0, month.Items.IndexOf(selected));
        }
        catch (Exception ex)
        {
            if (version != catalogVersion) return;
            ClearCatalog();
            pageInfo.Text = "Could not load the catalog. " + ex.Message;
        }
        finally { if (version == catalogVersion) load.IsEnabled = true; }
    }

    private void FilterCatalog()
    {
        if (month.SelectedIndex < 0) return;
        string? target = month.SelectedIndex == 0 ? null : month.SelectedItem as string;
        string term = catalogFilter.Text.Trim();
        matches = locations.Where(clip => (target == null || target == clip.Month)
            && (term.Length == 0 || clip.Contains(term))).ToArray();
        page = 0;
        ShowPage();
    }

    private void ShowPage()
    {
        int pages = Math.Max(1, (matches.Length + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        catalog.ItemsSource = matches.Skip(page * PageSize).Take(PageSize).ToArray();
        pageInfo.Text = $"Page {page + 1:N0} of {pages:N0}   ·   {matches.Length:N0} of {locations.Length:N0} locations";
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < pages;
    }
}
