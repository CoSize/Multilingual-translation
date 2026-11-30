using System.Drawing.Drawing2D;
using System.Diagnostics;

namespace LocalTranslator;

/// <summary>
/// 卸载界面。
///
/// 与安装向导（HTML + WebView2）不同，这个窗口是纯 WinForms 原生绘制。
/// 理由是硬性的：**卸载程序不能依赖它要卸载的东西**。
/// 用户来卸载的常见原因之一，恰恰是 WebView2 运行时坏了、界面起不来。
/// 如果卸载器也走 WebView2，用户就会卡在"程序用不了，也卸不掉"。
///
/// 视觉上仍然对齐主界面那套 token（同一个蓝、同一组灰、同样的字号
/// 与圆角），只是用 GDI+ 自己画圆角矩形，不追求像素级一致。
/// </summary>
internal sealed class UninstallForm : Form
{
    // ---- 与主界面 index.html :root 保持一致的取值 ----
    private static readonly Color Ink = ColorTranslator.FromHtml("#14161a");
    private static readonly Color Ink2 = ColorTranslator.FromHtml("#3f444d");
    private static readonly Color Ink3 = ColorTranslator.FromHtml("#67707d");
    private static readonly Color Line = ColorTranslator.FromHtml("#ebedf1");
    private static readonly Color Line2 = ColorTranslator.FromHtml("#d5d9e0");
    private static readonly Color Field = ColorTranslator.FromHtml("#f5f6f8");
    private static readonly Color Blue = ColorTranslator.FromHtml("#2b6ef6");
    private static readonly Color BlueHover = ColorTranslator.FromHtml("#1f5cd6");
    private static readonly Color Danger = ColorTranslator.FromHtml("#c0392b");

    private const int BaseWidth = 520;
    private const int BaseHeight = 470;

    private readonly string? _captureDir;
    private readonly string _installDir;
    private readonly string _dataDir;

    private CheckBox _chkData = null!;
    private Panel _body = null!;
    private Panel _progress = null!;
    private RoundedButton _btnMain = null!;
    private RoundedButton _btnCancel = null!;
    private Label _logText = null!;
    private ProgressBar _bar = null!;

    private bool _busy;
    private bool _done;

    public UninstallForm(string? captureDir = null)
    {
        _captureDir = captureDir;

        _installDir = Installer.DetectInstallDir();
        _dataDir = ResolveDataDir();

        SuspendLayout();

        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Text = "卸载 " + Installer.AppName;

        try { Icon = AppIcon.Create(); } catch { }

        ClientSize = new Size(BaseWidth, BaseHeight);

        // 顺序不能随便改：WinForms 按 z 序倒序分配停靠空间，
        // 最后 Add 的最先占边。所以 Fill 的容器先加，Top/Bottom 后加。
        BuildBody();
        BuildProgress();
        BuildHeader();
        BuildFooter();

        ResumeLayout(performLayout: true);

        if (_captureDir is not null) Shown += (_, _) => RunCapture();
    }

    // ------------------------------------------------------------ 布局

    private void BuildHeader()
    {
        var head = new Panel
        {
            Dock = DockStyle.Top,
            Height = 72,
            BackColor = Color.White,
            Padding = new Padding(24, 20, 24, 0),
        };

        var logo = new LogoBox { Location = new Point(24, 22), Size = new Size(26, 26) };
        head.Controls.Add(logo);

        var title = new Label
        {
            Text = "卸载 " + Installer.AppName,
            Font = new Font("Segoe UI Variable Text", 13.5f, FontStyle.Bold),
            ForeColor = Ink,
            AutoSize = true,
            Location = new Point(60, 18),
        };
        head.Controls.Add(title);

        var sub = new Label
        {
            Text = "会从此电脑移除下面列出的内容。",
            Font = new Font("Segoe UI Variable Text", 9f),
            ForeColor = Ink3,
            AutoSize = true,
            Location = new Point(61, 44),
        };
        head.Controls.Add(sub);

        Controls.Add(head);
    }

