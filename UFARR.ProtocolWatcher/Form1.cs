using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ImageMagick;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;

namespace UFARR.ProtocolWatcher
{
    public partial class Form1 : Form
    {
        private readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        private readonly SemaphoreSlim _workerLock = new SemaphoreSlim(1, 1);

        private string _botToken = "";
        private string _chatId = "";
        private string _template = "";

        private Label lblHeader;
        private Label lblCurrentPath;
        private Button btnSelectFolder;
        private NotifyIcon trayIcon;

        private TabControl tabControl;
        private ListView lvFiles;
        private ImageList largeImageList;
        private TextBox txtBotToken;
        private TextBox txtChatId;
        private TextBox txtTemplate;
        private Button btnSaveSettings;
        private Button btnSaveTemplate;
        private Button btnRefreshFiles;
        private System.Windows.Forms.Timer autoRefreshTimer;
        private System.Windows.Forms.Timer queueTimer;

        private Dictionary<string, string> _sentDb = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string? _currentWatchPath;
        private bool _isUpdatingUi = false;

        public Form1()
        {
            LoadConfiguration();

            InitializeCustomUI();
            InitializeTrayIcon();
        }

        private void LoadConfiguration()
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt");

            string defaultTemplate = "{EMOJI}<b>{HEADER}</b>\\n📋 <b>Раунд:</b> {ROUND}\\n✨ <b>Дисципліна:</b> {DISCIPLINE}\\n👥 <b>Категорія:</b> {CATEGORY}\\n\\n🇺🇦 ВГО \"ФАРРУ\", {YEAR}";

            if (!File.Exists(configPath))
            {
                var defaultLines = new[]
                {
                    "// НАСТРОЙКИ TELEGRAM БОТА ДЛЯ ВЫГРУЗКИ ПРОТОКОЛОВ",
                    "// Отредактируйте строки ниже, вставив данные вашей федерации",
                    "BOT_TOKEN=ВСТАВЬ_СЮДА_ТОКЕН_БОТА",
                    "CHAT_ID=@ВСТАВЬ_СЮДА_ИМЯ_КАНАЛА_ИЛИ_ID",
                    $"TEMPLATE={defaultTemplate}"
                };
                File.WriteAllLines(configPath, defaultLines);
            }

            try
            {
                var lines = File.ReadAllLines(configPath);
                foreach (var line in lines)
                {
                    if (line.StartsWith("//") || string.IsNullOrWhiteSpace(line)) continue;

                    if (line.StartsWith("BOT_TOKEN="))
                        _botToken = line.Replace("BOT_TOKEN=", "").Trim();
                    else if (line.StartsWith("CHAT_ID="))
                        _chatId = line.Replace("CHAT_ID=", "").Trim();
                    else if (line.StartsWith("TEMPLATE="))
                        _template = line.Replace("TEMPLATE=", "").Replace("\\n", Environment.NewLine).Trim();
                }

                if (string.IsNullOrEmpty(_template))
                {
                    _template = defaultTemplate.Replace("\\n", Environment.NewLine);
                }
            }
            catch (Exception ex)
            {
                LogException($"Ошибка чтения файла конфигурации config.txt: {ex.Message}");
            }
        }

        private void SaveConfiguration()
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt");
            try
            {
                _botToken = txtBotToken?.Text?.Trim() ?? _botToken;
                _chatId = txtChatId?.Text?.Trim() ?? _chatId;
                _template = txtTemplate?.Text ?? _template;

                string rawTemplate = _template.Replace(Environment.NewLine, "\\n");

                var lines = new List<string>
                {
                    "// НАСТРОЙКИ TELEGRAM БОТА ДЛЯ ВЫГРУЗКИ ПРОТОКОЛОВ",
                    "// Отредактируйте строки ниже, вставив данные вашей федерации",
                    $"BOT_TOKEN={_botToken}",
                    $"CHAT_ID={_chatId}",
                    $"TEMPLATE={rawTemplate}"
                };
                File.WriteAllLines(configPath, lines);

                MessageBox.Show("Настройки успешно сохранены!", "Конфигурация", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                LogException($"Ошибка сохранения config.txt: {ex.Message}");
            }
        }

