using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyProduct("Spotify Radio Bridge Installer")]
[assembly: AssemblyTitle("Spotify Radio Bridge Installer")]
[assembly: AssemblyVersion("1.9.6.0")]
[assembly: AssemblyFileVersion("1.9.6.0")]
[assembly: AssemblyInformationalVersion("1.9.6")]

sealed class Engine : IDisposable
{
    static readonly string[] Payload = {
        "engine/VISE/ViceHook-1.2.0.dll", "engine/VISE/ViceHook.dll", "engine/VISE/licenses/VISE.txt", "engine/VISE/licenses/vicehook.txt",
        "node.exe", "NODE-LICENSE.txt", "ViceHook-LICENSE", "ViceHook-NOTICE.md", "engine/Install.mjs", "engine/RunnerPatterns.txt", "engine/LICENSE", "engine/README.txt",
        "engine/audio-check.exe", "engine/audio-setup.mjs",
        "engine/assets/SpotifyRadio.rgb", "engine/mods/SpotifyRadio.ini",
        "engine/mods/SpotifyRadioMetadata.exe", "engine/mods/SpotifySpatialAudio.exe", "engine/mods/RadioControlPanel.exe",
        "engine/mods/zSpotifyRadioTrial.dll", "engine/mods/ViceHook.dll", "engine/tools/prepare-wktt-logo.mjs",
        "engine/tools/reencode-chunk.mjs", "engine/tools/import-music.mjs"
    };
    string directory;

    void Extract()
    {
        if (directory != null) return;
        directory = Path.Combine(Path.GetTempPath(), "SpotifyRadioSetup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpotifyRadio.Payload"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                foreach (var name in Payload) {
                    var entry = zip.GetEntry(name) ?? zip.GetEntry(name.Replace('/', '\\'));
                    if (entry == null) throw new InvalidDataException("Missing setup component: " + name);
                    var file = Path.Combine(directory, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var input = entry.Open())
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                        input.CopyTo(output);
                }
        } catch { Dispose(); throw; }
    }

    internal static string Quote(string value)
    {
        return "\"" + Regex.Replace(value, "(\\\\*)(\"|$)", m =>
            m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Value == "\"" ? "\\\"" : "")) + "\"";
    }

    public string Run(string action, string root, string game, Action<string> progress)
    {
        Extract();
        string script = Path.Combine(directory, "engine", "Install.mjs");
        var start = new ProcessStartInfo(Path.Combine(directory, "node.exe"),
            Quote(script) + " " + Quote(action) + " " + Quote(root) +
            (String.IsNullOrWhiteSpace(game) ? "" : " " + Quote(game))) {
            WorkingDirectory = Path.GetDirectoryName(script), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.EnvironmentVariables.Remove("NODE_OPTIONS");
        start.EnvironmentVariables.Remove("NODE_PATH");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using (var process = new Process {StartInfo = start}) {
            process.OutputDataReceived += (sender, e) => {
                if (e.Data == null) return;
                if (e.Data.StartsWith("@stage:", StringComparison.Ordinal)) {
                    if (progress != null) progress(e.Data.Substring(7));
                }
                else stdout.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (sender, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException((stdout.ToString() + stderr).Trim());
        }
        return stdout.ToString().Trim();
    }

    public static string Licenses()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpotifyRadio.Payload"))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) {
            var text = new StringBuilder();
                foreach (string name in new[]{"engine/LICENSE", "NODE-LICENSE.txt", "ViceHook-LICENSE", "ViceHook-NOTICE.md", "engine/VISE/licenses/VISE.txt", "engine/VISE/licenses/vicehook.txt"}) {
                var entry = zip.GetEntry(name) ?? zip.GetEntry(name.Replace('/', '\\'));
                using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                    text.AppendLine(name).AppendLine().AppendLine(reader.ReadToEnd()).AppendLine();
            }
            return text.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
        }
    }

    public void Dispose()
    {
        if (directory == null) return;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Payload) {
            var file = Path.Combine(directory, name);
            try { File.Delete(file); } catch (IOException) {}
            for (var folder = Path.GetDirectoryName(file); folder != directory; folder = Path.GetDirectoryName(folder))
                folders.Add(folder);
        }
        foreach (var folder in folders.OrderByDescending(value => value.Length).Concat(new[]{directory}))
            try { Directory.Delete(folder, false); } catch (IOException) {}
        directory = null;
    }
}

sealed class Layout
{
    public bool missingBridge { get; set; }
    public string dependency { get; set; }
    public bool needsVise { get; set; }
    public string launcher { get; set; }
    public string root { get; set; }
    public string mods { get; set; }
    public string game { get; set; }
    public string source { get; set; }
    public bool installed { get; set; }
    public string installedVersion { get; set; }
    public bool viceHook { get; set; }
    public bool modsEnabled { get; set; }
    public bool shuffle { get; set; }
    public bool subfolders { get; set; }
    public string musicFolder { get; set; }
    public string spotifyOutput { get; set; }
}

sealed class Setup : Form
{
    static readonly Color Background = Color.FromArgb(18, 18, 18);
    static readonly Color Card = Color.FromArgb(29, 29, 29);
    static readonly Color Border = Color.FromArgb(58, 58, 58);
    static readonly Color Foreground = Color.FromArgb(246, 246, 246);
    static readonly Color Muted = Color.FromArgb(178, 178, 178);
    static readonly Color Green = Color.FromArgb(30, 215, 96);
    static readonly Color Warning = Color.FromArgb(255, 189, 133);
    readonly Engine engine = new Engine();
    readonly ComboBox language = new ComboBox();
    readonly TextBox root = new TextBox(), game = new TextBox(), details = new TextBox();
    readonly Label subtitle = new Label(), rootLabel = new Label(), gameLabel = new Label(),
        state = new Label(), audioTitle = new Label(), audioGuide = new Label(), status = new Label(),
        sourceTitle = new Label();
    readonly Button installBridge = new Button(), browse = new Button(), browseGame = new Button(), detect = new Button(),
        install = new Button(), update = new Button(), uninstall = new Button(),
        mixer = new Button(), confirm = new Button(), verify = new Button(), setupAudio = new Button(),
        diagnose = new Button(), useSpotify = new Button(), useLocal = new Button(), openMusic = new Button(),
        chooseMusic = new Button(), updateSetup = new Button();
    readonly CheckBox directOutput = new CheckBox(), shuffleMusic = new CheckBox(), subfolders = new CheckBox();
    readonly ProgressBar progress = new ProgressBar();
    readonly LinkLabel legal = new LinkLabel(), viseHelp = new LinkLabel();
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();
    readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    CancellationTokenSource updateDownload;
    ReleaseUpdater.AvailableUpdate availableUpdate;
    bool checkingUpdate;
    Layout layout;
    bool busy, changing, manualGame;
    string locale = "en";
    static readonly string[] LocaleIds = {"en", "es", "pt", "fr", "de", "ru", "tr", "zh-Hans", "zh-Hant", "ko", "ja"};
    static readonly string[] LanguageNames = {"English", "Español", "Português (BR)", "Français",
        "Deutsch", "Русский", "Türkçe", "简体中文", "繁體中文", "한국어", "日本語"};
    static readonly Dictionary<string, Dictionary<string, string>> Translations = LoadTranslations();
    Dictionary<string, object> lastPreview;

