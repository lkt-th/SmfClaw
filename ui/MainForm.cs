using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace SmfClaw.Ui;

public sealed class MainForm : Form
{
    private sealed record Settings(string Out, bool Images, int Parallel, decimal Delay);
    internal static readonly Icon AppIcon = new(typeof(MainForm).Assembly.GetManifestResourceStream("smfclaw.ico")!);
    private static string SettingsPath => Path.Combine(SessionStore.Folder, "ui-settings.json");

    private readonly Label _site = new() { Name = "site", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _session = new() { Name = "session", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button _account = NewButton("account", "เข้าสู่ระบบ"); // logs in or out, whichever applies

    private readonly RadioButton _byTopic = new() { Name = "byTopic", Text = "เลือกกระทู้", AutoSize = true, Checked = true };
    private readonly RadioButton _byBoard = new() { Name = "byBoard", Text = "ทั้งบอร์ด", AutoSize = true };
    private readonly TextBox _ids = new() { Name = "ids", Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 70 };
    private readonly CheckBox _images = new() { Name = "images", Text = "โหลดภาพในโพสต์", AutoSize = true };
    private readonly CheckBox _attachments = new() { Name = "attachments", Text = "โหลดไฟล์แนบ", AutoSize = true };
    private readonly CheckBox _refresh = new() { Name = "refresh", Text = "โหลดใหม่เพื่อเอาโพสต์ล่าสุด", AutoSize = true };
    private readonly NumericUpDown _parallel = new() { Name = "parallel", Minimum = 1, Maximum = 16, Value = 8, Width = 60 };
    private readonly NumericUpDown _delay = new() { Name = "delay", Maximum = 60, DecimalPlaces = 1, Increment = 0.1m, Value = 0.2m, Width = 60 };
    private readonly NumericUpDown _maxTopics = new() { Name = "maxTopics", Maximum = 1_000_000, Width = 80, Enabled = false };
    private readonly TextBox _out = new() { Name = "out", Dock = DockStyle.Fill };
    private readonly Button _browse = NewButton("browse", "เลือก...");

    private readonly Button _start = NewButton("start", "ดาวน์โหลด");
    private readonly Button _stop = NewButton("stop", "หยุด");
    private readonly Button _open = NewButton("open", "เปิดผลลัพธ์");
    private readonly ProgressBar _bar = new() { Name = "bar", Dock = DockStyle.Fill, Maximum = 1000, Height = 22 };
    private readonly Label _status = new() { Name = "status", Dock = DockStyle.Fill, AutoEllipsis = true, Text = "พร้อมใช้งาน" };
    private readonly TextBox _log = new() { Name = "log", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    private readonly ListView _topics = new()
    {
        Name = "topics", Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, ShowItemToolTips = true,
        CheckBoxes = true,
    };
    private readonly CheckBox _checkAll = new() { Name = "checkAll", Text = "เลือกทั้งหมด", AutoSize = true };
    private readonly Button _update = NewButton("update", ""), _check = NewButton("check", ""), _delete = NewButton("delete", "");
    /// <summary>Results of the last check. They stop applying once the topic is saved again.</summary>
    private readonly Dictionary<int, (int? Count, DateTime Saved)> _newPosts = [];
    private bool _filling, _doubleClick;
    private string _shownFolder = "";
    private int _listing; // number of the latest ShowTopicsAsync call
    private readonly TabControl _tabs = new() { Name = "tabs", Dock = DockStyle.Fill };
    private readonly TabPage _downloadTab = new("ดาวน์โหลด") { UseVisualStyleBackColor = true }, _topicsTab = new(),
        _changesTab = new("มีอะไรใหม่") { UseVisualStyleBackColor = true, Padding = new Padding(10) };

    private CancellationTokenSource? _running;
    private string _forum = "", _user = "";
    private bool _expired;

    public MainForm()
    {
        Text = "SmfClaw";
        Icon = AppIcon;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 680);
        MinimumSize = new Size(720, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BuildLayout();
        LoadSettings();

        _out.TextChanged += async (_, _) => { UpdateButtons(); await ShowTopicsAsync(); };
        _topics.ItemActivate += (_, _) => Open(((SavedTopic)_topics.SelectedItems[0].Tag!).Path);
        _topics.Resize += (_, _) => FitColumns();
        // Double-clicking a row opens it; Windows would also flip its checkbox.
        _topics.MouseDown += (_, e) => _doubleClick = e.Clicks > 1 && _topics.HitTest(e.Location).Location != ListViewHitTestLocations.StateImage;
        _topics.MouseUp += (_, _) => _doubleClick = false;
        _topics.ItemCheck += (_, e) => { if (_doubleClick) e.NewValue = e.CurrentValue; };
        // Posted, because Windows also raises this while the list is being created and its rows are not ready.
        _topics.ItemChecked += (_, _) => { if (!_filling) Post(ShowChecked); };
        _checkAll.Click += (_, _) =>
        {
            _filling = true;
            foreach (ListViewItem item in _topics.Items) item.Checked = _checkAll.Checked;
            _filling = false;
            ShowChecked();
        };
        _update.Click += async (_, _) =>
        {
            _tabs.SelectedTab = _downloadTab; // progress is shown there
            await ExportAsync("topic", CheckedIds(), refresh: true);
        };
        _check.Click += async (_, _) => await CheckAsync();
        _delete.Click += async (_, _) => await DeleteAsync();
        _byBoard.CheckedChanged += (_, _) => UpdateButtons();
        _account.Click += async (_, _) => await AccountAsync();
        Shown += (_, _) => { if (!LoggedIn) ShowLogin(); };
        _start.Click += async (_, _) => await DownloadAsync();
        _stop.Click += (_, _) => { _running?.Cancel(); _status.Text = "กำลังหยุด..."; };
        _browse.Click += (_, _) => Browse();
        _open.Click += (_, _) => Open(IndexPath);
        FormClosing += (_, _) => { _running?.Cancel(); SaveSettings(); };

        Console.SetOut(new LogWriter(Append));
        Console.SetError(new LogWriter(Append));
        Progress.Listener = (fraction, text) => Post(() =>
        {
            if (_running is not { IsCancellationRequested: false }) return;
            _bar.Value = (int)(fraction * _bar.Maximum);
            _status.Text = $"{(int)(fraction * 100)}%  {text}";
        });
        UpdateButtons();
        _ = ShowTopicsAsync();
    }

    private string IndexPath => Path.Combine(_out.Text.Trim(), "index.html");

    // ---------- commands ----------
    private async Task AccountAsync()
    {
        if (!LoggedIn) ShowLogin();
        else if (await RunAsync("logout", []) == 0) _status.Text = "ออกจากระบบแล้ว";
        UpdateButtons();
    }

    private void ShowLogin(string message = "")
    {
        using var form = new LoginForm(_forum, _user, message);
        var result = form.ShowDialog(this);
        if (result is not (DialogResult.OK or DialogResult.Ignore)) return;
        if (result == DialogResult.OK) (_user, _expired) = (form.User, false);
        else if (form.Forum == _forum && _expired)
        {
            SessionStore.Delete(new Uri(_forum)); // or every guest download would stop at the dead session
            _expired = false;
        }
        else if (form.Forum != _forum) (_user, _expired) = ("", false); // the name belongs to the other forum
        _forum = form.Forum;
        _status.Text = result == DialogResult.OK ? "เข้าสู่ระบบแล้ว" : "พร้อมใช้งาน";
        UpdateButtons();
    }

    private async Task DownloadAsync()
    {
        var ids = _ids.Text.Split([' ', ',', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (ids.Length == 0) _status.Text = "กรุณาใส่เลขหรือลิงก์";
        else if (_byBoard.Checked) await ExportAsync("board", ids, refresh: false);
        else await ExportAsync("topic", ids, _refresh.Checked);
    }

    /// <summary>Checks the ticked topics, or all of them, then ticks those that have new posts.</summary>
    private async Task CheckAsync()
    {
        var ids = CheckedIds();
        if (ids.Length == 0) ids = _topics.Items.Cast<ListViewItem>().Select(i => i.Text).ToArray();
        var saved = _topics.Items.Cast<ListViewItem>().Select(i => (SavedTopic)i.Tag!).ToDictionary(t => t.Id, t => t.Saved);
        _tabs.SelectedTab = _downloadTab; // progress is shown there
        Checker.Listener = (id, count) => Post(() => _newPosts[id] = (count, saved[id]));
        var code = await ExportAsync("check", ids, refresh: false);
        Checker.Listener = null;
        if (code != 0 || IsDisposed) return;
        var found = 0;
        _filling = true;
        foreach (ListViewItem item in _topics.Items)
        {
            item.Checked = ids.Contains(item.Text) && NewPosts((SavedTopic)item.Tag!) is > 0;
            if (item.Checked) found++;
        }
        _filling = false;
        ShowChecked();
        _status.Text = found > 0 ? $"มีโพสต์ใหม่ {found} กระทู้" : "ไม่พบโพสต์ใหม่";
        _tabs.SelectedTab = _topicsTab;
    }

    /// <summary>Moves the ticked topics to the Recycle Bin, since posts gone from the forum cannot be downloaded again.</summary>
    private async Task DeleteAsync()
    {
        var topics = _topics.CheckedItems.Cast<ListViewItem>().Select(i => (SavedTopic)i.Tag!).ToList();
        if (topics.Count == 0) return;
        var names = string.Join("\n", topics.Take(10).Select(t => $"•  {t.Title} ({t.Id})"));
        if (topics.Count > 10) names += $"\n...และอีก {topics.Count - 10} กระทู้";
        if (MessageBox.Show(this, $"ลบ {topics.Count} กระทู้นี้ออกจากเครื่องหรือไม่\n\n{names}\n\n"
                + "รวมถึงโพสต์เวอร์ชันเดิมที่เก็บไว้ และภาพกับไฟล์แนบที่กระทู้อื่นไม่ได้ใช้\nไฟล์จะถูกย้ายไปถังขยะของ Windows",
                "ลบกระทู้", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var folder = _out.Text.Trim();
        var ids = topics.Select(t => t.Id).ToHashSet();
        var code = await RunAsync(ct => Task.Run(() =>
        {
            try
            {
                var files = Library.Delete(folder, ids, file => FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin), ct);
                Console.WriteLine($"Deleted {ids.Count} topics ({files} files moved to the Recycle Bin)");
                return 0;
            }
            catch (OperationCanceledException) { return 130; }
        }));
        if (code == 0 && !IsDisposed) _status.Text = $"ลบแล้ว {ids.Count} กระทู้";
    }

    private int? NewPosts(SavedTopic topic) =>
        _newPosts.TryGetValue(topic.Id, out var r) && r.Saved == topic.Saved ? r.Count : null;

    private string NewPostsText(SavedTopic topic) =>
        !_newPosts.TryGetValue(topic.Id, out var r) || r.Saved != topic.Saved ? ""
        : r.Count switch { null => "ตรวจไม่ได้", 0 => "ไม่มี", var n => $"+{n}" };

    private async Task<int> ExportAsync(string command, IReadOnlyList<string> ids, bool refresh)
    {
        if (_out.Text.Trim() == "")
        {
            _status.Text = "กรุณาเลือกโฟลเดอร์ปลายทาง";
            return 1;
        }
        if (_forum == "") ShowLogin();
        if (_forum == "") return 1;
        List<string> arguments =
        [
            .. ids, "--out", _out.Text.Trim(),
            "--parallel", _parallel.Value.ToString(CultureInfo.InvariantCulture),
            "--delay", _delay.Value.ToString(CultureInfo.InvariantCulture),
        ];
        if (command != "check" && _images.Checked) arguments.Add("--include-images");
        if (command != "check" && _attachments.Checked) arguments.Add("--attachments");
        if (refresh) arguments.Add("--refresh");
        if (command == "board") arguments.AddRange(["--max-topics", _maxTopics.Value.ToString(CultureInfo.InvariantCulture)]);
        SaveSettings();
        var code = await RunAsync(command, arguments);
        if (code == 0) SessionStore.SaveLast(_forum, _user == "" ? null : _user);
        if (code != Commands.SessionExpired) return code;
        _expired = true;
        UpdateButtons();
        ShowLogin("session หมดอายุแล้ว กรุณาเข้าสู่ระบบใหม่ แล้วสั่งอีกครั้ง");
        return code;
    }

    private Task<int> RunAsync(string command, IEnumerable<string> arguments)
    {
        string[] line = [command, _forum, .. arguments];
        return RunAsync(ct => Task.Run(() => Commands.RunAsync(line, ct)));
    }

    private async Task<int> RunAsync(Func<CancellationToken, Task<int>> work)
    {
        if (_running is not null) return 1;
        using var cts = new CancellationTokenSource();
        _running = cts;
        _bar.Value = 0;
        _status.Text = "กำลังทำงาน...";
        UpdateButtons();
        var code = 1;
        try { code = await work(cts.Token); }
        catch (Exception e) { Append($"Error: {e.Message}{Environment.NewLine}"); }
        finally { _running = null; }
        if (IsDisposed) return code;
        _bar.Value = code == 0 ? _bar.Maximum : 0;
        _status.Text = code switch { 0 => "เสร็จแล้ว", 130 => "หยุดแล้ว สั่งอีกครั้งเพื่อทำต่อ", _ => "ไม่สำเร็จ ดูรายละเอียดด้านล่าง" };
        if (code is not (0 or 130)) _tabs.SelectedTab = _downloadTab; // the log is there
        await ShowTopicsAsync(keepChecked: code != 0);
        if (!IsDisposed) UpdateButtons();
        return code;
    }

    // ---------- state ----------
    private bool LoggedIn => _forum != "" && !_expired && SessionStore.Load(new Uri(_forum)) is not null;

    private void UpdateButtons()
    {
        var idle = _running is null;
        var loggedIn = LoggedIn;
        _account.Text = loggedIn ? "ออกจากระบบ" : "เข้าสู่ระบบ";
        _site.Text = _forum == "" ? "ยังไม่ได้เลือกเว็บ" : _forum;
        _session.Text = !loggedIn ? "○ ยังไม่ได้เข้าสู่ระบบ" : _user == "" ? "● เข้าสู่ระบบแล้ว" : $"● เข้าสู่ระบบแล้ว: {_user}";
        _session.ForeColor = loggedIn ? Color.SeaGreen : SystemColors.GrayText;
        foreach (Control c in new Control[] { _account, _byTopic, _byBoard, _ids, _images,
                     _attachments, _parallel, _delay, _out, _browse, _start }) c.Enabled = idle;
        _refresh.Enabled = idle && _byTopic.Checked;
        _maxTopics.Enabled = idle && _byBoard.Checked;
        _ids.PlaceholderText = _byBoard.Checked ? "เลขบอร์ด เช่น 5 7" : "เลขหรือลิงก์กระทู้ คั่นด้วยเว้นวรรคหรือขึ้นบรรทัดใหม่";
        _stop.Enabled = !idle;
        ShowChecked();
        _open.Enabled = File.Exists(IndexPath);
    }

    private string[] CheckedIds() =>
        _topics.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => i.Text).ToArray();

    private void ShowChecked()
    {
        var count = CheckedIds().Length;
        _update.Text = $"โหลดใหม่ที่เลือก ({count})";
        _update.Enabled = _running is null && count > 0;
        _delete.Text = $"ลบที่เลือก ({count})";
        _delete.Enabled = _running is null && count > 0;
        _check.Text = count > 0 ? $"ตรวจโพสต์ใหม่ที่เลือก ({count})" : "ตรวจโพสต์ใหม่ทั้งหมด";
        _check.Enabled = _running is null && _topics.Items.Count > 0;
        _checkAll.Checked = count > 0 && count == _topics.Items.Count;
        _checkAll.Enabled = _topics.Items.Count > 0;
    }

    /// <summary>Lists the folder's topics, in the background because adding an older folder to the database can take a while.</summary>
    private async Task ShowTopicsAsync(bool keepChecked = false)
    {
        var folder = _out.Text.Trim();
        var number = ++_listing;
        if (folder != _shownFolder) Fill([], []); // or the buttons would act on the other folder's topics
        _shownFolder = folder;
        var saved = await Task.Run(() =>
        {
            try { return Library.Topics(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; } // folder still being typed
        });
        if (IsDisposed || number != _listing) return;
        Fill(saved, keepChecked ? [.. CheckedIds()] : []);
        _open.Enabled = File.Exists(IndexPath);
    }

    private void Fill(List<SavedTopic> saved, HashSet<string> ticked)
    {
        _filling = true;
        _topics.BeginUpdate();
        _topics.Items.Clear();
        _topics.Items.AddRange(saved.Select(t => new ListViewItem(
            [t.Id.ToString(), t.Title, t.Pages.ToString(), t.Saved.ToString("g"), NewPostsText(t)]) { Tag = t, ToolTipText = t.Title, Checked = ticked.Contains(t.Id.ToString()) }).ToArray());
        _topics.EndUpdate();
        _filling = false;
        ShowChecked();
        _topicsTab.Text = $"กระทู้ที่โหลดแล้ว ({saved.Count})";
        FitColumns();
    }

    /// <summary>The title takes whatever width the other columns leave.</summary>
    private void FitColumns()
    {
        var others = _topics.Columns.Cast<ColumnHeader>().Where(c => c.Index != 1).Sum(c => c.Width);
        _topics.Columns[1].Width = Math.Max(LogicalToDeviceUnits(120), _topics.ClientSize.Width - others);
    }

    private void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { _status.Text = $"เปิดไม่ได้: {e.Message}"; }
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { InitialDirectory = _out.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK) _out.Text = dialog.SelectedPath;
    }

    private void LoadSettings()
    {
        _out.Text = @"C:\SmfClaw"; // not Documents: OneDrive may upload it
        var (forum, user) = SessionStore.LoadLast();
        (_forum, _user) = (forum ?? "", user ?? "");
        try
        {
            if (!File.Exists(SettingsPath) || JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) is not { } s) return;
            if (!string.IsNullOrWhiteSpace(s.Out)) _out.Text = s.Out;
            _images.Checked = s.Images;
            _parallel.Value = Math.Clamp(s.Parallel, _parallel.Minimum, _parallel.Maximum);
            _delay.Value = Math.Clamp(s.Delay, _delay.Minimum, _delay.Maximum);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { } // defaults will do
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(SessionStore.Folder);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(
                new Settings(_out.Text.Trim(), _images.Checked, (int)_parallel.Value, _delay.Value)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // not worth stopping for
    }

    private void Append(string text) => Post(() => _log.AppendText(text));

    private void Post(Action action)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { } // the window closed meanwhile
    }

    // ---------- layout ----------
    private static Button NewButton(string name, string text) =>
        new() { Name = name, Text = text, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        foreach (var c in controls)
        {
            c.Anchor = AnchorStyles.Left;
            row.Controls.Add(c);
        }
        return row;
    }

    private static TableLayoutPanel Grid(params (string Caption, Control Content)[] rows)
    {
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (caption, content) in rows)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(Caption(caption));
            grid.Controls.Add(content);
        }
        return grid;
    }

    private static GroupBox Group(string text, Control content)
    {
        var box = new GroupBox { Text = text, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8) };
        box.Controls.Add(content);
        return box;
    }

    /// <summary>Shows CHANGELOG.md, which uses only headings, "- " items and `code`.</summary>
    private RichTextBox ChangeLog()
    {
        // Its own font: inheriting one later would reset the headings.
        var box = new RichTextBox { Name = "changes", Font = Font, Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window };
        using var reader = new StreamReader(typeof(MainForm).Assembly.GetManifestResourceStream("CHANGELOG.md")!);
        var heading = new Font(Font.FontFamily, 13, FontStyle.Bold);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("# ")) continue; // the tab already says it
            box.SelectionFont = line.StartsWith("## ") ? heading : Font;
            box.AppendText((line.StartsWith("## ") ? line[3..] : line.StartsWith("- ") ? "•  " + line[2..] : line).Replace("`", "") + "\n");
        }
        box.Select(0, 0);
        return box;
    }

