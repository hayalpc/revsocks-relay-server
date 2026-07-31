using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace RevSocksRelay.Agent;

public sealed class MainForm : Form
{
    /// <summary>Tepsi ikonunun rengi ile anlatilan toplu durum.</summary>
    private enum TrayState { Stopped, Connecting, Partial, Registered, Error }

    private readonly NotifyIcon _tray = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly ToolStripMenuItem _trayShow = new("Pencereyi Goster");
    private readonly ToolStripMenuItem _trayStart = new("Baslat");
    private readonly ToolStripMenuItem _trayStop = new("Durdur");
    private readonly ToolStripMenuItem _trayExit = new("Cikis");
    private readonly Dictionary<TrayState, Icon> _trayIcons = new();

    private bool _minimizeNoticeShown;
    private bool _exiting;

    /// <summary>Uplink listesindeki "sistem karar versin" secenegi.</summary>
    private const string AutomaticUplink = "Otomatik (sistem yonlendirmesi)";

    private readonly TextBox _serverHost = new();
    private readonly NumericUpDown _serverPort = new();
    private readonly ComboBox _uplink = new();
    private readonly CheckBox _useTls = new();
    private readonly CheckBox _skipCertValidation = new();

    private readonly DataGridView _grid = new();
    private readonly DataGridViewCheckBoxColumn _colEnabled = new();
    private readonly DataGridViewTextBoxColumn _colUsername = new();
    private readonly DataGridViewTextBoxColumn _colPassword = new();
    private readonly DataGridViewComboBoxColumn _colExitIp = new();
    private readonly DataGridViewTextBoxColumn _colStatus = new();
    private readonly DataGridViewTextBoxColumn _colPool = new();

    private readonly Button _addProfile = new();
    private readonly Button _removeProfile = new();
    private readonly Button _refreshIps = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();
    private readonly Button _save = new();

    private readonly TextBox _log = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new();

    private readonly List<ProfileRunner> _runners = new();
    private readonly Dictionary<ProfileRunner, DataGridViewRow> _rows = new();

    private AgentConfig _config = new();
    private bool _running;

    public MainForm()
    {
        Text = "RevSocksRelay Agent";
        MinimumSize = new Size(880, 560);
        Size = new Size(1000, 680);
        StartPosition = FormStartPosition.CenterScreen;

        BuildLayout();
        BuildTray();
        WireEvents();

        _config = AgentConfig.Load();
        RefreshIpList();      // ApplyConfigToUi'den once: uplink listesi dolu olmali
        ApplyConfigToUi();
        LoadProfilesIntoGrid();
        UpdateButtons();
        UpdateTray();
    }

    // ---------------------------------------------------------------- Tepsi

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private void BuildTray()
    {
        foreach (TrayState state in Enum.GetValues<TrayState>())
            _trayIcons[state] = CreateStatusIcon(ColorOf(state));

        Icon = _trayIcons[TrayState.Stopped];

        _trayShow.Font = new Font(_trayShow.Font, FontStyle.Bold);
        _trayMenu.Items.AddRange(new ToolStripItem[]
        {
            _trayShow,
            new ToolStripSeparator(),
            _trayStart,
            _trayStop,
            new ToolStripSeparator(),
            _trayExit,
        });

        _tray.Icon = _trayIcons[TrayState.Stopped];
        _tray.Text = "RevSocksRelay Agent";
        _tray.ContextMenuStrip = _trayMenu;
        _tray.Visible = true;
    }