    static Dictionary<string, Dictionary<string, string>> LoadTranslations() {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SpotifyRadio.Locales"))
        using (var text = new StreamReader(stream, Encoding.UTF8))
            return new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string, string>>>(text.ReadToEnd());
    }

    string T(string english) {
        Dictionary<string, string> messages;
        string text;
        if (!Translations.TryGetValue(locale, out messages) || !messages.TryGetValue(english, out text)) text = english;
        if (!english.Contains("Jaxe")) return text;
        if (english.Contains("jaxe.exe") || english.Contains("bin folder") || english.Contains("not detected") || english.StartsWith("Choose your"))
            return T("Launcher directory") + "  (VODKA / Jaxe / LARP / VISE)";
        var host = layout == null || String.IsNullOrEmpty(layout.launcher) ? "VODKA / Jaxe / LARP / VISE" : layout.launcher;
        return text.Replace("Jaxe / LARP", "Jaxe").Replace("Jaxe/LARP", "Jaxe").Replace("Jaxe", host);
    }

    public Setup(string handoffRoot = null, string handoffLanguage = null)
    {
        Text = "Spotify Radio Bridge Setup";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(840, 768);
        MinimumSize = new Size(760, 758);
        BackColor = Background;
        ForeColor = Foreground;
        Font = new Font("Segoe UI", 10);
        DoubleBuffered = true;
        BuildInterface();
        language.SelectedIndex = Math.Max(0, Array.IndexOf(LocaleIds, handoffLanguage));
        refresh.Interval = 450;
        refresh.Tick += async (sender, e) => { refresh.Stop(); await Inspect(false); };
        root.TextChanged += (sender, e) => {
            if (changing) return;
            layout = null; manualGame = false; game.Clear(); UpdateButtons();
            refresh.Stop(); refresh.Start();
        };
        game.TextChanged += (sender, e) => { if (!changing) manualGame = true; };
        Shown += async (sender, e) =>
        {
            if (handoffLanguage == null)
            {
                await Task.WhenAll(Detect(), CheckSetupUpdate(false));
                return;
            }
            var selected = FindRoot(handoffRoot);
            if (selected == null) { await Detect(); return; }
            SetRoot(selected);
            await Inspect(true);
            Version installed;
            if (layout != null && layout.installed &&
                Version.TryParse(layout.installedVersion, out installed) && installed < ReleaseUpdater.CurrentVersion)
                await Operate("update");
        };
        FormClosing += (sender, e) => {
            if (busy) {
                e.Cancel = true;
                if (updateDownload != null) updateDownload.Cancel();
                status.Text = T("Wait for the current operation to finish.");
            }
        };
        FormClosed += (sender, e) => { lifetime.Cancel(); lifetime.Dispose(); engine.Dispose(); };
    }

    Label Caption(Label label, string text, float size, Color color)
    {
        label.Text = text;
        label.ForeColor = color;
        label.Font = new Font("Segoe UI", size);
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    void Style(Button button, bool primary)
    {
        button.AutoSize = true;
        button.Padding = new Padding(10, 1, 10, 1);
        button.Height = 36;
        button.Margin = new Padding(0, 5, 8, 4);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Green : Border;
        button.BackColor = primary ? Green : Card;
        button.ForeColor = primary ? Background : Foreground;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
    }

    void Field(TextBox box)
    {
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(0, 8, 10, 0);
        box.BackColor = Card;
        box.ForeColor = Foreground;
        box.BorderStyle = BorderStyle.FixedSingle;
    }

    static TableLayoutPanel Table(int columns)
    {
        return new TableLayoutPanel {ColumnCount = columns, Dock = DockStyle.Fill, Margin = Padding.Empty};
    }

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel {Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false};
        row.Controls.AddRange(controls);
        return row;
    }

    static void Add(TableLayoutPanel panel, Control control, int height)
    {
        int row = panel.RowCount++;
        panel.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        panel.Controls.Add(control, 0, row);
    }

