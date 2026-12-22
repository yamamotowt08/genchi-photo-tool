using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GenchiPhotoTool
{
    static class Program
    {
        internal const string Title = "現地調査写真整理ツール";
        // 作業用のフォルダは各自のパソコンに作る（共有フォルダに書き込まないように）
        internal static readonly string LocalDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GenchiPhotoTool");
        internal static string LibDir;

        [STAThread]
        static void Main()
        {
            try { LibDir = ExtractLibraries(); }
            catch (Exception ex)
            {
                MessageBox.Show("起動の準備ができませんでした。\n\n" + ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            // EXE の横に WebView2 の DLL がないときは、取り出した DLL を使う
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string path = Path.Combine(LibDir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Run();
        }

        // WebView2 の型を使うのは、DLL の読み込み先を決めたあと（このメソッドの中）から
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Run()
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(LibDir);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        // EXE の中に入れてある WebView2 の DLL を、作業用のフォルダに取り出す（版と CPU の種類ごとのフォルダ）
        static string ExtractLibraries()
        {
            string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64"
                : Environment.Is64BitProcess ? "x64" : "x86";
            string dir = Path.Combine(LocalDir, "lib", Assembly.GetExecutingAssembly().GetName().Version + "-" + arch);
            Directory.CreateDirectory(dir);
            ExtractResource("lib.Microsoft.Web.WebView2.Core.dll", Path.Combine(dir, "Microsoft.Web.WebView2.Core.dll"));
            ExtractResource("lib.Microsoft.Web.WebView2.WinForms.dll", Path.Combine(dir, "Microsoft.Web.WebView2.WinForms.dll"));
            ExtractResource("native." + arch + ".WebView2Loader.dll", Path.Combine(dir, "WebView2Loader.dll"));
            return dir;
        }

        internal static void ExtractResource(string name, string path)
        {
            using (Stream src = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (src == null) throw new FileNotFoundException("アプリの中に " + name + " が見つかりません。");
                if (File.Exists(path) && new FileInfo(path).Length == src.Length) return; // 取り出し済み
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (Stream dst = File.Create(tmp)) src.CopyTo(dst);
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                }
                catch (IOException) when (File.Exists(path))
                {
                    File.Delete(tmp); // ほかに起動中のアプリが使っているときは、そのファイルをそのまま使う
                }
            }
        }
    }

    // 作業パック：このアプリ（EXE）の後ろに、作業内容と写真を入れた ZIP を付けたもの。次の人がダブルクリックすると、
    // 写真と作業内容を EXE の横のフォルダに取り出して、続きから開く。
    // ファイルの終わりの 16 バイト＝ZIP の始まりの位置（8 バイト）＋目じるし「GENCHIPK」
    static class Pack
    {
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("GENCHIPK");
        internal const string WorkJson = "作業ファイル_引き継ぎ.json";

        // 作業パックなら ZIP の始まりの位置、ふつうの EXE なら -1
        internal static long PayloadStart(string exe)
        {
            try
            {
                using (var fs = File.OpenRead(exe))
                {
                    if (fs.Length < 16) return -1;
                    fs.Seek(-16, SeekOrigin.End);
                    var b = new byte[16];
                    if (fs.Read(b, 0, 16) != 16 || !b.Skip(8).SequenceEqual(Magic)) return -1;
                    long start = BitConverter.ToInt64(b, 0);
                    return start > 0 && start < fs.Length - 16 ? start : -1;
                }
            }
            catch { return -1; }
        }

        // 作業パック（ZIP）を、ZIP の横の「（ZIP の名前）_写真」フォルダに取り出す（書き込めなければ「ドキュメント」の中）。
        // 前に取り出したフォルダがあれば、取り出さずにそのフォルダで続ける
        internal static string ExtractZip(string zipPath)
        {
            string folder = PrepareFolder(zipPath, out bool fresh);
            if (!fresh) return folder;
            using (var fs = File.OpenRead(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read, false, Encoding.UTF8)) ExtractAll(zip, folder);
            return folder;
        }
        static string PrepareFolder(string file, out bool fresh)
        {
            string name = Path.GetFileNameWithoutExtension(file) + "_写真";
            string folder = Path.Combine(Path.GetDirectoryName(file), name);
            fresh = false;
            if (Directory.Exists(folder)) return folder;
            try { Directory.CreateDirectory(folder); }
            catch
            {
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name);
                if (Directory.Exists(folder)) return folder;
                Directory.CreateDirectory(folder);
            }
            fresh = true;
            return folder;
        }
        static void ExtractAll(ZipArchive zip, string folder)
        {
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue;
                string dest = Path.GetFullPath(Path.Combine(folder, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // フォルダの外には出さない
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var es = e.Open())
                using (var ds = File.Create(dest)) es.CopyTo(ds);
                File.SetLastWriteTime(dest, e.LastWriteTime.DateTime);
            }
        }

        // 写真と作業内容を、EXE の横の「（EXE の名前）_写真」フォルダに取り出す（書き込めなければ「ドキュメント」の中）。
        // 前に取り出したフォルダがあれば、取り出さずにそのフォルダで続ける（そのフォルダに、続きの作業内容が保存されている）
        internal static string Extract(string exe, long start)
        {
            string folder = PrepareFolder(exe, out bool fresh);
            if (!fresh) return folder;
            using (var fs = File.OpenRead(exe))
            using (var sub = new Part(fs, fs.Length - 16)) // ZIP の位置は、ファイルの頭からの位置で入っている
            using (var zip = new ZipArchive(sub, ZipArchiveMode.Read, false, Encoding.UTF8)) ExtractAll(zip, folder);
            return folder;
        }

        // ファイルの頭から length までだけを見せる（終わりの目じるしを ZIP に見せないため）
        sealed class Part : Stream
        {
            readonly Stream s; readonly long len;
            public Part(Stream s, long len) { this.s = s; this.len = len; }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => len;
            public override long Position { get => s.Position; set => s.Position = value; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                long left = len - s.Position;
                if (left <= 0) return 0;
                return s.Read(buffer, offset, (int)Math.Min(count, left));
            }
            public override long Seek(long offset, SeekOrigin origin) =>
                s.Seek(origin == SeekOrigin.End ? len + offset : origin == SeekOrigin.Current ? s.Position + offset : offset, SeekOrigin.Begin);
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    // 現地調査写真整理ツール（HTML）を、Edge の部品（WebView2）で表示するだけのアプリ。
    // ツールを「アプリの中だけの https のアドレス」で開くので、共有フォルダ（\\newjec\dfs\…）に
    // 置いたままでも、フォルダを選んで写真を読み書きする機能が使える。
    sealed class MainForm : Form
    {
        const string Host = "genchi-photo-tool.local"; // アプリの中だけで使うアドレス
        const string ToolName = "現地調査写真整理ツール.html";
        const string RuntimeUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };

        public MainForm()
        {
            Text = Program.Title;
            Size = new Size(1400, 900);
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* アイコンがなくても動く */ }
            Controls.Add(web);
            Load += async (s, e) => await StartAsync();
        }

        async Task StartAsync()
        {
            try
            {
                string appDir = Path.Combine(Program.LocalDir, "app");
                Directory.CreateDirectory(appDir);
                // ツール本体は EXE の中に入っている。毎回取り出し直して、EXE と同じ版を使う
                string target = Path.Combine(appDir, ToolName);
                if (File.Exists(target)) File.Delete(target);
                Program.ExtractResource("tool.html", target);

                // 作業パック（前の人が「作業を保存」で作った EXE）なら、写真と作業内容を取り出す
                long ps = Pack.PayloadStart(Application.ExecutablePath);
                if (ps > 0)
                {
                    Text = Program.Title + "（作業を取り出しています…）";
                    packFolder = await Task.Run(() => Pack.Extract(Application.ExecutablePath, ps));
                    Text = Program.Title;
                }
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.LocalDir, "WebView2"));
                await web.EnsureCoreWebView2Async(env);
                CoreWebView2 core = web.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping(Host, appDir, CoreWebView2HostResourceAccessKind.Allow);

                // 選んだフォルダへの書き込み（名前の変更・データの保存・Word の保存）は、確認を出さずに許可する。
                // フォルダを選ぶこと自体は、これまでどおり使う人がフォルダ選択の画面で行う。
                core.PermissionRequested += (s, e) =>
                {
                    if (e.PermissionKind == CoreWebView2PermissionKind.FileReadWrite && IsTool(e.Uri))
                        e.State = CoreWebView2PermissionState.Allow;
                };
                // 説明の中のリンク（国土地理院のページなど）は、ふだんのブラウザで開く
                core.NewWindowRequested += (s, e) => { e.Handled = true; OpenInBrowser(e.Uri); };
                core.NavigationStarting += (s, e) =>
                {
                    if (!IsTool(e.Uri)) { e.Cancel = true; OpenInBrowser(e.Uri); }
                };
                core.DocumentTitleChanged += (s, e) => Text = string.IsNullOrEmpty(core.DocumentTitle) ? Program.Title : core.DocumentTitle;
                core.WebMessageReceived += (s, e) => OnWebMessage(core, e);

                // アドレスに版を付けて開く。同じアドレスのままだと、EXE を新しくしても、WebView2 が前に読んだ古いツールを
                // 覚えていて（キャッシュ）、そちらを出してしまうことがあるため
                core.Navigate("https://" + Host + "/" + Uri.EscapeDataString(ToolName) + "?v=" + Uri.EscapeDataString(Application.ProductVersion));
            }
            catch (WebView2RuntimeNotFoundException)
            {
                if (MessageBox.Show(this,
                        "このパソコンには、アプリが使う「Microsoft Edge WebView2 ランタイム」が入っていません。\n\n" +
                        "ダウンロードのページを開きますか？（入れるには、パソコン管理担当の許可が必要なことがあります）",
                        Program.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    OpenInBrowser(RuntimeUrl);
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "起動できませんでした。\n\n" + ex.Message, Program.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        // ツールからの頼みごと：写真を選ぶ（Windows のファイルの画面）。
        // 選んだ写真と、写真が入っているフォルダを、読み書きできる形でツールに渡す
        // （ブラウザの部品だけでは、選んだ写真がどのフォルダにあるかがわからず、「rename」フォルダを作れないため）
        string lastPhotoDir;
        string packFolder; // 作業パックから取り出したフォルダ（ツールが開いたら渡す）
        void OnWebMessage(CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!IsTool(e.Source)) return;
            string msg;
            try { msg = e.TryGetWebMessageAsString(); } catch (ArgumentException) { return; }
            var m = Regex.Match(msg ?? "", "\"type\"\\s*:\\s*\"(pickPhotos|pickAny|packQuery|packOpen|whoami|pickFolder)\".*\"id\"\\s*:\\s*\"([A-Za-z0-9]+)\"");
            if (!m.Success) return;
            string type = m.Groups[1].Value, id = m.Groups[2].Value;
            // ファイルの画面は、イベントの外で出す
            if (type == "packQuery") BeginInvoke((Action)(() => PackOpen(core, id)));
            else if (type == "packOpen") BeginInvoke((Action)(async () => await PackOpenFile(core, id)));
            else if (type == "whoami") core.PostWebMessageAsJson("{\"type\":\"whoami\",\"id\":\"" + id + "\",\"name\":" + Json(Environment.UserName + "（" + Environment.MachineName + "）") + "}");
            else if (type == "pickFolder") BeginInvoke((Action)(() => PickFolder(core, id)));
            else BeginInvoke((Action)(() => PickPhotos(core, type, id)));
        }

        // 「作業を開く」：作業パック（ZIP）なら写真と作業内容をフォルダに取り出して渡し、作業ファイル（JSON）ならそのファイルを渡す
        async Task PackOpenFile(CoreWebView2 core, string id)
        {
            string head = "{\"type\":\"packOpen\",\"id\":\"" + id + "\"";
            try
            {
                string file;
                using (var dlg = new OpenFileDialog { Title = "作業を開く（作業パックの ZIP か、作業ファイル）", Filter = "作業パック・作業ファイル (*.zip;*.json)|*.zip;*.json" })
                {
                    if (lastPhotoDir != null && Directory.Exists(lastPhotoDir)) dlg.InitialDirectory = Path.GetDirectoryName(lastPhotoDir) ?? lastPhotoDir;
                    if (dlg.ShowDialog(this) != DialogResult.OK) { core.PostWebMessageAsJson(head + ",\"cancel\":true}"); return; }
                    file = dlg.FileName;
                }
                if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    core.PostWebMessageAsJson(head + ",\"json\":true,\"path\":" + Json(file) + "}",
                        new List<object> { core.Environment.CreateWebFileSystemFileHandle(file, CoreWebView2FileSystemHandlePermission.ReadOnly) });
                    return;
                }
                core.PostWebMessageAsJson(head + ",\"busy\":true}");
                string folder = await Task.Run(() => Pack.ExtractZip(file));
                lastPhotoDir = folder;
                core.PostWebMessageAsJson(head + ",\"folder\":true,\"path\":" + Json(folder) + "}",
                    new List<object> { core.Environment.CreateWebFileSystemDirectoryHandle(folder, CoreWebView2FileSystemHandlePermission.ReadWrite) });
            }
            catch (Exception ex) { try { core.PostWebMessageAsJson(head + ",\"error\":" + Json(ex.Message) + "}"); } catch { } }
        }
        // 作業を置くフォルダを選ぶ（共有フォルダなど。新しいフォルダも作れる）
        void PickFolder(CoreWebView2 core, string id)
        {
            string head = "{\"type\":\"pickFolder\",\"id\":\"" + id + "\"";
            try
            {
                using (var dlg = new FolderBrowserDialog { Description = "写真と作業内容を置くフォルダを選んでください（共有フォルダに置くと、ほかの人もこのフォルダを開いて続きから作業できます）", ShowNewFolderButton = true })
                {
                    if (lastPhotoDir != null && Directory.Exists(lastPhotoDir)) dlg.SelectedPath = lastPhotoDir;
                    if (dlg.ShowDialog(this) != DialogResult.OK) { core.PostWebMessageAsJson(head + ",\"cancel\":true}"); return; }
                    lastPhotoDir = dlg.SelectedPath;
                    core.PostWebMessageAsJson(head + ",\"folder\":true,\"path\":" + Json(dlg.SelectedPath) + "}",
                        new List<object> { core.Environment.CreateWebFileSystemDirectoryHandle(dlg.SelectedPath, CoreWebView2FileSystemHandlePermission.ReadWrite) });
                }
            }
            catch (Exception ex) { try { core.PostWebMessageAsJson(head + ",\"error\":" + Json(ex.Message) + "}"); } catch { } }
        }
        // ツールが開いたら、作業パックから取り出したフォルダを渡す（作業パックでなければ何もしない）
        void PackOpen(CoreWebView2 core, string id)
        {
            string head = "{\"type\":\"packQuery\",\"id\":\"" + id + "\"";
            if (packFolder == null || !Directory.Exists(packFolder)) { core.PostWebMessageAsJson(head + ",\"none\":true}"); return; }
            string f = packFolder;
            packFolder = null; // 渡すのは 1 回だけ（ツールを読み込み直しても、2 回は開かない）
            lastPhotoDir = f;
            core.PostWebMessageAsJson(head + ",\"folder\":true,\"path\":" + Json(f) + "}",
                new List<object> { core.Environment.CreateWebFileSystemDirectoryHandle(f, CoreWebView2FileSystemHandlePermission.ReadWrite) });
        }

        // 「フォルダ・写真を選ぶ」（pickAny）のとき、名前の欄にはじめから入れておく文字。
        // Windows のファイルの画面はファイルとフォルダを同時に選べないので、フォルダを開いてこの名前のまま「開く」を
        // 押したら、そのフォルダを選んだことにする
        const string UseFolderName = "（このフォルダの写真をすべて使う）";

        void PickPhotos(CoreWebView2 core, string type, string id)
        {
            bool any = type == "pickAny";
            string head = "{\"type\":\"" + type + "\",\"id\":\"" + id + "\"";
            try
            {
                string[] files;
                using (var dlg = new OpenFileDialog
                {
                    Title = any ? "フォルダか写真を選ぶ（写真を選んで「開く」＝その写真だけ／フォルダを開いてそのまま「開く」＝フォルダの写真をすべて）"
                                : "写真を選ぶ（Ctrl キーを押しながらクリックすると、何枚でも選べます）",
                    Multiselect = true,
                    Filter = "写真 (*.jpg;*.jpeg;*.png;*.heic;*.heif;*.gif;*.webp)|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.gif;*.webp|すべてのファイル (*.*)|*.*",
                })
                {
                    if (any)
                    {
                        dlg.CheckFileExists = false;
                        dlg.ValidateNames = false;
                        dlg.FileName = UseFolderName;
                    }
                    if (lastPhotoDir != null && Directory.Exists(lastPhotoDir)) dlg.InitialDirectory = lastPhotoDir;
                    if (dlg.ShowDialog(this) != DialogResult.OK) { core.PostWebMessageAsJson(head + ",\"cancel\":true}"); return; }
                    files = dlg.FileNames;
                }
                // 写真ではなく、開いているフォルダを選んだとき（名前の欄がそのまま、またはないファイルの名前）
                if (any && (files.Length == 0 || !files.All(File.Exists)))
                {
                    string folder = files.Length > 0 ? Path.GetDirectoryName(files[0]) : null;
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    {
                        core.PostWebMessageAsJson(head + ",\"error\":" + Json("フォルダが見つかりませんでした。") + "}");
                        return;
                    }
                    lastPhotoDir = folder;
                    core.PostWebMessageAsJson(head + ",\"folder\":true,\"path\":" + Json(folder) + "}",
                        new List<object> { core.Environment.CreateWebFileSystemDirectoryHandle(folder, CoreWebView2FileSystemHandlePermission.ReadWrite) });
                    return;
                }
                var dirs = files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                lastPhotoDir = dirs[0];
                var objs = new List<object>();
                foreach (string f in files) objs.Add(core.Environment.CreateWebFileSystemFileHandle(f, CoreWebView2FileSystemHandlePermission.ReadWrite));
                foreach (string d in dirs) objs.Add(core.Environment.CreateWebFileSystemDirectoryHandle(d, CoreWebView2FileSystemHandlePermission.ReadWrite));
                var dirOf = files.Select(f => dirs.FindIndex(d => string.Equals(d, Path.GetDirectoryName(f), StringComparison.OrdinalIgnoreCase)));
                core.PostWebMessageAsJson(head + ",\"count\":" + files.Length + ",\"dirOf\":[" + string.Join(",", dirOf) + "],\"dirs\":[" +
                    string.Join(",", dirs.Select(Json)) + "]}", objs);
            }
            catch (Exception ex)
            {
                try { core.PostWebMessageAsJson(head + ",\"error\":" + Json(ex.Message) + "}"); } catch { /* 送れなくても続ける */ }
            }
        }

        static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.AppendFormat("\\u{0:x4}", (int)c);
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        static bool IsTool(string uri) =>
            uri != null && uri.StartsWith("https://" + Host + "/", StringComparison.OrdinalIgnoreCase);

        static void OpenInBrowser(string uri)
        {
            if (uri == null || !(uri.StartsWith("https://") || uri.StartsWith("http://"))) return;
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { /* 開けなくても続ける */ }
        }
    }
}
