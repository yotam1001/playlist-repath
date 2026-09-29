using PlaylistRepath.Core;

namespace PlaylistRepath.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    private readonly TextBox playlistBox = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly TextBox mediaBox = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Text = "Choose playlists and a media folder to begin." };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false
    };
    private readonly Button scanButton = new() { Text = "Scan and preview", AutoSize = true };
    private readonly Button exportButton = new() { Text = "Export repaired copies", AutoSize = true, Enabled = false };
    private readonly Button choosePlaylists = new() { Text = "Choose playlists…", Width = 164, Dock = DockStyle.Fill };
    private readonly Button chooseMedia = new() { Text = "Choose media folder…", Width = 164, Dock = DockStyle.Fill };
    private string[] playlists = [];
    private string? mediaFolder;
    private List<PlaylistPlan> plans = [];
    private CancellationTokenSource? scanCancellation;
    private int indexedCount;
    private int warningCount;

    public MainForm()
    {
        Text = "PlaylistRepath";
        MinimumSize = new Size(950, 620);
        Size = new Size(1200, 740);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(247, 249, 252);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 5 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        Controls.Add(root);

        var heading = new Label
        {
            Dock = DockStyle.Fill, Font = new Font("Segoe UI", 17, FontStyle.Bold),
            Text = "Repair playlists without changing your originals\nChoose M3U files and the folder containing your media.",
            ForeColor = Color.FromArgb(34, 46, 65)
        };
        root.Controls.Add(heading, 0, 0);

        root.Controls.Add(MakePicker(choosePlaylists, playlistBox), 0, 1);
        root.Controls.Add(MakePicker(chooseMedia, mediaBox), 0, 2);
        choosePlaylists.Click += (_, _) => PickPlaylists();
        chooseMedia.Click += (_, _) => PickMediaFolder();

        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "Use", FillWeight = 8 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", ReadOnly = true, FillWeight = 14 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Playlist", HeaderText = "Playlist", ReadOnly = true, FillWeight = 17 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Original", HeaderText = "Original entry", ReadOnly = true, FillWeight = 30 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proposed", HeaderText = "Proposed file (double-click to choose)", ReadOnly = true, FillWeight = 37 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Reason", HeaderText = "Why", ReadOnly = true, FillWeight = 27 });
        grid.CellDoubleClick += (_, e) => ChooseCandidate(e.RowIndex);
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_, e) => UpdateApproval(e.RowIndex, e.ColumnIndex);
        root.Controls.Add(grid, 0, 3);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(scanButton, 1, 0);
        footer.Controls.Add(exportButton, 2, 0);
        root.Controls.Add(footer, 0, 4);
        scanButton.Click += async (_, _) =>
        {
            if (scanCancellation is not null) scanCancellation.Cancel();
            else await ScanAsync();
        };
        exportButton.Click += (_, _) => Export();
    }

    private static Control MakePicker(Button button, TextBox box)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(button, 0, 0);
        panel.Controls.Add(box, 1, 0);
        return panel;
    }

    private void PickPlaylists()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "M3U playlists (*.m3u;*.m3u8)|*.m3u;*.m3u8", Multiselect = true,
            Title = "Choose one or more playlists"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        playlists = dialog.FileNames;
        playlistBox.Text = string.Join("; ", playlists.Select(Path.GetFileName));
        ClearPreview();
    }

    private void PickMediaFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose the folder containing your moved media files" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        mediaFolder = dialog.SelectedPath;
        mediaBox.Text = mediaFolder;
        ClearPreview();
    }

    private void ClearPreview()
    {
        grid.Rows.Clear();
        plans = [];
        exportButton.Enabled = false;
        status.Text = "Ready to scan.";
    }

    private async Task ScanAsync()
    {
        if (playlists.Length == 0 || mediaFolder is null)
        {
            MessageBox.Show(this, "Choose playlists and a media folder first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        scanCancellation = new CancellationTokenSource();
        var token = scanCancellation.Token;
        scanButton.Text = "Cancel scan";
        choosePlaylists.Enabled = false;
        chooseMedia.Enabled = false;
        exportButton.Enabled = false;
        status.Text = "Scanning media files…";
        try
        {
            var result = await Task.Run(() =>
            {
                var index = MediaIndex.Build(mediaFolder, token);
                token.ThrowIfCancellationRequested();
                return (Index: index, Plans: playlists.Select(path => PlaylistPlan.Create(path, index)).ToList());
            });
            plans = result.Plans;
            indexedCount = result.Index.FileCount;
            warningCount = result.Index.Warnings.Count;
            grid.Rows.Clear();
            foreach (var plan in plans)
            foreach (var entry in plan.Entries)
            {
                var rowIndex = grid.Rows.Add(entry.Apply, entry.Kind.ToString(), Path.GetFileName(plan.SourcePath),
                    entry.Original, entry.SelectedPath ?? "", entry.Reason);
                grid.Rows[rowIndex].Tag = entry;
                if (entry.Kind == MatchKind.Ambiguous) grid.Rows[rowIndex].DefaultCellStyle.BackColor = Color.FromArgb(255, 244, 221);
                if (entry.Kind == MatchKind.Missing) grid.Rows[rowIndex].DefaultCellStyle.BackColor = Color.FromArgb(255, 231, 231);
            }
            RefreshSummary();
            exportButton.Enabled = true;
            if (result.Index.Warnings.Count > 0)
                MessageBox.Show(this, string.Join("\n", result.Index.Warnings.Take(10)), "Scan warnings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException)
        {
            status.Text = "Scan canceled.";
        }
        catch (Exception ex)
        {
            status.Text = "Scan failed.";
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            scanCancellation.Dispose();
            scanCancellation = null;
            scanButton.Text = "Scan and preview";
            choosePlaylists.Enabled = true;
            chooseMedia.Enabled = true;
        }
    }

    private void ChooseCandidate(int rowIndex)
    {
        if (rowIndex < 0 || grid.Rows[rowIndex].Tag is not PlanEntry entry || entry.Candidates.Count == 0) return;
        using var picker = new Form { Text = "Choose the correct media file", Size = new Size(800, 420), StartPosition = FormStartPosition.CenterParent };
        var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        list.Items.AddRange(entry.Candidates.Cast<object>().ToArray());
        var confirm = new Button { Text = "Use selected file", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
        picker.Controls.Add(list);
        picker.Controls.Add(confirm);
        picker.AcceptButton = confirm;
        if (picker.ShowDialog(this) != DialogResult.OK || list.SelectedItem is not string selected) return;
        entry.Choose(selected);
        grid.Rows[rowIndex].Cells[0].Value = true;
        grid.Rows[rowIndex].Cells[1].Value = "Manual";
        grid.Rows[rowIndex].Cells[4].Value = selected;
        grid.Rows[rowIndex].Cells[5].Value = entry.Reason;
        grid.Rows[rowIndex].DefaultCellStyle.BackColor = Color.White;
        RefreshSummary();
    }

    private void UpdateApproval(int rowIndex, int columnIndex)
    {
        if (rowIndex < 0 || columnIndex != 0 || grid.Rows[rowIndex].Tag is not PlanEntry entry) return;
        var requested = grid.Rows[rowIndex].Cells[0].Value is true;
        entry.Apply = requested && entry.SelectedPath is not null;
        if (requested && !entry.Apply) grid.Rows[rowIndex].Cells[0].Value = false;
        RefreshSummary();
    }

    private int UnresolvedCount() => plans.Sum(plan => plan.Entries.Count(entry =>
        entry.Kind is not (MatchKind.Existing or MatchKind.External) && !(entry.Apply && entry.SelectedPath is not null)));

    private void RefreshSummary()
    {
        var selected = plans.Sum(plan => plan.Entries.Count(entry => entry.Apply && entry.SelectedPath is not null));
        status.Text = $"{indexedCount:N0} media files indexed · {selected} selected fixes · {UnresolvedCount()} unresolved · {warningCount} scan warnings";
    }

    private void Export()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose where to save repaired copies" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var created = plans.Select(plan => plan.Export(dialog.SelectedPath)).ToList();
            var unresolved = UnresolvedCount();
            status.Text = $"Exported {created.Count} playlist copies. {unresolved} entries remain unresolved.";
            MessageBox.Show(this, $"Saved {created.Count} repaired playlist copies to:\n{dialog.SelectedPath}\n\n{unresolved} entries remain unresolved and were preserved as written.",
                Text, MessageBoxButtons.OK, unresolved > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
