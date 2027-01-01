using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class MainWindow
{
    readonly TabControl pages = new TabControl();
    readonly TabPage filePage = new TabPage("تبدیل فایل");
    readonly TabPage livePage = new TabPage("تبدیل زنده");
    readonly ComboBox sourceKind = new ComboBox(), endpoint = new ComboBox(), liveModel = new ComboBox();
    readonly NumericUpDown liveThreads = new NumericUpDown();
    readonly ProgressBar meter = new ProgressBar();
    readonly System.Windows.Forms.Timer liveTick = new System.Windows.Forms.Timer { Interval = 90 };
    readonly TextBox stableText = new TextBox(), partialText = new TextBox();
    readonly Panel liveSettings = new Panel();
    readonly CheckBox saveAudio = new CheckBox();
    readonly Label liveStatus = new Label(), liveTime = new Label();
    Button begin, pause, end, saveLive, copyLive, secondPass;
    LiveSession session;
    string recordingPath, completeText = "";
    int viewOffset, scanNumber;
    bool ending, unsaved;

    void InitTabs()
    {
        // Host the existing file controls together, leaving their coordinates intact.
        var fileContent = new Panel();
        fileContent.SetBounds(8, 6, 656, 475);
        filePage.Controls.Add(fileContent);
        var original = new Control[Controls.Count];
        Controls.CopyTo(original, 0);
        foreach (Control item in original) {
            if (item.Top >= 58 || item == settings) {
                int top = item.Top;
                fileContent.Controls.Add(item);
                item.Top = top - 42;
            }
        }
        ClientSize = new Size(704, 631);
        pages.SetBounds(12, 58, 680, 560);
        pages.RightToLeft = RightToLeft.Yes;
        pages.RightToLeftLayout = true;
        filePage.BackColor = livePage.BackColor = Color.White;
        pages.TabPages.AddRange(new TabPage[] { filePage, livePage });
        Controls.Add(pages);
        pages.SelectedIndexChanged += delegate {
            if (pages.SelectedTab == livePage && session == null && endpoint.Items.Count == 0)
                RefreshDevices(null, EventArgs.Empty);
        };

        liveSettings.SetBounds(0, 4, 668, 138);
        livePage.Controls.Add(liveSettings);
        Selection(sourceKind, "منبع صدا", 468, 0, 176);
        Selection(endpoint, "دستگاه صوتی", 145, 0, 310);
        ActionButton(liveSettings, "بازخوانی", 24, 30, 109, 34, RefreshDevices);
        sourceKind.Items.AddRange(new object[] { "میکروفون", "صدای سیستم" });
        sourceKind.SelectedIndex = 0;
        sourceKind.SelectedIndexChanged += RefreshDevices;
        Selection(liveModel, "مدل", 414, 68, 230);
        foreach (object name in model.Items) liveModel.Items.Add(name);
        liveModel.SelectedIndex = 0;
        Caption(liveSettings, "تعداد رشته‌ها", 295, 68, 105, 25);
        liveThreads.SetBounds(295, 97, 105, 28);
        liveThreads.AccessibleName = "تعداد رشته‌های زنده";
        liveThreads.Minimum = 1;
        liveThreads.Maximum = 64;
        liveThreads.Value = 4;
        liveSettings.Controls.Add(liveThreads);
        saveAudio.Text = "ذخیرهٔ WAV برای بازپردازش";
        saveAudio.SetBounds(24, 91, 257, 36);
        liveSettings.Controls.Add(saveAudio);

        StatusLabel(liveStatus, 180, 140, 464);
        StatusLabel(liveTime, 24, 140, 149);
        liveTime.Text = "00:00:00";
        liveTime.RightToLeft = RightToLeft.No;
        liveTime.TextAlign = ContentAlignment.MiddleLeft;
        meter.SetBounds(24, 176, 620, 10);
        meter.RightToLeftLayout = true;
        meter.AccessibleName = "سطح صدای ورودی";
        livePage.Controls.Add(meter);
        Caption(livePage, "متن تثبیت‌شده", 24, 191, 620, 27);
        Transcript(stableText, 220, 112, "متن تثبیت‌شده");
        Caption(livePage, "متن موقت — ممکن است تغییر کند", 24, 335, 620, 27);
        Transcript(partialText, 363, 52, "متن موقت");
        partialText.ForeColor = teal;
        begin = ActionButton(livePage, "شروع", 495, 427, 149, 40, BeginLive);
        begin.BackColor = teal;
        begin.ForeColor = Color.White;
        begin.FlatAppearance.BorderSize = 0;
        pause = ActionButton(livePage, "مکث", 372, 427, 111, 40, TogglePause);
        end = ActionButton(livePage, "پایان", 252, 427, 108, 40, EndLive);
        copyLive = ActionButton(livePage, "کپی متن زنده", 24, 427, 216, 40, CopyLive);
        saveLive = ActionButton(livePage, "ذخیرهٔ متن زنده…", 390, 476, 254, 39, SaveLive);
        secondPass = ActionButton(livePage, "بازپردازش WAV و ذخیرهٔ متن نهایی…", 24, 476, 354, 39, Reprocess);
        pause.Enabled = end.Enabled = copyLive.Enabled = saveLive.Enabled = secondPass.Enabled = begin.Enabled = false;
        liveTick.Tick += UpdateLive;
        FormClosed += delegate { liveTick.Dispose(); };
    }

    void Selection(ComboBox box, string title, int x, int y, int width)
    {
        Caption(liveSettings, title, x, y, width, 26);
        box.SetBounds(x, y + 31, width, 28);
        box.DropDownStyle = ComboBoxStyle.DropDownList;
        box.AccessibleName = title;
        liveSettings.Controls.Add(box);
    }

    void StatusLabel(Label label, int x, int y, int width)
    {
        label.SetBounds(x, y, width, 32);
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.AutoEllipsis = true;
        label.ForeColor = teal;
        livePage.Controls.Add(label);
    }

    void Transcript(TextBox box, int top, int height, string caption)
    {
        box.Multiline = true;
        box.ReadOnly = true;
        box.ScrollBars = ScrollBars.Vertical;
        box.BackColor = Color.White;
        box.AccessibleName = caption;
        box.RightToLeft = RightToLeft.Yes;
        box.SetBounds(24, top, 620, height);
        livePage.Controls.Add(box);
    }

    async void RefreshDevices(object sender, EventArgs e)
    {
        if (session != null) return;
        int scan = ++scanNumber;
        bool system = sourceKind.SelectedIndex == 1;
        var previous = endpoint.SelectedItem as AudioDevice;
        endpoint.Items.Clear();
        begin.Enabled = false;
        liveStatus.Text = "در حال یافتن دستگاه‌ها…";
        try {
            var devices = await Task.Run(() => Wasapi.Devices(system));
            if (IsDisposed || scan != scanNumber) return;
            endpoint.Items.AddRange(devices);
            if (devices.Length == 0) {
                liveStatus.Text = "دستگاه فعالی یافت نشد. اتصال را بررسی و بازخوانی کنید.";
                return;
            }
            int previousIndex = Array.FindIndex(devices, d => previous != null && d.Id == previous.Id);
            endpoint.SelectedIndex = Math.Max(0, previousIndex);
            begin.Enabled = true;
            liveStatus.Text = system ? "تمام صدای خروجی انتخابی دریافت می‌شود." : "آماده • میکروفون خاموش است.";
        } catch (Exception ex) {
            if (!IsDisposed && scan == scanNumber) ReportLive(ex.Message);
        }
    }

    void ReportLive(string detail)
    {
        MessageBox.Show(this, detail, "تبدیل زنده", MessageBoxButtons.OK,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading);
    }

    string NewPath(string extension, string name)
    {
        using (var dialog = new SaveFileDialog { DefaultExt = extension, Filter = extension + "|*." + extension,
            FileName = name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "." + extension,
            OverwritePrompt = false, RestoreDirectory = true }) {
            if (dialog.ShowDialog(this) != DialogResult.OK) return null;
            if (File.Exists(dialog.FileName) || Directory.Exists(dialog.FileName) ||
                !dialog.FileName.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) {
                ReportLive("نام تازه‌ای با پسوند درست انتخاب کنید.");
                return null;
            }
            return dialog.FileName;
        }
    }

    async void BeginLive(object sender, EventArgs e)
    {
        var device = endpoint.SelectedItem as AudioDevice;
        if (device == null || session != null || active != null) return;
        if (unsaved && MessageBox.Show(this, "متن ذخیره نشده است. نشست تازه جای آن را می‌گیرد. ادامه می‌دهید؟",
            "نشست تازه", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        string path = saveAudio.Checked ? NewPath("wav", "audio") : null;
        if (saveAudio.Checked && path == null) return;

        bool system = sourceKind.SelectedIndex == 1;
        string modelName = liveModel.SelectedIndex == 0 ? "fa" : "en-fa";
        session = new LiveSession(() => new Wasapi(device.Id, system), modelName, (int)liveThreads.Value, path);
        filePage.Enabled = liveSettings.Enabled = begin.Enabled = false;
        secondPass.Enabled = saveLive.Enabled = copyLive.Enabled = false;
        end.Enabled = true;
        ending = unsaved = false;
        viewOffset = 0;
        recordingPath = null;
        stableText.Clear();
        partialText.Clear();
        completeText = "";
        liveStatus.Text = "در حال بارگیری مدل • دریافت صدا خاموش است";
        liveTime.Text = "00:00:00";
        liveTick.Start();
        SessionResult result;
        try { result = await Task.Run<SessionResult>(() => session.Run()); }
        catch (Exception ex) { result = new SessionResult { Error = ex.Message }; }
        liveTick.Stop();
        UpdateLive(null, EventArgs.Empty);
        int origin = 0;
        string pending;
        completeText = session.Read(ref origin, out pending).Trim();
        if (!result.Completed && pending.Length > 0) partialText.Text = pending;
        session = null;
        recordingPath = result.Recording;
        meter.Value = 0;
        liveSettings.Enabled = filePage.Enabled = true;
        begin.Enabled = endpoint.SelectedIndex >= 0;
        end.Enabled = pause.Enabled = false;
        pause.Text = "مکث";
        saveLive.Enabled = copyLive.Enabled = unsaved = completeText.Length > 0;
        secondPass.Enabled = recordingPath != null && File.Exists(recordingPath);
        liveStatus.Text = (result.Error == null ? "پایان نشست" : "نشست با خطا پایان یافت") +
            (secondPass.Enabled ? " • صوت ذخیره شد" : " • بدون ضبط") + GapLabel(result.Gaps);
        if (result.Error != null) {
            string detail = result.Error;
            if (detail.Contains("0x80070005")) detail = "دسترسی میکروفون را در تنظیمات حریم خصوصی ویندوز بررسی کنید.";
            else if (detail.Contains("0x8889")) detail = "ارتباط صوتی قطع شد. فهرست دستگاه‌ها را بازخوانی کنید.\n" + detail;
            ReportLive(detail);
        }
        if (closing) Close();
    }

    static string GapLabel(int count)
    {
        return count == 0 ? "" : " • هشدار صدا: " + count;
    }

    void UpdateLive(object sender, EventArgs e)
    {
        if (session == null) return;
        string draft;
        string delta = session.Read(ref viewOffset, out draft);
        if (delta.Length > 0) {
            // Keep rendering bounded while the complete text stays available for export.
            if (stableText.TextLength + delta.Length > 30000) {
                string tail = stableText.Text;
                stableText.Text = tail.Substring(Math.Max(0, tail.Length - 16000));
            }
            stableText.AppendText(delta);
            stableText.ScrollToCaret();
        }
        if (partialText.Text != draft) partialText.Text = draft;
        liveTime.Text = FormatTime(session.Duration.TotalSeconds);
        meter.Value = session.Level;
        copyLive.Enabled = viewOffset != 0;
        if (ending || session.Draining) {
            end.Enabled = pause.Enabled = false;
            if (!session.IsRunning) liveStatus.Text = "دریافت قطع شد • در حال تثبیت متن…";
            return;
        }
        if (!session.IsRunning) return;
        pause.Enabled = true;
        pause.Text = session.IsPaused ? "ادامه" : "مکث";
        liveStatus.Text = session.IsPaused ? "مکث • دریافت و ضبط قطع است" :
            (sourceKind.SelectedIndex == 0 ? "میکروفون روشن" : "دریافت صدای سیستم") +
            (session.IsRecording ? " • در حال ذخیرهٔ WAV" : " • بدون ضبط") + GapLabel(session.Gaps);
    }

    void TogglePause(object sender, EventArgs e)
    {
        if (!pause.Enabled || session == null) return;
        bool requested = !session.IsPaused;
        pause.Enabled = false;
        session.SetPaused(requested);
        liveStatus.Text = requested ? "در حال مکث…" : "در حال ادامه…";
    }

    void EndLive(object sender, EventArgs e)
    {
        if (session == null || ending) return;
        ending = true;
        end.Enabled = pause.Enabled = false;
        session.Stop();
        liveStatus.Text = "در حال پایان دریافت و تثبیت متن…";
    }

    void CopyLive(object sender, EventArgs e)
    {
        try {
            string text = completeText;
            if (session != null) {
                int offset = 0;
                string draft;
                text = session.Read(ref offset, out draft);
            }
            if (text.Length > 0) Clipboard.SetText(text);
        } catch (Exception ex) { ReportLive(ex.Message); }
    }

    void SaveLive(object sender, EventArgs e)
    {
        string path = NewPath("txt", "live");
        if (path == null) return;
        try {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.WriteLine(completeText);
            unsaved = false;
            liveStatus.Text = "متن زنده ذخیره شد.";
        } catch (Exception ex) { ReportLive(ex.Message); }
    }

    void Reprocess(object sender, EventArgs e)
    {
        if (recordingPath == null || session != null || active != null) return;
        if (!File.Exists(recordingPath)) { ReportLive("فایل WAV در دسترس نیست."); return; }
        string path = NewPath("txt", "final");
        if (path == null) return;
        input.Text = recordingPath;
        output.Text = path;
        model.SelectedIndex = liveModel.SelectedIndex;
        threads.Value = liveThreads.Value;
        pages.SelectedTab = filePage;
        StartRun(sender, e);
    }
}
