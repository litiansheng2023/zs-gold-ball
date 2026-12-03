using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("浙商金价悬浮球")]
[assembly: System.Reflection.AssemblyDescription("浙商积存金实时金价桌面悬浮球")]
[assembly: System.Reflection.AssemblyProduct("ZsGoldBall")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.0.0")]

namespace ZsGoldBall
{
    internal static class Program
    {
        private static Mutex mutex;

        [STAThread]
        private static void Main()
        {
            bool created;
            mutex = new Mutex(true, "ZsGoldBall_SingleInstance", out created);
            if (!created) return;

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new BallForm());
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }

    internal static class Config
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "ZsGoldBall";

        private static readonly string Dir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZsGoldBall");

        private static readonly string FilePath = Path.Combine(Dir, "config.ini");

        public static int X = int.MinValue;
        public static int Y = int.MinValue;
        public static int Interval = 3000;
        public static bool ShowChange = true;
        public static int Size = 128;
        public static bool Collapsed;
        public static int Edge = 1;

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string key = line.Substring(0, i).Trim();
                    string val = line.Substring(i + 1).Trim();
                    switch (key)
                    {
                        case "X":
                            X = ParseInt(val, int.MinValue);
                            break;
                        case "Y":
                            Y = ParseInt(val, int.MinValue);
                            break;
                        case "Interval":
                            Interval = Math.Max(1000, ParseInt(val, 3000));
                            break;
                        case "ShowChange":
                            ShowChange = val != "0";
                            break;
                        case "Size":
                            Size = Math.Max(96, Math.Min(220, ParseInt(val, 128)));
                            break;
                        case "Collapsed":
                            Collapsed = val == "1";
                            break;
                        case "Edge":
                            Edge = Math.Max(0, Math.Min(3, ParseInt(val, 1)));
                            break;
                    }
                }
            }
            catch
            {
                // 配置损坏时使用默认值
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[]
                {
                    "X=" + X,
                    "Y=" + Y,
                    "Interval=" + Interval,
                    "ShowChange=" + (ShowChange ? "1" : "0"),
                    "Size=" + Size,
                    "Collapsed=" + (Collapsed ? "1" : "0"),
                    "Edge=" + Edge
                });
            }
            catch
            {
                // 忽略写入失败
            }
        }

        public static bool StartupEnabled
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue(AppName) != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static void SetStartup(bool enabled)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (enabled)
                        k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                    else
                        k.DeleteValue(AppName, false);
                }
            }
            catch
            {
                MessageBox.Show("设置开机启动失败，请检查权限。", "浙商金价", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }
    }

    internal sealed class BallForm : Form
    {
        private const string PriceUrl =
            "https://api.jdjygold.com/gw2/generic/jrm/h5/m/stdLatestPrice?productSku=1961543816";

        private const int MinSize = 96;
        private const int MaxSize = 220;
        private const int EdgeSnap = 24;

        private readonly float dpi;
        private readonly System.Windows.Forms.Timer timer;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem infoItem;
        private readonly ToolStripMenuItem timeItem;
        private readonly ToolStripMenuItem refreshItem;
        private readonly ToolStripMenuItem foldItem;
        private readonly ToolStripMenuItem sizeCurrentItem;
        private readonly ToolStripMenuItem showChangeItem;
        private readonly ToolStripMenuItem startupItem;
        private readonly ToolStripMenuItem[] sizeItems;
        private readonly NotifyIcon tray;

        private Bitmap canvas;
        private Bitmap ballBase;
        private string price = "--";
        private string rate = "";
        private string amount = "";
        private string yesterday = "";
        private int trend; // 1 涨, -1 跌, 0 平
        private DateTime lastOk = DateTime.MinValue;
        private bool fetching;
        private bool dragging;
        private bool dragMoved;
        private Point dragStart;
        private Point dragOrigin;
        private bool collapsed;
        private int edge = 1;
        private bool hover;
        private int ballPx;
        private System.Windows.Forms.Timer animTimer;
        private float sweepAngle;

        public BallForm()
        {
            Config.Load();
            Config.Size = Math.Max(MinSize, Math.Min(MaxSize, Config.Size));

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                dpi = Math.Max(1f, g.DpiX / 96f);

            ballPx = S(Config.Size);

            Text = "浙商积存金";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);

            Rectangle primary = Screen.PrimaryScreen.WorkingArea;
            if (Config.X == int.MinValue || Config.Y == int.MinValue)
            {
                Config.X = primary.Right - ballPx - S(24);
                Config.Y = primary.Bottom - ballPx - S(24);
            }

            edge = Config.Edge;
            collapsed = Config.Collapsed;
            if (collapsed)
            {
                ApplyCollapsedBounds();
            }
            else
            {
                Size = new Size(ballPx, ballPx);
                Location = new Point(Config.X, Config.Y);
                EnsureOnScreen();
            }

            menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Font = new Font("Microsoft YaHei UI", 9f);

            infoItem = new ToolStripMenuItem("浙商积存金（京东金融）");
            infoItem.Enabled = false;
            timeItem = new ToolStripMenuItem("正在读取…");
            timeItem.Enabled = false;
            refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { Fetch(); };

            foldItem = new ToolStripMenuItem("收起到屏幕边缘");
            foldItem.Click += delegate
            {
                if (collapsed) Expand();
                else Collapse(NearestEdge(int.MaxValue));
            };

            ToolStripMenuItem intervalMenu = new ToolStripMenuItem("刷新间隔");
            int[] options = { 3000, 5000, 10000, 30000, 60000 };
            ToolStripMenuItem[] intervalItems = new ToolStripMenuItem[options.Length];
            for (int i = 0; i < options.Length; i++)
            {
                int ms = options[i];
                ToolStripMenuItem item = new ToolStripMenuItem((ms / 1000) + " 秒");
                item.Checked = Config.Interval == ms;
                item.Click += delegate
                {
                    Config.Interval = ms;
                    timer.Interval = ms;
                    Config.Save();
                    UpdateMenuChecks();
                    Fetch();
                };
                intervalItems[i] = item;
                intervalMenu.DropDownItems.Add(item);
            }

            ToolStripMenuItem sizeMenu = new ToolStripMenuItem("大小");
            sizeCurrentItem = new ToolStripMenuItem("当前：128 px");
            sizeCurrentItem.Enabled = false;
            sizeMenu.DropDownItems.Add(sizeCurrentItem);
            sizeMenu.DropDownItems.Add(new ToolStripSeparator());

            int[] sizeOptions = { 96, 128, 160, 192 };
            string[] sizeNames = { "小", "中", "大", "特大" };
            sizeItems = new ToolStripMenuItem[sizeOptions.Length];
            for (int i = 0; i < sizeOptions.Length; i++)
            {
                int px = sizeOptions[i];
                ToolStripMenuItem item = new ToolStripMenuItem(sizeNames[i] + "（" + px + " px）");
                item.Click += delegate { ApplySize(px); };
                sizeItems[i] = item;
                sizeMenu.DropDownItems.Add(item);
            }
            sizeMenu.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem hint = new ToolStripMenuItem("点击球后可用滚轮微调");
            hint.Enabled = false;
            sizeMenu.DropDownItems.Add(hint);

            showChangeItem = new ToolStripMenuItem("显示涨跌幅");
            showChangeItem.Checked = Config.ShowChange;
            showChangeItem.Click += delegate
            {
                Config.ShowChange = !Config.ShowChange;
                showChangeItem.Checked = Config.ShowChange;
                Config.Save();
                Render();
            };

            startupItem = new ToolStripMenuItem("开机自动启动");
            startupItem.Checked = Config.StartupEnabled;
            startupItem.Click += delegate
            {
                Config.SetStartup(!Config.StartupEnabled);
                startupItem.Checked = Config.StartupEnabled;
            };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Quit(); };

            menu.Items.Add(infoItem);
            menu.Items.Add(timeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(refreshItem);
            menu.Items.Add(foldItem);
            menu.Items.Add(intervalMenu);
            menu.Items.Add(sizeMenu);
            menu.Items.Add(showChangeItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            tray = new NotifyIcon();
            try
            {
                tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }
            if (tray.Icon == null) tray.Icon = SystemIcons.Application;
            tray.Text = "浙商积存金";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowBall(); };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = Config.Interval;
            timer.Tick += delegate { Fetch(); };

            animTimer = new System.Windows.Forms.Timer();
            animTimer.Interval = 40;
            animTimer.Tick += delegate
            {
                sweepAngle = (sweepAngle + 3.5f) % 360f;
                if (!collapsed) Render();
            };

            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp += OnMouseUp;
            MouseEnter += delegate
            {
                if (!collapsed) return;
                hover = true;
                Render();
            };
            MouseLeave += delegate
            {
                if (!hover) return;
                hover = false;
                Render();
            };
            DoubleClick += delegate { Fetch(); };
            Shown += delegate
            {
                Render();
                Fetch();
                timer.Start();
                animTimer.Start();
            };
            FormClosing += delegate
            {
                animTimer.Stop();
                SavePosition();
                if (ballBase != null) { ballBase.Dispose(); ballBase = null; }
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                }
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000; // WS_EX_LAYERED
                cp.ExStyle |= 0x80;    // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (collapsed) return;
            int delta = e.Delta > 0 ? 8 : -8;
            ApplySize(Math.Max(MinSize, Math.Min(MaxSize, Config.Size + delta)));
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_EXITSIZEMOVE = 0x0232;
            base.WndProc(ref m);
            if (m.Msg == WM_EXITSIZEMOVE)
            {
                if (!collapsed)
                {
                    EnsureOnScreen();
                    ApplyLayered();
                    SavePosition();
                }
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                dragging = false;
                Cursor = Cursors.Default;
            }
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (collapsed)
            {
                Expand();
                dragMoved = false;
            }

            dragging = true;
            dragStart = Cursor.Position;
            dragOrigin = Location;
            Capture = true;
            Cursor = Cursors.SizeAll;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging || collapsed) return;

            Point cur = Cursor.Position;
            if (!dragMoved)
            {
                int dx = cur.X - dragStart.X;
                int dy = cur.Y - dragStart.Y;
                if (dx * dx + dy * dy >= 9) dragMoved = true;
            }

            int x = dragOrigin.X + cur.X - dragStart.X;
            int y = dragOrigin.Y + cur.Y - dragStart.Y;
            Rectangle wa = Screen.FromPoint(cur).WorkingArea;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
            Location = new Point(x, y);
        }

        private void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                UpdateMenuChecks();
                menu.Show(Cursor.Position);
                return;
            }

            if (e.Button != MouseButtons.Left || !dragging) return;

            dragging = false;
            Capture = false;
            Cursor = Cursors.Default;

            if (collapsed)
            {
                Config.Save();
                return;
            }

            if (dragMoved)
            {
                int target = NearestEdge(EdgeSnap);
                if (target >= 0)
                {
                    Collapse(target);
                    return;
                }
            }

            SavePosition();
        }

        private void ApplySize(int newSize)
        {
            newSize = Math.Max(MinSize, Math.Min(MaxSize, newSize));
            if (newSize == Config.Size) return;

            Config.Size = newSize;
            ballPx = S(newSize);

            if (!collapsed)
            {
                int cx = Left + Width / 2;
                int cy = Top + Height / 2;
                Size = new Size(ballPx, ballPx);
                Location = new Point(cx - ballPx / 2, cy - ballPx / 2);
                EnsureOnScreen();
                SavePosition();
                Render();
            }
            else
            {
                Config.Save();
            }
            UpdateMenuChecks();
        }

        private void Collapse(int target)
        {
            if (collapsed) return;
            if (target < 0) target = NearestEdge(int.MaxValue);

            edge = target;
            Config.Edge = target;
            Config.Collapsed = true;
            SavePosition();
            animTimer.Stop();
            collapsed = true;
            hover = false;
            ApplyCollapsedBounds();
            Config.Save();
            UpdateMenuChecks();
            Render();
        }

        private void Expand()
        {
            if (!collapsed) return;

            collapsed = false;
            hover = false;
            Config.Collapsed = false;
            Size = new Size(ballPx, ballPx);
            Location = new Point(Config.X, Config.Y);
            EnsureOnScreen();
            SavePosition();
            animTimer.Start();
            UpdateMenuChecks();
            Render();
        }

        private void ApplyCollapsedBounds()
        {
            Rectangle wa = Screen.FromPoint(BallCenter()).WorkingArea;
            int t = S(26);
            int l = S(54);
            int cx = Config.X + ballPx / 2;
            int cy = Config.Y + ballPx / 2;

            switch (edge)
            {
                case 0:
                    Size = new Size(t, l);
                    Location = new Point(wa.Left, Clamp(cy - l / 2, wa.Top, wa.Bottom - l));
                    break;
                case 2:
                    Size = new Size(l, t);
                    Location = new Point(Clamp(cx - l / 2, wa.Left, wa.Right - l), wa.Top);
                    break;
                case 3:
                    Size = new Size(l, t);
                    Location = new Point(Clamp(cx - l / 2, wa.Left, wa.Right - l), wa.Bottom - t);
                    break;
                default:
                    edge = 1;
                    Size = new Size(t, l);
                    Location = new Point(wa.Right - t, Clamp(cy - l / 2, wa.Top, wa.Bottom - l));
                    break;
            }
        }

        private Point BallCenter()
        {
            return new Point(Config.X + ballPx / 2, Config.Y + ballPx / 2);
        }

        private int NearestEdge(int maxDistance)
        {
            Rectangle wa = Screen.FromPoint(BallCenter()).WorkingArea;
            Rectangle r = collapsed
                ? new Rectangle(Config.X, Config.Y, ballPx, ballPx)
                : new Rectangle(Left, Top, Width, Height);

            int dl = r.Left - wa.Left;
            int dr = wa.Right - r.Right;
            int dt = r.Top - wa.Top;
            int db = wa.Bottom - r.Bottom;

            int best = -1;
            int bestDist = maxDistance == int.MaxValue ? int.MaxValue : maxDistance + 1;

            if (dl <= maxDistance && dl < bestDist)
            {
                best = 0;
                bestDist = dl;
            }
            if (dr <= maxDistance && dr < bestDist)
            {
                best = 1;
                bestDist = dr;
            }
            if (dt <= maxDistance && dt < bestDist)
            {
                best = 2;
                bestDist = dt;
            }
            if (db <= maxDistance && db < bestDist)
            {
                best = 3;
                bestDist = db;
            }
            return best;
        }

        private void ShowBall()
        {
            if (collapsed) Expand();
            else
            {
                EnsureOnScreen();
                SavePosition();
            }
            Show();
            TopMost = true;
            Render();
        }

        private void Quit()
        {
            timer.Stop();
            animTimer.Stop();
            SavePosition();
            Close();
        }

        private void SavePosition()
        {
            if (!collapsed)
            {
                Config.X = Left;
                Config.Y = Top;
            }
            Config.Save();
        }

        private void UpdateMenuChecks()
        {
            timeItem.Text = lastOk == DateTime.MinValue
                ? "尚未获取到数据"
                : "更新于 " + lastOk.ToString("HH:mm:ss") + " · 昨收 " + (yesterday.Length > 0 ? yesterday : "--");
            refreshItem.Enabled = !fetching;
            foldItem.Text = collapsed ? "展开悬浮球" : "收起到屏幕边缘";
            showChangeItem.Checked = Config.ShowChange;
            startupItem.Checked = Config.StartupEnabled;
            sizeCurrentItem.Text = "当前：" + Config.Size + " px";
            int[] sizeOptions = { 96, 128, 160, 192 };
            for (int i = 0; i < sizeOptions.Length; i++)
                sizeItems[i].Checked = Config.Size == sizeOptions[i];
        }

        private void Fetch()
        {
            if (fetching) return;
            fetching = true;
            RefreshInfoLater();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string body;
                try
                {
                    body = Download();
                }
                catch
                {
                    body = null;
                }

                try
                {
                    BeginInvoke((Action)delegate { ApplyResponse(body); });
                }
                catch
                {
                    // 窗口已关闭
                }
            });
        }

        private static string Download()
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(PriceUrl);
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                            "(KHTML, like Gecko) Chrome/124.0 Safari/537.36";
            req.Referer = "https://m.jr.jd.com/";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private void ApplyResponse(string body)
        {
            fetching = false;

            if (body != null)
            {
                string p = Match(body, "\"price\":\"([0-9]+(?:\\.[0-9]+)?)\"");
                if (p != null)
                {
                    string r = Match(body, "\"upAndDownRate\":\"([^\"]*)\"");
                    string a = Match(body, "\"upAndDownAmt\":\"([^\"]*)\"");
                    string yd = Match(body, "\"yesterdayPrice\":\"([0-9]+(?:\\.[0-9]+)?)\"");

                    price = p;
                    rate = r ?? "";
                    rate = rate.Replace("%", "").Trim();
                    amount = a ?? "";
                    yesterday = yd ?? "";

                    decimal amtValue;
                    decimal rateValue;
                    if (decimal.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out amtValue) &&
                        amtValue != 0)
                        trend = amtValue > 0 ? 1 : -1;
                    else if (decimal.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out rateValue))
                        trend = rateValue > 0 ? 1 : rateValue < 0 ? -1 : 0;
                    else
                        trend = amount.StartsWith("-") || rate.StartsWith("-") ? -1
                            : amount.StartsWith("+") || rate.StartsWith("+") ? 1 : 0;

                    lastOk = DateTime.Now;
                    try
                    {
                        tray.Text = "浙商积存金 " + price + (rate.Length > 0 ? "  " + rate + "%" : "");
                    }
                    catch
                    {
                    }
                }
            }

            UpdateMenuChecks();
            Render();
        }

        private void RefreshInfoLater()
        {
            try
            {
                BeginInvoke((Action)UpdateMenuChecks);
            }
            catch
            {
            }
        }

        private static string Match(string text, string pattern)
        {
            Match m = Regex.Match(text, pattern);
            return m.Success ? m.Groups[1].Value : null;
        }

        private void Render()
        {
            if (canvas == null || canvas.Width != Width || canvas.Height != Height)
            {
                if (canvas != null) canvas.Dispose();
                canvas = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            }

            using (Graphics g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (collapsed) DrawTab(g);
                else DrawBall(g);
            }

            ApplyLayered();
        }

        private Bitmap BuildBallBase(int size)
        {
            float u = size / 128f;
            float half = size / 2f;
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                float pad = 1.2f * u;
                RectangleF circle = new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad);

                float rimInset = 4.2f * u;
                float ringWidth = 2.6f * u;
                float ringOuterR = half - rimInset;
                float ringInnerR = ringOuterR - ringWidth;
                RectangleF rimOuter = new RectangleF(half - ringOuterR, half - ringOuterR,
                    ringOuterR * 2f, ringOuterR * 2f);

                using (GraphicsPath body = new GraphicsPath())
                {
                    body.AddEllipse(circle);

                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        circle,
                        Color.FromArgb(172, 0, 0, 0),
                        Color.FromArgb(196, 0, 0, 0),
                        62f))
                        g.FillPath(bg, body);

                    // 外圈发光：沿球体深色边晕开
                    GraphicsState bodyState = g.Save();
                    g.SetClip(body, CombineMode.Replace);
                    int outerSteps = 9;
                    using (Pen outerGlow = new Pen(Color.Empty, 1.9f * u))
                    {
                        for (int i = outerSteps; i >= 0; i--)
                        {
                            float t = i / (float)outerSteps;
                            float radius = ringOuterR + 1.5f * u * t;
                            int alpha = (int)Math.Round(86 * Math.Pow(1 - t, 1.8));
                            outerGlow.Color = Color.FromArgb(alpha, 245, 205, 126);
                            g.DrawEllipse(outerGlow, half - radius, half - radius,
                                radius * 2f, radius * 2f);
                        }
                    }
                    g.Restore(bodyState);
                }

                // 内圈暗边：浅色背景下给金环和光晕留出对比
                int vignetteSteps = 14;
                using (Pen vignette = new Pen(Color.Empty, 2.6f * u))
                {
                    for (int i = 0; i < vignetteSteps; i++)
                    {
                        float t = i / (float)(vignetteSteps - 1);
                        float radius = (ringInnerR - 1f * u) - 9f * u * t;
                        int alpha = (int)Math.Round(100 * Math.Pow(1 - t, 1.15));
                        vignette.Color = Color.FromArgb(alpha, 0, 0, 0);
                        g.DrawEllipse(vignette, half - radius, half - radius,
                            radius * 2f, radius * 2f);
                    }
                }

                // 金色柔光：从金环内侧晕开
                int glowSteps = 14;
                using (Pen glowPen = new Pen(Color.Empty, 2.8f * u))
                {
                    for (int i = glowSteps; i >= 0; i--)
                    {
                        float t = i / (float)glowSteps;
                        float radius = ringInnerR - 5f * u * t;
                        int alpha = (int)Math.Round(92 * Math.Pow(1 - t, 2f));
                        glowPen.Color = Color.FromArgb(alpha, 238, 188, 96);
                        g.DrawEllipse(glowPen, half - radius, half - radius,
                            radius * 2f, radius * 2f);
                    }
                }

                // 金色外圈（用填充环绘制，避免细线锯齿）
                RectangleF rimInner = RectangleF.Inflate(rimOuter, -ringWidth, -ringWidth);
                using (GraphicsPath ringPath = new GraphicsPath(FillMode.Alternate))
                {
                    ringPath.AddEllipse(rimOuter);
                    ringPath.AddEllipse(rimInner);
                    using (SolidBrush rimBrush = new SolidBrush(Color.FromArgb(255, 178, 143, 86)))
                        g.FillPath(rimBrush, ringPath);
                }

                // 金环的明暗边：浅色背景下也能立住轮廓
                using (Pen edgeDark = new Pen(Color.FromArgb(86, 84, 58, 22), 0.9f * u))
                    g.DrawEllipse(edgeDark, RectangleF.Inflate(rimOuter, -0.45f * u, -0.45f * u));
                using (Pen edgeLight = new Pen(Color.FromArgb(72, 255, 240, 206), 0.8f * u))
                    g.DrawEllipse(edgeLight, RectangleF.Inflate(rimInner, 0.4f * u, 0.4f * u));
            }

            return bmp;
        }

        private void DrawBall(Graphics g)
        {
            float u = Width / 128f;
            bool stale = lastOk == DateTime.MinValue ||
                         (DateTime.Now - lastOk).TotalMilliseconds > Math.Max(15000, Config.Interval * 3.0);

            Color accent = stale
                ? Color.FromArgb(255, 168, 168, 176)
                : trend > 0
                    ? Color.FromArgb(255, 228, 96, 90)
                    : trend < 0
                        ? Color.FromArgb(255, 79, 186, 139)
                        : Color.FromArgb(255, 226, 211, 180);

            float pad = 1.2f * u;
            RectangleF circle = new RectangleF(pad, pad, Width - 2 * pad, Height - 2 * pad);

            // 金环嵌在球体内部，外留一圈深色边，浅色背景下轮廓才立得住
            float rimInset = 4.2f * u;
            float ringWidth = 2.6f * u;
            float ringOuterR = Width / 2f - rimInset;
            float ringInnerR = ringOuterR - ringWidth;
            float ringRadius = ringOuterR - ringWidth / 2f;
            RectangleF rimOuter = new RectangleF(Width / 2f - ringOuterR, Height / 2f - ringOuterR,
                ringOuterR * 2f, ringOuterR * 2f);

            if (ballBase == null || ballBase.Width != Width)
            {
                if (ballBase != null) ballBase.Dispose();
                ballBase = BuildBallBase(Width);
            }
            g.DrawImageUnscaled(ballBase, 0, 0);

            // 跑马灯头部光晕：画在金环之下，只向球内扩散
            float headRad = sweepAngle * (float)Math.PI / 180f;
            float headX = Width / 2f + ringRadius * (float)Math.Cos(headRad);
            float headY = Height / 2f + ringRadius * (float)Math.Sin(headRad);
            float bloomR = 4.5f * u;
            float innerR = ringInnerR - 0.5f * u;
            using (GraphicsPath bloom = new GraphicsPath())
            using (GraphicsPath innerClip = new GraphicsPath())
            {
                bloom.AddEllipse(headX - bloomR, headY - bloomR, bloomR * 2f, bloomR * 2f);
                innerClip.AddEllipse(Width / 2f - innerR, Height / 2f - innerR,
                    innerR * 2f, innerR * 2f);
                GraphicsState bs = g.Save();
                g.SetClip(innerClip, CombineMode.Replace);
                using (PathGradientBrush bg2 = new PathGradientBrush(bloom))
                {
                    bg2.CenterColor = Color.FromArgb(150, 255, 232, 180);
                    bg2.SurroundColors = new[] { Color.FromArgb(0, 255, 214, 140) };
                    g.FillPath(bg2, bloom);
                }
                g.Restore(bs);
            }

            // 跑马灯：沿金环顺时针流动的高光
            DrawComet(g, Width / 2f, Height / 2f, ringRadius, ringWidth);

            using (StringFormat center = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            })
            {
                bool showChange = Config.ShowChange && rate.Length > 0;
                bool showLabel = u >= 0.85f;

                if (showLabel)
                {
                    using (Font labelFont = new Font("Microsoft YaHei UI", 11.5f * u, FontStyle.Regular,
                        GraphicsUnit.Pixel))
                    using (SolidBrush labelBrush = new SolidBrush(Color.FromArgb(255, 246, 244, 238)))
                        g.DrawString("浙商黄金", labelFont, labelBrush,
                            new RectangleF(0, 22f * u, Width, 18f * u), center);
                }

                float priceTop = showChange ? (showLabel ? 42f : 38f) * u : (showLabel ? 48f : 44f) * u;
                float priceHeight = showChange ? 40f * u : 42f * u;

                float fontSize = 28f * u;
                Font priceFont = null;
                try
                {
                    for (; fontSize >= 15f * u; fontSize -= 1f * u)
                    {
                        Font f = new Font("Segoe UI Semibold", fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
                        SizeF size = g.MeasureString(price, f, new SizeF(Width * 4, Height * 2));
                        if (size.Width <= Width - 24f * u)
                        {
                            priceFont = f;
                            break;
                        }
                        f.Dispose();
                    }
                    if (priceFont == null)
                        priceFont = new Font("Segoe UI Semibold", 15f * u, FontStyle.Regular, GraphicsUnit.Pixel);

                    using (priceFont)
                        DrawShadowed(g, price, priceFont, stale ? Color.FromArgb(255, 190, 190, 198) : accent,
                            new RectangleF(0, priceTop, Width, priceHeight), center, 1.2f * u, 90);
                }
                catch
                {
                    if (priceFont != null) priceFont.Dispose();
                }

                if (showChange)
                {
                    string amt = amount.TrimStart('+');
                    string rt = rate.TrimStart('+');
                    string sign = trend > 0 ? "+" : "";
                    if (amt.StartsWith("-") || rt.StartsWith("-")) sign = "";
                    string text = sign + (amt.Length > 0 ? amt : "0.00") + "  " +
                                  sign + (rt.Length > 0 ? rt : "0.00") + "%";
                    using (Font changeFont = new Font("Segoe UI", 11f * u, FontStyle.Regular,
                        GraphicsUnit.Pixel))
                    using (SolidBrush changeBrush = new SolidBrush(accent))
                        g.DrawString(text, changeFont, changeBrush,
                            new RectangleF(0, 87f * u, Width, 16f * u), center);
                }
            }
        }

        private void DrawTab(Graphics g)
        {
            float u = dpi;
            bool vertical = edge == 0 || edge == 1;
            float radius = (vertical ? Width : Height) / 2f;

            using (GraphicsPath bodyPath = RoundedRect(new RectangleF(0, 0, Width, Height), radius))
            {
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(hover ? 188 : 172, 0, 0, 0)))
                    g.FillPath(bg, bodyPath);
            }

            // 边框向内收半个笔宽，避免贴边处被窗口裁掉、闭合不上
            float inset = 0.8f * u;
            using (GraphicsPath path = RoundedRect(
                new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset),
                (vertical ? Width : Height) / 2f - inset))
            using (Pen pen = new Pen(Color.FromArgb(255, 178, 143, 86), 1.6f * u))
                g.DrawPath(pen, path);

            float cx = Width / 2f;
            float cy = Height / 2f;
            float s = 5.2f * u;
            PointF[] pts;
            switch (edge)
            {
                case 0:
                    pts = new[] { new PointF(cx - s / 2, cy - s), new PointF(cx + s / 2, cy), new PointF(cx - s / 2, cy + s) };
                    break;
                case 2:
                    pts = new[] { new PointF(cx - s, cy - s / 2), new PointF(cx, cy + s / 2), new PointF(cx + s, cy - s / 2) };
                    break;
                case 3:
                    pts = new[] { new PointF(cx - s, cy + s / 2), new PointF(cx, cy - s / 2), new PointF(cx + s, cy + s / 2) };
                    break;
                default:
                    pts = new[] { new PointF(cx + s / 2, cy - s), new PointF(cx - s / 2, cy), new PointF(cx + s / 2, cy + s) };
                    break;
            }

            using (Pen pen = new Pen(
                hover ? Color.FromArgb(255, 255, 252, 244) : Color.FromArgb(230, 236, 232, 222),
                1.9f * u))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, pts);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void DrawComet(Graphics g, float cx, float cy, float ringRadius, float bandWidth)
        {
            const float tail = 100f;
            const int segs = 40;
            float step = tail / segs;
            float r = ringRadius;
            RectangleF arc = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
            Color gold = Color.FromArgb(255, 222, 180, 104);
            Color hot = Color.FromArgb(255, 255, 240, 186);

            for (int i = 0; i < segs; i++)
            {
                float t = (i + 1f) / segs;
                float start = sweepAngle - tail + i * step;
                float k = (float)Math.Pow(t, 1.5);
                Color c = Mix(gold, hot, k);
                float w = bandWidth * (0.72f + 0.28f * t);

                using (Pen p = new Pen(c, w))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawArc(p, arc, start, step + 1.4f);
                }
            }
        }

        private static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static void DrawShadowed(Graphics g, string text, Font font, Color color,
            RectangleF rect, StringFormat format, float offset, int shadowAlpha = 150)
        {
            float o = Math.Max(0.8f, offset);
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(shadowAlpha, 0, 0, 0)))
                g.DrawString(text, font, shadow,
                    new RectangleF(rect.X, rect.Y + o, rect.Width, rect.Height), format);
            using (SolidBrush brush = new SolidBrush(color))
                g.DrawString(text, font, brush, rect, format);
        }

        private void ApplyLayered()
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                hBitmap = canvas.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE(canvas.Width, canvas.Height);
                POINT src = new POINT(0, 0);
                POINT dst = new POINT(Left, Top);
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1
                };

                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    SelectObject(memDc, oldBitmap);
                    DeleteObject(hBitmap);
                }
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private int S(int value)
        {
            return (int)Math.Round(value * dpi);
        }

        private static int Clamp(int value, int min, int max)
        {
            if (max < min) return min;
            return Math.Max(min, Math.Min(value, max));
        }

        private void EnsureOnScreen()
        {
            Rectangle bounds = Screen.FromPoint(Location).WorkingArea;
            int x = Math.Max(bounds.Left, Math.Min(Left, bounds.Right - Width));
            int y = Math.Max(bounds.Top, Math.Min(Top, bounds.Bottom - Height));
            Location = new Point(x, y);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc,
            int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;

            public POINT(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int CX;
            public int CY;

            public SIZE(int cx, int cy)
            {
                CX = cx;
                CY = cy;
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }
    }
}