    private void BuildLayout()
    {
        var folder = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folder.Controls.Add(_out);
        folder.Controls.Add(_browse);

        foreach (var (text, width) in new[] { ("เลข", 100), ("ชื่อกระทู้", 300), ("หน้า", 60), ("โหลดเมื่อ", 150), ("โพสต์ใหม่", 90) })
            _topics.Columns.Add(text, LogicalToDeviceUnits(width));
        var saved = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(6) };
        saved.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        saved.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        saved.Controls.Add(Row(_checkAll, _check, _update, _delete));
        saved.Controls.Add(_topics);
        _topicsTab.UseVisualStyleBackColor = true;
        _topicsTab.Controls.Add(saved);

        var root = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(10) };
        Control[] parts =
        [
            Group("เว็บบอร์ด", Grid(
                ("ที่อยู่เว็บ", _site),
                ("บัญชี", Row(_session, _account)))),
            Group("ดาวน์โหลด", Grid(
                ("แบบ", Row(_byTopic, _byBoard, Caption("จำกัดจำนวนกระทู้ (0 = ทั้งหมด)"), _maxTopics)),
                ("รายการ", _ids),
                ("ตัวเลือก", Row(_images, _attachments, _refresh)),
                ("ความเร็ว", Row(Caption("โหลดพร้อมกัน"), _parallel, Caption("เว้นช่วง (วินาที)"), _delay)),
                ("เก็บไว้ที่", folder))),
            Row(_start, _stop, _open),
            _bar,
            _status,
            _log,
        ];
        foreach (var part in parts)
        {
            root.RowStyles.Add(part == _log ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            root.Controls.Add(part);
        }
        _downloadTab.Controls.Add(root);
        _changesTab.Controls.Add(ChangeLog());
        _tabs.TabPages.AddRange([_downloadTab, _topicsTab, _changesTab]);
        Controls.Add(_tabs);
    }
}
