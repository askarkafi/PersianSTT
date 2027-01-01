using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyInformationalVersion("0.2.0")]
[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyProduct("PersianSTT")]
[assembly: System.Reflection.AssemblyCompany("Mehdi Askarkafi")]

sealed partial class MainWindow : Form
{
    readonly TextBox input = new TextBox(), output = new TextBox();
    readonly ComboBox model = new ComboBox();
    readonly NumericUpDown threads = new NumericUpDown();
    readonly Panel settings = new Panel();
    readonly ProgressBar progress = new ProgressBar();
    readonly Timer timer = new Timer { Interval = 250 };
    readonly Stopwatch clock = new Stopwatch();
    readonly Label state, elapsed, percent;
    readonly Button start, stop, open;
    readonly Color teal = Color.FromArgb(0, 107, 98);
    readonly Color ink = Color.FromArgb(28, 46, 58);
    readonly string root = Application.StartupPath;
    Process active;
    string destination, partial, suggested, lastResult;
    double duration, position;
    bool probing, cancelled, closing;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainWindow());
    }

    MainWindow()
    {
        Text = "PersianSTT   •   v" + Application.ProductVersion;
        Font = new Font("Segoe UI", 10);
        RightToLeft = RightToLeft.Yes;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScroll = true;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ForeColor = ink;
        Label title = Caption(this, "تبدیل گفتار به متن", 192, 12, 476, 44);
        title.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
        title.ForeColor = teal;
        ActionButton(this, "دربارهٔ نرم‌افزار", 28, 16, 149, 36, ShowAbout);
        settings.SetBounds(0, 60, 656, 235);
        Controls.Add(settings);
        PathRow("فایل صوتی یا ویدیویی", input, 0, BrowseInput);
        PathRow("مسیر ذخیرهٔ متن", output, 76, BrowseOutput);
        input.TextChanged += delegate {
            if (output.TextLength != 0 && output.Text != suggested) return;
            try {
                suggested = input.TextLength == 0 ? "" : Path.Combine(
                    Path.GetDirectoryName(input.Text), Path.GetFileNameWithoutExtension(input.Text) + "-persianstt.txt");
                output.Text = suggested;
            } catch (ArgumentException) { suggested = ""; }
        };
        Caption(settings, "مدل گفتار", 348, 152, 280, 28);
        model.DropDownStyle = ComboBoxStyle.DropDownList;
        model.Items.AddRange(new object[] { "فارسی", "فارسی ـ انگلیسی" });
        model.SelectedIndex = 0;
        model.AccessibleName = "مدل گفتار";
        model.SetBounds(348, 184, 280, 30);
        settings.Controls.Add(model);
        Caption(settings, "تعداد رشته‌های پردازش", 28, 152, 278, 28);
        threads.Minimum = 1;
        threads.Maximum = 64;
        threads.Value = 4;
        threads.AccessibleName = "تعداد رشته‌ها";
        threads.SetBounds(28, 184, 278, 30);
        settings.Controls.Add(threads);

        state = Caption(this, "آماده", 220, 300, 408, 30);
        elapsed = Caption(this, "زمان پردازش   00:00:00", 28, 300, 188, 30);
        elapsed.TextAlign = ContentAlignment.MiddleRight;
        progress.SetBounds(28, 342, 538, 16);
        progress.RightToLeftLayout = true;
        progress.AccessibleName = "پیشرفت";
        Controls.Add(progress);
        percent = Caption(this, "۰٪", 569, 332, 59, 34);
        percent.ForeColor = teal;
        start = ActionButton(this, "شروع تبدیل", 450, 406, 178, 48, StartRun);
        start.BackColor = teal;
        start.ForeColor = Color.White;
        start.FlatAppearance.BorderSize = 0;
        stop = ActionButton(this, "توقف", 321, 406, 117, 48, CancelRun);
        open = ActionButton(this, "باز کردن متن", 28, 406, 178, 48, OpenText);
        stop.Enabled = open.Enabled = false;
        InitTabs();
        timer.Tick += Tick;
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (session != null) {
                e.Cancel = true;
                closing = true;
                EndLive(sender, EventArgs.Empty);
                return;
            }
            if (active == null && unsaved && MessageBox.Show(this,
                "متن زنده ذخیره نشده است. برنامه بسته شود؟", "خروج", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
                closing = false;
                e.Cancel = true;
                return;
            }
            if (active == null) return;
            e.Cancel = true;
            closing = true;
            CancelRun(sender, EventArgs.Empty);
        };
    }

    void ShowAbout(object sender, EventArgs args)
    {
        using (var dialog = new Form {
            Text = "دربارهٔ نرم‌افزار", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            RightToLeft = RightToLeft.Yes, Font = Font, BackColor = Color.White, ForeColor = ink,
            ClientSize = new Size(520, 345), ShowInTaskbar = false
        }) {
            string version = Application.ProductVersion;
            var heading = Caption(dialog, "PersianSTT  v" + version, 24, 14, 472, 42);
            heading.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
            heading.ForeColor = teal;
            Caption(dialog, "توسعه‌دهنده: ‎Mehdi Askarkafi", 24, 60, 472, 32);
            Caption(dialog, "تبدیل آفلاین گفتار فارسی به متن با موتور متن‌باز TinyASR تلگرام. " +
                "صدا و متن روی همین دستگاه پردازش می‌شوند.", 24, 100, 472, 62);
            Caption(dialog, "PersianSTT، موتور TinyASR و مدل‌ها: Apache 2.0\n" +
                "Silero VAD: MIT     |     FFmpeg و FFprobe در نسخهٔ قابل حمل: LGPL 2.1 یا جدیدتر",
                24, 164, 472, 78);
            const string url = "https://github.com/askarkafi/PersianSTT";
            var link = new LinkLabel { Text = url, LinkColor = teal, RightToLeft = RightToLeft.No,
                TextAlign = ContentAlignment.MiddleCenter };
            link.SetBounds(20, 244, 480, 34);
            link.LinkClicked += delegate {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "خطا در باز کردن مخزن"); }
            };
            dialog.Controls.Add(link);
            var close = ActionButton(dialog, "بستن", 24, 290, 110, 36, delegate { dialog.Close(); });
            dialog.CancelButton = close;
            string notices = Path.Combine(root, "THIRD-PARTY.txt");
            if (File.Exists(notices)) {
                ActionButton(dialog, "جزئیات مجوزها", 328, 290, 168, 36, delegate {
                    try { Process.Start(new ProcessStartInfo(notices) { UseShellExecute = true }); }
                    catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "خطا در باز کردن مجوزها"); }
                });
            }
            dialog.ShowDialog(this);
        }
    }

    static Label Caption(Control parent, string text, int x, int y, int w, int h)
    {
        Label label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        label.SetBounds(x, y, w, h);
        parent.Controls.Add(label);
        return label;
    }

    static Button ActionButton(Control parent, string text, int x, int y, int w, int h, EventHandler click)
    {
        Button button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = Color.FromArgb(189, 203, 207);
        button.SetBounds(x, y, w, h);
        button.Click += click;
        parent.Controls.Add(button);
        return button;
    }

    void PathRow(string caption, TextBox path, int top, EventHandler browse)
    {
        Caption(settings, caption, 28, top, 600, 27);
        path.AccessibleName = caption;
        path.RightToLeft = RightToLeft.No;
        path.SetBounds(152, top + 34, 476, 29);
        settings.Controls.Add(path);
        ActionButton(settings, "انتخاب…", 28, top + 30, 112, 34, browse).AccessibleName = caption;
    }

    void BrowseInput(object sender, EventArgs args)
    {
        using (var dialog = new OpenFileDialog {
            Title = "انتخاب فایل صوتی یا ویدیویی",
            Filter = "صوت و ویدیو|*.mp3;*.wav;*.aac;*.m4a;*.flac;*.ogg;*.opus;*.wma;*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.wmv;*.3gp|همهٔ فایل‌ها|*.*"
        }) {
            if (dialog.ShowDialog(this) == DialogResult.OK) input.Text = dialog.FileName;
        }
    }

    void BrowseOutput(object sender, EventArgs args)
    {
        using (var dialog = new SaveFileDialog {
            Title = "انتخاب نام تازه برای متن", Filter = "متن UTF-8|*.txt",
            FileName = Path.GetFileName(output.Text), OverwritePrompt = false
        }) {
            if (dialog.ShowDialog(this) == DialogResult.OK) output.Text = dialog.FileName;
        }
    }

    void OpenText(object sender, EventArgs args)
    {
        try { Process.Start(new ProcessStartInfo(lastResult) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "خطا در باز کردن متن"); }
    }

    static string Quote(string path) { return "\"" + path + "\""; }

    void StartRun(object sender, EventArgs args)
    {
        if (active != null) return;
        if (!File.Exists(input.Text)) { state.Text = "یک فایل ورودی معتبر انتخاب کنید."; return; }
        try {
            if (output.Text.IndexOf('"') >= 0 || output.Text.LastIndexOf(':') > 1) {
                state.Text = "مسیر خروجی معتبر نیست.";
                return;
            }
            destination = Path.GetFullPath(output.Text);
            if (!destination.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(Path.GetDirectoryName(destination))) {
                state.Text = "پوشه و نام فایل متنی را بررسی کنید.";
                return;
            }
            if (File.Exists(destination) || Directory.Exists(destination)) {
                state.Text = "این نام قبلاً استفاده شده است. نام تازه‌ای انتخاب کنید.";
                return;
            }
            partial = Path.Combine(Path.GetDirectoryName(destination), ".pstt-" + Guid.NewGuid().ToString("N") + ".txt");
            duration = position = 0;
            cancelled = false;
            lastResult = null;
            livePage.Enabled = false;
            open.Enabled = start.Enabled = settings.Enabled = false;
            stop.Enabled = true;
            state.Text = "در حال بررسی فایل…";
            clock.Restart();
            progress.Value = 0;
            percent.Text = "۰٪";
            timer.Start();
            Launch("ffprobe.exe", "-v error -protocol_whitelist file -show_entries format=duration -of csv=p=0 " +
                Quote(Path.GetFullPath(input.Text)), true);
        } catch (Exception ex) {
            Finish("خطا در شروع تبدیل", ex.Message);
        }
    }

    void Launch(string name, string arguments, bool probe)
    {
        probing = probe;
        string local = Path.Combine(root, name);
        var info = new ProcessStartInfo(local, arguments) {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = probe, RedirectStandardError = true
        };
        active = Process.Start(info);
        active.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
            if (e.Data == null || probe) return;
            double seconds;
            string[] fields = e.Data.Split('=');
            if (fields.Length == 2 && (fields[0] == "processed_seconds" || fields[0] == "audio_seconds") &&
                double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) {
                BeginInvoke((Action)delegate { if (sender == active) position = seconds; });
            }
        };
        active.BeginErrorReadLine();
    }

    void Tick(object sender, EventArgs args)
    {
        elapsed.Text = "زمان پردازش   " + FormatTime(clock.Elapsed.TotalSeconds);
        if (active == null) return;
        if (!active.HasExited) {
            if (!probing && !cancelled) {
                state.Text = "در حال تبدیل   " + FormatTime(position) + (duration > 0 ? " از " + FormatTime(duration) : "");
                if (duration > 0) {
                    progress.Value = Math.Min(99, (int)(position * 100 / duration));
                    percent.Text = progress.Value + "٪";
                }
            }
            return;
        }
        using (Process done = active) {
            active = null;
            if (cancelled) { Finish("تبدیل متوقف شد.", null); return; }
            try {
                if (probing) {
                    if (done.ExitCode != 0) { Finish("خواندن فایل ممکن نشد.", null); return; }
                    double.TryParse(done.StandardOutput.ReadLine(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                    if (!(duration > 0) || duration > TimeSpan.MaxValue.TotalSeconds - 1) { duration = 0; progress.Style = ProgressBarStyle.Marquee; percent.Text = ""; }
                    string pack = model.SelectedIndex == 0 ? "fa" : "en-fa";
                    Launch("persianstt.exe", Quote(Path.GetFullPath(input.Text)) + " " + Quote(partial) +
                        " " + pack + " " + threads.Value, false);
                } else if (done.ExitCode != 0) {
                    Finish("تبدیل ناموفق بود. صدا، مدل و مسیر خروجی را بررسی کنید.", null);
                } else {
                    File.Move(partial, destination);
                    lastResult = destination;
                    progress.Value = 100;
                    percent.Text = "۱۰۰٪";
                    Finish("متن ذخیره شد.", null);
                }
            } catch (Exception ex) { Finish("تبدیل کامل نشد.", ex.Message); }
        }
    }

    static string FormatTime(double seconds)
    {
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        return string.Format("{0:00}:{1:00}:{2:00}", (int)time.TotalHours, time.Minutes, time.Seconds);
    }

    void CancelRun(object sender, EventArgs args)
    {
        if (active == null || cancelled) return;
        try {
            if (!active.HasExited) {
                using (var kill = Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + active.Id + " /T /F")
                    { UseShellExecute = false, CreateNoWindow = true })) {
                    kill.WaitForExit(3000);
                    if (!active.HasExited) active.Kill();
                }
            }
            cancelled = true;
            state.Text = "در حال توقف…";
            stop.Enabled = false;
        } catch (Exception ex) {
            closing = false;
            MessageBox.Show(this, ex.Message, "خطا در توقف");
        }
    }

    void Finish(string message, string detail)
    {
        timer.Stop();
        clock.Stop();
        if (active != null) { active.Dispose(); active = null; }
        progress.Style = ProgressBarStyle.Blocks;
        livePage.Enabled = true;
        settings.Enabled = start.Enabled = true;
        stop.Enabled = false;
        open.Enabled = lastResult != null;
        state.Text = message;
        if (partial != null && File.Exists(partial)) {
            try { File.Delete(partial); }
            catch (IOException) { detail = "فایل موقت باقی ماند\n" + partial; }
        }
        if (detail != null) MessageBox.Show(this, detail, message);
        if (closing) Close();
    }
}
