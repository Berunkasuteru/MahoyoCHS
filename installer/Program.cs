using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("MahoyoCHS v1.3")]
[assembly: AssemblyProduct("MahoyoCHS")]
[assembly: AssemblyDescription("《魔法使之夜》Windows Steam版简体中文重译补丁")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: AssemblyInformationalVersion("1.3.0")]

internal static class Program
{
    internal const string ProjectUrl = "https://github.com/Berunkasuteru/MahoyoCHS";

    private const string Usage =
        "MahoyoCHS v1.3\n" +
        "  MahoyoCHS.exe [--game-dir <游戏目录>]\n" +
        "  MahoyoCHS.exe install <游戏目录> [--original-half-width] [--migrate-legacy] [--isolate-unknown] [--japanese-op-title]\n" +
        "  MahoyoCHS.exe uninstall|restore <游戏目录>\n" +
        "  --original-half-width 保留 Steam 原版半角字库。原版缺少 ä，Kärcher 中的 ä 会显示为方框。默认重绘模式可正常显示。";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || (args.Length == 2 && args[0] == "--game-dir"))
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new InstallerWindow(args.Length == 0 ? null : args[1]))
                Application.Run(window);
            return 0;
        }
        var utf8 = new UTF8Encoding(false);
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        if (args.Length == 1 && args[0] == "--help")
        {
            Console.WriteLine(Usage);
            return 0;
        }
        bool install = args[0] == "install";
        string[] options = args.Skip(2).ToArray();
        if (args.Length < 2 || (!install && ((args[0] != "uninstall" && args[0] != "restore") || options.Length != 0)) ||
            options.Any(option => option != "--original-half-width" && option != "--migrate-legacy" && option != "--isolate-unknown" && option != "--japanese-op-title") ||
            options.Distinct().Count() != options.Length)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        try
        {
            Installer.Run(args[1], install, !options.Contains("--original-half-width"),
                options.Contains("--japanese-op-title"), Console.WriteLine, null, args[0]=="restore", options.Contains("--isolate-unknown"));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("操作已停止。" + FormatError(error));
            return 1;
        }
    }

    internal static string FormatError(Exception error)
    {
        bool unauthorized = false;
        for (Exception cause = error; cause != null; cause = cause.InnerException)
            if (cause is UnauthorizedAccessException) unauthorized = true;
        if (!unauthorized) return error.Message;
        return error.Message + Environment.NewLine +
            "提示：无法写入游戏或备份目录，请确认相关文件未被设为只读，或尝试右键以管理员身份运行本程序。";
    }
}

internal sealed class InstallerWindow : Form
{
    private static readonly Color BgWindow = Color.FromArgb(247, 248, 250);
    private static readonly Color BgCard = Color.White;
    private static readonly Color BorderDefault = Color.FromArgb(209, 213, 219);
    private static readonly Color BorderCard = Color.FromArgb(229, 231, 235);
    private static readonly Color BorderFocus = Color.FromArgb(37, 99, 235);
    private static readonly Color TextPrimary = Color.FromArgb(17, 24, 39);
    private static readonly Color TextSecondary = Color.FromArgb(75, 85, 99);
    private static readonly Color TextMuted = Color.FromArgb(107, 114, 128);
    private static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
    private static readonly Color AccentBlueHover = Color.FromArgb(29, 78, 216);
    private static readonly Color AccentBlueDown = Color.FromArgb(30, 64, 175);
    private static readonly Color AccentBlueDisabled = Color.FromArgb(147, 197, 253);
    private static readonly Color StatusSuccess = Color.FromArgb(21, 128, 61);
    private static readonly Color StatusError = Color.FromArgb(220, 38, 38);

    private readonly float dpiScale;
    private readonly Icon applicationIcon;
    private readonly Font uiFont;
    private readonly Font titleFont;
    private readonly Font smallFont;
    private readonly ToolTip tips = new ToolTip();

    private const string DefaultDetailsText = "请核对游戏目录。支持拖入游戏文件夹或 WoH.exe，点击安装后才会写入。";