    private void BuildBody()
    {
        _body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(24, 4, 24, 0),
            AutoScroll = true,
        };

        int y = 8;

        // 会删除的项
        y = AddItem(_body, y, "程序文件",
            _installDir, removing: true);

        y = AddItem(_body, y, "快捷方式与开机自启",
            "桌面、开始菜单、HKCU\\...\\Run", removing: true);

        // 数据：可选，单独一块，因为这里涉及用户数据
        y = AddItem(_body, y, "配置与翻译历史",
            _dataDir + @"\config.json · history.json", removing: true);

        y += 6;

        _chkData = new CheckBox
        {
            Text = "同时删除配置和翻译历史（含已保存的 API Key）",
            Font = new Font("Segoe UI Variable Text", 9f),
            ForeColor = Ink2,
            AutoSize = false,
            Location = new Point(26, y),
            Size = new Size(ClientSize.Width - 72, 22),
            Checked = true,
            BackColor = Color.White,
            FlatStyle = FlatStyle.System,
        };
        _body.Controls.Add(_chkData);
        y += 30;

        // 提醒：取消勾选时这些会保留
        var keepNote = new Label
        {
            Text = "取消勾选则保留：下次安装后 Key 和历史记录还在。",
            Font = new Font("Segoe UI Variable Text", 8.5f),
            ForeColor = Ink3,
            AutoSize = false,
            Location = new Point(46, y),
            Size = new Size(ClientSize.Width - 92, 20),
        };
        _body.Controls.Add(keepNote);

        _chkData.CheckedChanged += (_, _) =>
        {
            keepNote.ForeColor = _chkData.Checked ? Ink3 : Ink2;
        };

