using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            var package = PackageManifest.Read();
            string selected = args.Length >= 2 && args[0] == "--game-folder" ? args[1] : null;
            string cache = selected != null && args.Length == 4 && args[2] == "--cache-folder" ? args[3] : null;
            if (args.Length == 2 && args[0] == "--play")
            {
                selected = args[1];
                try
                {
                    string setupFolder = Path.GetDirectoryName(Application.ExecutablePath);
                    var install = new TranslationInstall(package, Path.Combine(setupFolder, "payload"));
                    install.Play(selected);
                    return;
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "HoloMahjong English Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            Application.Run(new SetupForm(package, selected, cache));
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "HoloMahjong English Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal sealed class SetupForm : Form
{
    private static readonly Color Ink = Color.FromArgb(31, 31, 55);
    private static readonly Color Purple = Color.FromArgb(86, 62, 187);
    private readonly TextBox location;
    private readonly Button browse;
    private readonly CheckBox accept;
    private readonly Button install;
    private readonly Button showShortcut;
    private readonly Label status;
    private readonly TranslationInstall setup;
    private readonly string cacheDirectory;
    private string shortcut;
    private bool busy;

    internal SetupForm(PackageManifest package, string selected, string cache)
    {
        string basePath = Path.GetDirectoryName(Application.ExecutablePath);
        cacheDirectory = cache ?? TranslationInstall.DefaultCacheDirectory();
        setup = new TranslationInstall(package, Path.Combine(basePath, "payload"), cacheDirectory);

        Text = "HoloMahjong English Setup | Preview 4";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(704, 453);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(248, 247, 252);
        ForeColor = Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;

        var header = new Panel
        {
            BackColor = Color.FromArgb(41, 31, 71),
            Location = new Point(0, 0),
            Size = new Size(704, 93),
        };
        header.Controls.Add(LabelAt("HoloMahjong English", 28, 15, 648, 39,
                                   new Font("Segoe UI Semibold", 23), Color.White));
        string catalog = (package.CatalogBuild ?? "");
        header.Controls.Add(LabelAt("Fan translation for HoloMahjong " + package.GameVersion +
                                   "   |   Japanese data " + catalog.Substring(0, Math.Min(catalog.Length, 8)),
                                   31, 56, 642, 22, Font, Color.FromArgb(221, 212, 255)));
        Controls.Add(header);

        var warning = new Panel
        {
            BackColor = Color.FromArgb(255, 242, 219),
            Location = new Point(28, 110),
            Size = new Size(648, 157),
        };
        warning.Controls.Add(LabelAt("Unofficial fan translation", 15, 10, 617, 25,
                                     new Font("Segoe UI Semibold", 13), Color.FromArgb(82, 45, 16)));
        warning.Controls.Add(LabelAt(
            "The game developer or service provider may enforce its terms of service, including by suspending or banning the account you use with this patch.\r\n\r\n" +
            "You take full responsibility for using this patch and for any consequences to your account. If you are unwilling to accept that risk, do not install this patch.",
            16, 43, 615, 107, Font, Ink));
        Controls.Add(warning);

        accept = new CheckBox
        {
            Text = "I understand the account risk and take full responsibility.",
            Location = new Point(31, 278),
            Size = new Size(645, 29),
            UseVisualStyleBackColor = true,
        };
        Controls.Add(accept);

        Controls.Add(LabelAt("Game folder", 28, 319, 648, 24, new Font("Segoe UI Semibold", 10), Ink));
        location = new TextBox
        {
            Location = new Point(28, 348),
            Size = new Size(548, 25),
            AccessibleName = "Game folder",
            Text = selected ?? NearbyGame(basePath),
        };
        Controls.Add(location);
        var releases = new LinkLabel
        {
            Text = "Check for updates",
            Location = new Point(548, 319),
            Size = new Size(130, 23),
            TextAlign = ContentAlignment.MiddleRight,
        };
        releases.LinkClicked += delegate
        {
            try { Process.Start("https://github.com/Karan-Vess/holomahjong-english/releases"); }
            catch (Exception error) { ReportError(error); }
        };
        Controls.Add(releases);
        releases.BringToFront();
        browse = new Button { Text = "Browse...", Location = new Point(583, 344), Size = new Size(93, 30) };
        browse.Click += Browse;
        Controls.Add(browse);

        install = new Button
        {
            Text = "Install and create shortcut",
            Location = new Point(459, 396),
            Size = new Size(217, 37),
            FlatStyle = FlatStyle.Flat,
            BackColor = Purple,
            ForeColor = Color.White,
            UseVisualStyleBackColor = false,
            Enabled = false,
        };
        install.FlatAppearance.BorderSize = 0;
        install.Click += InstallClicked;
        Controls.Add(install);
        AcceptButton = install;

        showShortcut = new Button
        {
            Text = "Show shortcut",
            Location = new Point(323, 396),
            Size = new Size(126, 37),
            Visible = false,
        };
        showShortcut.Click += delegate
        {
            try { Process.Start("explorer.exe", "/select," + QuotePath(shortcut)); }
            catch (Exception error) { ReportError(error); }
        };
        Controls.Add(showShortcut);
        status = LabelAt("", 28, 389, 288, 49, Font, Ink);
        status.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(status);

        accept.CheckedChanged += delegate { SetInstallEnabled(); };
        location.TextChanged += delegate
        {
            shortcut = null;
            showShortcut.Visible = false;
            SetInstallEnabled();
        };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = busy; };
        SetInstallEnabled();
    }

    private static Label LabelAt(string text, int x, int y, int width, int height, Font font, Color color)
    {
        return new Label
        {
            Text = text, Location = new Point(x, y), Size = new Size(width, height),
            Font = font, ForeColor = color, UseMnemonic = false,
        };
    }

    private static string NearbyGame(string path)
    {
        if (File.Exists(Path.Combine(path, TranslationInstall.Player)))
            return path;
        var parent = Directory.GetParent(path);
        if (parent != null && File.Exists(Path.Combine(parent.FullName, TranslationInstall.Player)))
            return parent.FullName;
        return "";
    }

    private static string QuotePath(string path)
    {
        return "\"" + path.TrimEnd('\\') + "\"";
    }

    private void Browse(object sender, EventArgs e)
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = "Select the folder containing the original HoloMahjong.exe.",
            ShowNewFolderButton = false,
            SelectedPath = location.Text.Trim(),
        })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
                location.Text = dialog.SelectedPath;
        }
    }

    private void SetInstallEnabled()
    {
        install.Enabled = !busy && accept.Checked && !String.IsNullOrWhiteSpace(location.Text);
    }

    private void InstallClicked(object sender, EventArgs e)
    {
        if (busy || !accept.Checked)
            return;

        string folder = location.Text.Trim();
        busy = true;
        SetInstallEnabled();
        location.Enabled = browse.Enabled = accept.Enabled = showShortcut.Enabled = false;
        status.Text = "Checking the game version...";
        var worker = new BackgroundWorker { WorkerReportsProgress = true };
        worker.DoWork += delegate(object background, DoWorkEventArgs result)
        {
            result.Result = setup.Install(folder, message => worker.ReportProgress(0, message));
        };
        worker.ProgressChanged += delegate(object background, ProgressChangedEventArgs progress)
        {
            status.Text = (string)progress.UserState;
        };
        worker.RunWorkerCompleted += delegate(object background, RunWorkerCompletedEventArgs result)
        {
            busy = false;
            location.Enabled = browse.Enabled = accept.Enabled = showShortcut.Enabled = true;
            SetInstallEnabled();
            worker.Dispose();
            if (result.Error is UnauthorizedAccessException && !IsElevated())
            {
                AskToElevate(folder);
                return;
            }
            if (result.Error != null)
            {
                ReportError(result.Error);
                return;
            }
            shortcut = (string)result.Result;
            status.Text = "Ready to play in English.";
            showShortcut.Visible = true;
        };
        worker.RunWorkerAsync();
    }

    private static bool IsElevated()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void AskToElevate(string folder)
    {
        status.Text = "Windows permission required.";
        if (MessageBox.Show(this,
                "Windows requires administrator permission for this game folder. Reopen setup as administrator?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Application.ExecutablePath,
                Arguments = "--game-folder " + QuotePath(Path.GetFullPath(folder)) +
                            " --cache-folder " + QuotePath(cacheDirectory),
                UseShellExecute = true,
                Verb = "runas",
            });
            Close();
        }
        catch (Win32Exception error)
        {
            if (error.NativeErrorCode == 1223)
                status.Text = "Administrator request canceled.";
            else
                ReportError(error);
        }
    }

    private void ReportError(Exception error)
    {
        status.Text = "Setup couldn’t finish.";
        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
