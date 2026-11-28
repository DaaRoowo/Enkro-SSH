using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Instalator Enkro SSH")]
[assembly: AssemblyProduct("Enkro SSH")]

sealed class Setup : Form
{
    readonly CheckBox accept = new CheckBox { Text = "Akceptuję warunki korzystania", AutoSize = true };
    readonly CheckBox autostart = new CheckBox { Text = "Uruchamiaj w tle po zalogowaniu do Windows", AutoSize = true, Checked = true };
    readonly Button install = new Button { Text = "Zainstaluj", Enabled = false };
    readonly Button cancel = new Button { Text = "Anuluj", DialogResult = DialogResult.Cancel };
    readonly string destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "SSH Opiekun");

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var mutex = new Mutex(true, "Local\\SSHOpiekun.Setup", out first))
        {
            if (first) Application.Run(new Setup());
            else MessageBox.Show("Instalator jest już otwarty.", "Enkro SSH");
        }
    }

    internal Setup()
    {
        Text = "Instalator Enkro SSH";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 247, 251);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(620, 455);
        AutoScaleMode = AutoScaleMode.Font;
        var heading = new Label { Text = "Zainstaluj Enkro SSH", Font = new Font("Segoe UI", 20, FontStyle.Bold), AutoSize = true, Location = new Point(22, 18) };
        var intro = new Label { Text = "Instalacja dla bieżącego konta Windows", AutoSize = true, Location = new Point(25, 67) };
        var terms = new TextBox {
            Text = ReadText("Warunki.txt").Replace("\r\n", "\n").Replace("\n", "\r\n"),
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White
        };
        terms.SetBounds(25, 101, 570, 195);
        accept.Location = new Point(25, 309);
        autostart.Location = new Point(25, 340);
        install.SetBounds(464, 392, 131, 40);
        cancel.SetBounds(354, 392, 100, 40);
        install.FlatStyle = FlatStyle.Flat;
        install.BackColor = Color.FromArgb(40, 79, 170);
        install.ForeColor = Color.White;
        install.UseVisualStyleBackColor = false;
        accept.CheckedChanged += delegate { install.Enabled = accept.Checked; };
        install.Click += delegate { Install(); };
        Controls.AddRange(new Control[] { heading, intro, terms, accept, autostart, cancel, install });
        AcceptButton = install;
        CancelButton = cancel;
    }

    static Stream Resource(string name)
    {
        var stream = typeof(Setup).Assembly.GetManifestResourceStream(name);
        if (stream == null) throw new InvalidDataException("Brakuje składnika instalatora " + name);
        return stream;
    }

    static string ReadText(string name)
    {
        using (var reader = new StreamReader(Resource(name))) return reader.ReadToEnd();
    }

    internal static void Deploy(string path, string startMenu, string startup, bool startAutomatically)
    {
        Directory.CreateDirectory(path);
        foreach (var name in new[] { "SshOpiekun.exe", "plink.exe", "PuTTY-LICENCE.txt", "Warunki.txt" })
        {
            var target = Path.Combine(path, name);
            var temporary = target + ".new";
            try
            {
                using (var source = Resource(name))
                using (var output = File.Create(temporary)) source.CopyTo(output);
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        var program = Path.Combine(path, "SshOpiekun.exe");
        CreateShortcut(Path.Combine(startMenu, "Enkro SSH.lnk"), program, "");
        var startupLink = Path.Combine(startup, "Enkro SSH.lnk");
        if (startAutomatically) CreateShortcut(startupLink, program, "--background");
        else if (File.Exists(startupLink)) File.Delete(startupLink);
        foreach (var folder in new[] { startMenu, startup })
        {
            var oldShortcut = Path.Combine(folder, "SSH Opiekun.lnk");
            if (File.Exists(oldShortcut)) File.Delete(oldShortcut);
        }
    }

    static void CreateShortcut(string path, string program, string arguments)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = program;
            shortcut.Arguments = arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(program);
            shortcut.IconLocation = program + ",0";
            shortcut.Description = "Zaplanowane połączenia SSH";
            shortcut.Save();
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    void Install()
    {
        if (!accept.Checked) return;
        bool first;
        using (var appLock = new Mutex(true, "Local\\SSHOpiekun.Application", out first))
        {
            if (!first)
            {
                MessageBox.Show(this, "Kliknij prawym przyciskiem ikonę Enkro SSH obok zegara i wybierz „Zakończ monitorowanie”. Potem ponów instalację.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            install.Enabled = false;
            try
            {
                Deploy(destination, Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    Environment.GetFolderPath(Environment.SpecialFolder.Startup), autostart.Checked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Instalacja nie zakończyła się pomyślnie. " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                install.Enabled = true;
                return;
            }
        }
        if (MessageBox.Show(this, "Enkro SSH jest zainstalowany. Czy otworzyć aplikację?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
        {
            try { Process.Start(Path.Combine(destination, "SshOpiekun.exe")); }
            catch (Exception ex) { MessageBox.Show(this, "Aplikację możesz otworzyć z menu Start. " + ex.Message, Text); }
        }
        Close();
    }
}