        Controls.Add(_body);
    }

    /// <summary>一条"将被删除"的说明：标题 + 等宽路径。返回下一个可用 y。</summary>
    private static int AddItem(Control host, int y, string title, string detail, bool removing)
    {
        // 用小方块当项目符号，比默认的圆点更接近主页面的风格
        var bullet = new Panel
        {
            Location = new Point(24, y + 6),
            Size = new Size(6, 6),
            BackColor = removing ? Danger : Blue,
        };
        host.Controls.Add(bullet);

        var t = new Label
        {
            Text = title,
            Font = new Font("Segoe UI Variable Text", 9.5f, FontStyle.Bold),
            ForeColor = Ink,
            AutoSize = true,
            Location = new Point(40, y),
        };
        host.Controls.Add(t);

        var d = new Label
        {
            Text = detail,
            Font = new Font("Cascadia Mono", 8.5f),
            ForeColor = Ink3,
            AutoSize = false,
            Location = new Point(40, y + 20),
            Size = new Size(host.ClientSize.Width - 64, 18),
            AutoEllipsis = true,
            UseMnemonic = false,
        };
        host.Controls.Add(d);

        return y + 46;
    }

    private void BuildProgress()
    {
        _progress = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Visible = false,
            Padding = new Padding(24, 8, 24, 0),
        };

        var head = new Label
        {
            Text = "正在卸载…",
            Font = new Font("Segoe UI Variable Text", 11f, FontStyle.Bold),
            ForeColor = Ink,
            AutoSize = true,
            Location = new Point(24, 10),
        };
        _progress.Controls.Add(head);

        _bar = new ProgressBar
        {
            Location = new Point(24, 42),
            Size = new Size(ClientSize.Width - 48, 4),
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 26,
        };
        _progress.Controls.Add(_bar);

        _logText = new Label
        {
            Font = new Font("Segoe UI Variable Text", 8.5f),
            ForeColor = Ink3,
            AutoSize = false,
            Location = new Point(24, 58),
            Size = new Size(ClientSize.Width - 48, 200),
            UseMnemonic = false,
        };
        _progress.Controls.Add(_logText);

        Controls.Add(_progress);
    }

    private void BuildFooter()
    {
        var foot = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 62,
            BackColor = Color.FromArgb(252, 252, 253),
        };
        foot.Paint += (_, e) =>
        {
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 0, 0, foot.Width, 0);
        };

        _btnCancel = new RoundedButton
        {
            Text = "取消",
            Size = new Size(80, 34),
            Location = new Point(ClientSize.Width - 24 - 80 - 8 - 96, 14),
            BackColor = Color.White,
            ForeColor = Ink2,
            BorderColor = Line2,
            Font = new Font("Segoe UI Variable Text", 9f),
        };
        _btnCancel.Click += (_, _) => Close();

        _btnMain = new RoundedButton
        {
            Text = "卸载",
            Size = new Size(96, 34),
            Location = new Point(ClientSize.Width - 24 - 96, 14),
            BackColor = Blue,
            HoverColor = BlueHover,
            ForeColor = Color.White,
            BorderColor = Blue,
            Font = new Font("Segoe UI Variable Text", 9f, FontStyle.Bold),
        };
        _btnMain.Click += (_, _) => StartUninstall();

        foot.Controls.Add(_btnCancel);
        foot.Controls.Add(_btnMain);
        Controls.Add(foot);
    }

    // ------------------------------------------------------------ 卸载

    private async void StartUninstall()
    {
        if (_busy) return;
        _busy = true;

        _btnMain.Enabled = false;
        _btnCancel.Enabled = false;
        _btnMain.Text = "卸载中…";
        _body.Visible = false;
        _progress.Visible = true;
        _progress.BringToFront();

        var log = new List<string>();
        void Append(string s)
        {
            log.Add("· " + s);
            _logText.Text = string.Join("\n", log);
            _logText.Refresh();
        }

        var opt = new UninstallOptions
        {
            InstallDir = _installDir,
            RemoveData = _chkData.Checked,
        };

        var result = await Task.Run(() => Installer.Uninstall(opt, step =>
        {
            // 回到 UI 线程更新日志；用同步 Invoke 保证顺序不会乱
            try { BeginInvoke(new Action(() => Append(step))); } catch { }
        }));

        // 给自己一点时间把日志画出来，否则用户只看到闪一下
        await Task.Delay(500);

        _bar.Style = ProgressBarStyle.Blocks;
        _bar.Value = 0;
        _bar.Visible = false;

        if (!result.Ok)
        {
            _logText.Text += "\n\n卸载没有完成：" + result.Error;
            _btnMain.Text = "关闭";
            _btnMain.Enabled = true;
            _btnMain.Click += (_, _) => Close();
            _btnCancel.Visible = false;
            _busy = false;
            return;
        }

        _done = true;
        _logText.Text += "\n\n卸载完成。";

        // 把自己从磁盘上删掉，并移除空目录
        Installer.ScheduleSelfRemoval(
            Environment.ProcessPath ?? Application.ExecutablePath, _installDir);

        _btnMain.Text = "完成";
        _btnMain.Enabled = true;
        _btnMain.Click += (_, _) => Close();
        _btnCancel.Visible = false;
        _busy = false;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy && !_done)
        {
            e.Cancel = true;   // 卸载进行中不允许关窗
            return;
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !_busy)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static string ResolveDataDir()
    {
        try
        {
            string anchor = Path.Combine(ConfigStore.DefaultDataDir, "datadir.txt");
            if (File.Exists(anchor))
            {
                string s = File.ReadAllText(anchor, System.Text.Encoding.UTF8).Trim();
                if (s.Length > 0 && Path.IsPathFullyQualified(s)) return s;
            }
        }
        catch { }
        return ConfigStore.DefaultDataDir;
    }

    // ------------------------------------------------------------ 自检

    /// <summary>
    /// 界面自检：只量布局与状态，不真的卸载（那会把用户的东西删掉）。
    /// 卸载动作的正确性由 --test-uninstall 在临时目录里验证。
    /// </summary>
    private void RunCapture()
    {
        try
        {
            Directory.CreateDirectory(_captureDir!);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"窗口: {ClientSize.Width}x{ClientSize.Height}");
            sb.AppendLine($"安装目录: {_installDir}");
            sb.AppendLine($"数据目录: {_dataDir}");

            var foot = Controls.OfType<Panel>().FirstOrDefault(p => p.Dock == DockStyle.Bottom);
            sb.AppendLine($"\n页脚: {(foot is null ? "缺失" : $"{foot.Top},{foot.Height}")}");

            foreach (var b in new[] { _btnMain, _btnCancel })
            {
                sb.AppendLine($"按钮 {b.Text}: x={b.Left} y={b.Top} w={b.Width} h={b.Height} " +
                              $"右下={b.Left + b.Width} x {b.Top + b.Height}");
            }

            sb.AppendLine($"按钮在窗口内: {_btnMain.Right <= ClientSize.Width && _btnMain.Bottom <= ClientSize.Height}");
            sb.AppendLine($"复选框勾选: {_chkData.Checked}");
            sb.AppendLine($"正文区滚动: {_body.VerticalScroll.Visible}");

            // 正文里有没有被窗口右侧裁掉的控件
            var clipped = _body.Controls.Cast<Control>()
                .Where(c => c.Right > _body.ClientSize.Width)
                .Select(c => c.Text.Length > 0 ? c.Text[..Math.Min(18, c.Text.Length)] : c.GetType().Name)
                .ToArray();
            sb.AppendLine($"被裁切的控件: {(clipped.Length == 0 ? "无" : string.Join(" / ", clipped))}");

            using (var bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(Path.Combine(_captureDir!, "uninstall.png"),
                    System.Drawing.Imaging.ImageFormat.Png);
            }

            File.WriteAllText(Path.Combine(_captureDir!, "uninstalltest.txt"), sb.ToString(),
                new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(Path.Combine(_captureDir!, "uninstalltest-error.txt"), ex.ToString());
            }
            catch { }
        }

        Close();
    }
}

