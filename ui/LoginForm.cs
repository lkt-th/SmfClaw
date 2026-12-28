namespace SmfClaw.Ui;

/// <summary>Asks for the forum and login. OK means logged in; Ignore means continue as a guest.</summary>
public sealed class LoginForm : Form
{
    private readonly TextBox _forum = new() { Name = "forum", Width = 380, PlaceholderText = "https://example.com/webboard/index.php" };
    private readonly TextBox _user = new() { Name = "user", Width = 380 };
    private readonly TextBox _password = new() { Name = "password", Width = 380, UseSystemPasswordChar = true };
    private readonly Label _message = new() { Name = "message", AutoSize = true, MaximumSize = new Size(380, 0), MinimumSize = new Size(0, 44) };
    private readonly Button _login = new() { Name = "login", Text = "เข้าสู่ระบบ", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private readonly Button _guest = new() { Name = "guest", Text = "ใช้โดยไม่เข้าสู่ระบบ", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private CancellationTokenSource? _running;

    public string Forum { get; private set; } = "";
    public string User => _user.Text.Trim();

    public LoginForm(string forum, string user, string message = "")
    {
        Text = "เข้าสู่ระบบ - SmfClaw";
        Icon = MainForm.AppIcon;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        (MaximizeBox, MinimizeBox, ShowInTaskbar) = (false, false, false);
        StartPosition = FormStartPosition.CenterParent;
        (AutoSize, AutoSizeMode) = (true, AutoSizeMode.GrowAndShrink);
        (_forum.Text, _user.Text, _message.Text) = (forum, user, message);

        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        buttons.Controls.AddRange([_login, _guest]);
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(14) };
        foreach (var (caption, control) in new (string, Control)[]
                 { ("ที่อยู่เว็บ", _forum), ("ชื่อผู้ใช้", _user), ("รหัสผ่าน", _password), ("", _message), ("", buttons) })
        {
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left });
            grid.Controls.Add(control);
        }
        Controls.Add(grid);

        AcceptButton = _login;
        _login.Click += async (_, _) => await LoginAsync();
        _guest.Click += (_, _) => { if (ReadForum()) DialogResult = DialogResult.Ignore; };
        Shown += (_, _) => (_forum.Text == "" ? _forum : _user.Text == "" ? _user : _password).Focus();
        FormClosing += (_, e) =>
        {
            // Let a login in progress stop first; LoginAsync then closes the window.
            if (_running is null) return;
            e.Cancel = true;
            _running.Cancel();
        };
    }

    private bool ReadForum()
    {
        try
        {
            Forum = Options.ForumUrl(_forum.Text.Trim()).AbsoluteUri;
            return true;
        }
        catch (ArgumentException)
        {
            Show("ที่อยู่เว็บต้องขึ้นต้นด้วย http:// หรือ https://", error: true);
            return false;
        }
    }

    private async Task LoginAsync()
    {
        if (_running is not null || !ReadForum()) return;
        if (User == "" || _password.Text == "")
        {
            Show("กรุณาใส่ชื่อผู้ใช้และรหัสผ่าน", error: true);
            return;
        }

        using var cts = new CancellationTokenSource();
        _running = cts;
        SetEnabled(false);
        Show("กำลังเข้าสู่ระบบ...", error: false);
        // The reason for a failure is shown here as well as in the main window's log.
        var errors = new StringWriter();
        var log = Console.Error;
        Console.SetError(errors);
        var code = 1;
        try
        {
            string[] line = ["login", Forum, "--user", User, "--pass", _password.Text];
            code = await Task.Run(() => Commands.RunAsync(line, cts.Token));
        }
        catch (Exception e) { errors.WriteLine($"Error: {e.Message}"); }
        finally
        {
            Console.SetError(log);
            log.Write(errors.ToString());
            _running = null;
        }

        if (code == 0) DialogResult = DialogResult.OK;
        else if (cts.IsCancellationRequested) Close();
        else
        {
            SetEnabled(true);
            var reason = errors.ToString().Trim().Split('\n')[^1].Trim();
            Show("เข้าสู่ระบบไม่สำเร็จ: " + reason.Replace("Error: login failed: ", "").Replace("Error: ", ""), error: true);
            _password.SelectAll();
            _password.Focus();
        }
    }

    private void SetEnabled(bool enabled)
    {
        foreach (Control c in new Control[] { _forum, _user, _password, _login, _guest }) c.Enabled = enabled;
    }

    private void Show(string text, bool error)
    {
        _message.Text = text;
        _message.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
    }
}
