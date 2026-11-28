using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Enkro SSH")]
[assembly: System.Reflection.AssemblyProduct("Enkro SSH")]

public sealed class Server
{
    public string Name { get; set; }
    public string Address { get; set; }
    public string Host { get; set; }
    public string User { get; set; }
    public int Port { get; set; }
    public string Password { get; set; }
    public string Fingerprint { get; set; }
    public int Day { get; set; }
    public int SecondDay { get; set; }
    public DateTime Added { get; set; }
    public DateTime Covered { get; set; }
    public DateTime LastAttempt { get; set; }
    public string Status { get; set; }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var mutex = new Mutex(true, "Local\\SSHOpiekun.Application", out first))
        {
            if (!first)
            {
                if (!args.Contains("--background")) SignalOpen();
                return;
            }
            try { Application.Run(new Dashboard(args.Contains("--background"))); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Enkro SSH", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
    }

    internal static void SignalOpen()
    {
        try { using (var signal = EventWaitHandle.OpenExisting("Local\\SSHOpiekun.Open")) signal.Set(); }
        catch (WaitHandleCannotBeOpenedException) { }
    }
}

static class Ssh
{
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static string Quote(string value) { return "\"" + value + "\""; }

    static Process Start(string executable, string arguments)
    {
        var info = new ProcessStartInfo(executable, arguments) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        };
        var process = Process.Start(info);
        process.StandardInput.Close();
        return process;
    }

    static void Finish(Process process, int milliseconds)
    {
        if (process.WaitForExit(milliseconds)) return;
        try { process.Kill(); } catch (InvalidOperationException) { }
        throw new TimeoutException("Przekroczono limit czasu połączenia SSH.");
    }

    public static Server Parse(string address)
    {
        Uri uri;
        if (address.IndexOfAny(new[] { '\\', '/', '?', '#', '"', '%', ' ' }) >= 0 ||
            !Uri.TryCreate("ssh://" + address, UriKind.Absolute, out uri) ||
            !System.Text.RegularExpressions.Regex.IsMatch(uri.UserInfo, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$") ||
            uri.Port == 0 || uri.Host.StartsWith("-") ||
            (uri.HostNameType != UriHostNameType.Dns && uri.HostNameType != UriHostNameType.IPv4 && uri.HostNameType != UriHostNameType.IPv6))
            throw new ArgumentException("Wpisz adres w formacie login@host:port, np. admin@serwer.pl:22.");
        return new Server { Address = address, Host = uri.IdnHost.Trim('[', ']'), User = uri.UserInfo, Port = uri.Port < 0 ? 22 : uri.Port };
    }

    static string Plink { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plink.exe"); } }

    static string SessionArguments(Server server, bool terminal = false)
    {
        return "-ssh -batch " + (terminal ? "-t -no-antispoof" : "-T") +
            " -noagent -noshare -P " + server.Port + " -l " + Quote(server.User);
    }

    public static string Fingerprint(Server server)
    {
        // Require a deliberately mismatched pin so Plink exits at host verification, before authentication.
        const string probePin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        using (var process = Start(Plink, "-v " + SessionArguments(server) + " -hostkey " + Quote(probePin) +
            " " + Quote(server.Host) + " exit"))
        {
            process.BeginOutputReadLine();
            var errors = process.StandardError.ReadToEndAsync();
            Finish(process, 15000);
            var error = errors.Result;
            var fingerprint = System.Text.RegularExpressions.Regex.Match(error,
                @"(?m)^Host key fingerprint is:\s*\r?\n[^\r\n]+?\s(SHA256:[a-zA-Z0-9+/]{43})[ \t]*\r?$");
            if (process.ExitCode != 0 && error.Contains("FATAL ERROR: Host key not in manually configured list") && fingerprint.Success)
                return fingerprint.Groups[1].Value;
            var detail = error.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Length > 0);
            throw new IOException("Nie udało się odczytać klucza SSH. Sprawdź adres, port i dostępność serwera. " + detail);
        }
    }

    public static void Connect(Server server, bool terminal = false)
    {
        var pipeName = "SSHOpiekun-" + Guid.NewGuid().ToString("N");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User,
            PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        var secret = ProtectedData.Unprotect(Convert.FromBase64String(server.Password), null, DataProtectionScope.CurrentUser);
        try
        {
            using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 4096, security))
            {
                var waiting = pipe.BeginWaitForConnection(null, null);
                var arguments = SessionArguments(server, terminal) +
                    " -hostkey " + Quote(server.Fingerprint) + " -pwfile " + Quote(@"\\.\pipe\" + pipeName) +
                    " " + Quote(server.Host) + (terminal ? "" : " " + Quote("uptime && sleep 15"));
                using (var process = terminal
                    ? Process.Start(new ProcessStartInfo(Plink, arguments) { UseShellExecute = false })
                    : Start(Plink, arguments))
                {
                    var output = terminal ? null : process.StandardOutput.ReadToEndAsync();
                    var errors = terminal ? null : process.StandardError.ReadToEndAsync();
                    var limit = Stopwatch.StartNew();
                    using (var ready = waiting.AsyncWaitHandle)
                    {
                        while (!ready.WaitOne(100) && !process.HasExited && limit.ElapsedMilliseconds < 10000) { }
                        if (ready.WaitOne(0))
                        {
                            pipe.EndWaitForConnection(waiting);
                            pipe.Write(secret, 0, secret.Length);
                            pipe.WriteByte(10);
                            pipe.Dispose();
                        }
                        else if (terminal)
                        {
                            if (!process.HasExited) process.Kill();
                            throw new IOException("Nie udało się przekazać hasła do terminala SSH.");
                        }
                    }
                    if (terminal)
                    {
                        if (process.WaitForExit(1000) && process.ExitCode != 0)
                            throw new IOException("Terminal SSH zakończył połączenie z kodem " + process.ExitCode + ".");
                        return;
                    }
                    Finish(process, 45000);
                    if (process.ExitCode != 0)
                    {
                        var error = errors.Result.Trim();
                        if (error.Length == 0) error = output.Result.Trim();
                        throw new IOException(error.Length == 0 ? "SSH zakończył się z kodem " + process.ExitCode : error);
                    }
                }
            }
        }
        finally { Array.Clear(secret, 0, secret.Length); }
    }
}