/// <summary>自绘的圆角按钮。WinForms 原生按钮做不出圆角，用 Region 裁。</summary>
internal sealed class RoundedButton : Button
{
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color HoverColor { get; set; } = Color.Empty;

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Color.Empty;

    private bool _hover;

    public RoundedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Round(rect, 8);

        Color fill = BackColor;
        if (!Enabled) fill = ColorTranslator.FromHtml("#c8d6f5");
        else if (_hover && HoverColor != Color.Empty) fill = HoverColor;
        var borderIdle = ColorTranslator.FromHtml("#d5d9e0");
        var borderHover = ColorTranslator.FromHtml("#b8bfc9");

        using (var b = new SolidBrush(fill)) g.FillPath(b, path);

        if (BorderColor != Color.Empty)
        {
            using var p = new Pen(_hover ? borderHover : borderIdle);
            g.DrawPath(p, path);
        }

        TextRenderer.DrawText(g, Text, Font, rect, Enabled ? ForeColor : Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding);
    }

    internal static GraphicsPath Round(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>标题栏旁边的小 logo，和主界面的渐变方块一致。</summary>
internal sealed class LogoBox : Control
{
    public LogoBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = RoundedButton.Round(r, 7);

        using (var b = new LinearGradientBrush(r,
                   ColorTranslator.FromHtml("#2c6ff7"),
                   ColorTranslator.FromHtml("#5e5ce6"), 45f))
        {
            g.FillPath(b, path);
        }

        // 白色双向箭头
        using var pen = new Pen(Color.White, 1.9f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        float w = Width, h = Height;
        g.DrawLine(pen, w * 0.24f, h * 0.38f, w * 0.68f, h * 0.38f);
        g.DrawLines(pen, new[]
        {
            new PointF(w * 0.56f, h * 0.24f),
            new PointF(w * 0.70f, h * 0.38f),
            new PointF(w * 0.56f, h * 0.52f),
        });
        g.DrawLine(pen, w * 0.76f, h * 0.64f, w * 0.32f, h * 0.64f);
        g.DrawLines(pen, new[]
        {
            new PointF(w * 0.44f, h * 0.50f),
            new PointF(w * 0.30f, h * 0.64f),
            new PointF(w * 0.44f, h * 0.78f),
        });
    }
}
