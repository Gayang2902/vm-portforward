using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace vm_portforward
{
    public partial class Form1 : Form
    {
        static readonly string PresetsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".vm_portforward_presets.json");
        static readonly string AliasFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".vm_portforward_aliases.json");
        const string FwPrefix = "VMPortFwd_";

        List<string>              _presets;
        Dictionary<string,string> _aliases;
        ComboBox     cboVmIp       = null!;
        TextBox      txtListenPort = null!, txtConnectPort = null!, txtDesc = null!;
        ComboBox     cboProto      = null!;
        DataGridView grid          = null!;
        Label        statusLabel   = null!;

        // ── Material Design 3 color tokens ───────────────────────────────────
        static readonly Color M_Bg        = Color.FromArgb(245, 245, 245); // grey50
        static readonly Color M_Surface   = Color.White;
        static readonly Color M_Outline   = Color.FromArgb(224, 224, 224); // grey300
        static readonly Color M_Primary   = Color.FromArgb( 25, 118, 210); // blue700
        static readonly Color M_PrimHov   = Color.FromArgb( 21, 101, 192); // blue800
        static readonly Color M_PrimPrs   = Color.FromArgb( 13,  71, 161); // blue900
        static readonly Color M_Error     = Color.FromArgb(211,  47,  47); // red700
        static readonly Color M_ErrHov    = Color.FromArgb(183,  28,  28); // red900
        static readonly Color M_ErrPrs    = Color.FromArgb(150,   0,   0);
        static readonly Color M_Tonal     = Color.FromArgb(227, 242, 253); // blue50
        static readonly Color M_TonalHov  = Color.FromArgb(187, 222, 251); // blue100
        static readonly Color M_TonalPrs  = Color.FromArgb(144, 202, 249); // blue200
        static readonly Color M_TonalFg   = Color.FromArgb( 13,  71, 161); // blue900
        static readonly Color M_TxtPri    = Color.FromArgb( 33,  33,  33); // grey900
        static readonly Color M_TxtSec    = Color.FromArgb( 97,  97,  97); // grey700
        static readonly Color M_GridHdr   = Color.FromArgb(227, 242, 253); // blue50
        static readonly Color M_GridSel   = Color.FromArgb(187, 222, 251); // blue100
        static readonly Color M_Divider   = Color.FromArgb(238, 238, 238); // grey200

        // Keep aliases used throughout non-visual code
        static readonly Color C_TxtPri  = Color.FromArgb(33, 33, 33);
        static readonly Color C_TxtSec  = Color.FromArgb(97, 97, 97);

        // ── DWM: Windows 11 rounded window corners ───────────────────────────
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public Form1()
        {
            InitializeComponent();
            _presets = LoadPresets();
            _aliases = LoadAliases();
            BuildUI();
            RefreshFromSystem();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int pref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
        }

        // ── Netsh ────────────────────────────────────────────────────────────

        static (bool ok, string output) Run(string cmd)
        {
            var psi = new ProcessStartInfo("cmd", "/c " + cmd)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode == 0, (stdout + stderr).Trim());
        }

        static (bool, string) AddPortProxy(int lp, string vmIp, int cp) =>
            Run($"netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport={lp} connectaddress={vmIp} connectport={cp}");

        static (bool, string) DeletePortProxy(int lp) =>
            Run($"netsh interface portproxy delete v4tov4 listenaddress=0.0.0.0 listenport={lp}");

        static (bool, string) AddFirewall(int lp, string proto, string desc)
        {
            string name = $"{FwPrefix}{lp}_{proto}";
            return Run($"netsh advfirewall firewall add rule name=\"{name}\" protocol={proto} dir=in localport={lp} action=allow description=\"VM Port Forward - {desc}\"");
        }

        static (bool, string) DeleteFirewall(int lp, string proto) =>
            Run($"netsh advfirewall firewall delete rule name=\"{FwPrefix}{lp}_{proto}\"");

        static List<(string vmIp, int lp, int cp, string proto, string desc)> LoadSystemRules()
        {
            var list = new List<(string, int, int, string, string)>();
            var (ok, output) = Run("netsh interface portproxy show all");
            if (!ok || string.IsNullOrWhiteSpace(output)) return list;
            bool parsing = false;
            foreach (var line in output.Split('\n'))
            {
                var t = line.Trim();
                if (t.Contains("---")) { parsing = true; continue; }
                if (!parsing || string.IsNullOrEmpty(t)) continue;
                var p = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 && int.TryParse(p[1], out int lp) && int.TryParse(p[3], out int cp))
                    list.Add((p[2], lp, cp, "TCP", "(시스템 로드)"));
            }
            return list;
        }

        // ── Presets ──────────────────────────────────────────────────────────

        static List<string> LoadPresets()
        {
            try
            {
                if (File.Exists(PresetsFile))
                    return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(PresetsFile)) ?? new();
            }
            catch { }
            return new();
        }

        void SavePresets()
        {
            try { File.WriteAllText(PresetsFile, JsonSerializer.Serialize(_presets)); }
            catch { }
        }

        // ── Aliases ──────────────────────────────────────────────────────────

        static Dictionary<string, string> LoadAliases()
        {
            try
            {
                if (File.Exists(AliasFile))
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AliasFile)) ?? new();
            }
            catch { }
            return new();
        }

        void SaveAliases()
        {
            try { File.WriteAllText(AliasFile, JsonSerializer.Serialize(_aliases)); }
            catch { }
        }

        // ── Validation ───────────────────────────────────────────────────────

        static bool ValidIp(string ip)
        {
            var p = ip.Trim().Split('.');
            return p.Length == 4 && p.All(s => int.TryParse(s, out int v) && v >= 0 && v <= 255);
        }

        static bool ValidPort(string s) =>
            int.TryParse(s.Trim(), out int v) && v >= 1 && v <= 65535;

        // ── UI ───────────────────────────────────────────────────────────────

        void BuildUI()
        {
            // Disable WinForms font-based auto-scaling.
            // Changing Font in this method would cause PerformAutoScale() to recompute
            // coordinates using the new font's em-height vs AutoScaleDimensions(7,15),
            // silently shifting all absolute y positions and causing overlap.
            AutoScaleMode = AutoScaleMode.None;

            Text = "VM 포트포워딩 관리자";
            ClientSize = new Size(940, 580);
            MinimumSize = new Size(820, 500);
            BackColor = M_Bg;
            Icon = SystemIcons.Shield;
            Font = GetFont("Segoe UI Variable Text", 9f) ?? new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;

            // ── Measure font heights for overlap-proof y positions ────────────
            var hdrFont = GetFont("Segoe UI Variable Text", 10f, FontStyle.Bold) ?? new Font("Segoe UI", 10f, FontStyle.Bold);
            var lblFont = new Font("Segoe UI", 8f);
            int hdrH, lblH;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                hdrH = TextRenderer.MeasureText(g, "포트포워딩 추가", hdrFont, new Size(9999, 9999), TextFormatFlags.Default).Height;
                lblH = TextRenderer.MeasureText(g, "VM IP", lblFont, new Size(9999, 9999), TextFormatFlags.Default).Height;
            }
            const int padTop = 14, gap = 5, padBot = 12, ctrlH = 26;
            int yHdr  = padTop;
            int yLbl  = yHdr + hdrH + gap + 4;
            int yCtrl = yLbl + lblH + gap;
            int cardH = yCtrl + ctrlH + padBot;

            // ── Main layout ───────────────────────────────────────────────────
            var mainTable = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16, 12, 16, 0),
                Margin = new Padding(0),
                BackColor = M_Bg,
            };
            mainTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            mainTable.RowStyles.Add(new RowStyle(SizeType.Absolute, cardH));
            mainTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            mainTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            mainTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            Controls.Add(mainTable);

            // ── Input card ───────────────────────────────────────────────────
            var cardInput = new MaterialCard { Margin = new Padding(0, 0, 0, 8) };
            mainTable.Controls.Add(cardInput, 0, 0);

            cardInput.Controls.Add(new Label
            {
                Text = "포트포워딩 추가",
                Location = new Point(16, yHdr),
                AutoSize = true,
                Font = hdrFont,
                ForeColor = M_Primary,
            });

            var fieldDefs = new[] {
                ("VM IP",    16), ("외부 포트", 170), ("VM 포트", 267),
                ("프로토콜", 364), ("메모",     440),
            };
            foreach (var (t, x) in fieldDefs)
                cardInput.Controls.Add(new Label { Text = t, Location = new Point(x, yLbl), AutoSize = true, ForeColor = M_TxtSec, Font = lblFont });

            cboVmIp = new ComboBox { Left = 16, Top = yCtrl, Width = 146, FlatStyle = FlatStyle.Flat };
            cboVmIp.Items.AddRange(_presets.Cast<object>().ToArray());
            cboVmIp.LostFocus += (_, _) => UpdatePresetList();
            cardInput.Controls.Add(cboVmIp);

            txtListenPort = new TextBox { Left = 170, Top = yCtrl, Width = 88 };
            cardInput.Controls.Add(txtListenPort);

            txtConnectPort = new TextBox { Left = 267, Top = yCtrl, Width = 88, PlaceholderText = "= 외부 포트" };
            cardInput.Controls.Add(txtConnectPort);

            cboProto = new ComboBox { Left = 364, Top = yCtrl, Width = 68, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
            cboProto.Items.AddRange(new object[] { "TCP", "UDP" });
            cboProto.SelectedIndex = 0;
            cardInput.Controls.Add(cboProto);

            txtDesc = new TextBox { Left = 440, Top = yCtrl, Width = 200, PlaceholderText = "선택 사항" };
            cardInput.Controls.Add(txtDesc);

            var btnAdd = new FluentButton("추가", M_Primary, M_PrimHov, M_PrimPrs, Color.White, bold: true)
            { Left = 650, Top = yCtrl - 1 };
            btnAdd.Click += (_, _) => AddRule();
            cardInput.Controls.Add(btnAdd);

            cardInput.Layout += (_, _) =>
            {
                int cw = cardInput.ClientSize.Width;
                if (cw < 200) return;
                int right = cw - 16;
                btnAdd.Left = right - btnAdd.Width;
                int dw = btnAdd.Left - 8 - txtDesc.Left;
                if (dw > 60) txtDesc.Width = dw;
            };

            // ── Rules card ───────────────────────────────────────────────────
            var cardRules = new MaterialCard { Margin = new Padding(0) };
            mainTable.Controls.Add(cardRules, 0, 1);

            var rulesTbl = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = M_Surface,
                Padding = new Padding(0),
                Margin = new Padding(0),
            };
            rulesTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rulesTbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            rulesTbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cardRules.Controls.Add(rulesTbl);

            var rulesHdrPanel = new Panel { Dock = DockStyle.Fill, BackColor = M_Surface, Margin = new Padding(0) };
            rulesHdrPanel.Controls.Add(new Label
            {
                Text = "활성 포트포워딩 규칙",
                Location = new Point(16, 11),
                AutoSize = true,
                Font = hdrFont,
                ForeColor = M_Primary,
            });
            // Thin bottom separator
            rulesHdrPanel.Paint += (_, e) =>
            {
                using var pen = new Pen(M_Divider);
                e.Graphics.DrawLine(pen, 0, rulesHdrPanel.Height - 1, rulesHdrPanel.Width, rulesHdrPanel.Height - 1);
            };
            rulesTbl.Controls.Add(rulesHdrPanel, 0, 0);

            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows    = false,
                AllowUserToDeleteRows = false,
                ReadOnly              = true,
                SelectionMode         = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect           = true,
                RowHeadersVisible     = false,
                BackgroundColor       = M_Surface,
                BorderStyle           = BorderStyle.None,
                GridColor             = M_Divider,
                AutoSizeRowsMode      = DataGridViewAutoSizeRowsMode.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight   = 34,
                EnableHeadersVisualStyles = false,
                RowTemplate           = { Height = 28 },
                CellBorderStyle       = DataGridViewCellBorderStyle.SingleHorizontal,
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor   = M_GridHdr;
            grid.ColumnHeadersDefaultCellStyle.ForeColor   = M_TxtSec;
            grid.ColumnHeadersDefaultCellStyle.Font        = new Font("Segoe UI", 8f, FontStyle.Bold);
            grid.ColumnHeadersDefaultCellStyle.Padding     = new Padding(10, 0, 0, 0);
            grid.DefaultCellStyle.SelectionBackColor        = M_GridSel;
            grid.DefaultCellStyle.SelectionForeColor        = M_TxtPri;
            grid.DefaultCellStyle.Padding                   = new Padding(10, 0, 0, 0);
            grid.DefaultCellStyle.Font                      = new Font("Segoe UI", 9f);
            grid.DefaultCellStyle.ForeColor                 = M_TxtPri;

            // Compute vmip column width at runtime so it fits IP + alias badge at any DPI.
            // Use NoPadding in measure so it matches the NoPadding draw calls in CellPainting.
            int vmipColW;
            using (var g2 = Graphics.FromHwnd(IntPtr.Zero))
            {
                const TextFormatFlags tf = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                var cellFont  = new Font("Segoe UI", 9f);
                var badgeFont = new Font("Segoe UI", 8f);
                int ipW    = TextRenderer.MeasureText(g2, "255.255.255.255", cellFont,  new Size(9999, 9999), tf).Width;
                int badgeW = TextRenderer.MeasureText(g2, "alias1234",       badgeFont, new Size(9999, 9999), tf).Width + 10;
                // layout: leftPad(10) + ip + gap(6) + badge + rightPad(10)
                vmipColW = 10 + ipW + 6 + badgeW + 10;
            }

            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "vmip",    HeaderText = "VM IP",    Width = vmipColW, MinimumWidth = vmipColW, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "listen",  HeaderText = "외부 포트", Width = 100, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "connect", HeaderText = "VM 포트",  Width = 100, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "proto",   HeaderText = "프로토콜", Width = 90,  SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "desc",    HeaderText = "메모",     AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
            rulesTbl.Controls.Add(grid, 0, 1);

            // ── Grid: alias-aware CellPainting ───────────────────────────────
            // NoPadding used in BOTH MeasureText and DrawText so measured width == drawn width.
            // Without NoPadding, DrawText adds ~2px internal padding each side, causing 4px
            // overflow beyond the measured rect → right edge clips.
            const TextFormatFlags TF_BASE  = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            const TextFormatFlags TF_MEAS  = TextFormatFlags.SingleLine     | TextFormatFlags.NoPadding;
            var aliasFont = new Font("Segoe UI", 8f);
            grid.CellPainting += (_, e) =>
            {
                if (e.ColumnIndex != grid.Columns["vmip"].Index || e.RowIndex < 0) return;
                var ip   = e.Value?.ToString() ?? "";
                var font = e.CellStyle.Font ?? grid.DefaultCellStyle.Font;
                _aliases.TryGetValue(ip, out var alias);

                e.Handled = true;
                e.PaintBackground(e.CellBounds, true);

                bool sel       = (e.State & DataGridViewElementStates.Selected) != 0;
                var ipColor    = sel ? Color.White                        : M_TxtPri;
                var aliasColor = sel ? Color.FromArgb(190, 220, 255)      : M_Primary;
                var g          = e.Graphics;
                const int pad  = 10;

                var ipSz = TextRenderer.MeasureText(ip, font, new Size(9999, 9999), TF_MEAS);
                TextRenderer.DrawText(g, ip, font,
                    new Rectangle(e.CellBounds.X + pad, e.CellBounds.Y, ipSz.Width, e.CellBounds.Height),
                    ipColor, TF_BASE);

                if (!string.IsNullOrEmpty(alias))
                {
                    int bx      = e.CellBounds.X + pad + ipSz.Width + 6;
                    var badgeSz = TextRenderer.MeasureText(alias, aliasFont, new Size(9999, 9999), TF_MEAS);
                    int by      = e.CellBounds.Y + (e.CellBounds.Height - badgeSz.Height) / 2 - 1;
                    var bRect   = new Rectangle(bx, by, badgeSz.Width + 10, badgeSz.Height + 2);
                    using var bgBrush = new SolidBrush(sel
                        ? Color.FromArgb(60, 255, 255, 255)
                        : Color.FromArgb(227, 242, 253));
                    using var bPath = BadgePath(bRect, 5);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(bgBrush, bPath);
                    TextRenderer.DrawText(g, alias, aliasFont,
                        new Rectangle(bRect.X + 5, bRect.Y, badgeSz.Width, bRect.Height),
                        aliasColor, TF_BASE);
                }
                e.Paint(e.ClipBounds, DataGridViewPaintParts.Focus);
            };

            // ── Grid: right-click context menu for alias ──────────────────────
            var ctxMenu = new ContextMenuStrip { BackColor = M_Surface };
            var miSetAlias   = new ToolStripMenuItem("별칭 설정...");
            var miClearAlias = new ToolStripMenuItem("별칭 제거") { ForeColor = M_Error };
            ctxMenu.Items.AddRange(new ToolStripItem[] { miSetAlias, new ToolStripSeparator(), miClearAlias });
            grid.ContextMenuStrip = ctxMenu;

            ctxMenu.Opening += (_, _) =>
            {
                bool hasRow = grid.SelectedRows.Count > 0;
                string? ip  = hasRow ? grid.SelectedRows[0].Cells["vmip"].Value?.ToString() : null;
                miSetAlias.Enabled   = hasRow;
                miClearAlias.Enabled = hasRow && ip != null && _aliases.ContainsKey(ip);
                if (ip != null)
                    miSetAlias.Text = _aliases.TryGetValue(ip, out var existing)
                        ? $"별칭 편집  ({ip})"
                        : $"별칭 설정  ({ip})";
            };
            miSetAlias.Click += (_, _) =>
            {
                if (grid.SelectedRows.Count == 0) return;
                var ip = grid.SelectedRows[0].Cells["vmip"].Value?.ToString() ?? "";
                _aliases.TryGetValue(ip, out var cur);
                var alias = QuickInput($"IP 별칭 설정 — {ip}", "별칭 이름:", cur ?? "");
                if (alias == null) return;
                if (alias.Length == 0) _aliases.Remove(ip);
                else _aliases[ip] = alias;
                SaveAliases();
                grid.Refresh();
            };
            miClearAlias.Click += (_, _) =>
            {
                if (grid.SelectedRows.Count == 0) return;
                var ip = grid.SelectedRows[0].Cells["vmip"].Value?.ToString() ?? "";
                if (_aliases.Remove(ip)) { SaveAliases(); grid.Refresh(); }
            };

            // ── Action buttons ───────────────────────────────────────────────
            var pnlAct = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 8, 0, 0),
                BackColor = M_Bg,
            };
            mainTable.Controls.Add(pnlAct, 0, 2);

            var btnDelSel = new FluentButton("선택 삭제", M_Error, M_ErrHov, M_ErrPrs, Color.White)
            { Margin = new Padding(0, 0, 6, 0) };
            btnDelSel.Click += (_, _) => RemoveSelected();
            pnlAct.Controls.Add(btnDelSel);

            var btnDelAll = new FluentButton("전체 삭제", M_Error, M_ErrHov, M_ErrPrs, Color.White)
            { Margin = new Padding(0) };
            btnDelAll.Click += (_, _) => RemoveAll();
            pnlAct.Controls.Add(btnDelAll);

            pnlAct.Controls.Add(new Panel
            { Width = 1, Height = 20, BackColor = M_Outline, Margin = new Padding(14, 6, 14, 0) });

            var btnRefresh = new FluentButton("새로고침", M_Tonal, M_TonalHov, M_TonalPrs, M_TonalFg)
            { Margin = new Padding(0) };
            btnRefresh.Click += (_, _) => RefreshFromSystem();
            pnlAct.Controls.Add(btnRefresh);

            pnlAct.Controls.Add(new Panel
            { Width = 1, Height = 20, BackColor = M_Outline, Margin = new Padding(14, 6, 14, 0) });

            var btnAlias = new FluentButton("별칭 관리", M_Tonal, M_TonalHov, M_TonalPrs, M_TonalFg)
            { Margin = new Padding(0) };
            btnAlias.Click += (_, _) =>
            {
                using var dlg = new AliasDialog(_aliases, () => { SaveAliases(); grid.Refresh(); });
                dlg.ShowDialog(this);
            };
            pnlAct.Controls.Add(btnAlias);

            // ── Status bar ───────────────────────────────────────────────────
            var sbPanel = new Panel { Dock = DockStyle.Fill, BackColor = M_Bg, Margin = new Padding(0) };
            sbPanel.Paint += (_, e) =>
            {
                using var pen = new Pen(M_Outline);
                e.Graphics.DrawLine(pen, 0, 0, sbPanel.Width, 0);
                // Primary accent dot
                e.Graphics.FillEllipse(new SolidBrush(M_Primary), 14, sbPanel.Height / 2 - 3, 6, 6);
            };
            statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(26, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = M_TxtSec,
                Font = new Font("Segoe UI", 8.5f),
                Text = "준비",
            };
            sbPanel.Controls.Add(statusLabel);
            mainTable.Controls.Add(sbPanel, 0, 3);
        }

        static Label MakeSectionLabel(string text, int y = 10) => new()
        {
            Text = text,
            Location = new Point(16, y),
            AutoSize = true,
            Font = GetFont("Segoe UI Variable Text", 10f, FontStyle.Bold) ?? new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = M_Primary,
        };

        static Label MakeFieldLabel(string text) => new()
        {
            Text = text,
            AutoSize = true,
            ForeColor = M_TxtSec,
            Font = new Font("Segoe UI", 8f),
        };

        static Font? GetFont(string name, float size, FontStyle style = FontStyle.Regular)
        {
            try { var f = new Font(name, size, style); return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? f : null; }
            catch { return null; }
        }

        static GraphicsPath BadgePath(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.Left,      r.Top,        d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top,        d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d,   0, 90);
            p.AddArc(r.Left,      r.Bottom - d, d, d,  90, 90);
            p.CloseFigure();
            return p;
        }

        string? QuickInput(string title, string prompt, string defaultValue = "")
        {
            string? result = null;
            using var dlg = new Form
            {
                Text = title, AutoScaleMode = AutoScaleMode.None,
                Size = new Size(380, 170), MinimumSize = new Size(320, 150),
                StartPosition = FormStartPosition.CenterParent,
                BackColor = M_Bg, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false,
            };
            var lbl = new Label { Text = prompt, Left = 16, Top = 16, AutoSize = true, ForeColor = M_TxtPri };
            var txt = new TextBox { Left = 16, Top = 38, Width = 340, Text = defaultValue };
            var btnOk = new FluentButton("확인", M_Primary, M_PrimHov, M_PrimPrs, Color.White)
            { Left = 0, Top = 80 };
            btnOk.Left = 16;
            var btnCancel = new FluentButton("취소", M_Tonal, M_TonalHov, M_TonalPrs, M_TonalFg)
            { Left = btnOk.Left + btnOk.Width + 8, Top = 80 };
            dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });
            btnOk.Click    += (_, _) => { result = txt.Text.Trim(); dlg.Close(); };
            btnCancel.Click += (_, _) => dlg.Close();
            dlg.AcceptButton = btnOk;
            dlg.CancelButton = btnCancel;
            dlg.ShowDialog(this);
            return result;
        }

        // ── Handlers ─────────────────────────────────────────────────────────

        void UpdatePresetList()
        {
            string ip = cboVmIp.Text.Trim();
            if (ValidIp(ip) && !_presets.Contains(ip))
            {
                _presets.Insert(0, ip);
                if (_presets.Count > 20) _presets.RemoveAt(20);
                SavePresets();
                cboVmIp.Items.Clear();
                cboVmIp.Items.AddRange(_presets.Cast<object>().ToArray());
            }
        }

        void AddRule()
        {
            string ip    = cboVmIp.Text.Trim();
            string lp    = txtListenPort.Text.Trim();
            string cp    = string.IsNullOrEmpty(txtConnectPort.Text.Trim()) ? lp : txtConnectPort.Text.Trim();
            string proto = cboProto.Text;
            string desc  = string.IsNullOrEmpty(txtDesc.Text.Trim()) ? $"{ip}:{cp}" : txtDesc.Text.Trim();

            if (!ValidIp(ip))   { Err("올바른 VM IP 주소를 입력하세요.\n예) 192.168.0.100"); return; }
            if (!ValidPort(lp)) { Err("외부 포트(Listen)가 올바르지 않습니다. (1~65535)"); return; }
            if (!ValidPort(cp)) { Err("VM 포트(Connect)가 올바르지 않습니다. (1~65535)"); return; }

            int lpI = int.Parse(lp), cpI = int.Parse(cp);

            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.Cells["listen"].Value?.ToString() == lp && row.Cells["proto"].Value?.ToString() == proto)
                {
                    MessageBox.Show($"포트 {lpI}/{proto} 은(는) 이미 등록되어 있습니다.", "중복", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            SetStatus($"추가 중... {lpI}/{proto} → {ip}:{cpI}");
            var (ok1, msg1) = AddPortProxy(lpI, ip, cpI);
            var (ok2, msg2) = AddFirewall(lpI, proto, desc);

            if (ok1 && ok2)
            {
                grid.Rows.Add(ip, lpI, cpI, proto, desc);
                UpdatePresetList();
                txtListenPort.Clear(); txtConnectPort.Clear(); txtDesc.Clear();
                SetStatus($"추가 완료: 포트 {lpI}/{proto} → {ip}:{cpI}  |  방화벽 인바운드 허용 완료");
            }
            else
            {
                string details = string.Join("\n", new[] { ok1 ? "" : msg1, ok2 ? "" : msg2 }.Where(s => s.Length > 0));
                Err($"규칙 추가 실패:\n{details}");
                SetStatus("오류 발생");
            }
        }

        void RemoveSelected()
        {
            var sel = grid.SelectedRows.Cast<DataGridViewRow>().ToList();
            if (!sel.Any())
            {
                MessageBox.Show("삭제할 규칙을 선택하세요.", "선택 없음", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string preview = string.Join("\n", sel.Select(r =>
                $"  • {r.Cells["vmip"].Value}  {r.Cells["listen"].Value}/{r.Cells["proto"].Value} → {r.Cells["connect"].Value}"));
            if (MessageBox.Show(
                $"아래 규칙을 삭제합니다. 포트포워딩과 방화벽 규칙이 모두 제거됩니다.\n\n{preview}\n\n계속하시겠습니까?",
                "삭제 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            foreach (var row in sel)
            {
                int lp       = int.Parse(row.Cells["listen"].Value!.ToString()!);
                string proto = row.Cells["proto"].Value!.ToString()!;
                DeletePortProxy(lp);
                DeleteFirewall(lp, proto);
                grid.Rows.Remove(row);
            }
            SetStatus($"{sel.Count}개 규칙 삭제 완료 (포트포워딩 + 방화벽 인바운드 모두 제거)");
        }

        void RemoveAll()
        {
            if (grid.Rows.Count == 0)
            {
                MessageBox.Show("삭제할 규칙이 없습니다.", "알림", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show($"모든 포트포워딩 규칙 {grid.Rows.Count}개를 삭제하시겠습니까?",
                "전체 삭제 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            foreach (DataGridViewRow row in grid.Rows)
            {
                int lp = int.Parse(row.Cells["listen"].Value!.ToString()!);
                DeletePortProxy(lp);
                DeleteFirewall(lp, row.Cells["proto"].Value!.ToString()!);
            }
            grid.Rows.Clear();
            SetStatus("전체 규칙 삭제 완료");
        }

        void RefreshFromSystem()
        {
            grid.Rows.Clear();
            var rules = LoadSystemRules();
            foreach (var r in rules)
                grid.Rows.Add(r.vmIp, r.lp, r.cp, r.proto, r.desc);
            SetStatus($"시스템에서 {rules.Count}개 규칙 로드 완료");
        }

        void SetStatus(string msg) { statusLabel.Text = msg; Application.DoEvents(); }

        void Err(string msg) => MessageBox.Show(msg, "입력 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);

        // ── FluentButton: WinUI-style button with hover/press states ──────────

        sealed class FluentButton : Button
        {
            readonly Color _bg, _hov, _prs, _fg;
            readonly Color? _brd;
            bool _hot, _dn;

            public FluentButton(string text, Color bg, Color hov, Color prs, Color fg,
                                bool bold = false, Color? border = null)
            {
                Text = text;
                _bg = bg; _hov = hov; _prs = prs; _fg = fg; _brd = border;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                Margin = new Padding(0);
                const string fn = "Segoe UI Variable Text";
                Font = bold
                    ? (GetFont(fn, 9.5f, FontStyle.Bold) ?? new Font("Segoe UI", 9.5f, FontStyle.Bold))
                    : (GetFont(fn, 9.5f)                 ?? new Font("Segoe UI", 9.5f));

                // Auto-size width from actual text metrics so DPI scaling never clips text.
                var sz = TextRenderer.MeasureText(text, Font, new Size(9999, 9999),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                Width  = sz.Width + 32; // 16 px padding each side
                Height = 34;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode   = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                // Fill the full rect with the parent's background first so the corners
                // outside the pill path are invisible (no black square artifact).
                using (var bg0 = new SolidBrush(Parent?.BackColor ?? SystemColors.Control))
                    g.FillRectangle(bg0, ClientRectangle);

                var bg     = _dn ? _prs : _hot ? _hov : _bg;
                var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
                using var path = RoundedPath(bounds, Height / 2); // pill shape
                using (var brush = new SolidBrush(bg)) g.FillPath(brush, path);
                if (_brd.HasValue) { using var pen = new Pen(_brd.Value); g.DrawPath(pen, path); }

                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, _fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }

            protected override void OnMouseEnter(EventArgs e) { _hot = true;  Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hot = false; _dn = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { _dn = true;  Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e)   { _dn = false; Invalidate(); base.OnMouseUp(e); }

            static GraphicsPath RoundedPath(Rectangle r, int radius)
            {
                int d = radius * 2;
                var path = new GraphicsPath();
                path.AddArc(r.Left,      r.Top,        d, d, 180, 90);
                path.AddArc(r.Right - d, r.Top,        d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d,   0, 90);
                path.AddArc(r.Left,      r.Bottom - d, d, d,  90, 90);
                path.CloseFigure();
                return path;
            }

            static Font? GetFont(string name, float size, FontStyle style = FontStyle.Regular)
            {
                try { var f = new Font(name, size, style); return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? f : null; }
                catch { return null; }
            }
        }

        // ── MaterialCard: white card with 12px rounded corners + Region clipping ──

        sealed class MaterialCard : Panel
        {
            const int R = 12;

            public MaterialCard()
            {
                BackColor = Color.White;
                Dock = DockStyle.Fill;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                if (Width > 0 && Height > 0)
                {
                    using var p = CardPath(new Rectangle(0, 0, Width, Height), R);
                    Region = new Region(p);
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var brush = new SolidBrush(BackColor);
                using var path  = CardPath(ClientRectangle, R);
                g.FillPath(brush, path);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen  = new Pen(Color.FromArgb(224, 224, 224));
                using var path = CardPath(new Rectangle(0, 0, Width - 1, Height - 1), R);
                g.DrawPath(pen, path);
            }

            static GraphicsPath CardPath(Rectangle r, int radius)
            {
                int d = radius * 2;
                var path = new GraphicsPath();
                path.AddArc(r.Left,      r.Top,        d, d, 180, 90);
                path.AddArc(r.Right - d, r.Top,        d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d,   0, 90);
                path.AddArc(r.Left,      r.Bottom - d, d, d,  90, 90);
                path.CloseFigure();
                return path;
            }
        }

        // ── AliasDialog ───────────────────────────────────────────────────────

        sealed class AliasDialog : Form
        {
            readonly Dictionary<string, string> _al;
            readonly Action _onChanged;
            ListView lv  = null!;
            TextBox  tIp = null!, tName = null!;

            public AliasDialog(Dictionary<string, string> aliases, Action onChanged)
            {
                _al = aliases; _onChanged = onChanged;
                AutoScaleMode = AutoScaleMode.None;
                Text = "IP 별칭 관리";
                Size = new Size(480, 400); MinimumSize = new Size(400, 320);
                StartPosition = FormStartPosition.CenterParent;
                BackColor = M_Bg;
                Font = GetFont("Segoe UI Variable Text", 9f) ?? new Font("Segoe UI", 9f);
                BuildUI(); Reload();
            }

            void BuildUI()
            {
                var tbl = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                    Padding = new Padding(16, 12, 16, 12), BackColor = M_Bg,
                };
                tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // list
                tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));   // input
                tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));   // buttons
                Controls.Add(tbl);

                // ── List ──────────────────────────────────────────────────────
                lv = new ListView
                {
                    Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                    GridLines = false, BorderStyle = BorderStyle.None,
                    BackColor = M_Surface, ForeColor = M_TxtPri,
                    Font = new Font("Segoe UI", 9f), Margin = new Padding(0, 0, 0, 6),
                };
                lv.Columns.Add("IP 주소", 185);
                lv.Columns.Add("별칭", -2);
                lv.DoubleClick += (_, _) =>
                {
                    if (lv.SelectedItems.Count > 0)
                    { tIp.Text = lv.SelectedItems[0].Text; tName.Text = lv.SelectedItems[0].SubItems[1].Text; }
                };
                tbl.Controls.Add(lv, 0, 0);

                // ── Input row ─────────────────────────────────────────────────
                var pIn = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = false, Padding = new Padding(0, 6, 0, 0), BackColor = M_Bg,
                };
                tIp   = new TextBox { Width = 148, PlaceholderText = "IP (예: 192.168.0.1)" };
                tName = new TextBox { Width = 148, PlaceholderText = "별칭 (예: MacBook)" };
                var btnAdd = new FluentButton("추가", M_Primary, M_PrimHov, M_PrimPrs, Color.White)
                { Margin = new Padding(8, 0, 0, 0) };
                btnAdd.Click += AddEntry;
                pIn.Controls.AddRange(new Control[] { tIp, tName, btnAdd });
                tbl.Controls.Add(pIn, 0, 1);

                // ── Buttons row ───────────────────────────────────────────────
                var pBt = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                    WrapContents = false, Padding = new Padding(0, 4, 0, 0), BackColor = M_Bg,
                };
                var btnClose = new FluentButton("닫기", M_Tonal, M_TonalHov, M_TonalPrs, M_TonalFg)
                { Margin = new Padding(0) };
                btnClose.Click += (_, _) => Close();
                var btnDel = new FluentButton("선택 삭제", M_Error, M_ErrHov, M_ErrPrs, Color.White)
                { Margin = new Padding(0, 0, 8, 0) };
                btnDel.Click += DeleteEntry;
                pBt.Controls.AddRange(new Control[] { btnClose, btnDel });
                tbl.Controls.Add(pBt, 0, 2);
            }

            void Reload()
            {
                lv.Items.Clear();
                foreach (var kv in _al.OrderBy(x => x.Key))
                {
                    var item = new ListViewItem(kv.Key);
                    item.SubItems.Add(kv.Value);
                    lv.Items.Add(item);
                }
            }

            void AddEntry(object? s, EventArgs e)
            {
                var ip   = tIp.Text.Trim();
                var name = tName.Text.Trim();
                if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(name)) return;
                if (!ValidIp(ip))
                { MessageBox.Show("올바른 IP 형식이 아닙니다.", "오류", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                _al[ip] = name;
                tIp.Clear(); tName.Clear();
                Reload(); _onChanged();
            }

            void DeleteEntry(object? s, EventArgs e)
            {
                foreach (ListViewItem item in lv.SelectedItems) _al.Remove(item.Text);
                Reload(); _onChanged();
            }
        }
    }
}
