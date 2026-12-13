// Небольшие окна программы: плашка «Вашим компьютером управляет…» и подготовка при первом запуске.

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Видна поверх всех окон, пока компьютером управляют, и не забирает фокус у окна, в котором работают.
class ControlBar : Form
{
    readonly Label text = new Label();
    readonly Button stop = new Button();
    readonly float scale;

    int Px(double v) { return (int)Math.Round(v * scale); }

    public ControlBar(float scale, Action onStop)
    {
        this.scale = scale;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(200, 48, 53);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        text.AutoSize = true;
        text.UseMnemonic = false;
        stop.Text = "Остановить";
        stop.AutoSize = true;
        stop.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        stop.Padding = new Padding(Px(10), Px(2), Px(10), Px(2));
        stop.FlatStyle = FlatStyle.Flat;
        stop.FlatAppearance.BorderSize = 0;
        stop.BackColor = Color.White;
        stop.ForeColor = Color.FromArgb(170, 30, 36);
        stop.TabStop = false;
        stop.Click += (s, e) => onStop();
        Controls.Add(text);
        Controls.Add(stop);
    }

    public void SetName(string name)
    {
        text.Text = "Вашим компьютером управляет " + (string.IsNullOrEmpty(name) ? "собеседник" : name);
        int h = Math.Max(stop.PreferredSize.Height, Px(34)) + Px(12);
        Size t = text.PreferredSize, b = stop.PreferredSize;
        text.Location = new Point(Px(16), (h - t.Height) / 2);
        stop.Location = new Point(Px(16) + t.Width + Px(14), (h - b.Height) / 2);
        ClientSize = new Size(stop.Left + b.Width + Px(8), h);
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        Location = new Point(screen.X + (screen.Width - Width) / 2, screen.Y);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80 | 0x8;   // не активируется, нет в Alt+Tab, поверх всех
            return p;
        }
    }
}

// Окну Звонилки нужен компонент Microsoft Edge WebView2. В Windows 11 и обновлённой 10 он уже есть, а на Windows 7 и 8
// его обычно нет — тогда программа сама скачивает установщик с сайта Microsoft и запускает его (прав администратора не нужно).
class RuntimeSetup : Form
{
    public static string Url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    readonly CancellationTokenSource cancel = new CancellationTokenSource();

    RuntimeSetup(float scale)
    {
        Func<double, int> px = v => (int)Math.Round(v * scale);
        AutoScaleMode = AutoScaleMode.None;
        Text = "Звонилка";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(px(440), px(170));
        Font = new Font("Segoe UI", 11f);
        Label text = new Label();
        text.Text = "Готовим Звонилку к первому запуску.\r\nСкачивается компонент Microsoft — это один раз, обычно 1–3 минуты.";
        text.SetBounds(px(20), px(18), px(400), px(66));
        ProgressBar bar = new ProgressBar();
        bar.Style = ProgressBarStyle.Marquee;
        bar.SetBounds(px(20), px(90), px(400), px(16));
        Button skip = new Button();
        skip.Text = "Не ждать, открыть в браузере";
        skip.SetBounds(px(20), px(120), px(400), px(34));
        skip.Click += (s, e) => Close();
        Controls.AddRange(new Control[] { text, bar, skip });
        FormClosing += (s, e) => cancel.Cancel();
    }

    public static async Task<bool> Install(float scale)
    {
        using (RuntimeSetup f = new RuntimeSetup(scale))
        {
            f.Show();
            bool ok = false;
            try { ok = await f.Work(); }
            catch (Exception e) { Program.Log("компонент WebView2: " + e.Message); Program.StartError = "установка WebView2: " + e.Message; }
            return ok && !f.cancel.IsCancellationRequested;
        }
    }

    async Task<bool> Work()
    {
        string dir = Path.Combine(Path.GetTempPath(), "Zvonilka-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "MicrosoftEdgeWebview2Setup.exe");
        try
        {
            using (WebClient w = new WebClient())
            using (cancel.Token.Register(w.CancelAsync))
                await w.DownloadFileTaskAsync(Url, file);
            // Страховка от подмены: запускаем только файл, подписанный Microsoft.
            string signer = X509Certificate.CreateFromSignedFile(file).Subject;
            if (signer.IndexOf("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("установщик подписан не Microsoft: " + signer);
            Program.Log("установщик WebView2 скачан, подписан: " + signer);
            if (RemoteInput.Dry) return false;   // проверка: ничего не устанавливаем
            ProcessStartInfo i = new ProcessStartInfo(file, "/silent /install");
            i.UseShellExecute = false;
            using (Process p = Process.Start(i))
            {
                for (int n = 0; n < 1200; n++)   // до 10 минут
                {
                    if (p.HasExited)
                    {
                        Program.Log("установщик WebView2: код " + p.ExitCode);
                        if (p.ExitCode != 0) Program.StartError = "установщик WebView2: код 0x" + p.ExitCode.ToString("X");
                        return p.ExitCode == 0;
                    }
                    if (cancel.IsCancellationRequested) return false;   // пусть доустановится сам — пригодится в следующий раз
                    await Task.Delay(500);
                }
            }
            return false;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
