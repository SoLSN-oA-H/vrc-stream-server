using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// P/Invoke の DLL は System32 からだけ読む（exe の隣に置かれた同名の偽物を読まない）
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace VrcStreamServer
{
    static class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetDefaultDllDirectories(uint flags);
        const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;

        [STAThread]
        static int Main(string[] args)
        {
            // これ以降に読み込む DLL は System32 からだけ探す
            try { SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32); } catch { }

            // 管理者として起動し直された、仮想アダプター追加の係
            if (args.Length > 0 && args[0] == "--add-loopback")
                return SelfAccess.AddAdapterHelper(args.Length > 1 ? args[1] : null);

            // 開発用：VRCSS_DATA_DIR があれば別の保存先で動かす（本番の起動中でも画面を確かめられるよう、二重起動の確認もしない）
            string mutexName = Environment.GetEnvironmentVariable("VRCSS_DATA_DIR") != null
                ? "VrcStreamServer.Test." + Guid.NewGuid().ToString("N") : "VrcStreamServer.SingleInstance";
            using (var mutex = new Mutex(true, mutexName, out bool first))
            {
                // 更新直後は旧プロセスがサーバーと UPnP を片付けるまで待つ。
                if (!first) { try { first = mutex.WaitOne(Array.IndexOf(args, "--restarted") >= 0 ? 20000 : 5000); } catch (AbandonedMutexException) { first = true; } }
                if (!first)
                {
                    MessageBox.Show("VRC Stream Server はすでに起動しています。", "VRC Stream Server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                _ = System.Threading.Tasks.Task.Run(() => Updates.CleanUpAsync(Updates.ExePath));
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
            return 0;
        }
    }
}
