// Звонилка для Windows: та же звонилка с сайта, но в своём окне (WebView2 — движок Edge, встроенный в Windows).
// Крестик убирает её в трей — она остаётся на связи и всплывает при входящем звонке; запускается вместе
// с Windows; компьютер не засыпает во время звонка; удалённая помощь работает без отдельного помощника.
//
// Первый запуск устанавливает программу в %LOCALAPPDATA%\Zvonilka (без прав администратора), кладёт
// ярлыки на рабочий стол и в меню «Пуск». Новая версия ставится так же — просто запустить её.
//
// Сборка (компилятор есть в Windows, библиотеки WebView2 — из пакета Microsoft.Web.WebView2):
//   csc /target:winexe /win32icon:../helper/icon.ico /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll
//       /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:Microsoft.CSharp.dll /resource:<каждая библиотека>
//       /resource:index.html,page.html ZvonilkaDesktop.cs RemoteInput.cs LocalHelper.cs HelpWindows.cs   (build.sh)
// (встроенная копия страницы — на случай, если сайт недоступен). Библиотеки — 1.0.1518.46, последние для Windows 7 и 8.
// Для проверки: --portable (не устанавливать), --dev (отдельная копия со своими данными, страницей можно
// управлять через порт отладки 9333; с --site-down — будто сайт недоступен), --url=адрес, --selftest --dry
// --log=путь, --tray (запуск в трей); с --dev ещё --args=ключи движка, --no-web (будто WebView2 нет), --no-show (окон не показывать).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