    void BuildInterface()
    {
        var body = Table(1);
        body.Padding = new Padding(30, 22, 30, 20);
        Controls.Add(body);
        var header = Table(2);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        var title = Caption(new Label(), "Spotify Radio Bridge", 30, Foreground);
        title.Font = new Font("Segoe UI Semibold", 30);
        header.Controls.Add(title, 0, 0);
        language.DropDownStyle = ComboBoxStyle.DropDownList;
        language.Items.AddRange(LanguageNames);
        language.AccessibleName = "Language";
        language.DropDownHeight = 280;
        language.Dock = DockStyle.Top;
        language.Margin = new Padding(0, 12, 0, 0);
        language.BackColor = Card;
        language.ForeColor = Foreground;
        language.DrawMode = DrawMode.OwnerDrawFixed;
        language.DrawItem += (sender, e) => {
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            using (var brush = new SolidBrush(selected ? Border : Card)) e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, language.Items[e.Index].ToString(), language.Font,
                e.Bounds, Foreground, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            e.DrawFocusRectangle();
        };
        language.SelectedIndexChanged += (sender, e) => {
            if (language.SelectedIndex < 0) return;
            locale = LocaleIds[language.SelectedIndex];
            Translate();
        };
        header.Controls.Add(language, 1, 0);
        Add(body, header, 60);
        var versionRow = Table(2);
        versionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        versionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        versionRow.Controls.Add(Caption(subtitle, "", 10, Green), 0, 0);
        Style(updateSetup, false);
        updateSetup.Height = 28;
        updateSetup.Margin = new Padding(0, 1, 0, 2);
        versionRow.Controls.Add(updateSetup, 1, 0);
        Add(body, versionRow, 36);
        Add(body, Caption(rootLabel, "", 11, Foreground), 32);
        foreach (var button in new[]{browse, browseGame, detect, update, uninstall, mixer, confirm, verify,
                setupAudio, diagnose, useSpotify, useLocal, openMusic, chooseMusic}) Style(button, false);
        Style(install, true);
        Field(root);
        Field(game);

        var pathRow = Table(2);
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.Controls.Add(root, 0, 0);
        var pathButtons = Row(browse, detect);
        pathButtons.AutoSize = true;
        pathRow.Controls.Add(pathButtons, 1, 0);
        Add(body, pathRow, 46);

        Add(body, Caption(gameLabel, "", 10, Muted), 25);
        var gameRow = Table(2);
        gameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        gameRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        gameRow.Controls.Add(game, 0, 0);
        gameRow.Controls.Add(browseGame, 1, 0);
        Add(body, gameRow, 43);
        var loaderRow = Table(2);
        loaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        loaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        loaderRow.Controls.Add(Caption(state, "", 10, Muted), 0, 0);
        viseHelp.AutoSize = true;
        viseHelp.Anchor = AnchorStyles.Right;
        viseHelp.LinkColor = Green;
        viseHelp.LinkClicked += (sender, e) => {
            try { Process.Start(new ProcessStartInfo((string)viseHelp.Tag) {UseShellExecute = true}); }
            catch (Exception error) { ShowError(error); }
        };
        loaderRow.Controls.Add(viseHelp, 1, 0);
        Add(body, loaderRow, 29);
        Style(installBridge, true);
        installBridge.Click += async (sender, e) => await Operate("install-bridge");
        Add(body, Row(install, update, uninstall, installBridge), 45);

        Add(body, Caption(sourceTitle, "", 11, Foreground), 27);
        Add(body, Row(useSpotify, useLocal, chooseMusic, openMusic), 45);
        foreach (var option in new[]{directOutput, shuffleMusic, subfolders}) {
            option.AutoSize = true;
            option.Margin = new Padding(0, 4, 18, 2);
        }
        var options = Row(directOutput, shuffleMusic, subfolders);
        options.WrapContents = true;
        Add(body, options, 35);

        var audio = Table(1);
        audio.Padding = new Padding(15, 7, 15, 8);
        audio.BackColor = Card;
        Add(audio, Caption(audioTitle, "", 12, Foreground), 32);
        Add(audio, Caption(audioGuide, "", 10, Muted), 54);
        var audioButtons = Row(setupAudio, mixer, confirm, verify, diagnose);
        audioButtons.WrapContents = true;
        Add(audio, audioButtons, 92);
        Add(body, audio, 193);

        Add(body, Caption(status, "", 10, Green), 38);
        progress.Dock = DockStyle.Fill;
        progress.Visible = false;
        progress.Margin = new Padding(0, 3, 0, 4);
        Add(body, progress, 12);
        details.ReadOnly = true;
        details.Multiline = true;
        details.ScrollBars = ScrollBars.Vertical;
        details.AccessibleName = "Details";
        Field(details);
        details.ForeColor = Muted;
        Add(body, details, 0);
        legal.Margin = new Padding(0, 6, 0, 0);
        legal.Dock = DockStyle.Fill;
        legal.LinkColor = Muted;
        legal.ActiveLinkColor = Green;
        legal.LinkClicked += (sender, e) => ShowLicenses();
        Add(body, legal, 29);

        browse.Click += async (sender, e) => {
            var selected = Browse(root.Text);
            if (selected == null) return;
            SetRoot(selected);
            await Inspect(true);
        };
        browseGame.Click += (sender, e) => { var chosen = Browse(game.Text); if (chosen != null) game.Text = chosen; };
        detect.Click += async (sender, e) => await Detect();
        install.Click += async (sender, e) => await Operate("install");
        update.Click += async (sender, e) => await Operate("update");
        uninstall.Click += async (sender, e) => await Operate("uninstall");
        useSpotify.Click += async (sender, e) => await Operate("source-spotify");
        useLocal.Click += async (sender, e) => await Operate("source-local");
        openMusic.Click += (sender, e) => OpenMusicFolder();
        chooseMusic.Click += async (sender, e) => {
            if (busy || layout == null || !layout.installed) return;
            var selected = Browse(layout.musicFolder);
            if (selected != null) await Operate("music-folder", selected);
        };
        directOutput.Click += async (sender, e) => await Operate(directOutput.Checked ? "output-direct" : "output-auto");
        shuffleMusic.Click += async (sender, e) => await Operate(shuffleMusic.Checked ? "shuffle-on" : "shuffle-off");
        subfolders.Click += async (sender, e) => await Operate(subfolders.Checked ? "subfolders-on" : "subfolders-off");
        mixer.Click += (sender, e) => {
            try { Process.Start("ms-settings:apps-volume"); }
            catch (Exception error) { ShowError(error); }
        };
        confirm.Click += async (sender, e) => await Operate("audio");
        verify.Click += async (sender, e) => await Operate("verify-audio");
        setupAudio.Click += async (sender, e) => await ScanAudio();
        diagnose.Click += async (sender, e) => await ExportDiagnostics();
        updateSetup.Click += async (sender, e) => await OnSetupUpdateClick();
    }

    void Translate()
    {
        subtitle.Text = String.Format(T("Windows  ·  v{0}"), Application.ProductVersion);
        rootLabel.Text = T("Launcher directory");
        root.AccessibleName = rootLabel.Text;
        gameLabel.Text = T("Game directory");
        game.AccessibleName = gameLabel.Text;
        browse.Text = browseGame.Text = T("Browse…");
        detect.Text = T("Detect");
        install.Text = T("Install");
        update.Text = T("Update / Repair");
        uninstall.Text = T("Uninstall");
        useSpotify.Text = T("Use Spotify");
        useLocal.Text = T("Use Local Radio");
        openMusic.Text = T("Open music folder");
        chooseMusic.Text = T("Choose music folder");
        directOutput.Text = T("Use Spotify's normal output");
        shuffleMusic.Text = T("Shuffle Local Radio");
        subfolders.Text = T("Include subfolders");
        audioTitle.Text = T("Spotify audio");
        audioGuide.Text = T("Tune to Spotify Radio to open Spotify and resume playback. A silent alternate output enables spatial audio.");
        setupAudio.Text = T("Set up audio");
        mixer.Text = T("Open volume mixer");
        confirm.Text = T("Confirm and test");
        verify.Text = T("Test again");
        diagnose.Text = T("Diagnostics");
        legal.Text = T("Licenses");
        status.Text = layout == null
            ? T("Choose your Jaxe folder to begin.")
            : T("Installation detected.");
        UpdateButtons();
    }

