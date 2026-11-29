using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Edition
{
    public readonly string Name, Root, Script, Log;
    public readonly int Port;
    // Sundark's ChatGPT account routes require this exact loopback hostname.
    public string Url { get { return "http://127.0.0.1:" + Port; } }
    public override string ToString() { return Name + "  ·  " + Port; }

    public Edition(bool fork)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Name = fork ? "수정한 fork" : "기존 Sundark";
        Port = fork ? 8744 : 8743;
        string launcherDir = AppDomain.CurrentDomain.BaseDirectory;
        Root = fork ? Path.GetFullPath(Path.Combine(launcherDir, "..", "..")) : Path.Combine(home, "sundark");
        Script = fork ? Path.Combine(launcherDir, "Start-Sundark-Fork.ps1")
                      : Path.Combine(Root, "Start-Sundark.ps1");
        string logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SundarkLauncher", "logs");
        Directory.CreateDirectory(logs);
        Log = Path.Combine(logs, "sundark-" + Port + ".log");
    }
}

internal static class Server
{
    private static readonly object logLock = new object();
    private static string PowerShell { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"); } }

    private static ProcessStartInfo Script(Edition edition, string name, string body)
    {
        string path = Path.Combine(Path.GetDirectoryName(edition.Log), name + "-" + edition.Port + ".ps1");
        File.WriteAllText(path, body, Encoding.UTF8);
        return new ProcessStartInfo(PowerShell, "-NoProfile -ExecutionPolicy Bypass -File \"" + path + "\"");
    }

    public static void Validate(Edition edition)
    {
        if (!File.Exists(edition.Script))
            throw new FileNotFoundException("실행 스크립트를 찾을 수 없습니다.\n" + edition.Script);
        if (!File.Exists(Path.Combine(edition.Root, @".venv\Scripts\python.exe")))
            throw new FileNotFoundException("Python 환경이 없습니다. 다음 폴더에서 uv sync를 실행하세요.\n" + edition.Root);
    }

    public static Task<bool> Ready(Edition edition)
    {
        return Task.Run(() => {
            try {
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + edition.Port + "/");
                request.Proxy = null;
                request.Timeout = 1000;
                request.ReadWriteTimeout = 1000;
                request.AllowAutoRedirect = false;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream())) {
                    char[] buffer = new char[2048];
                    int count = reader.Read(buffer, 0, buffer.Length);
                    return response.StatusCode == HttpStatusCode.OK &&
                        new string(buffer, 0, count).Contains("<title>Sundark</title>");
                }
            } catch (WebException) { return false; }
        });
    }

    private static void Log(Edition edition, string line)
    {
        if (line == null) return;
        lock (logLock) {
            try { File.AppendAllText(edition.Log, line + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { }
        }
    }

    public static async Task Start(Edition edition)
    {
        Validate(edition);
        if (await Ready(edition)) return;
        Log(edition, "\n--- " + DateTime.Now.ToString("s") + " ---");
        // Write logs in the detached PowerShell process so the server does not depend on
        // pipes owned by this UI. Closing the launcher must not close the server's output.
        string arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + edition.Script + "\" -NoBrowser";
        string launch = "$child = Start-Process -FilePath " + PS(PowerShell) + " -ArgumentList " + PS(arguments) +
            " -WorkingDirectory " + PS(edition.Root) + " -WindowStyle Hidden -RedirectStandardOutput " +
            PS(edition.Log + ".out.log") + " -RedirectStandardError " + PS(edition.Log + ".err.log") +
            " -Wait -PassThru; exit $child.ExitCode";
        var info = Script(edition, "launch", launch);
        info.WorkingDirectory = edition.Root;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.EnvironmentVariables["PYTHONUTF8"] = "1";
        info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        var process = new Process { StartInfo = info };
        process.Start();
        for (int i = 0; i < 180; i++) {
            if (await Ready(edition)) return;
            if (process.HasExited)
                throw new InvalidOperationException("서버 실행이 종료되었습니다. 다른 프로그램이 포트를 사용 중이거나 실행 오류가 있을 수 있습니다.\n로그 보기에서 확인해 주세요.");
            await Task.Delay(1000);
        }
        throw new TimeoutException("모델 준비가 예상보다 오래 걸립니다. 서버는 계속 준비 중일 수 있습니다.\n잠시 기다린 뒤 실행 버튼을 누르거나 로그를 확인해 주세요.");
    }

    private static string PS(string value) { return "'" + value.Replace("'", "''") + "'"; }

    public static async Task Stop(Edition edition)
    {
        // Verify the listener belongs to this installation before terminating it. Windows
        // venv launchers can delegate to a base interpreter, so also check the parent.
        string expected = Path.Combine(edition.Root, @".venv\Scripts\python.exe");
        const string entry = "uvicorn app.main:app";
        string script = "$ErrorActionPreference='Stop'; " +
            "$listener=Get-NetTCPConnection -LocalPort " + edition.Port + " -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1; " +
            "if(-not $listener){exit 0}; " +
            "$serverInfo=Get-CimInstance Win32_Process -Filter ('ProcessId='+$listener.OwningProcess); " +
            "$parentInfo=Get-CimInstance Win32_Process -Filter ('ProcessId='+$serverInfo.ParentProcessId); " +
            "$expected=" + PS(expected) + "; $entry=" + PS(entry) + "; " +
            "$owned=($serverInfo.ExecutablePath -eq $expected) -or " +
            "(($parentInfo.ExecutablePath -eq $expected) -and $parentInfo.CommandLine.Contains($entry)); " +
            "if(-not $owned -or -not $serverInfo.CommandLine.Contains($entry)){throw 'The port belongs to another application; it was not stopped.'}; " +
            "Stop-Process -Id $listener.OwningProcess;";
        var info = Script(edition, "stop", script);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardError = true;
        info.StandardErrorEncoding = Encoding.UTF8;
        using (var process = Process.Start(info)) {
            string error = await process.StandardError.ReadToEndAsync();
            await Task.Run(() => process.WaitForExit());
            if (process.ExitCode != 0) throw new InvalidOperationException("서버 종료를 완료하지 못했습니다.\n" + error);
        }
    }

    public static void OpenBrowser(Edition edition) { Process.Start(new ProcessStartInfo(edition.Url) { UseShellExecute = true }); }

    public static string LogFile(Edition edition)
    {
        string text = "Sundark " + edition.Port + "\r\n";
        foreach (string suffix in new[] { ".out.log", ".err.log" }) {
            string path = edition.Log + suffix;
            if (File.Exists(path)) {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    text += "\r\n--- " + suffix + " ---\r\n" + reader.ReadToEnd();
            }
        }
        File.WriteAllText(edition.Log, text, Encoding.UTF8);
        return edition.Log;
    }
}

internal sealed class Launcher : Form
{
    private readonly ComboBox versions = new ComboBox();
    private readonly Label state = new Label(), detail = new Label();
    private readonly Button start = new Button(), stop = new Button();
    private readonly Timer timer = new Timer();
    private bool busy, probing;
    private Edition Selected { get { return (Edition)versions.SelectedItem; } }

    public Launcher()
    {
        SuspendLayout();
        Text = "Sundark Launcher";
        Font = new Font("Malgun Gothic", 10);
        BackColor = SystemColors.Window;
        ClientSize = new Size(392, 196);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var editionLabel = new Label { Text = "버전", AutoSize = true, Location = new Point(18, 23) };
        var stateLabel = new Label { Text = "서버 상태", AutoSize = true, Location = new Point(18, 65) };
        var addressLabel = new Label { Text = "주소", AutoSize = true, Location = new Point(18, 96) };
        versions.SetBounds(100, 20, 274, 28);
        versions.DropDownStyle = ComboBoxStyle.DropDownList;
        versions.Items.Add(new Edition(true)); versions.Items.Add(new Edition(false));
        versions.SelectedIndex = 0;
        detail.AutoSize = state.AutoSize = true;
        detail.Location = new Point(100, 96);
        state.Location = new Point(100, 65);
        state.Text = "확인 중…";
        start.Text = "실행하고 열기"; start.SetBounds(266, 146, 108, 32);
        stop.Text = "서버 종료"; stop.SetBounds(168, 146, 90, 32);
        start.UseVisualStyleBackColor = stop.UseVisualStyleBackColor = true;
        stop.Enabled = false;
        AcceptButton = start;
        var logs = new LinkLabel { Text = "로그 보기", AutoSize = true, Location = new Point(18, 153),
            LinkColor = SystemColors.GrayText, LinkBehavior = LinkBehavior.HoverUnderline };
        var divider = new Label { BackColor = SystemColors.ControlLight, Bounds = new Rectangle(18, 132, 356, 1) };
        Controls.AddRange(new Control[] { editionLabel, versions, stateLabel, state, addressLabel, detail, divider, logs, stop, start });
        start.Click += async (sender, e) => {
            if (stop.Enabled) Server.OpenBrowser(Selected); else await StartSelected();
        };
        stop.Click += async (sender, e) => await StopSelected();
        logs.LinkClicked += (sender, e) => {
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Server.LogFile(Selected) + "\"") { UseShellExecute = true });
        };
        versions.SelectedIndexChanged += async (sender, e) => {
            detail.Text = Selected.Url;
            state.Text = "확인 중…";
            stop.Enabled = false;
            start.Text = "실행하고 열기";
            await RefreshState();
        };
        Shown += async (sender, e) => await RefreshState();
        timer.Interval = 3000;
        timer.Tick += async (sender, e) => await RefreshState();
        timer.Start();
        FormClosed += (sender, e) => timer.Dispose();
        detail.Text = Selected.Url;
        ResumeLayout(true);
    }

    private void Busy(bool value)
    {
        busy = value; versions.Enabled = start.Enabled = !value;
        if (value) stop.Enabled = false;
    }

    private async Task RefreshState()
    {
        if (busy || probing || IsDisposed) return;
        probing = true;
        Edition edition = Selected;
        try {
            bool ready = await Server.Ready(edition);
            if (busy || IsDisposed || edition != Selected) return;
            state.Text = ready ? "실행 중" : "꺼져 있음";
            stop.Enabled = ready;
            start.Text = ready ? "브라우저 열기" : "실행하고 열기";
        } finally { probing = false; }
    }

    private async Task StartSelected()
    {
        Edition edition = Selected;
        Busy(true);
        state.Text = "서버와 PDF 모델 준비 중…";
        try { await Server.Start(edition); Server.OpenBrowser(edition); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Sundark 실행", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { if (!IsDisposed) Busy(false); }
        if (!IsDisposed) await RefreshState();
    }

    private async Task StopSelected()
    {
        Edition edition = Selected;
        Busy(true); state.Text = "서버 종료 중…";
        try { await Server.Stop(edition); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Sundark 종료", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { if (!IsDisposed) Busy(false); }
        if (!IsDisposed) await RefreshState();
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "verification.txt");
        try {
            if (args.Length > 0 && args[0] == "--self-test") {
                Server.Validate(new Edition(false)); Server.Validate(new Edition(true));
                using (var window = new Launcher())
                using (var bitmap = new Bitmap(window.Width, window.Height)) {
                    IntPtr handle = window.Handle;
                    foreach (Control control in window.Controls) {
                        IntPtr child = control.Handle;
                        var combo = control as ComboBox;
                        if (combo != null && (combo.SelectedIndex != 0 || !combo.Text.Contains("8744")))
                            throw new Exception("Default edition selection is missing.");
                    }
                    window.PerformLayout();
                    Application.DoEvents();
                    window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-preview.png"));
                }
                File.WriteAllText(output, "PASS: both installations found; launcher rendered.", Encoding.UTF8);
                return;
            }
            if (args.Length == 2 && (args[0] == "--verify-start" || args[0] == "--verify-stop")) {
                var edition = new Edition(args[1] == "fork");
                if (args[0] == "--verify-start") Server.Start(edition).GetAwaiter().GetResult();
                else Server.Stop(edition).GetAwaiter().GetResult();
                bool ready = Server.Ready(edition).GetAwaiter().GetResult();
                if (ready != (args[0] == "--verify-start")) throw new Exception("Unexpected server state.");
                File.WriteAllText(output, "PASS: " + args[0] + " " + edition.Port, Encoding.UTF8);
                return;
            }
            Application.Run(new Launcher());
        } catch (Exception e) {
            File.WriteAllText(output, "FAIL: " + e.ToString(), Encoding.UTF8);
            Environment.ExitCode = 1;
            if (args.Length == 0) MessageBox.Show(e.Message, "Sundark Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