    /// <summary>
    /// Durum rengini tasiyan bir daire cizer. Ikon dosyasi tasimamak icin calisma
    /// aninda uretiliyor; her durum icin bir kez yapilip yeniden kullaniliyor.
    /// </summary>
    private static Icon CreateStatusIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);

        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var fill = new SolidBrush(color);
            using var edge = new Pen(Color.FromArgb(120, 0, 0, 0), 2f);
            g.FillEllipse(fill, 3, 3, 26, 26);
            g.DrawEllipse(edge, 3, 3, 26, 26);

            // Ust sol tarafa hafif bir parlaklik, kucuk boyutta daha okunakli duruyor.
            using var gloss = new SolidBrush(Color.FromArgb(60, 255, 255, 255));
            g.FillEllipse(gloss, 8, 7, 14, 9);
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Color ColorOf(TrayState state) => state switch
    {
        TrayState.Registered => Color.FromArgb(40, 170, 70),
        TrayState.Partial => Color.FromArgb(225, 165, 30),
        TrayState.Connecting => Color.FromArgb(225, 165, 30),
        TrayState.Error => Color.FromArgb(205, 55, 45),
        _ => Color.FromArgb(150, 155, 160),
    };

    private void UpdateTray()
    {
        TrayState state;
        string detail;

        if (!_running || _runners.Count == 0)
        {
            state = TrayState.Stopped;
            detail = "durduruldu";
        }
        else
        {
            int registered = _runners.Count(r => r.State == RunnerState.Registered);
            int failed = _runners.Count(r => r.State is RunnerState.Rejected or RunnerState.Error);

            if (registered == _runners.Count)
            {
                state = TrayState.Registered;
                detail = $"{registered} profil kayitli";
            }
            else if (registered > 0)
            {
                state = TrayState.Partial;
                detail = $"{registered}/{_runners.Count} kayitli";
            }
            else if (failed == _runners.Count)
            {
                state = TrayState.Error;
                detail = "baglanti yok";
            }
            else
            {
                state = TrayState.Connecting;
                detail = "baglaniyor";
            }
        }

        _tray.Icon = _trayIcons[state];
        Icon = _trayIcons[state];

        // NotifyIcon.Text 63 karakteri asamaz.
        string text = $"RevSocksRelay Agent - {detail}";
        _tray.Text = text.Length > 63 ? text[..60] + "..." : text;

        _trayStart.Enabled = !_running;
        _trayStop.Enabled = _running;
    }

    private void MinimizeToTray()
    {
        Hide();
        ShowInTaskbar = false;

        if (!_minimizeNoticeShown)
        {
            _minimizeNoticeShown = true;
            _tray.ShowBalloonTip(4000, "RevSocksRelay Agent",
                "Arka planda calismaya devam ediyor. Geri acmak icin simgeye cift tikla, "
                + "kapatmak icin sag tik > Cikis.",
                ToolTipIcon.Info);
        }
    }

    private void RestoreFromTray()
    {
        // Once durumu duzelt, sonra goster: aksi halde pencere bir an
        // simge durumunda gorunup sonra aciliyor.
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Show();
        Activate();
        BringToFront();
    }

    // ------------------------------------------------------------------ UI

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10),
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190f));

        root.Controls.Add(BuildServerBox(), 0, 0);
        root.Controls.Add(BuildToolbar(), 0, 1);
        root.Controls.Add(BuildGrid(), 0, 2);
        root.Controls.Add(BuildLogBox(), 0, 3);

        Controls.Add(root);
    }

    private Control BuildServerBox()
    {
        var box = new GroupBox
        {
            Text = "Main Server",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 10),
        };

        var rows = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
        };
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0),
        };

        flow.Controls.Add(new Label { Text = "Adres:", AutoSize = true, Margin = new Padding(0, 9, 4, 0) });

        _serverHost.Width = 260;
        _serverHost.Margin = new Padding(0, 5, 12, 0);
        _serverHost.PlaceholderText = "proxy.alanadin.com";
        flow.Controls.Add(_serverHost);

        flow.Controls.Add(new Label { Text = "Port:", AutoSize = true, Margin = new Padding(0, 9, 4, 0) });

        _serverPort.Minimum = 1;
        _serverPort.Maximum = 65535;
        _serverPort.Value = 7000;
        _serverPort.Width = 80;
        _serverPort.Margin = new Padding(0, 5, 20, 0);
        flow.Controls.Add(_serverPort);

        _useTls.Text = "TLS kullan";
        _useTls.AutoSize = true;
        _useTls.Margin = new Padding(0, 8, 16, 0);
        flow.Controls.Add(_useTls);

        _skipCertValidation.Text = "Sertifika dogrulamasini atla";
        _skipCertValidation.AutoSize = true;
        _skipCertValidation.Checked = true;
        _skipCertValidation.Margin = new Padding(0, 8, 0, 0);
        flow.Controls.Add(_skipCertValidation);

        // Ikinci satir: tunelin hangi yerel baglantidan gececegi.
        var uplinkRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 6, 0, 0),
        };

        uplinkRow.Controls.Add(new Label
        {
            Text = "Baglanti arayuzu:",
            AutoSize = true,
            Margin = new Padding(0, 9, 4, 0),
        });

        _uplink.DropDownStyle = ComboBoxStyle.DropDownList;
        _uplink.Width = 260;
        _uplink.Margin = new Padding(0, 5, 12, 0);
        uplinkRow.Controls.Add(_uplink);

        uplinkRow.Controls.Add(new Label
        {
            Text = "Tunelin tum trafigi buradan gecer - kotali hatti secme.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 9, 0, 0),
        });

        rows.Controls.Add(flow, 0, 0);
        rows.Controls.Add(uplinkRow, 0, 1);

        box.Controls.Add(rows);
        return box;
    }

    private Control BuildToolbar()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 8, 0, 6),
        };

        ConfigureButton(_addProfile, "Profil Ekle", 110);
        ConfigureButton(_removeProfile, "Profil Sil", 110);
        ConfigureButton(_refreshIps, "IP'leri Yenile", 120);

        var spacer = new Panel { Width = 30, Height = 1, Margin = new Padding(0) };

        ConfigureButton(_start, "Baslat", 110);
        ConfigureButton(_stop, "Durdur", 110);
        ConfigureButton(_save, "Kaydet", 110);

        _start.Font = new Font(_start.Font, FontStyle.Bold);

        flow.Controls.AddRange(new Control[]
        {
            _addProfile, _removeProfile, _refreshIps, spacer, _start, _stop, _save,
        });

        return flow;
    }

    private static void ConfigureButton(Button button, string text, int width)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 30;
        button.Margin = new Padding(0, 0, 8, 0);
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;

        _colEnabled.HeaderText = "Aktif";
        _colEnabled.Width = 50;

        _colUsername.HeaderText = "Kullanici Adi";
        _colUsername.Width = 150;

        _colPassword.HeaderText = "Sifre";
        _colPassword.Width = 150;

        _colExitIp.HeaderText = "Cikis IP";
        _colExitIp.Width = 190;
        _colExitIp.FlatStyle = FlatStyle.Flat;

        _colPool.HeaderText = "Havuz";
        _colPool.Width = 60;
        _colPool.ReadOnly = true;

        _colStatus.HeaderText = "Durum";
        _colStatus.ReadOnly = true;
        _colStatus.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _colStatus.MinimumWidth = 200;

        _grid.Columns.AddRange(_colEnabled, _colUsername, _colPassword, _colExitIp, _colPool, _colStatus);

        return _grid;
    }

    private Control BuildLogBox()
    {
        var box = new GroupBox
        {
            Text = "Kayit",
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 4, 8, 8),
        };

        _log.Dock = DockStyle.Fill;
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.WordWrap = false;
        _log.BackColor = SystemColors.Window;
        _log.Font = new Font(FontFamily.GenericMonospace, 8.5f);

        box.Controls.Add(_log);
        return box;
    }

    private void WireEvents()
    {
        _addProfile.Click += (_, _) => AddProfileRow(new AgentProfile { Enabled = true });
        _removeProfile.Click += (_, _) => RemoveSelectedRow();
        _refreshIps.Click += (_, _) => RefreshIpList();
        _start.Click += (_, _) => StartAll();
        _stop.Click += async (_, _) => await StopAllAsync();
        _save.Click += (_, _) => SaveConfig(showConfirmation: true);

        // Kayitli bir IP artik makinede yoksa hucre degeri listede olmayabilir.
        _grid.DataError += (_, e) => e.ThrowException = false;

        _refreshTimer.Interval = 1000;
        _refreshTimer.Tick += (_, _) => RefreshRunnerColumns();
        _refreshTimer.Start();

        // Simge durumuna kucultulunce gorev cubugundan cikip tepsiye insin.
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) MinimizeToTray();
        };

        // Sol tik de cift tik da geri acsin; sag tik menuyu acar.
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) RestoreFromTray();
        };
        _trayShow.Click += (_, _) => RestoreFromTray();
        _trayStart.Click += (_, _) => StartAll();
        _trayStop.Click += async (_, _) => await StopAllAsync();
        _trayExit.Click += (_, _) => { _exiting = true; Close(); };

        FormClosing += OnFormClosing;
        FormClosed += OnFormClosed;
    }

    // -------------------------------------------------------------- Config

    private void ApplyConfigToUi()
    {
        _serverHost.Text = _config.ServerHost;
        _serverPort.Value = Math.Clamp(_config.ServerPort, 1, 65535);
        _useTls.Checked = _config.UseTls;
        _skipCertValidation.Checked = _config.SkipCertificateValidation;
        SelectUplink(_config.UplinkIp);
    }

    private void SelectUplink(string? ip)
    {
        if (_uplink.Items.Count == 0) _uplink.Items.Add(AutomaticUplink);

        if (string.IsNullOrWhiteSpace(ip))
        {
            _uplink.SelectedIndex = 0;
            return;
        }

        // Kayitli adres artik makinede olmayabilir; yine de secilebilir kalsin ki
        // kullanici farkinda olmadan baska bir hatta dusmesin.
        if (!_uplink.Items.Contains(ip)) _uplink.Items.Add(ip);
        _uplink.SelectedItem = ip;
    }

    private string? ReadUplink()
        => _uplink.SelectedIndex <= 0 ? null : _uplink.SelectedItem as string;

    private void LoadProfilesIntoGrid()
    {
        _grid.Rows.Clear();
        foreach (AgentProfile profile in _config.Profiles)
            AddProfileRow(profile);

        if (_grid.Rows.Count == 0)
            AddProfileRow(new AgentProfile { Enabled = true });
    }

    private void AddProfileRow(AgentProfile profile)
    {
        EnsureIpItem(profile.ExitIp);

        int index = _grid.Rows.Add();
        DataGridViewRow row = _grid.Rows[index];
        row.Cells[_colEnabled.Index].Value = profile.Enabled;
        row.Cells[_colUsername.Index].Value = profile.Username;
        row.Cells[_colPassword.Index].Value = profile.Password;
        row.Cells[_colExitIp.Index].Value = string.IsNullOrWhiteSpace(profile.ExitIp)
            ? (_colExitIp.Items.Count > 0 ? _colExitIp.Items[0] : null)
            : profile.ExitIp;
        row.Cells[_colPool.Index].Value = "-";
        row.Cells[_colStatus.Index].Value = "Durduruldu";
    }

    private void RemoveSelectedRow()
    {
        if (_running)
        {
            MessageBox.Show(this, "Once durdur.", "RevSocksRelay", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_grid.CurrentRow is { } row && !row.IsNewRow)
            _grid.Rows.Remove(row);
    }

    private void RefreshIpList()
    {
        List<LocalAddress> addresses = LocalAddresses.List();

        // Mevcut hucre degerlerini koru.
        var existing = new List<string>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells[_colExitIp.Index].Value is string value && !string.IsNullOrWhiteSpace(value))
                existing.Add(value);
        }

        _colExitIp.Items.Clear();
        foreach (LocalAddress address in addresses)
            _colExitIp.Items.Add(address.Address);

        foreach (string value in existing)
            EnsureIpItem(value);

        // Baglanti arayuzu listesi de tazelensin, secim korunsun.
        string? selectedUplink = ReadUplink();
        _uplink.Items.Clear();
        _uplink.Items.Add(AutomaticUplink);
        foreach (LocalAddress address in addresses)
            _uplink.Items.Add(address.Address);
        SelectUplink(selectedUplink);

        AppendLog($"Yerel adresler: {string.Join(", ", addresses.Select(a => $"{a.Address} ({a.InterfaceName})"))}");
    }

    private void EnsureIpItem(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return;
        if (!_colExitIp.Items.Contains(ip)) _colExitIp.Items.Add(ip);
    }

    private List<AgentProfile> ReadProfilesFromGrid()
    {
        var profiles = new List<AgentProfile>();

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;

            profiles.Add(new AgentProfile
            {
                Enabled = row.Cells[_colEnabled.Index].Value is true,
                Username = (row.Cells[_colUsername.Index].Value as string ?? "").Trim(),
                Password = row.Cells[_colPassword.Index].Value as string ?? "",
                ExitIp = (row.Cells[_colExitIp.Index].Value as string ?? "").Trim(),
            });
        }

        return profiles;
    }

    private void SaveConfig(bool showConfirmation)
    {
        _config.ServerHost = _serverHost.Text.Trim();
        _config.ServerPort = (int)_serverPort.Value;
        _config.UseTls = _useTls.Checked;
        _config.SkipCertificateValidation = _skipCertValidation.Checked;
        _config.UplinkIp = ReadUplink();
        _config.Profiles = ReadProfilesFromGrid();

        try
        {
            _config.Save();
            AppendLog($"Ayarlar kaydedildi: {AgentConfig.DefaultPath}");
            if (showConfirmation)
                MessageBox.Show(this, "Ayarlar kaydedildi.", "RevSocksRelay", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"Ayarlar kaydedilemedi: {ex.Message}");
            if (showConfirmation)
                MessageBox.Show(this, ex.Message, "RevSocksRelay", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ------------------------------------------------------------- Calisma

    private void StartAll()
    {
        if (_running) return;

        SaveConfig(showConfirmation: false);

        if (string.IsNullOrWhiteSpace(_config.ServerHost))
        {
            MessageBox.Show(this, "Main server adresi bos.", "RevSocksRelay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Secili baglanti arayuzu makineden kalkmis olabilir; bind hatasini
        // beklemek yerine simdi soyleyelim.
        if (!string.IsNullOrWhiteSpace(_config.UplinkIp) &&
            !LocalAddresses.List().Any(a => a.Address == _config.UplinkIp))
        {
            var answer = MessageBox.Show(this,
                $"Secili baglanti arayuzu ({_config.UplinkIp}) bu makinede bulunamadi.\n\n"
                + "Yine de denensin mi? Hayir derseniz sistem yonlendirmesi kullanilir.",
                "RevSocksRelay", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);

            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.No)
            {
                _config.UplinkIp = null;
                SelectUplink(null);
                AppendLog("Baglanti arayuzu bulunamadi, sistem yonlendirmesine gecildi.");
            }
        }

        List<AgentProfile> active = _config.Profiles.Where(p => p.Enabled).ToList();
        if (active.Count == 0)
        {
            MessageBox.Show(this, "Aktif profil yok.", "RevSocksRelay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        foreach (AgentProfile profile in active)
        {
            if (string.IsNullOrWhiteSpace(profile.Username) || string.IsNullOrEmpty(profile.Password))
            {
                MessageBox.Show(this, "Kullanici adi ve sifre bos birakilamaz.", "RevSocksRelay",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!IPAddress.TryParse(profile.ExitIp, out _))
            {
                MessageBox.Show(this, $"'{profile.Username}' icin gecerli bir cikis IP secilmeli.", "RevSocksRelay",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        var duplicate = active.GroupBy(p => p.Username, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            MessageBox.Show(this, $"'{duplicate.Key}' kullanici adi birden fazla profilde kullanilmis.", "RevSocksRelay",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _runners.Clear();
        _rows.Clear();

        int rowIndex = 0;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;

            bool enabled = row.Cells[_colEnabled.Index].Value is true;
            if (!enabled)
            {
                row.Cells[_colStatus.Index].Value = "Pasif";
                row.Cells[_colPool.Index].Value = "-";
                continue;
            }

            AgentProfile profile = active[rowIndex++];
            var runner = new ProfileRunner(profile, _config);
            runner.StateChanged += OnRunnerStateChanged;
            runner.Message += OnRunnerMessage;

            _runners.Add(runner);
            _rows[runner] = row;
            runner.Start();
        }

        _running = true;
        SetEditingEnabled(false);
        UpdateButtons();
        UpdateTray();
        AppendLog($"{_runners.Count} profil baslatildi.");
    }

    private async Task StopAllAsync()
    {
        if (!_running) return;

        _stop.Enabled = false;
        AppendLog("Durduruluyor...");

        await Task.WhenAll(_runners.Select(r => r.StopAsync())).ConfigureAwait(true);

        foreach (ProfileRunner runner in _runners)
        {
            runner.StateChanged -= OnRunnerStateChanged;
            runner.Message -= OnRunnerMessage;
        }

        _runners.Clear();
        _rows.Clear();

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;
            row.Cells[_colStatus.Index].Value = "Durduruldu";
            row.Cells[_colPool.Index].Value = "-";
            row.DefaultCellStyle.ForeColor = SystemColors.ControlText;
        }

        _running = false;
        SetEditingEnabled(true);
        UpdateButtons();
        UpdateTray();
        AppendLog("Durduruldu.");
    }

    private void OnRunnerStateChanged(ProfileRunner runner) => RunOnUi(() =>
    {
        UpdateRow(runner);
        UpdateTray();
    });

    private void OnRunnerMessage(ProfileRunner runner, string message)
        => RunOnUi(() => AppendLog($"[{runner.Profile.Username}] {message}"));

    private void UpdateRow(ProfileRunner runner)
    {
        if (!_rows.TryGetValue(runner, out DataGridViewRow? row)) return;
        if (row.Index < 0) return;

        row.Cells[_colStatus.Index].Value = $"{Describe(runner.State)} - {runner.StateDetail}";
        row.Cells[_colPool.Index].Value = runner.State == RunnerState.Registered
            ? runner.IdleWorkers.ToString()
            : "-";

        row.DefaultCellStyle.ForeColor = runner.State switch
        {
            RunnerState.Registered => Color.FromArgb(0, 120, 40),
            RunnerState.Rejected or RunnerState.Error => Color.FromArgb(180, 30, 30),
            RunnerState.Connecting or RunnerState.Reconnecting => Color.FromArgb(180, 110, 0),
            _ => SystemColors.ControlText,
        };
    }

    private void RefreshRunnerColumns()
    {
        if (!_running) return;
        foreach (ProfileRunner runner in _runners) UpdateRow(runner);
    }

    private static string Describe(RunnerState state) => state switch
    {
        RunnerState.Stopped => "Durduruldu",
        RunnerState.Connecting => "Baglaniyor",
        RunnerState.Registered => "Kayitli",
        RunnerState.Reconnecting => "Yeniden baglanacak",
        RunnerState.Rejected => "Reddedildi",
        RunnerState.Error => "Hata",
        _ => state.ToString(),
    };

    private void SetEditingEnabled(bool enabled)
    {
        _grid.ReadOnly = !enabled;
        _serverHost.Enabled = enabled;
        _serverPort.Enabled = enabled;
        _uplink.Enabled = enabled;
        _useTls.Enabled = enabled;
        _skipCertValidation.Enabled = enabled;
        _addProfile.Enabled = enabled;
        _removeProfile.Enabled = enabled;
        _save.Enabled = enabled;
    }

    private void UpdateButtons()
    {
        _start.Enabled = !_running;
        _stop.Enabled = _running;
    }

    // ---------------------------------------------------------------- Log

    private readonly StringBuilder _logBuffer = new();
    private int _logLines;

    private void AppendLog(string message)
    {
        if (_logLines > 800)
        {
            _logBuffer.Clear();
            _logLines = 0;
            _logBuffer.AppendLine("--- kayit temizlendi ---");
        }

        _logBuffer.AppendLine($"{DateTime.Now:HH:mm:ss}  {message}");
        _logLines++;

        _log.Text = _logBuffer.ToString();
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;

        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        // Profiller calisirken pencereyi kapatmak tuneli de oldurur. Bunun yerine
        // tepsiye in; gercekten cikmak icin tepsi menusundeki "Cikis" var.
        if (_running && !_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            MinimizeToTray();
            return;
        }

        _refreshTimer.Stop();

        if (_running)
        {
            e.Cancel = true;
            await StopAllAsync();
            SaveConfig(showConfirmation: false);
            FormClosing -= OnFormClosing;
            Close();
            return;
        }

        SaveConfig(showConfirmation: false);
    }

    private void OnFormClosed(object? sender, FormClosedEventArgs e)
    {
        _tray.Visible = false;
        _tray.Dispose();

        Icon = null;
        foreach (Icon icon in _trayIcons.Values) icon.Dispose();
        _trayIcons.Clear();
    }
}