sealed class AppPalette
{
    readonly bool dark;
    readonly bool highContrast;
    public Color Background { get { return highContrast ? SystemColors.Window : dark ? Color.FromArgb(27, 31, 40) : Color.FromArgb(245, 247, 251); } }
    public Color Surface { get { return highContrast ? SystemColors.Window : dark ? Color.FromArgb(36, 43, 55) : Color.White; } }
    public Color Text { get { return highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(232, 237, 246) : Color.FromArgb(28, 43, 75); } }
    public Color Muted { get { return highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(170, 183, 203) : Color.DimGray; } }
    public Color Border { get { return highContrast ? SystemColors.WindowText : dark ? Color.FromArgb(77, 91, 115) : Color.FromArgb(195, 205, 224); } }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string subApp, string subId);

    public AppPalette(bool dark, bool highContrast)
    {
        this.dark = dark;
        this.highContrast = highContrast;
    }

    public void Apply(Control control)
    {
        control.ForeColor = Text;
        control.BackColor = Background;
        if (control.Tag as string == "muted") control.ForeColor = Muted;
        var button = control as Button;
        if (button != null)
        {
            bool primary = button.Tag as string == "primary";
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = primary ? (highContrast ? SystemColors.Highlight : Color.FromArgb(40, 79, 170)) : Surface;
            button.ForeColor = primary ? (highContrast ? SystemColors.HighlightText : Color.White) : Text;
            button.FlatAppearance.BorderColor = Border;
            var themedButton = button as DashboardButton;
            if (themedButton != null) themedButton.DisabledText = Muted;
        }
        if (control is TextBoxBase || control is NumericUpDown || control is ListView)
        {
            control.BackColor = Surface;
            SetWindowTheme(control.Handle, dark && !highContrast ? "DarkMode_Explorer" : "Explorer", null);
        }
        var form = control as Form;
        if (form != null)
        {
            int value = dark && !highContrast ? 1 : 0;
            if (DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref value, sizeof(int));
        }
        foreach (Control child in control.Controls) Apply(child);
        control.Invalidate();
    }
}