    void UpdateButtons()
    {
        UpdateSetupButton();
        root.Enabled = browse.Enabled = detect.Enabled =
            language.Enabled = mixer.Enabled = !busy;
        game.Enabled = browseGame.Enabled = !busy && (layout == null || !layout.installed);
        bool ready = !busy && layout != null;
        install.Enabled = ready && !layout.installed && layout.dependency != "manual";
        update.Enabled = ready && layout.installed && layout.dependency != "manual";
        uninstall.Enabled = ready && layout.installed;
        openMusic.Enabled = chooseMusic.Enabled = ready && layout.installed;
        bool local = layout != null && Same(layout.source, "Local");
        bool forcedDirect = layout != null && Same(layout.spotifyOutput, "Direct");
        useSpotify.Enabled = openMusic.Enabled && !Same(layout.source, "Spotify");
        useLocal.Enabled = openMusic.Enabled && !local;
        directOutput.Enabled = openMusic.Enabled && !local;
        shuffleMusic.Enabled = openMusic.Enabled && local;
        subfolders.Enabled = openMusic.Enabled;
        directOutput.Checked = forcedDirect;
        shuffleMusic.Checked = layout != null && layout.shuffle;
        subfolders.Checked = layout != null && layout.subfolders;
        sourceTitle.Text = layout != null && layout.installed
            ? String.Format(T("Music source: {0}"), local ? "Local Radio" : layout.source ?? "Spotify")
            : T("Music source");
        setupAudio.Enabled = ready && !local && !forcedDirect;
        confirm.Enabled = verify.Enabled = openMusic.Enabled && !local && !forcedDirect;
        diagnose.Enabled = ready;
        foreach (var button in new[]{install, update}) {
            button.BackColor = button.Enabled ? Green : Card;
            button.ForeColor = button.Enabled ? Background : Muted;
            button.FlatAppearance.BorderColor = button.Enabled ? Green : Border;
        }
        viseHelp.Visible = layout != null && layout.needsVise;
        viseHelp.Enabled = ready;
        installBridge.Visible = layout != null && layout.dependency == "bridge";
        installBridge.Enabled = ready && layout.missingBridge;
        installBridge.Text = locale == "pt" ? "Instalar ViceHook" : "Install ViceHook";
        if (layout == null) {
            state.Text = T("Select the folder that contains Jaxe or its bin folder.");
            state.ForeColor = Muted;
            return;
        }
        if (layout.needsVise) {
            string version = "";
            try {
                var manifest = Path.Combine(Path.GetDirectoryName(layout.mods), "vise-bundle.json");
                var info = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(manifest));
                var candidate = info != null && info.ContainsKey("version") ? info["version"] as string : null;
                if (candidate != null && Regex.IsMatch(candidate, @"^[0-9]+\.[0-9]+\.[0-9]+$")) version = candidate;
            } catch (IOException) {} catch (UnauthorizedAccessException) {} catch (ArgumentException) {} catch (InvalidOperationException) {}
            viseHelp.Tag = "https://github.com/letilav0/VISE/releases" + (version == "" ? "" : "/tag/v" + version);
            viseHelp.Text = "VISE " + version + " - Windows Runner Bundle";
            state.ForeColor = Warning;
            if (layout.dependency == "bridge" || layout.dependency == "bundle") {
                var component = layout.dependency == "bridge" ? "ViceHook" : "VISE 1.2.1 + ViceHook";
                state.Text = layout.launcher + " - " + component + (locale == "pt" ? " será instalado automaticamente" : " will be installed automatically");
            } else state.Text = layout.missingBridge ? layout.launcher + " - VISE found, ViceHook.dll missing" : "VISE + ViceHook.dll required (" + layout.launcher + ")";
            return;
        }
        state.ForeColor = Green;
        var folder = layout.mods.Substring(layout.root.TrimEnd(Path.DirectorySeparatorChar).Length + 1);
        state.Text = folder + "   ·   " +
            (layout.viceHook ? T("ViceHook found")
                             : T("ViceHook will be installed")) +
            "   ·   " + (layout.installed ? T("Spotify Radio installed")
                                         : T("Spotify Radio absent"));
    }

    static bool Same(string left, string right) { return String.Equals(left, right, StringComparison.OrdinalIgnoreCase); }

    void UpdateSetupButton()
    {
        updateSetup.Enabled = updateDownload != null || (!busy && !checkingUpdate);
        updateSetup.Text = updateDownload != null ? T("Cancel download") :
            checkingUpdate ? T("Checking for updates…") :
            availableUpdate != null ? String.Format(T("Get setup v{0}"), availableUpdate.Version) :
            T("Check for updates");
    }

    async Task CheckSetupUpdate(bool manual)
    {
        if (checkingUpdate) return;
        checkingUpdate = true;
        UpdateSetupButton();
        using (var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
        {
            check.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                availableUpdate = await Task.Run(() => ReleaseUpdater.Check(check.Token));
                if (manual && !IsDisposed && availableUpdate == null)
                    MessageBox.Show(this, T("This setup is up to date."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                if (manual && !IsDisposed) ShowSetupUpdateError(error);
            }
            finally
            {
                checkingUpdate = false;
                if (!IsDisposed) UpdateSetupButton();
            }
        }
    }

    void ShowSetupUpdateError(Exception error)
    {
        status.ForeColor = Warning;
        status.Text = T("Setup could not be updated. See details below.");
        details.Text = error.Message;
    }

    async Task OnSetupUpdateClick()
    {
        if (updateDownload != null) { updateDownload.Cancel(); return; }
        if (busy || checkingUpdate) return;
        var update = availableUpdate;
        if (update == null) { await CheckSetupUpdate(true); return; }
        if (MessageBox.Show(this, String.Format(T("Download and open setup v{0}? Close the game first if you want to update the mod."), update.Version),
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        var selected = layout == null ? FindRoot(root.Text.Trim()) : layout.root;
        var arguments = "--after-update " + Engine.Quote(locale) +
            (selected == null ? "" : " " + Engine.Quote(selected));
        bool opened = false;
        using (var download = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
        {
            updateDownload = download;
            Begin(T("Downloading and verifying setup…"));
            try
            {
                string file = await Task.Run(() => ReleaseUpdater.Download(update, download.Token));
                download.Token.ThrowIfCancellationRequested();
                ReleaseUpdater.Launch(file, update, arguments);
                opened = true;
            }
            catch (Exception error)
            {
                if (download.IsCancellationRequested) status.Text = T("Setup download canceled.");
                else ShowSetupUpdateError(error);
            }
            finally
            {
                updateDownload = null;
                End();
            }
        }
        if (opened) Close();
    }

    void OpenMusicFolder()
    {
        if (busy || layout == null || !layout.installed) return;
        try {
            string defaultFolder = Path.Combine(layout.mods, "User Music");
            string folder = String.IsNullOrEmpty(layout.musicFolder) ? defaultFolder : layout.musicFolder;
            if (Same(folder, defaultFolder)) Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) {UseShellExecute = true});
        } catch (Exception error) { ShowError(error); }
    }

    string Browse(string current)
    {
        using (var dialog = new FolderBrowserDialog {
            ShowNewFolderButton = false,
            Description = T("Choose an existing folder.")
        }) {
            if (Directory.Exists(current)) dialog.SelectedPath = current;
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        }
    }

    void SetRoot(string folder)
    {
        refresh.Stop();
        changing = true;
        root.Text = folder;
        game.Clear();
        changing = false;
        manualGame = false;
        layout = null;
        lastPreview = null;
    }

    static string FindRoot(string input)
    {
        if (String.IsNullOrWhiteSpace(input)) return null;
        input = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if (File.Exists(input)) {
            var name = Path.GetFileName(input);
            if (!RunnerCatalog.Accepts(input) && !Same(name, "vodka-launcher.exe") && !Same(name, "tequila-launcher.exe") &&
                !Same(name,"vodka-continued-launcher.exe") && !Same(name,"tequila-launcher-x64.exe") &&
                !Same(name,"vise_kelvaroq_hook.dll") && !RunnerCatalog.HookRunner(name)) return null;
            input = Path.GetDirectoryName(Path.GetFullPath(input));
        }
        if (!Directory.Exists(input)) return null;
        var folder = new DirectoryInfo(input);
        if ((Same(folder.Name, "mods") || Same(folder.Name, "plugins")) && folder.Parent != null) folder = folder.Parent;
        var hook = Path.Combine(folder.FullName, "VISE-Hook");
        if (RunnerCatalog.IsHook(hook)) return hook;
        if (RunnerCatalog.IsHook(folder.FullName)) return folder.FullName;
        if (Same(folder.Name, "bin") && folder.Parent != null &&
            HasHost(folder.FullName))
            folder = folder.Parent;
        if (HasHost(folder.FullName) || HasHost(Path.Combine(folder.FullName, "bin"))) return folder.FullName;
        var nested = RunnerCatalog.Nested(folder.FullName).Where(HasHost).Take(2).ToArray();
        if (nested.Length == 1) return Same(Path.GetFileName(nested[0]), "bin") ? Path.GetDirectoryName(nested[0]) : nested[0];
        if (nested.Length > 1) return null;
        var runtime = Path.Combine(folder.FullName, "runtime");
        return File.Exists(Path.Combine(runtime, "bin", "larp.exe")) ? runtime : null;
    }

    static bool HasHost(string directory) { return RunnerCatalog.Suspect(directory) || RunnerCatalog.In(directory).Any(); }

    static void ReadRegisteredRoots(List<string> candidates)
    {
        foreach (var hive in new[]{Registry.CurrentUser, Registry.LocalMachine})
            try {
                using (var uninstall = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")) {
                    if (uninstall == null) continue;
                    foreach (string name in uninstall.GetSubKeyNames())
                        using (var entry = uninstall.OpenSubKey(name)) {
                            if (entry == null) continue;
                            var title = entry.GetValue("DisplayName") as string;
                            if (Same(title, "Jaxe") || Same(title, "LARP") ||
                                (title != null && (title.StartsWith("Tequila", StringComparison.OrdinalIgnoreCase) || title.StartsWith("VODKA", StringComparison.OrdinalIgnoreCase) || title.StartsWith("LarpCity", StringComparison.OrdinalIgnoreCase) ||
                                                   title.StartsWith("Jaxe", StringComparison.OrdinalIgnoreCase))))
                                candidates.Add(entry.GetValue("InstallLocation") as string);
                        }
                }
            } catch (System.Security.SecurityException) {} catch (UnauthorizedAccessException) {}
    }

    string[] FindInstallations()
    {
        var candidates = new List<string>();
        var configured = engine.Run("detect", "--json", null, null);
        candidates.AddRange(new JavaScriptSerializer().Deserialize<string[]>(configured));
        foreach (var procName in new[]{"suspect-native", "darner", "jaxe", "larp", "vodka", "vodka-znver5", "vodka-launcher", "vodka-continued", "vodka-continued-launcher", "Anachronic", "tequila", "tequila-launcher", "jaxe-rx6000"})
            foreach (var process in Process.GetProcessesByName(procName))
                using (process) {
                    try { candidates.Add(Path.GetDirectoryName(process.MainModule.FileName)); }
                    catch (System.ComponentModel.Win32Exception) {} catch (InvalidOperationException) {}
                }
        foreach (var start in new[]{Environment.CurrentDirectory, AppDomain.CurrentDomain.BaseDirectory}) {
            var parent = new DirectoryInfo(start);
            for (int level = 0; parent != null && level < 4; ++level, parent = parent.Parent)
                candidates.Add(parent.FullName);
        }
        ReadRegisteredRoots(candidates);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var places = new List<string> {
            Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        foreach (var drive in DriveInfo.GetDrives()) {
            if (drive.DriveType != DriveType.Fixed) continue;
            places.Add(Path.Combine(drive.Name, "Games"));
            places.Add(Path.Combine(drive.Name, "Games", "Grand Theft Auto VI"));
            places.Add(Path.Combine(drive.Name, "GTA VI"));
            places.Add(drive.Name);
        }
        foreach (var place in places.Where(Directory.Exists))
            try {
                candidates.AddRange(Directory.EnumerateDirectories(place, "Jaxe*").Take(40));
                candidates.AddRange(Directory.EnumerateDirectories(place, "Tequila*").Take(40));
                candidates.AddRange(Directory.EnumerateDirectories(place, "Nerr*").Take(40));
                candidates.AddRange(Directory.EnumerateDirectories(place, "Larp*").Take(40));
                candidates.AddRange(Directory.EnumerateDirectories(place, "Vodka*").Take(40));
            }
            catch (IOException) {} catch (UnauthorizedAccessException) {}
        return candidates.Select(FindRoot).Where(value => value != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    async Task Detect()
    {
        if (busy) return;
        Begin(T("Looking for Jaxe / LARP…"));
        try {
            var found = await Task.Run((Func<string[]>)FindInstallations);
            if (found.Length == 1) SetRoot(found[0]);
            else if (found.Length > 1) {
                string chosen = ChooseInstallation(found);
                if (chosen == null) return;
                SetRoot(chosen);
            } else {
                status.Text = T("Jaxe was not detected. Select its folder using Browse.");
                return;
            }
            await LoadLayout();
        } catch (Exception error) { ShowError(error); }
        finally { End(); }
    }

    string ChooseInstallation(string[] found)
    {
        using (var dialog = new Form { Text = rootLabel.Text, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(620, 200), BackColor = Background, ForeColor = Foreground, Font = Font,
                MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog }) {
            var list = new ListBox {Dock = DockStyle.Fill, BackColor = Card, ForeColor = Foreground};
            list.HorizontalScrollbar = true;
            foreach (var dir in found)
                list.Items.Add((File.Exists(Path.Combine(dir,"darner.exe")) ? "Darner  -  " : "") + dir);
            list.SelectedIndex = 0;
            var accept = new Button {Text = T("Select"), DialogResult = DialogResult.OK, Dock = DockStyle.Bottom};
            Style(accept, true);
            dialog.Controls.Add(list);
            dialog.Controls.Add(accept);
            dialog.AcceptButton = accept;
            return dialog.ShowDialog(this) == DialogResult.OK ? found[list.SelectedIndex] : null;
        }
    }

    void ShowLicenses()
    {
        using (var dialog = new Form {Text = legal.Text, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(640, 460), BackColor = Card, ForeColor = Foreground,
                MinimizeBox = false, MaximizeBox = false}) {
            var text = new TextBox {Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical};
            Field(text);
            text.Text = Engine.Licenses();
            dialog.Controls.Add(text);
            dialog.ShowDialog(this);
        }
    }

    void Begin(string message)
    {
        busy = true;
        status.ForeColor = Green;
        status.Text = message;
        details.Clear();
        progress.Style = ProgressBarStyle.Marquee;
        progress.Visible = true;
        UpdateButtons();
    }

    void End()
    {
        busy = false;
        progress.Style = ProgressBarStyle.Blocks;
        progress.Visible = false;
        UpdateButtons();
    }

    async Task Inspect(bool showInvalid)
    {
        if (busy) return;
        var selected = FindRoot(root.Text.Trim());
        if (selected == null) {
            if (showInvalid) ShowError(new InvalidOperationException("Launcher executable missing. Use Detect or select the actual runner folder. A launcher or setup alone is insufficient."));
            return;
        }
        Begin(T("Checking the installation…"));
        try { await LoadLayout(); }
        catch (Exception error) { ShowError(error); }
        finally { End(); }
    }

    async Task LoadLayout(bool report = true)
    {
        string selected = FindRoot(root.Text.Trim());
        if (selected == null) throw new InvalidOperationException("Launcher executable missing. Use Detect or select the actual runner folder. A launcher or setup alone is insufficient.");
        string result = await Task.Run(() => engine.Run("status", selected, null, stage => {}));
        layout = new JavaScriptSerializer().Deserialize<Layout>(result);
        changing = true;
        root.Text = layout.root;
        if (layout.installed || !manualGame) game.Text = layout.game ?? "";
        changing = false;
        if (report) status.Text = layout.dependency == "bridge" || layout.dependency == "bundle"
            ? (locale == "pt" ? "Instale ou atualize a rádio. O Setup inclui as dependências ausentes." : "Install or update the radio to include missing dependencies automatically.") : layout.needsVise ? "Install VISE beside the runner, then run Detect." : !layout.modsEnabled && layout.installed ? T("Enable Mods in Jaxe to load the radio.") : layout.viceHook
            ? T("Installation detected.")
            : T("ViceHook will be installed");
    }

    async Task Operate(string action, string argument = null)
    {
        if (busy || layout == null) return;
        if (action == "uninstall" && MessageBox.Show(this,
            T("Remove Spotify Radio and restore the original game resources?"),
            uninstall.Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        if (action == "audio" && MessageBox.Show(this,
            T("Confirm only if Spotify is playing on a separate output that you cannot physically hear."),
            confirm.Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        string selected = layout.root;
        string option = action == "install" ? game.Text.Trim() : argument;
        Begin((action == "install" || action == "update") && layout.needsVise
            ? (locale == "pt" ? "Verificando e instalando dependências…" : "Verifying and installing dependencies…") : T("Preparing…"));
        bool previewStarted = action == "verify-audio";
        if (action == "audio" || previewStarted) lastPreview = null;
        try {
            string result = await Task.Run(() => engine.Run(action, selected, option,
                stage => BeginInvoke((Action)(() => ShowStage(stage)))));
            if (action == "audio") {
                previewStarted = true;
                result += Environment.NewLine + await Task.Run(() => engine.Run(
                    "verify-audio", selected, null, stage => BeginInvoke((Action)(() => ShowStage(stage)))));
            }
            details.Text = result;
            await LoadLayout(false);
            switch (action) {
                case "install-bridge":
                    status.Text = locale == "pt" ? "ViceHook instalado. Agora instale ou atualize a rádio." : "ViceHook installed. You can now install or update the radio.";
                    break;
                case "install": status.Text = T("Installed. Open Jaxe and tune to Spotify Radio."); break;
                case "update": status.Text = T("Updated / Repaired. Your configuration was preserved."); break;
                case "uninstall": status.Text = T("Uninstalled. Original game resources were restored."); break;
                case "source-local":
                case "source-spotify":
                    status.Text = T("Music source saved. Open Jaxe to use it.");
                    break;
                case "output-direct":
                case "output-auto":
                case "shuffle-on":
                case "shuffle-off":
                case "music-folder":
                case "subfolders-on":
                case "subfolders-off":
                    status.Text = T("Setting saved. Open Jaxe to use it.");
                    break;
                default:
                    RememberPreview(result);
                    bool heard = MessageBox.Show(this,
                        T("Did you hear your Spotify song through your usual speakers or headphones?"),
                        verify.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (lastPreview != null) lastPreview["heard"] = heard;
                    status.ForeColor = heard ? Green : Warning;
                    status.Text = heard ? T("Audio test passed. You can open Jaxe!")
                                        : T("Check headphone or speaker volume and repeat the test.");
                    break;
            }
        } catch (Exception error) {
            if (previewStarted) RememberPreview(error.Message);
            ShowError(error);
        }
        finally { End(); }
    }

    static MatchCollection AudioResults(string value) {
        return Regex.Matches(value, @"(?m)^AudioCheck status=([0-9]{1,3}) hr=([0-9A-Fa-f]{8}) played=([0-9]{1,16})\s*$");
    }

    void RememberPreview(string value) {
        var results = AudioResults(value);
        if (results.Count == 0) return;
        var result = results[results.Count - 1];
        lastPreview = new Dictionary<string, object> {
            {"status", Int32.Parse(result.Groups[1].Value, CultureInfo.InvariantCulture)},
            {"hresult", result.Groups[2].Value},
            {"samplesPlayed", Int64.Parse(result.Groups[3].Value, CultureInfo.InvariantCulture)},
        };
    }

    string AudioAdvice(int code)
    {
        switch (code) {
            case 0: return T("Spotify is using the confirmed output. Run the playback test.");
            case 20: return T("Connect your usual speakers or headphones and select them in Windows Sound settings.");
            case 21: return T("Windows audio could not be inspected. Check that your outputs are connected and rescan.");
            case 22: return T("Open Spotify desktop and play a song on This computer.");
            case 23: return T("Play a song on This computer and make sure Spotify is not paused.");
            case 24: return T("Assign only Spotify to an alternate output in the mixer, then scan again.");
            case 25: return T("Verify the alternate output is physically silent, then choose Confirm and test.");
            case 26: return T("Keep Spotify on one silent alternate output and confirm it again.");
            case 28: return T("Connect a separate silent output to configure spatial audio.");
            case 30: return T("Spotify capture failed. Check playback, Windows audio support and export diagnostics if it persists.");
            case 31: return T("The playback device failed. Select your usual Windows output and retry.");
            case 32: return T("The audio route changed during the test. Rescan and repeat setup.");
            case 33: return T("Play a song locally and raise the volume inside Spotify, then test again.");
            case 34: return T("Spotify was captured, but Windows did not play the test. Check the main output.");
            default: return T("Audio check failed. See the details or export a diagnostic report.");
        }
    }

    async Task ScanAudio()
    {
        if (busy || layout == null) return;
        string selected = layout.root;
        Begin(T("Detecting Spotify and Windows outputs…"));
        try {
            string result = await Task.Run(() => engine.Run("scan-audio", selected, null, null));
            var summary = new List<string>();
            foreach (var line in result.Split(new[]{'\n'}, StringSplitOptions.RemoveEmptyEntries)) {
                string[] device = line.TrimEnd('\r').Split(new[]{'\t'}, 4);
                if (device.Length != 4 || device[0] != "Device") continue;
                string role = device[1] == "main" ? T("Windows main output")
                    : device[1] == "output" ? T("Mod playback output")
                    : device[1] == "alternate" ? T("Possible alternate")
                    : T("Reserved by Windows");
                summary.Add(role + " · " + device[3] +
                    (device[2] == "1" ? T(" [Spotify is using this]") : ""));
            }
            bool running = result.Contains("Route spotify=1 ");
            summary.Insert(0, running ? T("Spotify desktop is open.")
                                       : T("Spotify desktop is not detected."));
            details.Lines = summary.ToArray();
            var checks = AudioResults(result);
            int code = checks.Count == 0 ? 21 : Int32.Parse(checks[checks.Count-1].Groups[1].Value, CultureInfo.InvariantCulture);
            status.ForeColor = code == 0 ? Green : Warning;
            status.Text = AudioAdvice(code);
        } catch (Exception error) { ShowError(error); }
        finally { End(); }
    }

    async Task ExportDiagnostics()
    {
        if (busy || layout == null) return;
        using (var dialog = new SaveFileDialog {
            Title = T("Save privacy-filtered diagnostics"),
            Filter = "JSON (*.json)|*.json", FileName = "SpotifyRadio-diagnostics.json",
            RestoreDirectory = true
        }) {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string selected = layout.root;
            Begin(T("Collecting diagnostic signals…"));
            try {
                string report = await Task.Run(() => engine.Run("diagnose", selected, null, null));
                // Node emits an allowlisted report. Add only the numeric outcome of this window's test.
                if (lastPreview != null)
                    report = report.TrimEnd().TrimEnd('}') + ",\n  \"setupPlayback\": " +
                        new JavaScriptSerializer().Serialize(lastPreview) + "\n}\n";
                new JavaScriptSerializer().DeserializeObject(report);
                File.WriteAllText(dialog.FileName, report, new UTF8Encoding(false));
                status.Text = T("Diagnostic report saved. You can share the JSON file.");
                details.Text = T("The report contains technical status and counters only.");
            } catch (Exception error) { ShowError(error); }
            finally { End(); }
        }
    }

    void ShowStage(string stage)
    {
        switch (stage) {
            case "checks": status.Text = T("Checking files and backups…"); break;
            case "resources": status.Text = T("Preparing game resource copies…"); break;
            case "files": status.Text = T("Updating mod files…"); break;
            case "restore": status.Text = T("Restoring the originals…"); break;
            case "audio": status.Text = T("Checking Spotify output…"); break;
        }
    }

    void ShowError(Exception error)
    {
        details.Text = error.Message;
        status.ForeColor = Warning;
        string message = error.Message;
        var checks = AudioResults(message);
        if (checks.Count > 0) status.Text = AudioAdvice(Int32.Parse(checks[checks.Count-1].Groups[1].Value, CultureInfo.InvariantCulture));
        else if (message.Contains("Close Jaxe") || message.Contains("Close LARP")) status.Text = T("Close Jaxe/LARP and its helpers, then retry. You can leave Spotify open.");
        else if (message.Contains("output") || message.Contains("Audio route")) status.Text = T("Spotify output could not be verified. Check the mixer and try again.");
        else if (message.Contains("Unsupported") || message.Contains("Original backup") || message.Contains("resource"))
            status.Text = T("The game resources or backups did not pass verification. See details.");
        else if (message.Contains("VISE required")) status.Text = "Install VISE beside the runner, then run Detect.";
        else if (message.Contains("ViceHook.dll")) status.Text = T("ViceHook is missing from the selected mods folder.");
        else if (message.Contains("executable")) status.Text = T("Select the Jaxe root containing jaxe.exe or bin\\jaxe.exe.");
        else if (message.Contains("game folder") || message.Contains("game-dir.txt")) status.Text = T("Select the GTA VI game folder and try again.");
        else status.Text = T("The operation could not finish. See details below.");
    }

    static int SelfTest()
    {
        ReleaseUpdater.SelfTest();
        var english = Translations["en"];
        foreach (var id in LocaleIds) {
            Dictionary<string, string> messages;
            if (!Translations.TryGetValue(id, out messages) || messages.Count != english.Count ||
                english.Keys.Any(key => !messages.ContainsKey(key) || String.IsNullOrWhiteSpace(messages[key]))) return 14;
        }
        using (var form = new Setup()) {
            if (form.locale != "en" || form.install.Text != "Install" || form.language.Items.Count != LocaleIds.Length) return 15;
            for (int index = 0; index < LocaleIds.Length; ++index) {
                form.language.SelectedIndex = index;
                var messages = Translations[LocaleIds[index]];
                if (form.install.Text != messages["Install"] || form.locale != LocaleIds[index] ||
                    form.useLocal.Text != messages["Use Local Radio"] ||
                    form.useSpotify.Text != messages["Use Spotify"] ||
                    form.openMusic.Text != messages["Open music folder"] ||
                    form.chooseMusic.Text != messages["Choose music folder"] ||
                    form.subfolders.Text != messages["Include subfolders"]) return 16;
            }
            if (form.useLocal.Enabled || form.useSpotify.Enabled || form.openMusic.Enabled) return 17;
            string rootFolder = Path.GetTempPath();
            form.layout = new Layout {root = rootFolder, mods = Path.Combine(rootFolder, "mods"),
                installed = true, source = "Spotify"};
            form.UpdateButtons();
            if (!form.useLocal.Enabled || form.useSpotify.Enabled || !form.openMusic.Enabled) return 18;
            form.layout.source = "Local";
            form.UpdateButtons();
            if (form.useLocal.Enabled || !form.useSpotify.Enabled || !form.openMusic.Enabled) return 19;
        }
        using (var driver = new Engine()) {
            string path = Path.Combine(Path.GetTempPath(), "Spotify setup test " + Guid.NewGuid().ToString("N"));
            var bin = Path.Combine(path, "bin");
            var mods = Path.Combine(bin, "mods");
            Directory.CreateDirectory(mods);
            try {
                foreach (var candidate in RunnerCatalog.Examples()) {
                    var sample = Path.Combine(bin, candidate);
                    File.WriteAllText(sample, "");
                    try {
                        if (!Same(FindRoot(sample), path)) return 25;
                    } finally { File.Delete(sample); }
                }
                var launcher = Path.Combine(path, "vodka-launcher.exe");
                File.WriteAllText(launcher, "");
                if (FindRoot(launcher) != null) return 20;
                foreach (var name in new[]{"vodka.exe", "vodka-znver5.exe", "vodka-custom.exe", "vodka-continued.exe", "tequila.exe"}) {
                    var exe = Path.Combine(path, name);
                    File.WriteAllText(exe, "");
                    if (!Same(FindRoot(launcher), path) || !Same(FindRoot("\"" + exe + "\""), path)) return 21;
                    var vodka = new JavaScriptSerializer().Deserialize<Layout>(driver.Run("status", path, null, stage => {}));
                    if (vodka.launcher != (name == "tequila.exe" ? "Tequila" : name == "vodka-continued.exe" ? "VODKA Continued" : "VODKA") || !Same(vodka.mods, Path.Combine(path, "mods"))) return 22;
                    File.Delete(exe);
                }
                File.Delete(launcher);
                File.WriteAllText(Path.Combine(bin, "jaxe.exe"), "");
                File.WriteAllText(Path.Combine(mods, "ViceHook.dll"), "");
                if (!Same(FindRoot(mods), path) || !Same(FindRoot(bin), path)) return 11;
                var result = new JavaScriptSerializer().Deserialize<Layout>(driver.Run("status", path, null, stage => {}));
                if (!Same(result.root, path) || !Same(result.mods, mods) || result.installed || !result.viceHook) return 12;
            } finally {
                foreach (var name in new[]{"vodka-launcher.exe", "vodka.exe", "vodka-znver5.exe", "vodka-custom.exe", "vodka-continued.exe", "tequila.exe"}) File.Delete(Path.Combine(path, name));
                File.Delete(Path.Combine(mods, "ViceHook.dll"));
                File.Delete(Path.Combine(bin, "jaxe.exe"));
                Directory.Delete(mods);
                Directory.Delete(bin);
                Directory.Delete(path);
            }
        }
        return 0;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test") {
            try { return SelfTest(); } catch (Exception error) {
                Console.Error.WriteLine(error);
                return 13;
            }
        }
        bool afterUpdate = (args.Length == 2 || args.Length == 3) && args[0] == "--after-update" &&
            LocaleIds.Contains(args[1]);
        using (var instance = new Mutex(false, @"Local\SpotifyRadioGraphicalSetup")) {
            try {
                if (!instance.WaitOne(afterUpdate ? 30000 : 0)) {
                    if (afterUpdate) MessageBox.Show("Close the previous setup and open the update again.", "Spotify Radio Bridge Setup");
                    return afterUpdate ? 1 : 0;
                }
            } catch (AbandonedMutexException) { }
            try {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Setup(afterUpdate && args.Length == 3 ? args[2] : null, afterUpdate ? args[1] : null));
            } finally { instance.ReleaseMutex(); }
        }
        return 0;
    }
}