// Сведения о программе в свойствах файла: без них Windows и антивирусы относятся к файлу подозрительнее.
[assembly: AssemblyTitle("Звонилка")]
[assembly: AssemblyDescription("Звонилка — звонки и переписка с родными")]
[assembly: AssemblyProduct("Звонилка")]
[assembly: AssemblyCompany("Mikhail Zhuravlev")]
[assembly: AssemblyCopyright("Mikhail Zhuravlev")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

static class Program
{
    public const string Home = "https://valiant22assault-hue.github.io/zvonilka/";
    // --dev: отдельная копия для проверки — свои данные, настройки и окно, установленной Звонилке не мешает.
    public static string Name = "Zvonilka";
    public static bool Dev, SiteDown;
    public static string ExtraArgs = "";
    public static bool NoWeb, NoShow;      // только для проверки
    public const string Version = "1.2";
    public static string PassArgs = "";    // ключи проверки — передаются и обновлённой копии
    public static string StartError;       // почему не запустилось своё окно (уйдёт в журнал)
    public static string AppDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name); } }
    public static string InstalledExe { get { return Path.Combine(AppDir, "Zvonilka.exe"); } }
    static string OpenFile { get { return Path.Combine(AppDir, "open.txt"); } }
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string logPath;

    [STAThread]
    static void Main(string[] args)
    {
        bool portable = false, tray = false, selftest = false, help = false, update = false;
        string url = Home, open = null;
        foreach (string a in args)
        {
            if (Dev && a != "--update" && a != "--tray") PassArgs += " \"" + a + "\"";
            if (a == "--portable") portable = true;
            else if (a == "--update") update = true;   // нас скачала и запустила прежняя версия
            else if (a.StartsWith("--upd=") && Dev) AutoUpdate.Base = a.Substring(6);
            else if (a == "--tray") tray = true;
            else if (a == "--selftest") selftest = true;
            else if (a == "--dev") { Name = "Zvonilka.Dev"; portable = Dev = true; PassArgs = " --dev"; }
            else if (a == "--site-down" && Dev) SiteDown = true;   // проверка: будто сайт заблокирован
            else if (a == "--dry") RemoteInput.Dry = true;   // удалённая помощь только записывается
            else if (a.StartsWith("--url=")) url = a.Substring(6);
            else if (a.StartsWith("--log=")) logPath = a.Substring(6);
            else if (a == "--no-web" && Dev) NoWeb = true;
            else if (a == "--no-show" && Dev) NoShow = true;
            else if (a.StartsWith("--setup=") && Dev) RuntimeSetup.Url = a.Substring(8);
            // Браузер просит включить программу, чтобы собеседник мог управлять: окно не нужно, хватит значка.
            else if (a.StartsWith("zvonilka:help", StringComparison.OrdinalIgnoreCase)) tray = help = true;
            else if (a.StartsWith("--args=") && Dev) ExtraArgs = " " + a.Substring(7);   // проверка: ещё ключи для движка
            else if (a.StartsWith("zvonilka:", StringComparison.OrdinalIgnoreCase)) open = HashOf(a);
        }
        RemoteInput.Log = Log;
        DpiAware();
        // GitHub принимает только TLS 1.2 и новее, а без этой строки .NET может предложить старый.
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        if (update || (!portable && !SamePath(Application.ExecutablePath, InstalledExe)))
        {
            Install(open, update, tray);
            return;
        }
        if (!Dev) RegisterLinks();
        bool first;
        Mutex single = new Mutex(true, @"Local\" + Name + ".Desktop", out first);
        if (!first)
        {
            // Уже запущена — показываем её окно (и передаём ссылку, если открыли по ней).
            if (help) return;
            if (open != null) try { File.WriteAllText(OpenFile, open); } catch { }
            try { EventWaitHandle.OpenExisting(@"Local\" + Name + ".Show").Set(); } catch { }
            return;
        }
        // Обновление скачалось в прошлый раз — ставим до того, как откроется окно.
        if (SamePath(Application.ExecutablePath, InstalledExe) && AutoUpdate.Ready())
        {
            if (open != null) try { File.WriteAllText(OpenFile, open); } catch { }
            single.ReleaseMutex();
            single.Close();
            if (AutoUpdate.Apply(tray && open == null)) return;
            single = new Mutex(true, @"Local\" + Name + ".Desktop", out first);
        }
        Run(url, tray && open == null, selftest, open);
        GC.KeepAlive(single);
    }

    // Отдельный метод: типы WebView2 загружаются только здесь — установщику они не нужны.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string url, bool tray, bool selftest, string open)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(url, tray, selftest, open));
    }

    // ---------- ссылки zvonilka: из браузера ----------
    // На странице приглашения в браузере есть кнопка «Открыть в программе»: zvonilka:add/<код> и zvonilka:link/<код>
    // (связать браузер и программу). Windows запускает программу с этой ссылкой, а та открывает её на своей странице.

    public static string HashOf(string link)
    {
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(link ?? "",
            @"^zvonilka:(?://)?(add|link)/([A-Za-z0-9_.\-]{20,300})/?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? "#" + m.Groups[1].Value.ToLowerInvariant() + "=" + m.Groups[2].Value : null;
    }

    public static string TakeOpened()
    {
        try
        {
            if (!File.Exists(OpenFile)) return null;
            string s = File.ReadAllText(OpenFile).Trim();
            File.Delete(OpenFile);
            return s;
        }
        catch { return null; }
    }

    // Без прав администратора: только для этого пользователя.
    static void RegisterLinks()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\zvonilka"))
            {
                k.SetValue("", "URL:Звонилка");
                k.SetValue("URL Protocol", "");
                using (RegistryKey icon = k.CreateSubKey("DefaultIcon")) icon.SetValue("", "\"" + InstalledExe + "\",0");
                using (RegistryKey cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", "\"" + InstalledExe + "\" \"%1\"");
            }
        }
        catch (Exception e) { Log("ссылки zvonilka: " + e.Message); }
    }

    // ---------- установка ----------

    // quiet — обновление: без ярлыков и окон, и открыться так же, как было (в трее или с окном).
    static void Install(string open, bool quiet, bool tray)
    {
        try
        {
            Directory.CreateDirectory(AppDir);
            // Запущена прежняя версия — просим её закрыться, чтобы заменить файл.
            try
            {
                EventWaitHandle.OpenExisting(@"Local\" + Name + ".Quit").Set();
                Thread.Sleep(2000);
            }
            catch { }
            for (int i = 0; ; i++)
            {
                try { File.Copy(Application.ExecutablePath, InstalledExe, true); break; }
                catch (IOException) { if (i >= 10) throw; Thread.Sleep(500); }
            }
            // Скачанная прежней версией страница могла быть старше встроенной в новую.
            try { File.Delete(Path.Combine(AppDir, "page.html")); } catch { }
            foreach (string name in new[] { "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll" })
                Extract(name, name);
            Extract("WebView2Loader." + Arch() + ".dll", "WebView2Loader.dll");
            if (quiet)
            {
                Log("обновлено до " + Version);
                Process.Start(InstalledExe, (tray ? "--tray" : "") + PassArgs);
                return;
            }
            Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Звонилка.lnk"));
            Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Звонилка.lnk"));
            // Запуск вместе с Windows — по умолчанию; если его выключили в меню значка, не включаем снова.
            if (Setting("autostartChosen") == null) SetAutostart(true);
            RegisterLinks();
            if (open != null) File.WriteAllText(OpenFile, open);   // установленная копия откроет ссылку сама
            Process.Start(InstalledExe);
        }
        catch (Exception e)
        {
            if (quiet)   // прежняя программа осталась — просто открываем её снова
            {
                Log("обновление не встало: " + e.Message);
                try { Process.Start(InstalledExe, "--tray" + PassArgs); } catch { }
                return;
            }
            MessageBox.Show("Не получилось установить Звонилку: " + e.Message, "Звонилка", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static void Extract(string resource, string fileName)
    {
        using (Stream s = typeof(Program).Assembly.GetManifestResourceStream(resource))
        {
            if (s == null) throw new FileNotFoundException("нет файла " + resource + " внутри программы");
            using (FileStream f = File.Create(Path.Combine(AppDir, fileName))) s.CopyTo(f);
        }
    }

    static string Arch()
    {
        string a = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
        return a.Equals("ARM64", StringComparison.OrdinalIgnoreCase) ? "arm64" : Environment.Is64BitProcess ? "x64" : "x86";
    }

    static void Shortcut(string path)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = InstalledExe;
            link.WorkingDirectory = AppDir;
            link.IconLocation = InstalledExe + ",0";
            link.Description = "Звонилка — звонки и переписка с родными";
            link.Save();
        }
        catch (Exception e) { Log("ярлык: " + e.Message); }
    }

    public static bool Autostart()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue(Name) != null;
    }

    public static void SetAutostart(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue(Name, "\"" + InstalledExe + "\" --tray");
            else k.DeleteValue(Name, false);
        }
        SetSetting("autostartChosen", "1");
    }

    public static string Setting(string name)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\" + Name))
            return k == null ? null : k.GetValue(name) as string;
    }

    public static void SetSetting(string name, string value)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\" + Name)) k.SetValue(name, value);
    }

    public static bool SamePath(string a, string b)
    {
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }

    // «Windows 7 SP1 (7601), 64 бит» — для журнала звонков: на старых Windows многое устроено иначе.
    public static string Os()
    {
        string name = "Windows";
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                int b;
                int.TryParse(k.GetValue("CurrentBuildNumber") as string, out b);
                name = b >= 22000 ? "Windows 11" : b >= 10240 ? "Windows 10" : b >= 9600 ? "Windows 8.1" : b >= 9200 ? "Windows 8"
                     : b >= 7601 ? "Windows 7 SP1" : b >= 7600 ? "Windows 7" : "Windows старая";
                name += " (" + b + ")";
            }
        }
        catch { }
        return name + (Environment.Is64BitOperatingSystem ? ", 64 бит" : ", 32 бит");
    }

    // Своё окно не запустилось — сообщаем в журнал звонков на сервере: версия Windows и текст ошибки, больше ничего.
    public static void ReportStart(string reason)
    {
        Log("своё окно не работает: " + reason);
        if (Dev) return;
        ThreadPool.QueueUserWorkItem(x =>
        {
            try
            {
                Dictionary<string, object> r = new Dictionary<string, object>();
                r["kind"] = "desk";
                r["v"] = "программа " + Version;
                r["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
                r["me"] = r["peer"] = r["callId"] = r["role"] = r["q"] = r["path"] = r["err"] = "";
                r["dev"] = "программа";
                r["ua"] = Os() + ", .NET " + Environment.Version;
                r["reason"] = reason.Length > 600 ? reason.Substring(0, 600) : reason;
                r["dur"] = 0;
                r["rows"] = null;
                r["ev"] = r["relays"] = new string[0];
                using (WebClient w = new WebClient())
                {
                    w.Headers["Content-Type"] = "text/plain";
                    w.UploadData("https://94-159-96-240.sslip.io/diag", Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(r)));
                }
            }
            catch (Exception e) { Log("журнал: " + e.Message); }
        });
    }

    public static void Log(string s)
    {
        if (logPath == null) return;
        try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n", Encoding.UTF8); }
        catch { }
    }

    // Чёткий текст на экранах с увеличением: иначе Windows растягивает окно картинкой и оно мылится.
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static void DpiAware()
    {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
        try { SetProcessDPIAware(); } catch { }
    }
}