        private void SaveTemplate()
        {
            _template = txtTemplate?.Text ?? _template;
            SaveConfiguration();
        }

        private void InitializeCustomUI()
        {
            this.Text = "UFARR Protocol Watcher";
            this.Size = new Size(950, 620);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.BackColor = Color.FromArgb(19, 26, 38);
            this.StartPosition = FormStartPosition.CenterScreen;

            if (!string.IsNullOrEmpty(Environment.ProcessPath))
            {
                try { this.Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }
            }

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Color.FromArgb(14, 20, 30) };
            lblHeader = new Label
            {
                Text = "🏆  UFARR PROTOCOL WATCHER",
                Font = new Font("Segoe UI", 15, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 215, 0),
                Location = new Point(20, 16),
                AutoSize = true
            };
            topPanel.Controls.Add(lblHeader);

            var leftMenu = new Panel { Dock = DockStyle.Left, Width = 180, BackColor = Color.FromArgb(24, 32, 44) };

            var btnMenuHome = new Button { Text = "📁  Главная", Dock = DockStyle.Top, Height = 55, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(15, 0, 0, 0) };
            btnMenuHome.FlatAppearance.BorderSize = 0;

            var btnMenuSettings = new Button { Text = "⚙️  Настройки", Dock = DockStyle.Top, Height = 55, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(15, 0, 0, 0) };
            btnMenuSettings.FlatAppearance.BorderSize = 0;

            var btnMenuTemplate = new Button { Text = "📝  Шаблон поста", Dock = DockStyle.Top, Height = 55, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(15, 0, 0, 0) };
            btnMenuTemplate.FlatAppearance.BorderSize = 0;

