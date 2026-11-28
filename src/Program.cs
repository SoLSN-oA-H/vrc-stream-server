using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace VrcStreamServer
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // 管理者として起動し直された、仮想アダプター追加の係
            if (args.Length > 0 && args[0] == "--add-loopback")
                return SelfAccess.AddAdapterHelper(args.Length > 1 ? args[1] : null);

            // 開発用：VRCSS_DATA_DIR があれば別の保存先で動かす（本番の起動中でも画面を確かめられるよう、二重起動の確認もしない）
            string mutexName = Environment.GetEnvironmentVariable("VRCSS_DATA_DIR") != null
                ? "VrcStreamServer.Test." + Guid.NewGuid().ToString("N") : "VrcStreamServer.SingleInstance";
            using (var mutex = new Mutex(true, mutexName, out bool first))
            {
                // 言語の切り替えで再起動したときは、前のプロセスが終わるのを少し待つ
                if (!first) { try { first = mutex.WaitOne(5000); } catch (AbandonedMutexException) { first = true; } }
                if (!first)
                {
                    MessageBox.Show("VRC Stream Server はすでに起動しています。", "VRC Stream Server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
            return 0;
        }
    }
}