class MainForm : Form
{
    readonly string startUrl, origin;
    readonly bool selftest;
    readonly WebView2 web = new WebView2();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ToolStripMenuItem autostartItem = new ToolStripMenuItem("Запускать вместе с Windows");
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly CaptionBar caption;
    readonly float scale;
    CoreWebView2Controller controller;
    CoreWebView2Environment env;
    string pendingOpen;   // ссылка zvonilka:, которую откроем, когда загрузится страница
    bool allowShow, quitting, keepNormalSize, pageReady;
    bool browserMode;          // своё окно не запустилось: звонилка открывается в браузере, отсюда — только управление
    readonly bool startedInTray;
    ControlBar bar;            // плашка «Вашим компьютером управляет…»; не null — управление идёт
    bool controlFromPage;      // управляют через это окно (иначе — через браузер)
    readonly System.Windows.Forms.Timer cursorTimer = new System.Windows.Forms.Timer();
    Point cursorSent = new Point(-1, -1);
    int cursorSame;
    LocalHelper helper;
    bool inCall, updateReady, updateBusy;
    DateTime updateChecked = DateTime.UtcNow;
    readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
    Size normalSize;

    int Px(double v) { return (int)Math.Round(v * scale); }

    public MainForm(string url, bool startInTray, bool selftest, string link)
    {
        pendingOpen = link ?? Program.TakeOpened();   // программу запустили ссылкой zvonilka: (или установщик передал её)
        startUrl = url;
        origin = new Uri(url).GetLeftPart(UriPartial.Authority);
        this.selftest = selftest;
        allowShow = !startInTray;
        startedInTray = startInTray;

        Text = "Звонилка";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BackColor = CaptionBar.Back;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        MinimumSize = new Size(Px(360), Px(480));
        // Как окно приложения из Chrome: открывается там же и такого же размера, как его оставили.
        StartPosition = FormStartPosition.Manual;
        bool maximized;
        Rectangle saved = SavedBounds(out maximized);
        Bounds = saved.IsEmpty ? DefaultBounds() : saved;
        normalSize = Size;
        if (maximized) WindowState = FormWindowState.Maximized;
        Resize += (s, e) => TrackNormalSize();

        caption = new CaptionBar(this, scale);
        web.Dock = DockStyle.Fill;
        web.DefaultBackgroundColor = BackColor;
        Controls.Add(caption);
        Controls.Add(web);
        web.BringToFront();   // заголовок сверху, страница — на всё остальное
        Activated += (s, e) => caption.Invalidate();
        Deactivate += (s, e) => caption.Invalidate();
        Resize += (s, e) => caption.Invalidate();
        // Страница должна знать, что окно спрятано или свёрнуто: тогда новое сообщение — непрочитанное и с уведомлением.
        VisibleChanged += (s, e) => SyncVisible();
        Resize += (s, e) => SyncVisible();

        ContextMenuStrip menu = new ContextMenuStrip();
        ToolStripMenuItem open = new ToolStripMenuItem("Открыть Звонилку", null, (s, e) => ShowApp());
        open.Font = new Font(open.Font, FontStyle.Bold);
        autostartItem.CheckOnClick = true;
        autostartItem.Checked = Program.Autostart();
        autostartItem.CheckedChanged += (s, e) => Program.SetAutostart(autostartItem.Checked);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(autostartItem);
        menu.Items.Add(new ToolStripMenuItem("Выход", null, (s, e) => Quit()));
        tray.Icon = Icon;
        tray.Text = "Звонилка";
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowApp(); };
        tray.BalloonTipClicked += (s, e) => ShowApp();

        FormClosing += OnClosing;
        // Повторный запуск показывает это окно, новая версия при установке просит его закрыться.
        Signal(@"Local\" + Program.Name + ".Show", () =>
        {
            string opened = Program.TakeOpened();
            if (opened == null || !browserMode) ShowApp();
            OpenLink(opened);
        });
        Signal(@"Local\" + Program.Name + ".Quit", Quit);

        updateTimer.Interval = Program.Dev ? 2000 : 60000;
        updateTimer.Tick += (s, e) => CheckUpdate();
        if (Program.SamePath(Application.ExecutablePath, Program.InstalledExe))
        {
            updateTimer.Start();
            updateChecked = DateTime.MinValue;
        }
        cursorTimer.Interval = 40;
        cursorTimer.Tick += (s, e) => SendCursor();
        List<string> origins = new List<string> { new Uri(Program.Home).GetLeftPart(UriPartial.Authority) };
        if (Program.Dev) origins.Add(origin);
        helper = new LocalHelper(origins.ToArray(),
            name => Ui(() => BeginControl(name, false)), () => Ui(() => { if (!controlFromPage) EndControl(false); }));

        var unused = web.Handle;   // окно может быть скрыто (запуск в трей), а WebView2 нужен готовый элемент
        BeginInvoke((Action)StartWeb);
    }