sealed class DashboardButton : Button
{
    public Color DisabledText { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Enabled) { base.OnPaint(e); return; }
        using (var brush = new SolidBrush(BackColor)) e.Graphics.FillRectangle(brush, ClientRectangle);
        using (var pen = new Pen(FlatAppearance.BorderColor)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, DisabledText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

sealed class Dashboard : Form
{
    readonly string dataFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SSH Opiekun", "servers.json");
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly List<Server> servers;
    readonly ListView list = new ListView();
    readonly Label status = new Label();
    readonly Button add = new DashboardButton(), edit = new DashboardButton(), run = new DashboardButton(), remove = new DashboardButton();
    readonly Button terminal = new DashboardButton();
    readonly Button theme = new Button();
    readonly ContextMenuStrip themeMenu = new ContextMenuStrip();
    readonly ContextMenuStrip serverMenu = new ContextMenuStrip();
    readonly List<Form> dialogs = new List<Form>();
    readonly NotifyIcon tray;
    readonly Icon appIcon;
    readonly Bitmap headerLogo;
    readonly System.Windows.Forms.Timer timer;
    readonly EventWaitHandle showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\SSHOpiekun.Open");
    IntPtr wakeTimer;
    bool busy, exiting, editing, renaming, openingTerminal, wakeAvailable;
    DateTime armedFor;
    DateTime nextThemeCheck;
    AppPalette palette;
    string themeMode;
    bool appliedDark, appliedHighContrast;
    string ThemeFile { get { return Path.Combine(Path.GetDirectoryName(dataFile), "theme.txt"); } }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWaitableTimer(IntPtr attributes, bool manualReset, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr argument, bool resume);
    [DllImport("kernel32.dll")] static extern bool CancelWaitableTimer(IntPtr timer);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    public Dashboard(bool background)
    {
        servers = File.Exists(dataFile) ? json.Deserialize<List<Server>>(File.ReadAllText(dataFile)) : new List<Server>();
        Text = "Enkro SSH";
        using (var artwork = typeof(Dashboard).Assembly.GetManifestResourceStream("SSHOpiekun.ico"))
        using (var icon = new Icon(artwork, 48, 48))
            appIcon = (Icon)icon.Clone();
        Icon = appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(985, 470);
        MinimumSize = new Size(850, 400);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 247, 251);
        using (var artwork = typeof(Dashboard).Assembly.GetManifestResourceStream("SSHOpiekun.Header.png"))
        using (var image = new Bitmap(artwork))
            headerLogo = new Bitmap(image);
        var logo = new PictureBox { Image = headerLogo, SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(20, 18, 57, 57), TabStop = false };
        var title = new Label { Text = "Enkro SSH", Font = new Font("Segoe UI", 22, FontStyle.Bold), ForeColor = Color.FromArgb(28, 43, 75), AutoSize = true, Location = new Point(82, 15) };
        var description = new Label { Text = "Zaplanowane połączenia SSH", Tag = "muted", AutoSize = true, Location = new Point(85, 61) };
        Controls.AddRange(new Control[] {logo, title, description});
        themeMode = ReadTheme();
        foreach (var name in new[] { "Systemowy", "Jasny", "Ciemny" })
        {
            var item = new ToolStripMenuItem(name);
            item.Click += delegate { SelectTheme(item.Text); };
            themeMenu.Items.Add(item);
        }
        theme.SetBounds(815, 26, 147, 34);
        theme.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        theme.AccessibleName = "Wybierz motyw aplikacji";
        theme.Click += delegate { themeMenu.Show(theme, new Point(0, theme.Height)); };
        Controls.Add(theme);
        list.SetBounds(23, 104, 939, 264);
        list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        list.View = View.Details;
        list.BorderStyle = BorderStyle.None;
        list.FullRowSelect = true;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.ShowItemToolTips = true;
        list.OwnerDraw = true;
        list.DrawItem += delegate(object sender, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
        list.DrawSubItem += delegate(object sender, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
        list.DrawColumnHeader += delegate(object sender, DrawListViewColumnHeaderEventArgs e) {
            using (var brush = new SolidBrush(palette.Background)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var pen = new Pen(palette.Border)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var bounds = Rectangle.Inflate(e.Bounds, -6, 0);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, bounds, palette.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };
        list.Columns.Add("Nazwa", 148);
        list.Columns.Add("Adres SSH", 220);
        list.Columns.Add("Dni miesiąca", 96);
        list.Columns.Add("Następny termin", 145);
        list.Columns.Add("Ostatnia próba", 143);
        list.Columns.Add("Wynik", 175);
        list.LabelEdit = true;
        list.BeforeLabelEdit += delegate(object sender, LabelEditEventArgs e) {
            e.CancelEdit = busy || editing;
            renaming = !e.CancelEdit;
        };
        list.AfterLabelEdit += RenameServer;
        serverMenu.Items.Add("Zmień nazwę", null, delegate {
            if (Selected != null) list.SelectedItems[0].BeginEdit();
        });
        serverMenu.Items.Add("Otwórz terminal", null, async delegate { await OpenTerminal(); });
        list.MouseUp += delegate(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Right) return;
            var row = list.GetItemAt(e.X, e.Y);
            if (row == null) return;
            row.Selected = true;
            row.Focused = true;
            serverMenu.Items[0].Enabled = !busy && !editing;
            serverMenu.Items[1].Enabled = !openingTerminal;
            serverMenu.Show(list, e.Location);
        };
        list.SelectedIndexChanged += delegate { Buttons(); };
        list.DoubleClick += async delegate { if (!busy && !editing && Selected != null) await Configure(Selected); };
        Controls.Add(list);
        Place(add, "Dodaj serwer", 23, 128, true);
        Place(edit, "Edytuj", 161, 94, false);
        Place(terminal, "Otwórz terminal", 265, 155, true);
        Place(run, "Sprawdź połączenie", 430, 170, false);
        Place(remove, "Usuń", 610, 95, false);
        add.Click += async delegate { await Configure(null); };
        edit.Click += async delegate { await Configure(Selected); };
        run.Click += async delegate { if (Selected != null) await Execute(Selected); };
        terminal.Click += async delegate { await OpenTerminal(); };
        remove.Click += delegate {
            var server = Selected;
            if (server != null && MessageBox.Show(this, "Usunąć zapis i harmonogram dla " + server.Address + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                var index = servers.IndexOf(server);
                servers.RemoveAt(index);
                try { Save(); }
                catch (Exception ex) { servers.Insert(index, server); Report(ex.Message); }
                RefreshList(null);
            }
        };
        status.SetBounds(23, 427, 939, 25);
        status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        status.AutoEllipsis = true;
        status.Tag = "muted";
        Controls.Add(status);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Otwórz", null, delegate { Open(); });
        menu.Items.Add("Zakończ monitorowanie", null, delegate { Exit(); });
        tray = new NotifyIcon { Icon = appIcon, Text = "Enkro SSH", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += delegate { Open(); };
        tray.BalloonTipClicked += delegate { Open(); };
        wakeTimer = CreateWaitableTimer(IntPtr.Zero, false, null);
        timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += async delegate {
            if (showSignal.WaitOne(0)) Open();
            if (DateTime.UtcNow >= nextThemeCheck) UpdateTheme(false);
            if (!busy && !editing && !renaming) await CheckSchedule();
        };
        if (background) { ShowInTaskbar = false; WindowState = FormWindowState.Minimized; }
        UpdateTheme(true);
        Shown += async delegate {
            if (background) Hide();
            RefreshList(null);
            timer.Start();
            await CheckSchedule();
        };
        FormClosing += delegate(object sender, FormClosingEventArgs args) {
            if (!exiting && args.CloseReason == CloseReason.UserClosing) { args.Cancel = true; Hide(); }
        };
        FormClosed += delegate {
            timer.Dispose(); tray.Dispose(); showSignal.Dispose(); themeMenu.Dispose(); serverMenu.Dispose();
            headerLogo.Dispose(); appIcon.Dispose();
            if (wakeTimer != IntPtr.Zero) CloseHandle(wakeTimer);
        };
    }

    Server Selected { get { return list.SelectedItems.Count == 0 ? null : (Server)list.SelectedItems[0].Tag; } }

    void RenameServer(object sender, LabelEditEventArgs e)
    {
        renaming = false;
        if (e.Label == null) return;
        e.CancelEdit = true;
        if (e.Item < 0 || e.Item >= list.Items.Count) return;
        var server = (Server)list.Items[e.Item].Tag;
        var name = e.Label.Trim();
        if (name.Length > 80) { Report("Nazwa serwera może mieć maksymalnie 80 znaków."); return; }
        var previous = server.Name;
        server.Name = name;
        try { Save(); }
        catch (Exception ex) { server.Name = previous; Report(ex.Message); return; }
        BeginInvoke(new Action(() => RefreshList(server)));
    }

    async Task OpenTerminal()
    {
        var server = Selected;
        if (server == null || openingTerminal) return;
        openingTerminal = true;
        Buttons();
        try { await Task.Run(() => Ssh.Connect(server, true)); }
        catch (Exception ex) { Report(server.Address + " — " + ex.Message); }
        finally { openingTerminal = false; Buttons(); }
    }

    string ReadTheme()
    {
        try
        {
            if (File.Exists(ThemeFile))
            {
                var saved = File.ReadAllText(ThemeFile).Trim();
                if (saved == "Jasny" || saved == "Ciemny") return saved;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "Systemowy";
    }

    void SelectTheme(string mode)
    {
        themeMode = mode;
        UpdateTheme(true);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ThemeFile));
            File.WriteAllText(ThemeFile, mode);
        }
        catch (IOException ex) { Report("Nie udało się zapisać motywu. " + ex.Message); }
        catch (UnauthorizedAccessException ex) { Report("Nie udało się zapisać motywu. " + ex.Message); }
    }

    void UpdateTheme(bool force)
    {
        nextThemeCheck = DateTime.UtcNow.AddSeconds(5);
        bool highContrast = SystemInformation.HighContrast;
        bool dark = themeMode == "Ciemny";
        if (themeMode == "Systemowy")
        {
            var light = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            dark = light is int && (int)light == 0;
        }
        if (!force && dark == appliedDark && highContrast == appliedHighContrast) return;
        appliedDark = dark;
        appliedHighContrast = highContrast;
        palette = new AppPalette(dark, highContrast);
        theme.Text = "Motyw: " + themeMode;
        themeMenu.BackColor = palette.Surface;
        themeMenu.ForeColor = palette.Text;
        serverMenu.BackColor = palette.Surface;
        serverMenu.ForeColor = palette.Text;
        foreach (ToolStripMenuItem item in themeMenu.Items)
        {
            item.Checked = item.Text == themeMode;
            item.ForeColor = palette.Text;
        }
        palette.Apply(this);
        foreach (var dialog in dialogs) palette.Apply(dialog);
    }

    DialogResult ShowThemedDialog(Form dialog)
    {
        palette.Apply(dialog);
        dialogs.Add(dialog);
        try { return dialog.ShowDialog(this); }
        finally { dialogs.Remove(dialog); }
    }

    void Place(Button button, string label, int x, int width, bool primary)
    {
        button.Text = label;
        if (primary) button.Tag = "primary";
        button.SetBounds(x, 385, width, 34);
        button.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = primary ? Color.FromArgb(40, 79, 170) : Color.White;
        button.ForeColor = primary ? Color.White : Color.FromArgb(28, 43, 75);
        button.FlatAppearance.BorderColor = Color.FromArgb(195, 205, 224);
        Controls.Add(button);
    }

    void Open()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    void Exit()
    {
        if (busy || editing) { Report("Poczekaj na zakończenie bieżącej operacji."); return; }
        exiting = true;
        Close();
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dataFile));
        var temporary = dataFile + ".tmp";
        File.WriteAllText(temporary, json.Serialize(servers));
        if (File.Exists(dataFile)) File.Replace(temporary, dataFile, null);
        else File.Move(temporary, dataFile);
    }

    static IEnumerable<DateTime> Slots(Server server, DateTime now)
    {
        var month = new DateTime(now.Year, now.Month, 1);
        for (int offset = -2; offset <= 2; offset++)
        {
            var start = month.AddMonths(offset);
            var lastDay = DateTime.DaysInMonth(start.Year, start.Month);
            var days = new[] {server.Day, server.SecondDay}.Where(day => day > 0)
                .Select(day => Math.Min(day, lastDay)).Distinct().OrderBy(day => day);
            foreach (var day in days)
                yield return start.AddDays(day - 1).AddHours(12);
        }
    }

    static DateTime Due(Server server, DateTime now)
    {
        return Slots(server, now).Where(slot => slot <= now).Select(slot => slot.ToUniversalTime()).Where(slot => slot >= server.Added && slot > server.Covered).LastOrDefault();
    }

    static DateTime Next(Server server, DateTime now) { return Slots(server, now).First(slot => slot > now); }
    static string Display(DateTime date) { return date == DateTime.MinValue ? "—" : date.ToLocalTime().ToString("dd.MM.yyyy HH:mm"); }

    void ArmWake(DateTime now)
    {
        var next = servers.Count == 0 ? DateTime.MinValue : servers.Min(server => Next(server, now));
        if (wakeTimer == IntPtr.Zero || next == armedFor) return;
        CancelWaitableTimer(wakeTimer);
        armedFor = next;
        if (next == DateTime.MinValue) return;
        var fileTime = DateTime.SpecifyKind(next, DateTimeKind.Local).ToFileTimeUtc();
        wakeAvailable = SetWaitableTimer(wakeTimer, ref fileTime, 0, IntPtr.Zero, IntPtr.Zero, true) && Marshal.GetLastWin32Error() != 50;
    }

    void RefreshList(Server selection)
    {
        var now = DateTime.Now;
        ArmWake(now);
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var server in servers)
        {
            var days = server.Day.ToString() + (server.SecondDay == 0 ? "" : " i " + server.SecondDay);
            var next = Due(server, now) != DateTime.MinValue ? "Do nadrobienia" : Display(Next(server, now));
            var result = server.Status ?? "Oczekuje";
            var name = string.IsNullOrWhiteSpace(server.Name) ? server.Host : server.Name;
            var row = new ListViewItem(new[] { name, server.Address, days, next, Display(server.LastAttempt), result.Replace('\r', ' ').Replace('\n', ' ') });
            row.Tag = server;
            row.ToolTipText = result;
            list.Items.Add(row);
            if (server == selection) row.Selected = true;
        }
        list.EndUpdate();
        status.Text = servers.Count == 0 ? "Dodaj serwer, aby rozpocząć monitorowanie." :
            "Harmonogram działa o 12:00 czasu Windows. " + (wakeAvailable ? "Wybudzanie zależy od ustawień zasilania." : "Zaległe próby ruszą po wznowieniu pracy Windows.");
        Buttons();
    }

    void Buttons()
    {
        add.Enabled = !busy && !editing;
        edit.Enabled = run.Enabled = remove.Enabled = add.Enabled && Selected != null;
        terminal.Enabled = !openingTerminal && Selected != null;
    }

    async Task CheckSchedule()
    {
        var now = DateTime.Now;
        ArmWake(now);
        var utc = now.ToUniversalTime();
        var server = servers.FirstOrDefault(item => (Due(item, now) != DateTime.MinValue || (item.Covered == DateTime.MinValue && item.Status != null && item.Status.StartsWith("Błąd: "))) &&
            (item.LastAttempt > utc || utc - item.LastAttempt >= TimeSpan.FromMinutes(30)));
        if (server != null) await Execute(server);
    }

    void Report(string message)
    {
        status.Text = message;
        tray.ShowBalloonTip(10000, "Enkro SSH", message.Length > 240 ? message.Substring(0, 240) : message, ToolTipIcon.Error);
    }

    async Task Execute(Server server)
    {
        busy = true;
        Buttons();
        var start = DateTime.Now;
        var due = Due(server, start);
        var previouslyFailed = server.Status != null && server.Status.StartsWith("Błąd: ");
        string failure = null;
        status.Text = "Łączenie z " + server.Address + "…";
        try
        {
            try { await Task.Run(() => Ssh.Connect(server)); }
            catch (Exception ex) { failure = ex.Message; }
            if (failure == null && due != DateTime.MinValue) server.Covered = due;
            server.LastAttempt = start.ToUniversalTime();
            server.Status = failure == null ? "Połączenie udane" : "Błąd: " + failure;
            try { Save(); }
            catch (Exception ex) { failure = "Nie udało się zapisać wyniku. " + ex.Message; previouslyFailed = false; }
        }
        finally
        {
            busy = false;
            RefreshList(server);
            if (failure != null && !previouslyFailed) Report(server.Address + " — " + failure);
        }
    }

    async Task Configure(Server current)
    {
        editing = true;
        Buttons();
        try
        {
            using (var dialog = new ServerDialog(current))
            {
                if (ShowThemedDialog(dialog) != DialogResult.OK) return;
                var server = dialog.Result;
                status.Text = "Sprawdzanie klucza serwera…";
                if (current != null && current.Address == server.Address) server.Fingerprint = current.Fingerprint;
                else
                {
                    server.Fingerprint = await Task.Run(() => Ssh.Fingerprint(server));
                    using (var confirm = new Form { Text = "Klucz SSH serwera", Font = Font, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(560, 151) })
                    {
                        var label = new Label { Text = "Porównaj odcisk z kluczem podanym przez dostawcę serwera.", Location = new Point(16, 15), AutoSize = true };
                        var key = new TextBox { Text = server.Fingerprint, ReadOnly = true, Location = new Point(16, 47), Width = 528 };
                        var yes = new Button { Text = "Potwierdzam klucz", DialogResult = DialogResult.OK, Location = new Point(263, 97), Size = new Size(160, 32) };
                        var no = new Button { Text = "Anuluj", DialogResult = DialogResult.Cancel, Location = new Point(432, 97), Size = new Size(112, 32) };
                        confirm.Controls.AddRange(new Control[] { label, key, yes, no });
                        confirm.CancelButton = no;
                        if (ShowThemedDialog(confirm) != DialogResult.OK) return;
                    }
                }
                int index = current == null ? servers.Count : servers.IndexOf(current);
                if (current == null) servers.Add(server); else servers[index] = server;
                try { Save(); }
                catch { if (current == null) servers.RemoveAt(index); else servers[index] = current; throw; }
                await Execute(server);
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { editing = false; RefreshList(Selected); }
    }
}

sealed class ServerDialog : Form
{
    readonly TextBox name = new TextBox(), address = new TextBox(), password = new TextBox();
    readonly NumericUpDown day = new NumericUpDown(), second = new NumericUpDown();
    readonly CheckBox twice = new CheckBox();
    public Server Result { get; private set; }

    public ServerDialog(Server current)
    {
        Text = current == null ? "Dodaj serwer" : "Edytuj serwer";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(464, 358);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        BackColor = Color.FromArgb(245, 247, 251);
        LabelAt("Nazwa serwera (opcjonalnie)", 18, 15);
        name.SetBounds(18, 43, 428, 27);
        name.MaxLength = 80;
        name.Text = current == null ? "" : current.Name;
        LabelAt("Adres SSH, np. admin@serwer.pl:22", 18, 82);
        address.SetBounds(18, 110, 428, 27);
        address.Text = current == null ? "" : current.Address;
        LabelAt(current == null ? "Hasło SSH" : "Nowe hasło SSH (opcjonalnie)", 18, 149);
        password.SetBounds(18, 177, 428, 27);
        password.UseSystemPasswordChar = true;
        LabelAt("Dzień miesiąca (godz. 12:00)", 18, 218);
        day.SetBounds(18, 247, 69, 27);
        day.Minimum = second.Minimum = 1;
        day.Maximum = second.Maximum = 31;
        day.Value = current == null ? 12 : current.Day;
        twice.Text = "Drugi dzień w miesiącu";
        twice.SetBounds(114, 245, 213, 30);
        twice.Checked = current == null || current.SecondDay > 0;
        second.SetBounds(335, 247, 69, 27);
        second.Value = current == null || current.SecondDay == 0 ? 25 : current.SecondDay;
        second.Enabled = twice.Checked;
        twice.CheckedChanged += delegate { second.Enabled = twice.Checked; };
        var save = new Button { Text = "Zapisz i połącz", Tag = "primary", Location = new Point(300, 304), Size = new Size(146, 34) };
        var cancel = new Button { Text = "Anuluj", Location = new Point(191, 304), Size = new Size(100, 34), DialogResult = DialogResult.Cancel };
        Controls.AddRange(new Control[] {name, address, password, day, twice, second, save, cancel});
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += delegate {
            try
            {
                var server = Ssh.Parse(address.Text.Trim());
                server.Name = name.Text.Trim();
                var sameAddress = current != null && current.Address == server.Address;
                var secret = password.Text;
                if ((!sameAddress && secret.Length == 0) || secret.Length > 1024 || secret.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw new ArgumentException("Wpisz hasło SSH o długości od 1 do 1024 znaków, w jednej linii.");
                if (twice.Checked && day.Value == second.Value) throw new ArgumentException("Wybierz dwa różne dni miesiąca.");
                if (secret.Length == 0) server.Password = current.Password;
                else
                {
                    var bytes = Encoding.UTF8.GetBytes(secret);
                    try { server.Password = Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                server.Day = (int)day.Value;
                server.SecondDay = twice.Checked ? (int)second.Value : 0;
                var sameSchedule = sameAddress && server.Day == current.Day && server.SecondDay == current.SecondDay;
                server.Added = sameSchedule ? current.Added : DateTime.UtcNow;
                if (sameSchedule) server.Covered = current.Covered;
                Result = server;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
    }

    void LabelAt(string text, int x, int y)
    {
        Controls.Add(new Label { Text = text, Location = new Point(x, y), AutoSize = true });
    }
}