            var btnCheckUpdates = new Button { Text = "🔄  Проверить обновления", Dock = DockStyle.Bottom, Height = 50, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9, FontStyle.Bold), ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(15, 0, 0, 0), BackColor = Color.FromArgb(42, 52, 65), Cursor = Cursors.Hand };
            btnCheckUpdates.FlatAppearance.BorderSize = 0;
            btnCheckUpdates.Click += async (s, e) => await CheckForUpdatesAsync(btnCheckUpdates);

            leftMenu.Controls.Add(btnMenuTemplate);
            leftMenu.Controls.Add(btnMenuSettings);
            leftMenu.Controls.Add(btnMenuHome);
            leftMenu.Controls.Add(btnCheckUpdates);

            tabControl = new TabControl
            {
                Dock = DockStyle.Fill,
                Appearance = TabAppearance.Buttons,
                ItemSize = new Size(0, 1),
                SizeMode = TabSizeMode.Fixed
            };

            var tabHome = new TabPage { BackColor = this.BackColor };

            var homeTopPanel = new Panel { Dock = DockStyle.Top, Height = 50, BackColor = this.BackColor };

            btnSelectFolder = new Button { Text = "Выбрать папку Linum", Location = new Point(15, 10), Size = new Size(160, 32), BackColor = Color.FromArgb(77, 168, 218), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9, FontStyle.Bold), Cursor = Cursors.Hand };
            btnSelectFolder.FlatAppearance.BorderSize = 0;
            btnSelectFolder.Click += new EventHandler(btnSelectFolder_Click);

            btnRefreshFiles = new Button { Text = "Обновить список", Location = new Point(185, 10), Size = new Size(130, 32), BackColor = Color.FromArgb(55, 65, 80), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9, FontStyle.Bold), Cursor = Cursors.Hand };
            btnRefreshFiles.FlatAppearance.BorderSize = 0;
            btnRefreshFiles.Click += (s, e) => PopulateFileList();

            lblCurrentPath = new Label { Text = "📁 Папка сканирования не назначена.", Font = new Font("Segoe UI", 9, FontStyle.Italic), ForeColor = Color.FromArgb(150, 160, 175), Location = new Point(330, 17), Size = new Size(400, 20), TextAlign = ContentAlignment.MiddleLeft };

            homeTopPanel.Controls.Add(btnSelectFolder);
            homeTopPanel.Controls.Add(btnRefreshFiles);
            homeTopPanel.Controls.Add(lblCurrentPath);

            largeImageList = new ImageList { ImageSize = new Size(48, 48), ColorDepth = ColorDepth.Depth32Bit };
            lvFiles = new ListView { View = View.LargeIcon, Dock = DockStyle.Fill, LargeImageList = largeImageList, CheckBoxes = true, MultiSelect = false, BackColor = Color.FromArgb(26, 34, 48), ForeColor = Color.White, BorderStyle = BorderStyle.None };
            lvFiles.ItemCheck += LvFiles_ItemCheck;

            tabHome.Controls.Add(lvFiles);
            tabHome.Controls.Add(homeTopPanel);

            var tabSettings = new TabPage { BackColor = this.BackColor };
            var pnlSettingsBody = new Panel { Location = new Point(30, 30), Size = new Size(600, 400) };

            var lblToken = new Label { Text = "Telegram Bot Token:", Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.White, Location = new Point(0, 10), AutoSize = true };
            txtBotToken = new TextBox { Location = new Point(0, 35), Width = 550, Font = new Font("Consolas", 10), BackColor = Color.FromArgb(26, 34, 48), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };

            var lblChat = new Label { Text = "Target Chat ID / Channel (@channel_name):", Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.White, Location = new Point(0, 85), AutoSize = true };
            txtChatId = new TextBox { Location = new Point(0, 110), Width = 550, Font = new Font("Consolas", 10), BackColor = Color.FromArgb(26, 34, 48), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };

            btnSaveSettings = new Button { Text = "СОХРАНИТЬ КОНФИГУРАЦИЮ", Location = new Point(0, 170), Size = new Size(250, 45), BackColor = Color.FromArgb(43, 147, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10, FontStyle.Bold), Cursor = Cursors.Hand };
            btnSaveSettings.FlatAppearance.BorderSize = 0;
            btnSaveSettings.Click += (s, e) => SaveConfiguration();

            pnlSettingsBody.Controls.Add(lblToken); pnlSettingsBody.Controls.Add(txtBotToken);
            pnlSettingsBody.Controls.Add(lblChat); pnlSettingsBody.Controls.Add(txtChatId);
            pnlSettingsBody.Controls.Add(btnSaveSettings);
            tabSettings.Controls.Add(pnlSettingsBody);

            var tabTemplate = new TabPage { BackColor = this.BackColor };

            txtTemplate = new TextBox { Multiline = true, Location = new Point(20, 20), Size = new Size(420, 380), ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 11), BackColor = Color.FromArgb(26, 34, 48), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            btnSaveTemplate = new Button { Text = "СОХРАНИТЬ ШАБЛОН ТЕКСТА", Location = new Point(20, 415), Size = new Size(420, 45), BackColor = Color.FromArgb(77, 168, 218), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10, FontStyle.Bold), Cursor = Cursors.Hand };
            btnSaveTemplate.FlatAppearance.BorderSize = 0;
            btnSaveTemplate.Click += (s, e) => SaveTemplate();

            var pnlHelp = new Panel { Location = new Point(460, 20), Size = new Size(270, 440), BackColor = Color.FromArgb(24, 32, 44), Padding = new Padding(15) };
            var lblHelpTitle = new Label { Text = "💡 Шпаргалка тегов", Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.FromArgb(255, 215, 0), Location = new Point(15, 15), AutoSize = true, Dock = DockStyle.Top };

            var lblHelpBody = new Label
            {
                Text = "\nИспользуйте эти переменные в тексте. Программа заменит их данными из PDF:\n\n" +
                       "• {HEADER} — Тип протокола\n  (Стартовый или Результаты)\n\n" +
                       "• {ROUND} — Текущий раунд турнира\n  (Квалификация, Финал и т.д.)\n\n" +
                       "• {DISCIPLINE} — Вид программы\n  (Рок-н-ролл / Буги-Вуги)\n\n" +
                       "• {CATEGORY} — Сокращенный класс\n  (Например: Діти S, Юнаки D)\n\n" +
                       "• {YEAR} — Текущий год проведения\n\n" +
                       "• {EMOJI} — Авто-эмодзи под тип\n  документа (⏱️ или 🏆)\n\n" +
                       "Теги <b>текст</b> делают его жирным.",
                Font = new Font("Segoe UI", 9, FontStyle.Regular),
                ForeColor = Color.FromArgb(200, 210, 225),
                Location = new Point(15, 45),
                Size = new Size(240, 380)
            };
            pnlHelp.Controls.Add(lblHelpBody);
            pnlHelp.Controls.Add(lblHelpTitle);

            tabTemplate.Controls.Add(txtTemplate);
            tabTemplate.Controls.Add(btnSaveTemplate);
            tabTemplate.Controls.Add(pnlHelp);

            tabControl.TabPages.Add(tabHome);
            tabControl.TabPages.Add(tabSettings);
            tabControl.TabPages.Add(tabTemplate);

            btnMenuHome.Click += (s, e) => { tabControl.SelectedIndex = 0; ResetMenuButtons(leftMenu, btnMenuHome); };
            btnMenuSettings.Click += (s, e) => { tabControl.SelectedIndex = 1; ResetMenuButtons(leftMenu, btnMenuSettings); };
            btnMenuTemplate.Click += (s, e) => { tabControl.SelectedIndex = 2; ResetMenuButtons(leftMenu, btnMenuTemplate); };

            btnMenuHome.BackColor = Color.FromArgb(42, 52, 65);

            this.Controls.Add(tabControl);
            this.Controls.Add(leftMenu);
            this.Controls.Add(topPanel);

            txtBotToken.Text = _botToken;
            txtChatId.Text = _chatId;
            txtTemplate.Text = _template;
        }

        private void ResetMenuButtons(Panel menuPanel, Button activeButton)
        {
            foreach (Control ctrl in menuPanel.Controls)
            {
                if (ctrl is Button btn) btn.BackColor = Color.FromArgb(24, 32, 44);
            }
            activeButton.BackColor = Color.FromArgb(42, 52, 65);
        }

        private async Task CheckForUpdatesAsync(Button button)
        {
            button.Enabled = false;
            UseWaitCursor = true;

            try
            {
                Version currentVersion = typeof(Form1).Assembly.GetName().Version ?? new Version(1, 0, 0);
                var update = await GithubUpdater.DownloadLatestAsync(currentVersion);

                if (update is null)
                {
                    MessageBox.Show("Установлена последняя версия приложения.", "Обновления", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var answer = MessageBox.Show(
                    $"Доступна версия {update.VersionTag}. Установить её сейчас? Приложение будет перезапущено.",
                    "Доступно обновление",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (answer != DialogResult.Yes)
                {
                    GithubUpdater.DeleteTemporaryFiles(update);
                    return;
                }

                GithubUpdater.StartInstaller(update, Application.ExecutablePath, AppContext.BaseDirectory, Environment.ProcessId);
                Application.Exit();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось проверить или установить обновление: {ex.Message}", "Ошибка обновления", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                button.Enabled = true;
                UseWaitCursor = false;
            }
        }

        private void btnSelectFolder_Click(object? sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Укажите папку, куда Linum сохраняет PDF-протоколы";
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    StartWatching(dialog.SelectedPath);
                }
            }
        }

        private void StartWatching(string path)
        {
            _currentWatchPath = path;

            lblCurrentPath.Text = path.Length > 45 ? $"🛰️ Патрулируем: ...{path.Substring(path.Length - 40)}" : $"🛰️ Патрулируем: {path}";
            lblCurrentPath.ForeColor = Color.FromArgb(75, 210, 120);

            LoadSentDb();
            PopulateFileList();

            try { autoRefreshTimer?.Stop(); autoRefreshTimer?.Dispose(); } catch { }
            try { queueTimer?.Stop(); queueTimer?.Dispose(); } catch { }

            autoRefreshTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            autoRefreshTimer.Tick += (s, e) => { try { PopulateFileList(); } catch { } };
            autoRefreshTimer.Start();

            queueTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            queueTimer.Tick += async (s, e) => await ProcessQueueAsync();
            queueTimer.Start();

            _ = ProcessQueueAsync();
        }

        private string GetDbPath()
        {
            return Path.Combine(_currentWatchPath!, "sent_history.json");
        }

        private void LoadSentDb()
        {
            _sentDb.Clear();
            if (string.IsNullOrEmpty(_currentWatchPath)) return;
            try
            {
                string dbPath = GetDbPath();
                if (!File.Exists(dbPath))
                {
                    SaveSentDb();
                    return;
                }

                var json = File.ReadAllText(dbPath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (loaded != null)
                {
                    foreach (var kv in loaded)
                        _sentDb[kv.Key] = kv.Value;
                }
            }
            catch (Exception ex)
            {
                LogException($"Ошибка чтения sent_history.json: {ex.Message}");
            }
        }

        private void SaveSentDb()
        {
            if (string.IsNullOrEmpty(_currentWatchPath)) return;
            try
            {
                string dbPath = GetDbPath();
                string tmpPath = dbPath + ".tmp";
                var json = JsonSerializer.Serialize(_sentDb, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, dbPath, overwrite: true);
            }
            catch (Exception ex)
            {
                LogException($"Ошибка сохранения sent_history.json: {ex.Message}");
            }
        }

        private static string ComputeFileHash(string filePath)
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash);
        }

        private void MarkFileAsSent(string fileName, string hash)
        {
            if (string.IsNullOrEmpty(_currentWatchPath) || string.IsNullOrEmpty(fileName)) return;
            _sentDb[fileName] = hash;
            SaveSentDb();

            if (lvFiles == null) return;

            if (lvFiles.InvokeRequired)
            {
                lvFiles.BeginInvoke(() => SetItemCheckedSafe(fileName, true));
            }
            else
            {
                SetItemCheckedSafe(fileName, true);
            }
        }

        private void SetItemCheckedSafe(string fileName, bool isChecked)
        {
            _isUpdatingUi = true;
            try
            {
                foreach (ListViewItem item in lvFiles.Items)
                {
                    if (string.Equals(item.Text, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        item.Checked = isChecked;
                        break;
                    }
                }
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private void PopulateFileList()
        {
            if (lvFiles == null) return;
            _isUpdatingUi = true;
            lvFiles.BeginUpdate();
            lvFiles.Items.Clear();
            largeImageList.Images.Clear();
            if (string.IsNullOrEmpty(_currentWatchPath))
            {
                lvFiles.EndUpdate();
                _isUpdatingUi = false;
                return;
            }
            try
            {
                var files = Directory.GetFiles(_currentWatchPath, "*.pdf");
                int idx = 0;
                foreach (var file in files)
                {
                    string name = Path.GetFileName(file);
                    Icon? icon = null;
                    try { icon = Icon.ExtractAssociatedIcon(file); } catch { }

                    if (icon != null) largeImageList.Images.Add(name, icon);
                    else largeImageList.Images.Add(name, SystemIcons.WinLogo);

                    var item = new ListViewItem(name, idx) { Checked = _sentDb.ContainsKey(name) };
                    lvFiles.Items.Add(item);
                    idx++;
                }
            }
            catch (Exception ex) { LogException($"Ошибка заполнения списка: {ex.Message}"); }
            finally
            {
                lvFiles.EndUpdate();
                _isUpdatingUi = false;
            }
        }

        private void LvFiles_ItemCheck(object? sender, ItemCheckEventArgs e)
        {
            if (_isUpdatingUi) return;
            if (e.Index < 0 || e.Index >= lvFiles.Items.Count) return;

            var name = lvFiles.Items[e.Index].Text;
            if (e.NewValue == CheckState.Checked)
            {
                _sentDb[name] = "MANUAL";
            }
            else
            {
                _sentDb.Remove(name);
            }
            SaveSentDb();
        }

        private async Task ProcessQueueAsync()
        {
            if (string.IsNullOrEmpty(_currentWatchPath) || !Directory.Exists(_currentWatchPath))
                return;

            if (!await _workerLock.WaitAsync(0))
                return;

            try
            {
                if (string.IsNullOrEmpty(_botToken) || _botToken.Contains("ВСТАВЬ_СЮДА") || string.IsNullOrEmpty(_chatId))
                    return;

                var files = Directory.GetFiles(_currentWatchPath, "*.pdf")
                                     .OrderBy(File.GetCreationTimeUtc)
                                     .ToArray();

                foreach (var fullPath in files)
                {
                    string fileName = Path.GetFileName(fullPath);

                    if (_sentDb.TryGetValue(fileName, out var savedHash) && savedHash == "MANUAL")
                        continue;

                    string currentHash;
                    try
                    {
                        currentHash = ComputeFileHash(fullPath);
                    }
                    catch (IOException)
                    {
                        continue;
                    }

                    if (savedHash == currentHash)
                        continue;

                    bool delivered = await ProcessAndSendProtocolAsync(fullPath);

                    if (delivered)
                    {
                        MarkFileAsSent(fileName, currentHash);
                        await Task.Delay(3500);
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                LogException($"Ошибка очереди: {ex.Message}");
            }
            finally
            {
                _workerLock.Release();
            }
        }

        private async Task<bool> ProcessAndSendProtocolAsync(string fullPath)
        {
            List<string> tempImages = new List<string>();
            try
            {
                string pdfText = ExtractTextFromPdf(fullPath);
                string telegramCaption = GenerateSmartCaption(pdfText, Path.GetFileNameWithoutExtension(fullPath));

                var settings = new MagickReadSettings { Density = new Density(300) };
                int pageCount = GetPdfPageCount(fullPath);
                int pagesToRender = Math.Min(pageCount, 5);

                string directoryPath = Path.GetDirectoryName(fullPath) ?? AppDomain.CurrentDomain.BaseDirectory;

                await Task.Run(() =>
                {
                    using (var images = new MagickImageCollection())
                    {
                        for (int i = 0; i < pagesToRender; i++)
                        {
                            images.Read($"{fullPath}[{i}]", settings);
                            string tempPng = Path.Combine(directoryPath, $"temp_page_{i}_{Guid.NewGuid()}.png");

                            images[0].Format = MagickFormat.Png;
                            images[0].Write(tempPng);
                            tempImages.Add(tempPng);
                            images.Clear();
                        }
                    }
                });

                if (tempImages.Count == 1)
                {
                    return await SendSingleImageAsync(tempImages[0], telegramCaption);
                }
                else if (tempImages.Count > 1)
                {
                    return await SendMediaGroupAsync(tempImages, telegramCaption);
                }

                return false;
            }
            catch (Exception ex)
            {
                LogException($"Ошибка обработки {Path.GetFileName(fullPath)}: {ex.Message}");
                return false;
            }
            finally
            {
                CleanTempFiles(tempImages);
            }
        }

        private string GenerateSmartCaption(string pdfText, string defaultName)
        {
            string lowerText = pdfText.ToLower();

            string docHeader = "ІНФОРМАЦІЙНИЙ ПРОТОКОЛ";
            if (lowerText.Contains("протокол по заходах") || lowerText.Contains("heat list") || lowerText.Contains("жеребкування"))
                docHeader = "СТАРТОВИЙ ПРОТОКОЛ / ЗАХОДИ";
            else if (lowerText.Contains("результати туру") || lowerText.Contains("підсумковий") || lowerText.Contains("результати змагань"))
                docHeader = "ОФІЦІЙНІ РЕЗУЛЬТАТИ ТУРУ";

            string roundInfo = "Невідомий раунд";
            if (lowerText.Contains("кваліфікація") || lowerText.Contains("1/4")) roundInfo = "Кваліфікація";
            else if (lowerText.Contains("тур надії")) roundInfo = "Тур надії";
            else if (lowerText.Contains("півфінал") || lowerText.Contains("1/2")) roundInfo = "Півфінал";
            else if (lowerText.Contains("фінал")) roundInfo = "Фінал";

            string discipline = "Акробатичний рок-н-рол";
            bool isBoogie = false;

            string[] lines = pdfText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            string rawCategoryLine = "";

            foreach (var line in lines)
            {
                string l = line.ToLower();
                if ((l.Contains("рок-н-рол") || l.Contains("бугі") || l.Contains("boogie") || l.Contains("соло"))
                    && (l.Contains("діти") || l.Contains("юнаки") || l.Contains("юніори") || l.Contains("дорослі") || l.Contains("дівчата") || l.Contains("жінки") || l.Contains("кватро") || l.Contains("клас")))
                {
                    rawCategoryLine = line.Trim();
                    break;
                }
            }

            if (string.IsNullOrEmpty(rawCategoryLine)) rawCategoryLine = defaultName;

            string categoryInfo = "Дорослі";
            string normCat = rawCategoryLine.ToLower().Replace(" ", "");

            if (normCat.Contains("бугі") || normCat.Contains("boogie"))
            {
                isBoogie = true;
                discipline = "Бугі-Вугі";
            }

            string agePrefix = "Дорослі";
            if (normCat.Contains("діти")) agePrefix = "Діти";
            else if (normCat.Contains("юнаки")) agePrefix = "Юнаки";
            else if (normCat.Contains("юніори")) agePrefix = "Юніори";

            if (isBoogie)
            {
                if (normCat.Contains("ветерани")) categoryInfo = "Ветерани";
                else if (normCat.Contains("юніори")) categoryInfo = "Юніори";
                else if (normCat.Contains("юнаки")) categoryInfo = "Юнаки";
                else if (normCat.Contains("формейшн")) categoryInfo = "Формейшн";
                else categoryInfo = "Дорослі";
            }
            else
            {
                if (normCat.Contains("формейшн") || normCat.Contains("formation"))
                {
                    if (normCat.Contains("міні") || normCat.Contains("mini"))
                    {
                        if (normCat.Contains("діти")) categoryInfo = "Міні формейшн «Діти»";
                        else if (normCat.Contains("дiвчата") || normCat.Contains("дівчата")) categoryInfo = "Міні формейшн «Дівчата»";
                        else if (normCat.Contains("жінки") || normCat.Contains("ladies")) categoryInfo = "Міні формейшн «Жінки»";
                        else categoryInfo = "Міні формейшн";
                    }
                    else
                    {
                        if (normCat.Contains("дiвчатаюніори") || normCat.Contains("дівчатаюніори")) categoryInfo = "Формейшн Дівчата-Юніори";
                        else if (normCat.Contains("дiвчата") || normCat.Contains("дівчата")) categoryInfo = "Formation «Дівчата»";
                        else if (normCat.Contains("юніори")) categoryInfo = "Формейшн «Юніори»";
                        else if (normCat.Contains("жінки") || normCat.Contains("ladies")) categoryInfo = "Формейшн «Жінки»";
                        else if (normCat.Contains("основнийклас")) categoryInfo = "Формейшн «Основний клас»";
                        else categoryInfo = "Формейшн";
                    }
                }
                else if (normCat.Contains("кватро") || normCat.Contains("quatro")) categoryInfo = "Формейшн «Кватро»";
                else if (normCat.Contains("соло") || normCat.Contains("ds") || normCat.Contains("s"))
                {
                    categoryInfo = (normCat.Contains("ds") || normCat.Contains("дебют")) ? $"{agePrefix} DS" : $"{agePrefix} S";
                }
                else if (normCat.Contains("дует") || normCat.Contains("dd"))
                {
                    categoryInfo = $"{agePrefix} DD";
                }
                else if (normCat.Contains("bclass") || normCat.Contains("contactstyle")) categoryInfo = "B class";
                else if (normCat.Contains("aclass") || normCat.Contains("freestyle")) categoryInfo = "A class";
                else if (normCat.Contains("дебют") || normCat.Contains("d")) categoryInfo = $"{agePrefix} D";
                else if (normCat.Contains("н") || normCat.Contains("n")) categoryInfo = $"{agePrefix} N";
                else categoryInfo = agePrefix;
            }

            string currentYear = DateTime.Now.Year.ToString();
            string headerEmoji = docHeader.Contains("СТАРТОВИЙ") ? "⏱️" : "🏆";

            string finalCaption = _template
                .Replace("{HEADER}", docHeader)
                .Replace("{ROUND}", roundInfo)
                .Replace("{DISCIPLINE}", discipline)
                .Replace("{CATEGORY}", categoryInfo)
                .Replace("{YEAR}", currentYear)
                .Replace("{EMOJI}", headerEmoji);

            return finalCaption;
        }

        private string ExtractTextFromPdf(string pdfPath)
        {
            try
            {
                using (var pdfReader = new PdfReader(pdfPath))
                using (var pdfDoc = new PdfDocument(pdfReader))
                {
                    if (pdfDoc.GetNumberOfPages() > 0)
                        return PdfTextExtractor.GetTextFromPage(pdfDoc.GetPage(1));
                }
            }
            catch (Exception ex) { LogException($"Ошибка парсинга PDF: {ex.Message}"); }
            return "";
        }

        private int GetPdfPageCount(string pdfPath)
        {
            try
            {
                using (var pdfReader = new PdfReader(pdfPath))
                using (var pdfDoc = new PdfDocument(pdfReader))
                    return pdfDoc.GetNumberOfPages();
            }
            catch { return 1; }
        }

        private async Task<bool> IsTelegramAcceptedAsync(HttpResponseMessage response)
        {
            string body = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.GetBoolean())
                        return true;
                }
                catch { }
            }

            if ((int)response.StatusCode == 429)
            {
                int waitSec = 10;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("parameters", out var p) &&
                        p.TryGetProperty("retry_after", out var r))
                        waitSec = r.GetInt32() + 2;
                }
                catch { }

                LogException($"Лимит Telegram 429, пауза {waitSec} сек...");
                await Task.Delay(TimeSpan.FromSeconds(waitSec));
                return false;
            }

            LogException($"Ошибка ответа Telegram ({(int)response.StatusCode}): {body}");
            return false;
        }

        private async Task<bool> SendSingleImageAsync(string imagePath, string caption)
        {
            string url = $"https://api.telegram.org/bot{_botToken}/sendPhoto";
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new StringContent(_chatId), "chat_id");
                form.Add(new StringContent(caption), "caption");
                form.Add(new StringContent("HTML"), "parse_mode");

                using (var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read))
                {
                    form.Add(new StreamContent(fs), "photo", Path.GetFileName(imagePath));
                    using var response = await _httpClient.PostAsync(url, form);
                    return await IsTelegramAcceptedAsync(response);
                }
            }
        }

        private async Task<bool> SendMediaGroupAsync(List<string> imagePaths, string caption)
        {
            string url = $"https://api.telegram.org/bot{_botToken}/sendMediaGroup";
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new StringContent(_chatId), "chat_id");

                var mediaList = new List<object>();
                for (int i = 0; i < imagePaths.Count; i++)
                {
                    mediaList.Add(new
                    {
                        type = "photo",
                        media = $"attach://photo_{i}",
                        caption = (i == 0) ? caption : "",
                        parse_mode = (i == 0) ? "HTML" : ""
                    });
                }

                string mediaJson = JsonSerializer.Serialize(mediaList);
                form.Add(new StringContent(mediaJson), "media");

                List<FileStream> streams = new List<FileStream>();
                try
                {
                    for (int i = 0; i < imagePaths.Count; i++)
                    {
                        var fs = new FileStream(imagePaths[i], FileMode.Open, FileAccess.Read);
                        streams.Add(fs);
                        form.Add(new StreamContent(fs), $"photo_{i}", Path.GetFileName(imagePaths[i]));
                    }

                    using var response = await _httpClient.PostAsync(url, form);
                    return await IsTelegramAcceptedAsync(response);
                }
                finally
                {
                    foreach (var stream in streams) { stream.Close(); stream.Dispose(); }
                }
            }
        }

        private void CleanTempFiles(List<string> filePaths)
        {
            foreach (var path in filePaths)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        private void LogException(string message)
        {
            try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error_log.txt"), $"[{DateTime.Now}] {message}\n"); } catch { }
        }

        private void InitializeTrayIcon()
        {
            trayIcon = new NotifyIcon { Text = "UFARR Protocol Watcher", Visible = true };
            this.Load += (s, e) => { if (this.Icon != null) trayIcon.Icon = this.Icon; };
            trayIcon.Click += (s, e) => { this.Show(); this.WindowState = FormWindowState.Normal; };
            this.Resize += (s, e) => { if (this.WindowState == FormWindowState.Minimized) this.Hide(); };
        }
    }
}