    void Ui(Action action)
    {
        try { BeginInvoke(action); } catch { }
    }

    void Signal(string name, Action action)
    {
        EventWaitHandle ev = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        ThreadPool.RegisterWaitForSingleObject(ev, (state, timedOut) =>
        {
            try { BeginInvoke(action); } catch { }
        }, null, -1, false);
    }

    // Запуск в трей: окно не показываем, пока не попросят.
    protected override void SetVisibleCore(bool value)
    {
        if (!allowShow || browserMode)
        {
            value = false;
            if (!IsHandleCreated) CreateHandle();
        }
        base.SetVisibleCore(value);
    }

    // Своё окно. Нет компонента WebView2 — ставим его; не вышло (старая Windows, нет интернета) — звонилка
    // открывается в браузере, а программа остаётся у часов и помогает с управлением.
    async void StartWeb()
    {
        string failed = null;
        for (int attempt = 0; ; attempt++)
        {
            bool missing = false;
            try
            {
                if (Program.NoWeb) throw new WebView2RuntimeNotFoundException("проверка");
                await CreateWeb();
                break;
            }
            catch (WebView2RuntimeNotFoundException e) { missing = true; failed = "нет WebView2: " + e.Message; }
            catch (Exception e) { failed = e.ToString(); }
            // Вместе с Windows запускаемся молча: установка и окна — только когда программу открыл человек.
            if (missing && attempt == 0 && !startedInTray && await RuntimeSetup.Install(scale)) continue;
            UseBrowser(failed + (Program.StartError == null ? "" : "; " + Program.StartError));
            return;
        }
        SetupWeb();
    }