    private readonly BorderedBox pathBox;
    private readonly TextBox path = new TextBox { BorderStyle = BorderStyle.None, AccessibleName = "游戏目录" };
    private readonly FlatButton browse;
    private readonly CheckBox japaneseVisuals = new CheckBox
    {
        Text = "还原日文原版OP与标题Logo（魔法使いの夜）",
        Checked = false,
        AutoSize = true,
        Cursor = Cursors.Hand
    };
    private readonly Label status = new Label { Text = "准备就绪", AutoSize = false, AutoEllipsis = true };
    private readonly ProgressBar progress = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 28, Visible = false };
    private readonly BorderedBox detailsBox;
    private readonly RichTextBox details = new RichTextBox
    {
        BorderStyle = BorderStyle.None,
        ReadOnly = true,
        TabStop = false,
        BackColor = BgCard,
        ForeColor = TextSecondary,
        ScrollBars = RichTextBoxScrollBars.Vertical,
        AccessibleName = "操作详情",
        DetectUrls = false,
        Text = DefaultDetailsText
    };
    private readonly GitHubButton github;
    private readonly FlatButton uninstall;
    private readonly FlatButton install;
    private readonly Timer inspectTimer = new Timer { Interval = 350 };
    private int inspectGeneration;
    private bool busy;
    private bool hasOperationLog;

    internal InstallerWindow(string selected)
    {
        using (Graphics g = CreateGraphics()) dpiScale = g.DpiX / 96f;
        if (dpiScale < 1f) dpiScale = 1f;

        uiFont = CreateUiFont(9.5f, FontStyle.Regular);
        titleFont = CreateUiFont(9.5f, FontStyle.Bold);
        smallFont = CreateUiFont(8.5f, FontStyle.Regular);

        Text = "MahoyoCHS v1.3";
        AutoScaleMode = AutoScaleMode.None;
        Font = uiFont;
        BackColor = BgWindow;
        ForeColor = TextPrimary;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        DoubleBuffered = true;

        applicationIcon = Icon.ExtractAssociatedIcon(typeof(InstallerWindow).Assembly.Location);
        if (applicationIcon != null) Icon = applicationIcon;

        int pad = S(18);
        int width = S(560);
        int contentWidth = width - pad * 2;
        int controlHeight = S(34);
        int browseWidth = S(84);
        int gap = S(8);

        ClientSize = new Size(width, S(342));
        MinimumSize = SizeFromClientSize(new Size(S(480), S(316)));

        var header = new Label
        {
            Text = "《魔法使之夜》游戏目录",
            Font = titleFont,
            ForeColor = TextPrimary,
            AutoSize = true,
            Location = new Point(pad, S(18))
        };
        var buildTag = new Label
        {
            Text = "Steam 1.1 / 1.2",
            Font = smallFont,
            ForeColor = TextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        buildTag.Location = new Point(width - pad - buildTag.PreferredWidth, S(20));

        int pathY = S(46);
        int pathWidth = contentWidth - browseWidth - gap;
        pathBox = new BorderedBox(BorderDefault, BorderFocus, BgCard, S(6))
        {
            Location = new Point(pad, pathY),
            Size = new Size(pathWidth, controlHeight),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        path.Font = uiFont;
        path.BackColor = BgCard;
        path.ForeColor = TextPrimary;
        pathBox.Controls.Add(path);
        pathBox.Resize += delegate { CenterPathInput(); };
        path.GotFocus += delegate { pathBox.FocusedBorder = true; };
        path.LostFocus += delegate { pathBox.FocusedBorder = false; };

        browse = new FlatButton("浏览…", false, S(6), dpiScale)
        {
            Font = uiFont,
            Location = new Point(pad + pathWidth + gap, pathY),
            Size = new Size(browseWidth, controlHeight),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        japaneseVisuals.Font = uiFont;
        japaneseVisuals.ForeColor = TextPrimary;
        japaneseVisuals.BackColor = BgWindow;
        japaneseVisuals.Location = new Point(pad, S(90));
        tips.SetToolTip(japaneseVisuals, "将简体中文模式下的片头动画（OP）与标题画面大字切换为日文原版；取消勾选并重新点击「安装」可随时换回简体中文。");

        int statusY = S(126);
        int statusHeight = TextRenderer.MeasureText("状态", uiFont).Height + S(2);
        status.Font = uiFont;
        status.ForeColor = TextSecondary;
        status.Location = new Point(pad, statusY);
        status.Size = new Size(contentWidth, statusHeight);
        status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        int progressWidth = S(150);
        progress.Size = new Size(progressWidth, S(10));
        progress.Location = new Point(width - pad - progressWidth, statusY + S(5));
        progress.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        int detailsY = S(154);
        int footerY = S(290);
        int detailsHeight = footerY - detailsY - S(16);
        detailsBox = new BorderedBox(BorderCard, BorderCard, BgCard, S(6))
        {
            Location = new Point(pad, detailsY),
            Size = new Size(contentWidth, detailsHeight),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Padding = new Padding(S(11), S(9), S(9), S(9))
        };
        details.Font = uiFont;
        details.Dock = DockStyle.Fill;
        detailsBox.Controls.Add(details);

        github = new GitHubButton(dpiScale)
        {
            Location = new Point(pad - S(7), footerY),
            Size = new Size(controlHeight, controlHeight),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            AccessibleName = "GitHub项目主页"
        };
        tips.SetToolTip(github, "GitHub项目主页（" + Program.ProjectUrl + "）");

        int installWidth = S(96);
        int uninstallWidth = S(88);
        int buttonGap = S(10);
        install = new FlatButton("安装", true, S(6), dpiScale)
        {
            Font = titleFont,
            Location = new Point(width - pad - installWidth, footerY),
            Size = new Size(installWidth, controlHeight),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };
        uninstall = new FlatButton("卸载", false, S(6), dpiScale)
        {
            Font = uiFont,
            Location = new Point(width - pad - installWidth - buttonGap - uninstallWidth, footerY),
            Size = new Size(uninstallWidth, controlHeight),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };

        Controls.AddRange(new Control[]
        {
            header, buildTag, pathBox, browse, japaneseVisuals, status, progress, detailsBox, github, uninstall, install
        });

        CenterPathInput();
        AcceptButton = install;

        if (selected != null) path.Text = selected;
        else
        {
            try { path.Text = SteamLibrary.Find() ?? ""; }
            catch (Exception error) { WriteDetail("请点击「浏览」选择游戏目录。" + error.Message); }
        }

        Shown += delegate { install.Focus(); TriggerStatusRefresh(); };
        path.TextChanged += delegate { hasOperationLog = false; ScheduleStatusRefresh(); };
        Resize += delegate { UpdateStatusWidth(); };
        inspectTimer.Tick += delegate { inspectTimer.Stop(); TriggerStatusRefresh(); };
        browse.Click += delegate { Browse(); };
        AllowDrop = true;
        DragEnter += delegate(object sender, DragEventArgs e) {
            if (!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect=DragDropEffects.Copy;
        };
        DragDrop += delegate(object sender, DragEventArgs e) {
            var items=e.Data.GetData(DataFormats.FileDrop) as string[];
            if (busy || items==null || items.Length!=1) return;
            string item=items[0];
            if (Directory.Exists(item)) path.Text=item;
            else if (File.Exists(item) && String.Equals(Path.GetFileName(item),"WoH.exe",StringComparison.OrdinalIgnoreCase))
                path.Text=Path.GetDirectoryName(item);
        };
        github.Click += delegate { OpenProjectPage(); };
        install.Click += async delegate { await Apply(true); };
        uninstall.Click += async delegate { await Apply(false); };
    }

    private int S(int px)
    {
        return (int)Math.Round(px * dpiScale);
    }

    private static Font CreateUiFont(float sizePt, FontStyle style)
    {
        try { return new Font("Microsoft YaHei UI", sizePt, style, GraphicsUnit.Point); }
        catch { return new Font(SystemFonts.MessageBoxFont.FontFamily, sizePt, style, GraphicsUnit.Point); }
    }

    private void CenterPathInput()
    {
        int insetX = S(10);
        int textHeight = path.PreferredHeight;
        int y = Math.Max(1, (pathBox.ClientSize.Height - textHeight) / 2);
        path.SetBounds(insetX, y, Math.Max(20, pathBox.ClientSize.Width - insetX * 2), textHeight);
    }

    private void OpenProjectPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Program.ProjectUrl) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            WriteDetail("无法自动打开浏览器：" + error.Message + "。项目地址：" + Program.ProjectUrl);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            inspectTimer.Dispose();
            tips.Dispose();
            uiFont.Dispose();
            titleFont.Dispose();
            smallFont.Dispose();
            if (applicationIcon != null) applicationIcon.Dispose();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (busy)
        {
            args.Cancel = true;
            status.ForeColor = AccentBlue;
            status.Text = "正在写入封包，请等待当前操作完成后再关闭…";
        }
    }

    private void Browse()
    {
        string picked;
        bool handled = ModernFolderPicker.TryPick(Handle, path.Text, "选择《魔法使之夜》游戏目录", out picked);
        if (handled)
        {
            if (picked != null)
            {
                path.Text = picked;
                inspectTimer.Stop();
                TriggerStatusRefresh();
            }
            return;
        }
        using (var dialog = new FolderBrowserDialog { Description = "请选择WoH.exe所在的游戏目录。", ShowNewFolderButton = false })
        {
            if (Directory.Exists(path.Text)) dialog.SelectedPath = path.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                path.Text = dialog.SelectedPath;
                inspectTimer.Stop();
                TriggerStatusRefresh();
            }
        }
    }

    private void ScheduleStatusRefresh()
    {
        if (busy) return;
        inspectTimer.Stop();
        inspectTimer.Start();
    }

    private void UpdateStatusWidth()
    {
        int pad = S(18);
        int available = ClientSize.Width - pad * 2;
        if (progress.Visible) available -= progress.Width + S(8);
        status.Width = Math.Max(S(120), available);
    }

    private void SetStatus(string text, Color color, string detail = null)
    {
        status.ForeColor = color;
        status.Text = text;
        tips.SetToolTip(status, detail ?? text);
        if (!busy)
        {
            if (detail != null)
            {
                details.ForeColor = color == StatusError ? StatusError : TextSecondary;
                details.Text = detail;
            }
            else if (!hasOperationLog)
            {
                details.ForeColor = TextSecondary;
                details.Text = DefaultDetailsText;
            }
        }
    }

    private async void TriggerStatusRefresh()
    {
        if (busy || IsDisposed) return;
        string target = path.Text;
        int gen = ++inspectGeneration;
        if (String.IsNullOrWhiteSpace(target))
        {
            SetStatus("请选择游戏目录", TextSecondary);
            return;
        }
        SetStatus("正在检测目录状态…", TextMuted);
        InstallStatus info;
        try
        {
            info = await Task.Run(() => Installer.InspectStatus(target));
        }
        catch (Exception error)
        {
            string summary = error is PathTooLongException ? "游戏目录路径过长（详见下方说明）"
                           : (error is UnauthorizedAccessException ? "无法读取游戏目录，权限不足（详见下方说明）"
                           : (error is IOException ? "无法读取游戏封包，可能正被其他程序占用（详见下方说明）"
                           : "状态检测失败（详见下方说明）"));
            info = new InstallStatus(summary, StatusTone.Error, null, "状态检测失败：" + Program.FormatError(error));
        }
        if (busy || IsDisposed || gen != inspectGeneration) return;
        Color tone = info.Tone == StatusTone.Success ? StatusSuccess
                   : (info.Tone == StatusTone.Info ? AccentBlue
                   : (info.Tone == StatusTone.Error ? StatusError : TextSecondary));
        SetStatus(info.Summary, tone, info.Detail);
        if (info.JapaneseVisuals.HasValue) japaneseVisuals.Checked = info.JapaneseVisuals.Value;
    }

    private void WriteDetail(string message)
    {
        details.AppendText(message + Environment.NewLine);
        details.SelectionStart = details.TextLength;
        details.ScrollToCaret();
    }

    private bool AskCompatibility(string message)
    {
        var result = MessageBox.Show(this, message, "安装与恢复", MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (result == DialogResult.Cancel) throw new OperationCanceledException("已取消，未开始替换。");
        return result == DialogResult.Yes;
    }

    private async Task Apply(bool installing)
    {
        if (busy) return;
        string game = path.Text;
        if (String.IsNullOrWhiteSpace(game))
        {
            status.ForeColor = StatusError;
            status.Text = "请先选择游戏目录。";
            browse.Focus();
            return;
        }
        busy = true;
        hasOperationLog = true;
        inspectTimer.Stop();
        inspectGeneration++;
        bool useJapaneseVisuals = installing && japaneseVisuals.Checked;
        install.Enabled = uninstall.Enabled = browse.Enabled = path.Enabled = japaneseVisuals.Enabled = false;
        details.ForeColor = TextSecondary;
        details.Clear();
        progress.Visible = true;
        UpdateStatusWidth();
        status.ForeColor = AccentBlue;
        status.Text = installing ? "正在安装…" : "正在卸载…";
        tips.SetToolTip(status, status.Text);
        var output = (IProgress<string>)new Progress<string>(WriteDetail);
        try
        {
            Func<string, bool> confirm = message => (bool)Invoke(new Func<bool>(() =>
                AskCompatibility(message)));
            await Task.Run(() => Installer.Run(game, installing, true, useJapaneseVisuals, output.Report, confirm));
            status.ForeColor = StatusSuccess;
            status.Text = installing ? "安装完成" : "卸载完成";
            tips.SetToolTip(status, status.Text);
        }
        catch (Exception error)
        {
            status.ForeColor = StatusError;
            status.Text = "操作已停止";
            tips.SetToolTip(status, status.Text);
            WriteDetail(Program.FormatError(error));
        }
        finally
        {
            progress.Visible = false;
            UpdateStatusWidth();
            install.Enabled = uninstall.Enabled = browse.Enabled = path.Enabled = japaneseVisuals.Enabled = true;
            busy = false;
        }
    }

    internal static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var gp = new GraphicsPath();
        gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        gp.CloseFigure();
        return gp;
    }

    private sealed class BorderedBox : Panel
    {
        private readonly Color normalBorder;
        private readonly Color focusedBorder;
        private readonly Color fillColor;
        private readonly int radius;
        private bool isFocused;

        internal BorderedBox(Color normalBorder, Color focusedBorder, Color fillColor, int radius)
        {
            this.normalBorder = normalBorder;
            this.focusedBorder = focusedBorder;
            this.fillColor = fillColor;
            this.radius = radius;
            BackColor = BgWindow;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        internal bool FocusedBorder
        {
            set
            {
                if (isFocused == value) return;
                isFocused = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath gp = RoundedRect(rect, radius))
            using (var fill = new SolidBrush(fillColor))
            using (var pen = new Pen(isFocused ? focusedBorder : normalBorder, 1f))
            {
                e.Graphics.FillPath(fill, gp);
                e.Graphics.DrawPath(pen, gp);
            }
        }
    }

    private sealed class FlatButton : Button
    {
        private readonly bool primary;
        private readonly int radius;
        private readonly float scale;
        private bool hovered;
        private bool pressed;

        internal FlatButton(string text, bool primary, int radius, float scale)
        {
            Text = text;
            this.primary = primary;
            this.radius = radius;
            this.scale = scale;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BgWindow);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg;
            Color fg;
            Color border;
            if (primary)
            {
                bg = !Enabled ? AccentBlueDisabled : (pressed ? AccentBlueDown : (hovered ? AccentBlueHover : AccentBlue));
                fg = Color.White;
                border = bg;
            }
            else
            {
                bg = !Enabled ? Color.FromArgb(243, 244, 246)
                   : (pressed ? Color.FromArgb(229, 231, 235) : (hovered ? Color.FromArgb(243, 244, 246) : BgCard));
                fg = !Enabled ? Color.FromArgb(156, 163, 175) : TextPrimary;
                border = !Enabled ? BorderCard : (Focused ? BorderFocus : BorderDefault);
            }

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath gp = RoundedRect(rect, radius))
            using (var fill = new SolidBrush(bg))
            using (var pen = new Pen(border, Focused && !primary ? Math.Max(1f, 1.2f * scale) : 1f))
            {
                g.FillPath(fill, gp);
                g.DrawPath(pen, gp);
            }
            if (primary && Focused && ShowFocusCues)
            {
                float inset = Math.Max(2f, 2f * scale);
                var inner = new RectangleF(inset, inset, Width - 1f - inset * 2f, Height - 1f - inset * 2f);
                using (GraphicsPath ring = RoundedRect(inner, Math.Max(1f, radius - inset)))
                using (var ringPen = new Pen(Color.FromArgb(200, Color.White), 1f))
                    g.DrawPath(ringPen, ring);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    private sealed class GitHubButton : Control
    {
        private readonly float scale;
        private bool hovered;
        private bool pressed;

        internal GitHubButton(float scale)
        {
            this.scale = scale;
            Cursor = Cursors.Hand;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool IsInputKey(Keys keyData)
        {
            // Keep Enter for this control; otherwise the form's AcceptButton (Install) would take it.
            return keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BgWindow);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (hovered || pressed || Focused)
            {
                Color pill = pressed ? Color.FromArgb(209, 213, 219)
                           : (hovered ? Color.FromArgb(229, 231, 235) : Color.FromArgb(238, 242, 255));
                using (var bg = new SolidBrush(pill))
                    g.FillEllipse(bg, 1f, 1f, Width - 2.5f, Height - 2.5f);
            }

            float iconSize = 20f * scale;
            float offsetX = (Width - iconSize) / 2f;
            float offsetY = (Height - iconSize) / 2f;
            Color iconColor = (hovered || pressed) ? Color.FromArgb(17, 24, 39) : Color.FromArgb(87, 96, 106);

            using (GraphicsPath octocat = CreateOctocatPath())
            using (var matrix = new Matrix())
            using (var brush = new SolidBrush(iconColor))
            {
                matrix.Translate(offsetX, offsetY);
                matrix.Scale(iconSize / 16f, iconSize / 16f);
                octocat.Transform(matrix);
                g.FillPath(brush, octocat);
            }
        }

        private static GraphicsPath CreateOctocatPath()
        {
            // Standard 16x16 Octocat silhouette (mark-github-16)
            var p = new GraphicsPath();
            p.AddBezier(8f, 0f, 3.58f, 0f, 0f, 3.58f, 0f, 8f);
            p.AddBezier(0f, 8f, 0f, 11.54f, 2.29f, 14.53f, 5.47f, 15.59f);
            p.AddBezier(5.47f, 15.59f, 5.87f, 15.66f, 6.02f, 15.42f, 6.02f, 15.21f);
            p.AddBezier(6.02f, 15.21f, 6.02f, 15.02f, 6.01f, 14.39f, 6.01f, 13.72f);
            p.AddBezier(6.01f, 13.72f, 4.00f, 14.09f, 3.48f, 13.23f, 3.32f, 12.78f);
            p.AddBezier(3.32f, 12.78f, 3.23f, 12.55f, 2.84f, 11.84f, 2.50f, 11.65f);
            p.AddBezier(2.50f, 11.65f, 2.22f, 11.50f, 1.82f, 11.13f, 2.49f, 11.12f);
            p.AddBezier(2.49f, 11.12f, 3.12f, 11.11f, 3.57f, 11.70f, 3.72f, 11.94f);
            p.AddBezier(3.72f, 11.94f, 4.44f, 13.15f, 5.59f, 12.81f, 6.05f, 12.60f);
            p.AddBezier(6.05f, 12.60f, 6.12f, 12.08f, 6.33f, 11.73f, 6.56f, 11.53f);
            p.AddBezier(6.56f, 11.53f, 4.78f, 11.33f, 2.92f, 10.64f, 2.92f, 7.58f);
            p.AddBezier(2.92f, 7.58f, 2.92f, 6.71f, 3.23f, 5.99f, 3.74f, 5.43f);
            p.AddBezier(3.74f, 5.43f, 3.66f, 5.23f, 3.38f, 4.41f, 3.82f, 3.31f);
            p.AddBezier(3.82f, 3.31f, 3.82f, 3.31f, 4.49f, 3.10f, 6.02f, 4.13f);
            p.AddBezier(6.02f, 4.13f, 6.66f, 3.95f, 7.34f, 3.86f, 8.02f, 3.86f);
            p.AddBezier(8.02f, 3.86f, 8.70f, 3.86f, 9.38f, 3.95f, 10.02f, 4.13f);
            p.AddBezier(10.02f, 4.13f, 11.55f, 3.09f, 12.22f, 3.31f, 12.22f, 3.31f);
            p.AddBezier(12.22f, 3.31f, 12.66f, 4.41f, 12.38f, 5.23f, 12.30f, 5.43f);
            p.AddBezier(12.30f, 5.43f, 12.81f, 5.99f, 13.12f, 6.70f, 13.12f, 7.58f);
            p.AddBezier(13.12f, 7.58f, 13.12f, 10.65f, 11.25f, 11.33f, 9.47f, 11.53f);
            p.AddBezier(9.47f, 11.53f, 9.76f, 11.78f, 10.01f, 12.26f, 10.01f, 13.01f);
            p.AddBezier(10.01f, 13.01f, 10.01f, 14.08f, 10.00f, 14.94f, 10.00f, 15.21f);
            p.AddBezier(10.00f, 15.21f, 10.00f, 15.42f, 10.15f, 15.67f, 10.55f, 15.59f);
            p.AddArc(0f, 0f, 16f, 16f, 71.565f, -71.565f);
            p.AddBezier(16f, 8f, 16f, 3.58f, 12.42f, 0f, 8f, 0f);
            p.CloseFigure();
            return p;
        }
    }

    private static class ModernFolderPicker
    {
        private const uint FosNoChangeDir = 0x00000008u;
        private const uint FosPickFolders = 0x00000020u;
        private const uint FosForceFileSystem = 0x00000040u;
        private const uint FosPathMustExist = 0x00000800u;
        private const uint SigdnFileSysPath = 0x80058000u;
        private const int HrCancelled = unchecked((int)0x800704C7);

        internal static bool TryPick(IntPtr owner, string initialPath, string title, out string selected)
        {
            selected = null;
            IFileOpenDialog dialog = null;
            IShellItem initialItem = null;
            IShellItem resultItem = null;
            try
            {
                dialog = (IFileOpenDialog)new FileOpenDialogClass();
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | FosPickFolders | FosForceFileSystem | FosPathMustExist | FosNoChangeDir);
                if (!String.IsNullOrEmpty(title)) dialog.SetTitle(title);
                if (!String.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
                {
                    Guid iidShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                    try
                    {
                        SHCreateItemFromParsingName(initialPath, IntPtr.Zero, ref iidShellItem, out initialItem);
                        if (initialItem != null) dialog.SetFolder(initialItem);
                    }
                    catch (COMException) { }
                }
                int hr = dialog.Show(owner);
                if (hr == HrCancelled) return true;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out resultItem);
                if (resultItem != null) resultItem.GetDisplayName(SigdnFileSysPath, out selected);
                return true;
            }
            catch (COMException) { return false; }
            catch (ExternalException) { return false; }
            finally
            {
                if (resultItem != null) Marshal.ReleaseComObject(resultItem);
                if (initialItem != null) Marshal.ReleaseComObject(initialItem);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [In] string pszPath, [In] IntPtr pbc, [In] ref Guid riid,
            [Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogClass { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show([In] IntPtr parent);
            void SetFileTypes([In] uint cFileTypes, [In] IntPtr rgFilterSpec);
            void SetFileTypeIndex([In] uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise([In] IntPtr pfde, out uint pdwCookie);
            void Unadvise([In] uint dwCookie);
            void SetOptions([In] uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
            void SetFolder([In, MarshalAs(UnmanagedType.Interface)] IShellItem psi);
            void GetFolder([Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void GetCurrentSelection([Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([Out, MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult([Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler([In] IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
            void GetParent([Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
            void GetDisplayName([In] uint sigdnName, [Out, MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        }
    }
}