    async Task CreateWeb()
    {
        // Без притормаживания в фоне: звонилка в трее должна оставаться на связи и звонить
        // (и звонить вслух, даже если после запуска с Windows в окно ещё ни разу не нажимали).
        // Показ экрана — сразу весь экран, без окна выбора: разрешение спрашивает сама звонилка
        // (use-fake-ui отвечает движку «разрешено» вместо человека; чужих страниц в этом окне не бывает).
        CoreWebView2EnvironmentOptions opts = new CoreWebView2EnvironmentOptions(
            "--autoplay-policy=no-user-gesture-required --use-fake-ui-for-media-stream " +
            "--disable-background-timer-throttling --disable-renderer-backgrounding " +
            "--disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion,IntensiveWakeUpThrottling" +
            (Program.Dev ? " --remote-debugging-port=9333" : "") + Program.ExtraArgs);   // проверочная копия: управлять страницей из теста
        opts.Language = "ru";
        env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.AppDir, "Data"), opts);
        await web.EnsureCoreWebView2Async(env);
    }

    // Показ экрана без окна выбора проверен на движках 109 (последний для Windows 7 и 8) и 158; на более старых
    // окно выбора может открыться — тогда страница подскажет, что нажать.
    int EngineVersion()
    {
        int v;
        return int.TryParse((env.BrowserVersionString ?? "").Split('.')[0], out v) ? v : 0;
    }

    void UseBrowser(string reason)
    {
        browserMode = true;
        Program.ReportStart(reason);
        Hide();
        if (startedInTray && pendingOpen == null) return;   // вместе с Windows — просто значок у часов
        string h = pendingOpen;
        pendingOpen = null;
        OpenExternal(BrowserPage(h));
        Balloon("Звонилка открыта в браузере", "Значок у часов оставьте: с ним можно будет помочь вам с компьютером.");
    }

    // ?nodesk — чтобы страница приглашения не предлагала снова «Открыть в программе».
    string BrowserPage(string hash)
    {
        return startUrl.Split('#', '?')[0] + "?nodesk" + (hash ?? "");
    }

    async void SetupWeb()
    {
        // Элемент WinForms не говорит странице, что окно спрятано в трей, — делаем это сами через его CoreWebView2Controller.
        FieldInfo field = typeof(WebView2).GetField("_coreWebView2Controller", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field != null) controller = field.GetValue(web) as CoreWebView2Controller;
        SyncVisible();
        CoreWebView2 core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.PermissionRequested += (s, e) =>
        {
            // Микрофон, камера, показ экрана — только самой звонилке.
            e.State = Ours(e.Uri) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };
        core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationStarting += (s, e) =>
        {
            if (Ours(e.Uri) || e.Uri.StartsWith("about:")) return;
            e.Cancel = true;   // чужие ссылки из переписки — в обычном браузере, звонилка остаётся на месте
            OpenExternal(e.Uri);
        };
        core.WebMessageReceived += OnMessage;
        // Что умеет эта программа: страница с сайта работает и в прежних версиях.
        await core.AddScriptToExecuteOnDocumentCreatedAsync("window.zvDeskInfo = " + json.Serialize(new Dictionary<string, object> {
            { "v", Program.Version }, { "os", Program.Os() }, { "web", env.BrowserVersionString }, { "autoScreen", EngineVersion() >= 109 }, { "bar", true } }));
        core.ProcessFailed += (s, e) =>
        {
            Program.Log("сбой страницы: " + e.ProcessFailedKind);
            BeginInvoke((Action)(() => { try { web.Reload(); } catch { } }));
        };
        core.NavigationCompleted += (s, e) =>
        {
            pageReady = e.IsSuccess;
            if (pageReady && pendingOpen != null) { string h = pendingOpen; pendingOpen = null; OpenLink(h); }
        };
        if (selftest) core.NavigationCompleted += (s, e) => SelfTest();
        core.AddWebResourceRequestedFilter(startUrl.Split('#', '?')[0] + "*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += OnPageRequested;
        web.Source = new Uri(Fresh(startUrl));
    }

    // ---------- страница: с сайта, а если он недоступен — своя копия ----------
    // Сайт могут заблокировать, или интернета нет при запуске. Тогда показываем последнюю страницу, которую
    // удалось скачать (page.html рядом с программой), или встроенную в программу. Адрес тот же, поэтому
    // контакты и переписка на месте, а звонки и сообщения идут через реле — сайт для них не нужен.

    static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    static string SavedPage { get { return Path.Combine(Program.AppDir, "page.html"); } }
    const string PageMarker = "window.zvDesk";   // страница умеет работать с программой (как проверка в приложении для Android)

    async void OnPageRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.Request.Method != "GET") return;
        CoreWebView2Deferral deferral = e.GetDeferral();
        try
        {
            string html = await FetchPage(e.Request.Uri);
            if (html != null)
            {
                try { File.WriteAllText(SavedPage, html, Encoding.UTF8); } catch { }
            }
            else
            {
                html = OwnPage();
                Program.Log("сайт недоступен — своя копия страницы");
            }
            if (html == null) return;   // пусть браузер сам покажет ошибку
            e.Response = env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        }
        catch (Exception ex) { Program.Log("страница: " + ex.Message); }
        finally { deferral.Complete(); }
    }

    static async Task<string> FetchPage(string uri)
    {
        if (Program.SiteDown) return null;
        try
        {
            using (HttpResponseMessage r = await http.GetAsync(uri))
            {
                if (!r.IsSuccessStatusCode) { Program.Log("сайт: " + (int)r.StatusCode); return null; }
                string html = Encoding.UTF8.GetString(await r.Content.ReadAsByteArrayAsync());
                return html.Contains(PageMarker) ? html : null;
            }
        }
        catch (Exception ex)
        {
            Program.Log("сайт: " + (ex.InnerException ?? ex).Message);
            return null;
        }
    }

    static string OwnPage()
    {
        try
        {
            if (File.Exists(SavedPage))
            {
                string saved = File.ReadAllText(SavedPage, Encoding.UTF8);
                if (saved.Contains(PageMarker)) return saved;
            }
        }
        catch { }
        using (Stream s = typeof(Program).Assembly.GetManifestResourceStream("page.html"))
        {
            if (s == null) return null;
            using (StreamReader r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }
    }

    // Без метки в адресе сайт GitHub ещё минут десять после обновления отдаёт сохранённую копию страницы,
    // а программа запускается редко — пусть берёт новую версию сразу.
    static string Fresh(string url)
    {
        string[] parts = url.Split(new[] { '#' }, 2);
        string u = parts[0] + (parts[0].Contains("?") ? "&" : "?") + "v=" + DateTime.UtcNow.Ticks.ToString("x");
        return parts.Length > 1 ? u + "#" + parts[1] : u;
    }

    // Ссылка zvonilka: из браузера — открываем её на странице (приглашение или связка с браузером).
    void OpenLink(string hash)
    {
        if (hash == null || !System.Text.RegularExpressions.Regex.IsMatch(hash, @"^#(add|link)=[A-Za-z0-9_.\-]{20,300}$")) return;
        if (browserMode) { OpenExternal(BrowserPage(hash)); return; }
        ShowApp();
        if (!pageReady) { pendingOpen = hash; return; }
        Program.Log("ссылка: " + hash.Substring(0, Math.Min(10, hash.Length)) + "…");
        web.CoreWebView2.ExecuteScriptAsync("window.zvDesk && zvDesk.open(" + json.Serialize(hash) + ")");
    }

    bool Ours(string uri)
    {
        return uri != null && (uri == origin || uri.StartsWith(origin + "/", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- сообщения от страницы ----------

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Ours(e.Source)) return;
        Dictionary<string, object> d;
        try { d = json.DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>; }
        catch { return; }
        if (d == null) return;
        string t = Get(d, "t"), name = Get(d, "name");
        switch (t)
        {
            case "ring":      // входящий звонок — окно на передний план
                ShowApp();
                Flash(true);
                Balloon(name + " звонит", "Откройте Звонилку, чтобы ответить.");
                break;
            case "ringEnd":
                Flash(false);
                break;
            case "missed":
                Balloon("Пропущенный звонок", name);
                break;
            case "msg":
                if (!Visible || !ContainsFocus) Balloon("Сообщение от " + name, Get(d, "text"));
                break;
            case "call":      // во время разговора компьютер не засыпает
                bool on = d.ContainsKey("on") && d["on"] is bool && (bool)d["on"];
                inCall = on;
                SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
                break;
            case "ctlAsk":    // собеседник просит управлять — вопрос должен быть на виду
                ShowApp();
                Flash(true);
                break;
            case "ctlOn":     // разрешили: плашка «Остановить» поверх всех окон, а звонилка сворачивается, чтобы не мешать
                Flash(false);
                BeginControl(name, true);
                WindowState = FormWindowState.Minimized;
                break;
            case "input":     // удалённая помощь: собеседник управляет мышью и клавиатурой
                if (bar == null) BeginControl(name, true);   // страница прежней версии не предупреждает
                RemoteInput.Handle(d.ContainsKey("e") ? d["e"] as object[] : null);
                break;
            case "inputStop":
                if (controlFromPage) EndControl(false);
                Flash(false);
                break;
            case "screen":    // экран показывают: движок не рисует на нём стрелку мыши, поэтому передаём, где она
                cursorSent = new Point(-1, -1);
                cursorTimer.Enabled = d.ContainsKey("on") && d["on"] is bool && (bool)d["on"];
                break;
            case "devStop":   // только проверка: нажать «Остановить» на плашке, сохранить её картинку
                if (!Program.Dev || bar == null) break;
                using (Bitmap b = new Bitmap(bar.Width, bar.Height))
                {
                    bar.DrawToBitmap(b, new Rectangle(Point.Empty, bar.Size));
                    b.Save(Path.Combine(Program.AppDir, "bar.png"));
                }
                EndControl(true);
                break;
            case "browser":   // связать с браузером: та же страница с сайта, но в браузере по умолчанию
                string hash = Get(d, "hash");
                if (!System.Text.RegularExpressions.Regex.IsMatch(hash, @"^#link=[A-Za-z0-9_.\-]{20,300}$")) break;
                string page = startUrl.Split('#')[0] + hash;
                Program.Log("открыть в браузере: " + page.Substring(0, Math.Min(40, page.Length)) + "…");
                OpenExternal(page);
                break;
        }
    }

    // ---------- обновление программы ----------
    // Проверяем раз в три часа. Ставим, когда окно спрятано или свёрнуто, нет звонка и страница ничем не занята;
    // если такого момента не было — при следующем запуске (см. Program.Main).
    async void CheckUpdate()
    {
        if (updateBusy || quitting) return;
        updateBusy = true;
        try
        {
            if (!updateReady && DateTime.UtcNow - updateChecked > TimeSpan.FromHours(3))
            {
                updateChecked = DateTime.UtcNow;
                updateReady = await Task.Run(() => AutoUpdate.Fetch());
            }
            if (!updateReady || inCall || bar != null || (Visible && WindowState != FormWindowState.Minimized)) return;
            if (!browserMode)
            {
                if (web.CoreWebView2 == null) return;
                if (await web.CoreWebView2.ExecuteScriptAsync("!!(window.zvDesk && zvDesk.busy && zvDesk.busy())") == "true") return;
            }
            updateReady = false;
            AutoUpdate.Apply(!Visible);
        }
        catch (Exception e) { Program.Log("обновление: " + e.Message); }
        finally { updateBusy = false; }
    }

    // ---------- удалённая помощь ----------

    void BeginControl(string name, bool fromPage)
    {
        if (bar == null)
        {
            Program.Log("управление началось" + (fromPage ? "" : " (из браузера)"));
            controlFromPage = fromPage;
            RemoteInput.Area = fromPage ? SharedScreen() : Rectangle.Empty;
            bar = new ControlBar(scale, () => EndControl(true));
            bar.SetName(name);
            if (!Program.NoShow) bar.Show();
            SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        }
        else if (!string.IsNullOrEmpty(name)) bar.SetName(name);
    }

    // byUser — здесь нажали «Остановить»: сразу перестаём нажимать и говорим странице, чтобы узнал и собеседник.
    void EndControl(bool byUser)
    {
        if (bar == null) return;
        Program.Log("управление закончилось" + (byUser ? " (остановили здесь)" : ""));
        ControlBar old = bar;
        bar = null;
        RemoteInput.ReleaseAll();
        bool page = controlFromPage;
        controlFromPage = false;
        old.Close();
        old.Dispose();
        if (!page) { SetThreadExecutionState(ES_CONTINUOUS); if (byUser) helper.Stop(); return; }
        if (byUser) try { var unused = web.CoreWebView2.ExecuteScriptAsync("window.zvDesk && zvDesk.ctlStop && zvDesk.ctlStop()"); } catch { }
        if (allowShow) ShowApp();   // звонок продолжается — возвращаем его на экран
    }

    // Движок показывает монитор DISPLAY1; обычно он и есть основной (или единственный).
    static Rectangle SharedScreen()
    {
        foreach (Screen s in Screen.AllScreens)
            if (s.DeviceName.TrimEnd('\0').EndsWith("DISPLAY1", StringComparison.OrdinalIgnoreCase))
                return s.Primary ? Rectangle.Empty : s.Bounds;
        return Rectangle.Empty;
    }

    void SendCursor()
    {
        Rectangle r = SharedScreen();
        if (r.IsEmpty) r = Screen.PrimaryScreen.Bounds;
        Point p = Cursor.Position;
        if (p == cursorSent && ++cursorSame < 25) return;   // не двигается — повторяем раз в секунду: видео могло открыться позже
        cursorSent = p;
        cursorSame = 0;
        double x = (p.X - r.X) / (double)Math.Max(1, r.Width - 1), y = (p.Y - r.Y) / (double)Math.Max(1, r.Height - 1);
        try
        {
            web.CoreWebView2.PostWebMessageAsJson(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{{\"t\":\"cur\",\"x\":{0:0.####},\"y\":{1:0.####}}}", x, y));
        }
        catch { cursorTimer.Stop(); }
    }

    static string Get(Dictionary<string, object> d, string key)
    {
        object v;
        return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
    }

    // ---------- окно и трей ----------

    // Размер при первом запуске — как у нового окна Chrome: почти во всю высоту, шириной до 1050 точек
    // (на широком экране — до половины), с отступом 10 точек от края.
    Rectangle DefaultBounds()
    {
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        int tile = Px(10);
        int w = Math.Min(work.Width - 2 * tile, Px(1050));
        if ((double)work.Width / work.Height > 1.6 && work.Width > Px(1600)) w = Math.Max(w, work.Width / 2 - Px(15));
        return new Rectangle(work.X + tile, work.Y + tile, w, work.Height - 2 * tile);
    }

    Rectangle SavedBounds(out bool maximized)
    {
        maximized = false;
        string[] v = (Program.Setting("window") ?? "").Split(',');
        int x, y, w, h;
        if (v.Length != 5 || !int.TryParse(v[0], out x) || !int.TryParse(v[1], out y) ||
            !int.TryParse(v[2], out w) || !int.TryParse(v[3], out h)) return Rectangle.Empty;
        Rectangle r = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
        // Монитор могли отключить или поменять разрешение — тогда открываемся как в первый раз.
        foreach (Screen s in Screen.AllScreens)
        {
            Rectangle i = Rectangle.Intersect(s.WorkingArea, r);
            if (i.Width >= Px(200) && i.Height >= Px(100))
            {
                maximized = v[4] == "1";
                return r;
            }
        }
        return Rectangle.Empty;
    }

    void SaveBounds()
    {
        if (!allowShow) return;   // окно ещё ни разу не показывали
        Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        Program.SetSetting("window", b.X + "," + b.Y + "," + b.Width + "," + b.Height + "," +
            (WindowState == FormWindowState.Maximized ? "1" : "0"));
    }

    // ---------- свой заголовок окна ----------
    // Системный заголовок убираем (рамки по бокам и снизу остаются — за них тянут), вместо него — CaptionBar.

    const int WM_WINDOWPOSCHANGING = 0x46, WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84;
    const int HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
    const int SW_RESTORE = 9;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Тёмная тема для того, что рисует сама Windows (рамка, меню окна): 20 — Windows 10 2004 и новее, 19 — раньше.
        int on = 1;
        try { if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4); } catch { }
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);   // пересчитать рамку
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            RECT r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            int f = FrameSize();
            r.Left += f;
            r.Right -= f;
            r.Bottom -= f;
            if (IsZoomed(Handle)) r.Top += f;   // развёрнутое окно заходит за край экрана на ширину рамки
            Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_WINDOWPOSCHANGING) KeepNormalSize(ref m);
        base.WndProc(ref m);
        if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
        {
            // Сюда доходит только полоса заголовка: страница и кнопки окна отвечают сами.
            Point p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            if (WindowState == FormWindowState.Normal && p.Y < Px(5))
                m.Result = (IntPtr)(p.X < Px(16) ? HTTOPLEFT : p.X >= ClientSize.Width - Px(16) ? HTTOPRIGHT : HTTOP);
            else if (caption != null && p.Y < caption.Height)
                m.Result = (IntPtr)HTCAPTION;   // тянуть окно, двойной щелчок, прилипание к краям — как у обычного заголовка
        }
    }

    // После «развернуть → вернуть» (и после сворачивания) WinForms пересчитывает размер окна с системным
    // заголовком, которого у нас нет, — и окно каждый раз вырастает. Пока окно возвращается, держим прежний размер.
    void TrackNormalSize()
    {
        if (WindowState != FormWindowState.Normal) { keepNormalSize = true; return; }
        normalSize = Size;
        if (keepNormalSize) BeginInvoke((Action)(() => { keepNormalSize = false; }));
    }

    void KeepNormalSize(ref Message m)
    {
        if (!keepNormalSize || IsZoomed(Handle) || IsIconic(Handle)) return;
        WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
        if ((wp.flags & 0x0001) != 0 || (wp.cx == normalSize.Width && wp.cy == normalSize.Height)) return;   // SWP_NOSIZE
        wp.cx = normalSize.Width;
        wp.cy = normalSize.Height;
        Marshal.StructureToPtr(wp, m.LParam, false);
    }

    int FrameSize()
    {
        if (IsHandleCreated)
        {
            try
            {
                uint dpi = GetDpiForWindow(Handle);
                return GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
            }
            catch (EntryPointNotFoundException) { }   // Windows старше 10 (1607)
        }
        return GetSystemMetrics(SM_CXSIZEFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER);
    }

    const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, after; public int x, y, cx, cy; public uint flags; }
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void OnClosing(object sender, FormClosingEventArgs e)
    {
        SaveBounds();
        if (quitting || e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing)
        {
            tray.Visible = false;   // выключение Windows или «Снять задачу» — значок у часов не должен остаться
            return;
        }
        e.Cancel = true;   // крестик — в трей, звонилка остаётся на связи
        Hide();
        if (Program.Setting("trayHintShown") == null)
        {
            Program.SetSetting("trayHintShown", "1");
            Balloon("Звонилка работает в фоне", "Звонки и сообщения будут приходить. Открыть — значок у часов, выйти — правой кнопкой → «Выход».");
        }
    }

    void SyncVisible()
    {
        if (controller == null) return;
        try { controller.IsVisible = Visible && WindowState != FormWindowState.Minimized; }
        catch { }
    }

    void ShowApp()
    {
        if (Program.NoShow) return;
        if (browserMode) { OpenExternal(BrowserPage(null)); return; }
        allowShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, SW_RESTORE);   // каким было до сворачивания
        TopMost = true;    // поверх остальных окон хотя бы на миг — Windows не всегда даёт сразу перехватить фокус
        TopMost = false;
        Activate();
    }

    void Quit()
    {
        if (Visible) SaveBounds();
        quitting = true;
        tray.Visible = false;
        helper.Stop();
        RemoteInput.ReleaseAll();
        SetThreadExecutionState(ES_CONTINUOUS);
        Application.Exit();
    }

    void Balloon(string title, string text)
    {
        tray.ShowBalloonTip(6000, title, string.IsNullOrEmpty(text) ? " " : text, ToolTipIcon.Info);
    }

    static void OpenExternal(string uri)
    {
        if (Program.Dev) { Program.Log("открыть: " + uri); return; }   // при проверке браузер на экране не открываем
        if (uri == null || !(uri.StartsWith("https://") || uri.StartsWith("http://") || uri.StartsWith("mailto:") || uri.StartsWith("tel:"))) return;
        try { Process.Start(uri); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags, uCount, dwTimeout; }
    [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FLASHWINFO info);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    // Мигает значок на панели задач, пока звонят (или перестаёт).
    void Flash(bool on)
    {
        FLASHWINFO f = new FLASHWINFO();
        f.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO));
        f.hwnd = Handle;
        f.dwFlags = on ? 3u | 0xCu : 0u;   // окно и кнопка, пока не откроют; 0 — перестать
        FlashWindowEx(ref f);
    }

    // ---------- самопроверка (--selftest) ----------

    async void SelfTest()
    {
        await Task.Delay(4000);
        Program.Log("страница: " + await web.CoreWebView2.ExecuteScriptAsync(
            "JSON.stringify({ title: document.title, desk: typeof Desk !== 'undefined' && !!Desk, " +
            "screenShare: typeof navigator.mediaDevices?.getDisplayMedia, relays: typeof Relay !== 'undefined' })"));
        await web.CoreWebView2.ExecuteScriptAsync("window.zvTicks = 0; setInterval(() => window.zvTicks++, 500)");
        Close();   // как крестик: должно уйти в трей
        Program.Log("после крестика окно видно: " + Visible + ", в трее: " + tray.Visible +
            ", страница знает: " + (controller != null && !controller.IsVisible));
        await web.CoreWebView2.ExecuteScriptAsync("window.zvAudio = new AudioContext()");
        await Task.Delay(6000);
        // В трее таймеры страницы не должны засыпать (за 6 секунд — около 12 тиков), а звук — играть без нажатий.
        Program.Log("в трее страница жива: " + await web.CoreWebView2.ExecuteScriptAsync(
            "JSON.stringify({ visibility: document.visibilityState, ticks: window.zvTicks, audio: window.zvAudio.state })"));
        await web.CoreWebView2.ExecuteScriptAsync("window.chrome.webview.postMessage({ t: 'input', e: ['m', 0.5, 0.5] })");
        ShowApp();
        await Task.Delay(1000);
        Program.Log("окно снова открыто: " + await web.CoreWebView2.ExecuteScriptAsync("document.visibilityState"));
        Program.Log("проверка закончена");
        Quit();
    }
}

// Заголовок окна в цвет звонилки, как у приложений из Chrome: значок, название и кнопки окна.
class CaptionBar : Control
{
    public static readonly Color Back = Color.FromArgb(90, 94, 102);   // как theme-color страницы
    static readonly Color Edge = Color.FromArgb(80, 84, 92);           // тонкая полоска по верхнему краю
    static readonly Color Dim = Color.FromArgb(170, 174, 181);         // текст и значки неактивного окна
    static readonly string[] Names = { "Свернуть", "Развернуть", "Закрыть" };
    readonly Form form;
    readonly float scale;
    readonly Icon small;
    readonly ToolTip tip = new ToolTip();
    int hot = -1, pressed = -1;   // кнопка под мышью и нажатая: 0 — свернуть, 1 — развернуть, 2 — закрыть

    public CaptionBar(Form form, float scale)
    {
        this.form = form;
        this.scale = scale;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Dock = DockStyle.Top;
        Height = Px(33);
        BackColor = Back;
        Font = new Font("Segoe UI", 9f);
        try { small = new Icon(form.Icon, Px(16), Px(16)); } catch { }
    }

    int Px(double v) { return (int)Math.Round(v * scale); }

    Rectangle ButtonRect(int i)
    {
        int w = Px(46);
        return new Rectangle(Width - (3 - i) * w, 0, w, Height);
    }

    int ButtonAt(Point p)
    {
        for (int i = 0; i < 3; i++) if (ButtonRect(i).Contains(p)) return i;
        return -1;
    }

    // Мимо кнопок — «прозрачно»: тогда окно само решает, тянуть его за заголовок или растягивать за верхний край.
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84)   // WM_NCHITTEST
        {
            Point p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
            bool edge = form.WindowState == FormWindowState.Normal && p.Y < Px(5);
            if (edge || ButtonAt(p) < 0) { m.Result = (IntPtr)(-1); return; }   // HTTRANSPARENT
        }
        base.WndProc(ref m);
    }

    void SetHot(int b)
    {
        if (b == hot) return;
        hot = b;
        tip.SetToolTip(this, b < 0 ? null : b == 1 && form.WindowState == FormWindowState.Maximized ? "Свернуть в окно" : Names[b]);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e) { SetHot(ButtonAt(e.Location)); }
    protected override void OnMouseLeave(EventArgs e) { SetHot(-1); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        pressed = ButtonAt(e.Location);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int was = pressed;
        pressed = -1;
        if (was < 0 || ButtonAt(e.Location) != was) { Invalidate(); return; }
        SetHot(-1);
        if (was == 0) form.WindowState = FormWindowState.Minimized;
        else if (was == 1) form.WindowState = form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        else form.Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        bool active = Form.ActiveForm == form;
        Color fg = active ? Color.White : Dim;
        g.Clear(Back);
        if (form.WindowState == FormWindowState.Normal)
            using (SolidBrush b = new SolidBrush(Edge)) g.FillRectangle(b, 0, 0, Width, Math.Max(1, Px(1)));
        int icon = Px(16);
        if (small != null) g.DrawIcon(small, new Rectangle(Px(8), (Height - icon) / 2, icon, icon));
        int left = Px(30);
        TextRenderer.DrawText(g, form.Text, Font, new Rectangle(left, 0, Math.Max(0, ButtonRect(0).X - left), Height), fg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        for (int i = 0; i < 3; i++)
        {
            Rectangle r = ButtonRect(i);
            bool down = pressed == i, over = hot == i;
            Color glyph = fg;
            if (i == 2 && (down || over))
            {
                using (SolidBrush b = new SolidBrush(down ? Color.FromArgb(241, 112, 122) : Color.FromArgb(232, 17, 35))) g.FillRectangle(b, r);
                glyph = Color.White;
            }
            else if (down || over)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(down ? 50 : 28, Color.White))) g.FillRectangle(b, r);
            Glyph(g, i, r, glyph);
        }
    }

    // Значки кнопок — тонкими линиями, как у Windows 10.
    void Glyph(Graphics g, int i, Rectangle r, Color c)
    {
        int s = Px(10), d = Px(2);
        int x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
        using (Pen pen = new Pen(c, Math.Max(1, (int)scale)))
        {
            if (i == 0)
                g.DrawLine(pen, x, y + s / 2, x + s - 1, y + s / 2);
            else if (i == 1 && form.WindowState == FormWindowState.Maximized)
            {
                g.DrawRectangle(pen, x, y + d, s - d - 1, s - d - 1);
                g.DrawLines(pen, new[] { new Point(x + d, y + d), new Point(x + d, y), new Point(x + s - 1, y),
                                         new Point(x + s - 1, y + s - d - 1), new Point(x + s - d - 1, y + s - d - 1) });
            }
            else if (i == 1)
                g.DrawRectangle(pen, x, y, s - 1, s - 1);
            else
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLine(pen, x, y, x + s, y + s);
                g.DrawLine(pen, x + s, y, x, y + s);
                g.SmoothingMode = SmoothingMode.None;
            }
        }
    }
}
