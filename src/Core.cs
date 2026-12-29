using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace VrcStreamServer
{
    // ---------------------------------------------------------------- 設定（settings.json）
    public class Settings
    {
        public string StreamKey;
        public string PublishPass;
        public string ApiPass;         // MediaMTX の API（この PC の中だけ）のパスワード
        public int RtspPort = 8554;
        public string Adapter = "";   // 使うネットワーク（アダプター名）。空なら自動
        public bool SelfGlobal = true; // この PC でもインターネット越しの URL で見る（仮想アダプターにグローバル IP を付ける）
        public string Lang = "";       // 表示言語（ja / zh / en / ko）。空なら Windows の言語から選ぶ
        public string Theme = "";      // 画面の明るさ（light / dark）。空なら Windows の設定に合わせる

        // 画面を作る前に言語だけ読む。設定ファイルがあるのに言語がない（古い版）なら日本語、ファイルがなければ Windows の言語
        public static string PeekLang(string path)
        {
            try
            {
                if (!File.Exists(path)) return L.Detect();
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                return d.TryGetValue("lang", out var v) && v is string s && s.Length > 0 ? s : "ja";
            }
            catch { return L.Detect(); }
        }

        // 画面を作る前に明るさだけ読む
        public static string PeekTheme(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                return d.TryGetValue("theme", out var v) && v is string s ? s : "";
            }
            catch { return ""; }
        }

        public static string NewRandom(int len)
        {
            const string chars = "abcdefghijkmnpqrstuvwxyz23456789";
            var buf = new byte[len];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(buf);
            var sb = new StringBuilder(len);
            foreach (var b in buf) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
        }

        public static Settings LoadOrCreate(string path, out bool created)
        {
            created = false;
            // 読めない（ほかのプログラムが書き込み中など）からといって、黙って新しいキーを作らない。URL が変わってしまうため
            for (int attempt = 0; File.Exists(path); attempt++)
            {
                try
                {
                    var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                    var s = new Settings
                    {
                        StreamKey = d["streamKey"] as string,
                        PublishPass = d["publishPass"] as string,
                        RtspPort = d.ContainsKey("rtspPort") ? Convert.ToInt32(d["rtspPort"]) : 8554,
                        Adapter = d.ContainsKey("adapter") ? (d["adapter"] as string ?? "") : "",
                        SelfGlobal = !d.ContainsKey("selfGlobal") || (d["selfGlobal"] is bool sg && sg),
                        Lang = d.ContainsKey("lang") ? (d["lang"] as string ?? "") : "",
                        Theme = d.ContainsKey("theme") ? (d["theme"] as string ?? "") : "",
                        ApiPass = d.ContainsKey("apiPass") ? d["apiPass"] as string : null,
                    };
                    // 値は MediaMTX の設定ファイル（YAML）にそのまま入るので、作った形（英小文字と数字）以外は受け付けない
                    if (!IsToken(s.StreamKey) || !IsToken(s.PublishPass))
                        throw new InvalidDataException("streamKey / publishPass の形が正しくありません");
                    if (s.RtspPort < 1024 || s.RtspPort > 65535) throw new InvalidDataException("rtspPort が範囲外です");
                    if (!IsToken(s.ApiPass)) { s.ApiPass = NewRandom(24); s.Save(path); }   // 古い設定には無いので足す
                    return s;
                }
                catch (Exception e)
                {
                    if (attempt < 10) { System.Threading.Thread.Sleep(300); continue; }
                    // 壊れている：中身を残したうえで止める（勝手に作り直さない）
                    try { File.Copy(path, path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
                    throw new Exception(L.F("設定ファイルを読めません（{0}）。キーを勝手に変えないよう、ここで止めました：{1}", e.Message, path));
                }
            }
            created = true;
            return new Settings { StreamKey = NewRandom(24), PublishPass = NewRandom(24), ApiPass = NewRandom(24) };
        }

        public static bool IsToken(string v) => v != null && System.Text.RegularExpressions.Regex.IsMatch(v, "^[a-z0-9]{16,64}$");

        public void Save(string path)
        {
            var d = new Dictionary<string, object> { ["streamKey"] = StreamKey, ["publishPass"] = PublishPass, ["apiPass"] = ApiPass ?? "", ["rtspPort"] = RtspPort, ["adapter"] = Adapter ?? "", ["selfGlobal"] = SelfGlobal, ["lang"] = Lang ?? "", ["theme"] = Theme ?? "" };
            // 書きかけのファイルを残さないよう、別名に書いてから置き換える
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
    }

    // ---------------------------------------------------------------- MAP-E（IPv4 共有回線）のポート計算
    public class MapE
    {
        public string Name;
        public bool Verified;
        public List<int[]> Ranges = new List<int[]>();

        public static MapE Detect(IPAddress v6)
        {
            if (v6 == null || v6.AddressFamily != AddressFamily.InterNetworkV6) return null;
            var b = v6.GetAddressBytes();
            string p32 = $"{b[0]:x2}{b[1]:x2}:{b[2]:x2}{b[3]:x2}";
            int offset, psidLen, psid; string name; bool verified;
            if (p32 == "2400:4050")
            {   // OCN バーチャルコネクト：オフセット 6、PSID 長 6（16 ポート × 63 区間）
                name = L.T("OCN バーチャルコネクト"); offset = 6; psidLen = 6; psid = b[6] & 0x3F; verified = true;
            }
            else if (new[] { "240b:0010", "240b:0011", "240b:0012", "240b:0250", "240b:0251", "240b:0252", "240b:0253" }.Contains(p32))
            {   // v6プラス：オフセット 4、PSID 長 8（16 ポート × 15 区間）
                name = L.T("v6プラス"); offset = 4; psidLen = 8; psid = b[6]; verified = false;
            }
            else return null;

            var m = new MapE { Name = name, Verified = verified };
            int size = 1 << (16 - offset - psidLen);
            for (int a = 1; a < (1 << offset); a++)
            {
                int start = (a << (16 - offset)) | (psid << (16 - offset - psidLen));
                m.Ranges.Add(new[] { start, start + size - 1 });
            }
            return m;
        }

        public bool Contains(int port) => Ranges.Any(r => port >= r[0] && port <= r[1]);

        public int PickPort()
        {
            var r = Ranges.FirstOrDefault(x => x[0] >= 8000) ?? Ranges[0];
            return r[0];
        }

        public string RangesText(int perLine = 5)
        {
            var cells = Ranges.Select(r => $"{r[0]}-{r[1]}".PadRight(12)).ToList();
            var sb = new StringBuilder();
            for (int i = 0; i < cells.Count; i += perLine)
                sb.AppendLine(string.Join(" ", cells.Skip(i).Take(perLine)).TrimEnd());
            return sb.ToString();
        }
    }

    // ---------------------------------------------------------------- ネットワーク情報
    public class NetInfo
    {
        public string LanIp;
        public IPAddress Ipv6;
        public string GlobalIp;
        public string Gateway;
        public string AdapterName;   // 使っているネットワーク（アダプター名）
        public bool IsDefault;       // インターネットへの既定の経路か
        public bool Fallback;        // 選んだネットワークが見つからず、自動で選んだ
        public string OuterRouter;   // 2 段目のルーター（プライベート IP）。null なら 1 段

        public class Candidate
        {
            public string Name, Description, Ip, Gateway;
            public IPAddress Ipv6;
            public bool IsDefault;
            public string Label => L.F("{0}（{1}、ゲートウェイ {2}）", Name, Ip, Gateway) + (IsDefault ? L.T("［既定の経路］") : "");
        }

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]
        static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        // インターネットにつながっている（IPv4 とゲートウェイがある）ネットワークの一覧
        public static List<Candidate> Candidates()
        {
            int bestIndex = -1;
            try
            {
                if (GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse("8.8.8.8").GetAddressBytes(), 0), out uint idx) == 0) bestIndex = (int)idx;
            }
            catch { }
            var list = new List<Candidate>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = ni.GetIPProperties();
                var gw = p.GatewayAddresses.Select(g => g.Address)
                          .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw == null) continue;
                var v4 = p.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (v4 == null) continue;
                int index = -2;
                try { index = p.GetIPv4Properties().Index; } catch { }
                list.Add(new Candidate
                {
                    Name = ni.Name, Description = ni.Description, Ip = v4.ToString(), Gateway = gw.ToString(),
                    Ipv6 = p.UnicastAddresses.Select(u => u.Address)
                            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && (a.GetAddressBytes()[0] & 0xE0) == 0x20),
                    IsDefault = index == bestIndex,
                });
            }
            return list.OrderByDescending(c => c.IsDefault).ToList();
        }

        // preferred（アダプター名）を使う。見つからなければ既定の経路のものを使う
        public static NetInfo Detect(string preferred)
        {
            var cands = Candidates();
            var c = (!string.IsNullOrEmpty(preferred) ? cands.FirstOrDefault(x => x.Name == preferred) : null);
            bool fallback = !string.IsNullOrEmpty(preferred) && c == null;
            c = c ?? cands.FirstOrDefault(x => x.IsDefault) ?? cands.FirstOrDefault();
            var info = new NetInfo { Fallback = fallback };
            if (c == null) return info;
            info.AdapterName = c.Name; info.LanIp = c.Ip; info.Gateway = c.Gateway; info.Ipv6 = c.Ipv6; info.IsDefault = c.IsDefault;
            return info;
        }

        // インターネット上の IPv4 として使える住所か（プライベート、ループバック、リンクローカル、CGNAT、マルチキャストなどは不可）
        public static bool IsPublicIPv4(string s, out string normalized)
        {
            normalized = null;
            if (!IPAddress.TryParse(s ?? "", out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            bool bad = b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                    || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2))
                    || (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                    || (b[0] == 198 && b[1] == 51 && b[2] == 100) || (b[0] == 203 && b[1] == 0 && b[2] == 113);
            if (bad) return false;
            normalized = ip.ToString();
            return true;
        }

        public void DetectGlobalIp()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("https://api.ipify.org");
                req.Timeout = 5000;
                using (var res = req.GetResponse())
                using (var sr = new StreamReader(res.GetResponseStream()))
                {
                    var s = sr.ReadToEnd().Trim();
                    if (IsPublicIPv4(s, out var norm)) GlobalIp = norm;
                }
            }
            catch { }
        }

        // 2 ホップ目がプライベート IP なら、ルーターが 2 段になっている可能性が高い
        public void DetectDoubleNat()
        {
            OuterRouter = null;
            if (!IsDefault) return;   // ping は既定の経路を通るので、既定でないネットワークは調べられない
            try
            {
                using (var ping = new Ping())
                {
                    var reply = ping.Send("8.8.8.8", 1500, new byte[32], new PingOptions(2, true));
                    var a = reply?.Address;
                    if (a != null && (reply.Status == IPStatus.TtlExpired) && IsPrivate(a) && a.ToString() != Gateway)
                        OuterRouter = a.ToString();
                }
            }
            catch { }
        }

        public static bool IsPrivate(IPAddress a)
        {
            var b = a.GetAddressBytes();
            if (b.Length != 4) return false;
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }
    }

    // ---------------------------------------------------------------- この PC からもグローバル IP の URL で見る
    // モデムは家の中からの自分宛て（グローバル IP）を折り返さないため、仮想アダプター（Microsoft KM-TEST Loopback Adapter）に
    // グローバル IP を付けて、この PC からの接続をそのまま自分のサーバーへ届ける。本物の有線・Wi-Fi には絶対に付けない
    // （付けると Windows がそのアダプターの DHCP を切り、ネットが切れることを確認済み）
    public static class SelfAccess
    {
        public class Loopback { public int Index; public string Name; public List<string> Addresses = new List<string>(); }

        public static Loopback Find()
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.Description.IndexOf("KM-TEST Loopback", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var lb = new Loopback { Name = ni.Name };
                try { lb.Index = ni.GetIPProperties().GetIPv4Properties().Index; } catch { continue; }
                lb.Addresses = ni.GetIPProperties().UnicastAddresses.Select(u => u.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."))
                    .Select(a => a.ToString()).ToList();
                return lb;
            }
            return null;
        }

        static string Encode(string s) => Convert.ToBase64String(Encoding.Unicode.GetBytes(s));

        // 仮想アダプターの IPv4 アドレスを globalIp だけにする PowerShell（null ならすべて外す）
        static string Script(Loopback lb, string globalIp)
        {
            if (globalIp != null && !NetInfo.IsPublicIPv4(globalIp, out globalIp)) throw new ArgumentException("globalIp");
            var sb = new StringBuilder(SysExe.PsPrologue + "$ErrorActionPreference = 'Stop';");
            // 念のため、実行時にも対象が仮想アダプターであることを確かめる
            sb.Append($"$a = NetAdapter\\Get-NetAdapter -InterfaceIndex {lb.Index}; if ($a.InterfaceDescription -notlike '*KM-TEST Loopback*') {{ exit 3 }};");
            sb.Append($"NetTCPIP\\Get-NetIPAddress -InterfaceIndex {lb.Index} -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object {{ $_.IPAddress -notlike '169.254.*' -and $_.IPAddress -ne {SysExe.Q(globalIp ?? "")} }} | NetTCPIP\\Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue;");
            if (globalIp != null)
                sb.Append($"if (-not (NetTCPIP\\Get-NetIPAddress -InterfaceIndex {lb.Index} -IPAddress {SysExe.Q(globalIp)} -ErrorAction SilentlyContinue)) {{ NetTCPIP\\New-NetIPAddress -InterfaceIndex {lb.Index} -IPAddress {SysExe.Q(globalIp)} -PrefixLength 32 -SkipAsSource $false | Out-Null }};");
            return sb.ToString();
        }

        // 仮想アダプターの IPv4 アドレスを、globalIp だけにする（null ならすべて外す）。UAC が 1 回出る
        public static bool ApplyElevated(string globalIp, out string error)
        {
            error = null;
            var lb = Find();
            if (lb == null) { error = L.T("仮想アダプター（Microsoft KM-TEST Loopback Adapter）がありません"); return false; }
            if (globalIp != null && !NetInfo.IsPublicIPv4(globalIp, out globalIp)) { error = L.T("グローバル IP が不正です"); return false; }
            try
            {
                var p = Process.Start(new ProcessStartInfo(SysExe.PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + Encode(Script(lb, globalIp)))
                    { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                p.WaitForExit();
                if (p.ExitCode == 3) { error = L.T("対象が仮想アダプターではないため中止しました"); return false; }
                var after = Find();
                bool ok = globalIp == null ? after == null || after.Addresses.Count == 0
                                           : after != null && after.Addresses.Count == 1 && after.Addresses[0] == globalIp;
                if (!ok) error = L.F("設定できませんでした（終了コード {0}）", p.ExitCode);
                return ok;
            }
            catch (System.ComponentModel.Win32Exception) { error = L.T("UAC が拒否されました"); return false; }
            catch (Exception e) { error = e.Message; return false; }
        }

        // 仮想アダプターを追加し、globalIp があれば住所も付ける。この exe を管理者として起動し直すので UAC は 1 回
        public static bool AddAdapterElevated(string globalIp, out string error)
        {
            error = null;
            if (globalIp != null && !NetInfo.IsPublicIPv4(globalIp, out globalIp)) globalIp = null;
            // exe の隣（ダウンロードフォルダなど）に置かれた偽の DLL や .config を、管理者権限で読み込まないよう、
            // 新しく作った空のフォルダに exe だけをコピーして、そちらを管理者として起動する
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VrcStreamServer", "helper", Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string copy = Path.Combine(dir, "VrcStreamServer.exe");
                File.Copy(System.Windows.Forms.Application.ExecutablePath, copy);
                var p = Process.Start(new ProcessStartInfo(copy, "--add-loopback " + (globalIp ?? ""))
                    { Verb = "runas", UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory });
                p.WaitForExit();
                if (p.ExitCode != 0) { error = L.F("仮想アダプターの追加に失敗しました（コード {0}）", p.ExitCode); return false; }
                for (int i = 0; i < 20; i++) { if (Find() != null) return true; System.Threading.Thread.Sleep(500); }
                error = L.T("追加しましたが、仮想アダプターが見つかりません"); return false;
            }
            catch (System.ComponentModel.Win32Exception) { error = L.T("UAC が拒否されました"); return false; }
            catch (Exception e) { error = e.Message; return false; }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        // 管理者として起動された側（--add-loopback）。0 = 成功
        public static int AddAdapterHelper(string globalIp)
        {
            if (Find() == null)
            {
                int rc = LoopbackInstaller.Install();
                if (rc != 0) return rc;
                for (int i = 0; i < 40 && Find() == null; i++) System.Threading.Thread.Sleep(500);
            }
            var lb = Find();
            if (lb == null) return 20;
            if (globalIp != null && NetInfo.IsPublicIPv4(globalIp, out globalIp))
            {
                var p = Process.Start(new ProcessStartInfo(SysExe.PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + Encode(Script(lb, globalIp)))
                    { UseShellExecute = false, CreateNoWindow = true });
                p.WaitForExit();
            }
            return 0;
        }

        // この PC から globalIp:port に実際につながるか
        public static bool CanConnect(string globalIp, int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect(globalIp, port, null, null);
                    return ar.AsyncWaitHandle.WaitOne(2000) && c.Connected;
                }
            }
            catch { return false; }
        }
    }

    // ---------------------------------------------------------------- 回線の速度
    public static class LinkSpeed
    {
        // Wi-Fi のリンク速度（受信・送信、Mbps）。netsh wlan show interfaces の "(Mbps)" の行を読む（1 行目が受信、2 行目が送信）
        public static Dictionary<string, double[]> WifiRates()
        {
            var result = new Dictionary<string, double[]>();
            try
            {
                var psi = new ProcessStartInfo(SysExe.Netsh, "wlan show interfaces")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.Default };
                string text;
                using (var p = Process.Start(psi)) { text = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); }
                string name = null; var rates = new List<double>();
                void Flush() { if (name != null && rates.Count >= 2) result[name] = new[] { rates[0], rates[1] }; }
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Trim();
                    int c = line.IndexOf(':');
                    if (c < 0) continue;
                    string key = line.Substring(0, c).Trim(), val = line.Substring(c + 1).Trim();
                    if (key == "Name" || key == "名前")
                    {
                        Flush(); name = val; rates = new List<double>();
                    }
                    else if (key.Contains("(Mbps)") && double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        rates.Add(v);
                }
                Flush();
            }
            catch { }
            return result;
        }

        // アダプターごとの送受信バイト数（累計）とリンク速度
        public static List<(string Name, bool Wireless, double LinkMbps, double Sent, double Received)> Adapters()
        {
            var list = new List<(string, bool, double, double, double)>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = ni.GetIPProperties();
                if (!p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
                var st = ni.GetIPStatistics();
                list.Add((ni.Name, ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, ni.Speed / 1e6, st.BytesSent, st.BytesReceived));
            }
            return list;
        }
    }

    // ---------------------------------------------------------------- Windows ファイアウォール
    public class FwRule
    {
        public string Id;          // 規則の内部名（GUID など）
        public string Name;        // 表示名
        public bool Enabled, Inbound, Allow;
        public bool Active;        // 実際に適用されている（ActiveStore にある）か
        public string Protocol, Port;
        public string Profile = "Any";   // Any / Public / Private / Domain（複数は "Private, Public"）
        public bool Matches(int port) => Enabled && Inbound && Allow && Protocol == "TCP" && Port == port.ToString();
        // category（Public / Private / DomainAuthenticated）のネットワークで有効か
        public bool Covers(string category)
        {
            if (string.IsNullOrEmpty(category) || Profile == "Any") return true;
            string want = category.StartsWith("Domain") ? "Domain" : category;
            return Profile.Split(',').Any(x => x.Trim() == want);
        }
    }

    // Windows の実行ファイルは、必ずシステムフォルダのものをフルパスで使う。
    // 名前だけで起動すると、exe と同じフォルダ（ダウンロードフォルダなど）に置かれた同名の偽物が、管理者権限で動くおそれがあるため
    // 作者への支援（寄付）のページ。空ならボタンを出さない
    public static class Donate
    {
        public const string GitHubSponsors = "";   // 承認されたら：https://github.com/sponsors/SoLSN-oA-H
        public const string KoFi = "https://ko-fi.com/SoL5noAH";     // 例：https://ko-fi.com/xxxx
        public const string Afdian = "https://afdian.com/a/SoL5noAH";   // 例：https://afdian.com/a/xxxx
        public static bool Any => All.Length > 0;
        public static string[] All => new[] { GitHubSponsors, KoFi, Afdian }.Where(IsSafe).ToArray();
        // https の決まったサイトだけ開く（ほかのものを開かないように）
        public static bool IsSafe(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
            ((u.Host == "github.com" && u.AbsolutePath.StartsWith("/sponsors/")) || u.Host == "ko-fi.com" || u.Host == "afdian.com" || u.Host == "www.afdian.com" || u.Host == "afdian.net" || u.Host == "ifdian.net");
        public static void Open(string url)
        {
            if (!IsSafe(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }

    public static class SysExe
    {
        // PowerShell に渡すスクリプトの先頭に付ける：モジュールは Windows の標準の場所からだけ読む（ユーザーのフォルダに置かれた偽物を使わない）
        public const string PsPrologue = "$env:PSModulePath = (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\\v1.0\\Modules');";
        // PowerShell の '…' 文字列に入れる値。' と、PowerShell が同じく引用符として扱う ‘ ’ ‚ ‛ を二重にする
        public static string Q(string s) => "'" + System.Text.RegularExpressions.Regex.Replace(s ?? "", "['\u2018\u2019\u201A\u201B]", m => m.Value + m.Value) + "'";
        static readonly string Sys = Environment.SystemDirectory;
        public static readonly string PowerShell = Path.Combine(Sys, "WindowsPowerShell", "v1.0", "powershell.exe");
        public static readonly string Netsh = Path.Combine(Sys, "netsh.exe");
        public static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    }

    public static class Firewall
    {
        public const string Prefix = "VRC Stream Server";
        public static string RuleName(int port) => $"{Prefix} (TCP {port})";

        static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        static string Q(string s) => SysExe.Q(s);

        // このアプリが作った規則（表示名が "VRC Stream Server" で始まるもの）の一覧
        public static List<FwRule> List()
        {
            string script = SysExe.PsPrologue +
                "[Console]::OutputEncoding = [Text.Encoding]::UTF8;" +
                $"$act = @(Get-NetFirewallRule -PolicyStore ActiveStore -DisplayName {Q(Prefix + "*")} -ErrorAction SilentlyContinue | ForEach-Object {{ $_.Name }});" +
                $"$a = @(Get-NetFirewallRule -DisplayName {Q(Prefix + "*")} -ErrorAction SilentlyContinue | ForEach-Object {{" +
                "  $pf = $_ | Get-NetFirewallPortFilter;" +
                "  [pscustomobject]@{ Id = $_.Name; Name = $_.DisplayName; Enabled = [string]$_.Enabled; Dir = [string]$_.Direction;" +
                "                     Action = [string]$_.Action; Proto = [string]$pf.Protocol; Port = [string]($pf.LocalPort -join ',');" +
                "                     Active = [string]($act -contains $_.Name); Profile = [string]$_.Profile } });" +
                "ConvertTo-Json -InputObject $a -Compress";
            var psi = new ProcessStartInfo(SysExe.PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + Encode(script))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                string json = p.StandardOutput.ReadToEnd();
                p.WaitForExit(20000);
                var list = new List<FwRule>();
                if (string.IsNullOrWhiteSpace(json)) return list;
                var obj = new JavaScriptSerializer().DeserializeObject(json);
                var items = obj as object[] ?? (obj is Dictionary<string, object> one ? new object[] { one } : new object[0]);
                foreach (Dictionary<string, object> d in items)
                {
                    list.Add(new FwRule
                    {
                        Id = d["Id"] as string, Name = d["Name"] as string,
                        Enabled = (d["Enabled"] as string) == "True", Inbound = (d["Dir"] as string) == "Inbound",
                        Allow = (d["Action"] as string) == "Allow", Protocol = d["Proto"] as string, Port = d["Port"] as string,
                        Active = (d["Active"] as string) == "True",
                        Profile = d.ContainsKey("Profile") ? (d["Profile"] as string ?? "Any") : "Any",
                    });
                }
                return list;
            }
        }

        // 受信許可の規則（TCP port）が実際に適用されているか。重複はここでは問題にしない（「規則の管理」で消せる）
        // ※ 作り直し（削除→追加）でファイアウォールが不調になる環境があったため、使える規則があれば触らない
        public static bool HasRule(int port, List<FwRule> rules = null, string category = null)
        {
            rules = rules ?? List();
            return rules.Any(r => r.Matches(port) && r.Active && r.Covers(category));
        }

        // GetAdapterId は GUID を返すため dynamic では読めない。使うところまでを、Windows の定義（netlistmgr.h）と同じ順で書く
        [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface INetworkConnection
        {
            [return: MarshalAs(UnmanagedType.IDispatch)] object GetNetwork();
            bool IsConnectedToInternet { get; }
            bool IsConnected { get; }
            int GetConnectivity();
            Guid GetConnectionId();
            Guid GetAdapterId();
        }

        // ネットワークの種類（Public / Private / DomainAuthenticated）。分からなければ null
        // 15 秒ごとに呼ぶので、PowerShell は起動せず、Windows の Network List Manager に直接聞く
        public static string Category(string adapterName)
        {
            if (string.IsNullOrEmpty(adapterName)) return null;
            try
            {
                var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == adapterName);
                if (ni == null) return null;
                var id = new Guid(ni.Id);
                dynamic nlm = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
                foreach (object o in nlm.GetNetworkConnections())
                {
                    try
                    {
                        var c = (INetworkConnection)o;
                        if (c.GetAdapterId() != id) continue;
                        int cat = (int)((dynamic)c.GetNetwork()).GetCategory();
                        return cat == 0 ? "Public" : cat == 1 ? "Private" : cat == 2 ? "DomainAuthenticated" : null;
                    }
                    catch { }   // 切れかけの接続などは読めないことがある
                }
            }
            catch { }
            return null;
        }

        public static string CategoryJa(string c) =>
            c == "Public" ? L.T("パブリック") : c == "Private" ? L.T("プライベート") : c != null && c.StartsWith("Domain") ? L.T("ドメイン") : L.T("不明");

        // 保存はされているが Windows に適用されていない規則があるか（ファイアウォールの不調）
        public static bool SavedButInactive(int port, List<FwRule> rules = null)
        {
            rules = rules ?? List();
            return rules.Any(r => r.Matches(port)) && !rules.Any(r => r.Matches(port) && r.Active);
        }

        // 管理者権限（UAC 1 回）で removeIds の規則を消し、addPort の規則を 1 件だけ作る（同じポートの重複も消す）
        public static bool ApplyElevated(IEnumerable<string> removeIds, int? addPort, out string error, string program = null)
        {
            error = null;
            var ids = (removeIds ?? Enumerable.Empty<string>()).ToList();
            if (addPort != null)
                ids.AddRange(List().Where(r => r.Port == addPort.ToString()).Select(r => r.Id));   // 同じポートは作り直す
            // 規則の ID は Windows が付けたもの。ワイルドカードや改行など、ID に普通は入らない文字を含むものは扱わない
            ids = ids.Where(i => !string.IsNullOrEmpty(i) && System.Text.RegularExpressions.Regex.IsMatch(i, @"^[A-Za-z0-9{}()\-_. ]+$")).Distinct().ToList();
            if (ids.Count == 0 && addPort == null) return true;

            // 管理者権限ではファイルを書かない（一時フォルダへの書き込みを悪用されないように）。結果は実際の規則を読み直して判定する
            var sb = new StringBuilder(SysExe.PsPrologue + "$ErrorActionPreference = 'Stop'; try {");
            foreach (var id in ids) sb.Append($"NetSecurity\\Remove-NetFirewallRule -Name ([WildcardPattern]::Escape({Q(id)})) -ErrorAction SilentlyContinue;");
            if (addPort != null)
                sb.Append($"NetSecurity\\New-NetFirewallRule -DisplayName {Q(RuleName(addPort.Value))} -Group {Q(Prefix)} -Direction Inbound -Protocol TCP -LocalPort {addPort} -Action Allow -Profile Any" +
                          (program != null ? $" -Program {Q(program)}" : "") + " | Out-Null;");
            sb.Append("} catch { exit 1 }");
            try
            {
                var p = Process.Start(new ProcessStartInfo(SysExe.PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + Encode(sb.ToString()))
                    { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                p.WaitForExit();
                // 環境によっては規則を作れていても New-NetFirewallRule がエラーを返すため、実際の規則で判定する
                var after = List();
                bool removed = !after.Any(r => ids.Contains(r.Id));
                bool added = addPort == null || HasRule(addPort.Value, after);
                if (removed && added) return true;
                if (addPort != null && SavedButInactive(addPort.Value, after))
                {
                    error = L.T("規則は保存されましたが、Windows に適用されていません。PC を再起動してから、もう一度サーバーを起動してください");
                    return false;
                }
                error = (!removed ? L.T("削除できなかった規則があります") : L.T("規則を追加できませんでした")) + L.F("（終了コード {0}）", p.ExitCode);
                return false;
            }
            catch (System.ComponentModel.Win32Exception) { error = L.T("UAC が拒否されました"); return false; }
            catch (Exception e) { error = e.Message; return false; }
        }
    }

    // ---------------------------------------------------------------- ルーター（UPnP）
    public class UpnpMapping
    {
        public int Port;
        public string Client;
        public bool Enabled;
    }

    public static class Upnp
    {
        public const string Desc = "VRC Stream Server";

        static dynamic Collection()
        {
            dynamic nat = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.NATUPnP"));
            dynamic col = nat.StaticPortMappingCollection;
            if (col == null) throw new Exception(L.T("ルーターが UPnP に応答しません"));
            return col;
        }

        // このアプリが登録したもの（説明が "VRC Stream Server"）の一覧
        public static List<UpnpMapping> List()
        {
            var list = new List<UpnpMapping>();
            foreach (dynamic m in Collection())
            {
                if ((string)m.Protocol != "TCP" || (string)m.Description != Desc) continue;
                list.Add(new UpnpMapping { Port = (int)m.ExternalPort, Client = (string)m.InternalClient, Enabled = (bool)m.Enabled });
            }
            return list;
        }

        // TCP port → lanIp:port を登録する。同じポートで宛先が古い自分の登録は置き換える（他のポートには触れない）
        public static string Map(int port, string lanIp)
        {
            dynamic col = Collection();
            bool conflict = false, exists = false, replace = false;
            foreach (dynamic m in col)
            {
                if ((string)m.Protocol != "TCP" || (int)m.ExternalPort != port) continue;
                if ((string)m.Description != Desc) { conflict = true; continue; }
                if ((string)m.InternalClient == lanIp && (int)m.InternalPort == port) exists = true; else replace = true;
            }
            if (conflict) throw new Exception(L.F("TCP {0} は別の機器・アプリが使用中", port));
            if (replace) col.Remove(port, "TCP");
            if (!exists) col.Add(port, "TCP", port, lanIp, true, Desc);
            return $"TCP {port} → {lanIp}:{port}";
        }

        // client を指定したときは、その宛先への自分の登録だけ消す（同じ LAN の別の PC が登録したものは消さない）
        public static void Remove(int port, string client = null)
        {
            dynamic col = Collection();
            foreach (dynamic m in col)
            {
                if ((string)m.Protocol == "TCP" && (int)m.ExternalPort == port && (string)m.Description == Desc
                    && (client == null || (string)m.InternalClient == client)) { col.Remove(port, "TCP"); return; }
            }
        }

        // 登録したことをファイルに残しておく。アプリが強制終了しても、次に起動したときに消せるように
        public static void SaveRecord(string path, int port, string client) =>
            File.WriteAllText(path, port + "\n" + client, new UTF8Encoding(false));
        public static bool LoadRecord(string path, out int port, out string client)
        {
            port = 0; client = null;
            try
            {
                var lines = File.ReadAllText(path).Split('\n');
                return lines.Length >= 2 && int.TryParse(lines[0].Trim(), out port) && IPAddress.TryParse(client = lines[1].Trim(), out _);
            }
            catch { return false; }
        }
    }

    public static class Updates
    {
        const string ApiUrl = "https://api.github.com/repos/SoLSN-oA-H/vrc-stream-server/releases/latest";
        public const string ReleasesUrl = "https://github.com/SoLSN-oA-H/vrc-stream-server/releases/latest";
        const int MaxResponseBytes = 1024 * 1024;
        const int MaxExeBytes = 200 * 1024 * 1024;
        const string ReleaseKey = "RUNTMSAAAAB-2jqejR2aIr7NiTeaDesJQEn-m6RFmD-c8MiJC-Z4NOLr-d-DpFv_jAT8dDUnvjznu1ohehkj6ibhVR4wA4sy";
        const string DownloadRoot = "https://github.com/SoLSN-oA-H/vrc-stream-server/releases/download/";
        static readonly object CleanupGate = new object();
        static bool downloadStarted;

        internal static string ExePath => System.Windows.Forms.Application.ExecutablePath;
        internal static Version Current => Version3(typeof(Updates).Assembly.GetName().Version);
        static Version Version3(Version v) => new Version(v.Major, v.Minor, v.Build);
        // 起動時に片付けるので、利用者が自分で付けた控えの名前（.old.exe など）と重ならない名前にする
        static string StagedPath(string exe) => Path.ChangeExtension(exe, ".update-new.exe");
        static string BackupPath(string exe) => Path.ChangeExtension(exe, ".update-old.exe");

        public sealed class Release
        {
            public string Tag { get; }
            public Version Version { get; }
            internal string Signature, Key;   // Download で確かめた署名。入れ替えた後にもう一度使う
            internal Release(string tag, Version version) { Tag = tag; Version = version; }
        }

        internal sealed class SignatureException : Exception { }

        public static Version ParseTag(string tag)
        {
            if (tag == null || !System.Text.RegularExpressions.Regex.IsMatch(tag, @"\Av?[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z"))
                return null;
            return Version.Parse(tag[0] == 'v' ? tag.Substring(1) : tag);
        }

        // null は通信失敗、または版を判定できない応答。
        public static Release GetLatest()
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(ApiUrl);
                request.Method = "GET";
                request.UserAgent = "VrcStreamServer";
                request.Timeout = request.ReadWriteTimeout = 10000;
                request.AllowAutoRedirect = false;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaxResponseBytes) return null;
                    using (var stream = response.GetResponseStream())
                    using (var body = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int n;
                        while ((n = stream.Read(buffer, 0, Math.Min(buffer.Length, MaxResponseBytes + 1 - (int)body.Length))) > 0)
                        {
                            if (body.Length + n > MaxResponseBytes) return null;
                            body.Write(buffer, 0, n);
                        }
                        var json = new UTF8Encoding(false, true).GetString(body.ToArray());
                        var fields = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                        string tag = fields != null && fields.TryGetValue("tag_name", out var value) ? value as string : null;
                        var version = ParseTag(tag);
                        return version == null ? null : new Release(tag, version);
                    }
                }
            }
            catch (WebException ex) { ex.Response?.Dispose(); return null; }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal static void Download(Release release, string exe, Action<long, long> progress, CancellationToken token
#if UPDATE_TEST
            , string testKey = ReleaseKey
#endif
            )
        {
            if (release == null || ParseTag(release.Tag) != release.Version || release.Version <= Current)
                throw new InvalidDataException(L.T("今より新しい版ではありません。"));
            string staged = StagedPath(exe), part = staged + ".part";
            string url = DownloadRoot + release.Tag + "/VrcStreamServer.exe";
            string key = ReleaseKey;
#if UPDATE_TEST
            url = "http://127.0.0.1:18080/" + release.Tag + "/VrcStreamServer.exe";
            key = testKey;
#endif
            bool ownsPart = false;
            try
            {
                FileStream file;
                lock (CleanupGate)
                {
                    downloadStarted = true; // 起動時の再試行で今回の一時ファイルを消さない。
                    File.Delete(staged);
                    File.Delete(part);
                    file = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
                    ownsPart = true;
                }
                using (file)
                using (var sig = new MemoryStream())
                {
                    Receive(url + ".sig", sig, 512, null, token, true);
                    string signature = Encoding.ASCII.GetString(sig.ToArray());
                    if (!SignatureShape(signature)) throw new SignatureException();
                    Receive(url, file, MaxExeBytes, progress, token, false);
                    release.Signature = signature; release.Key = key;
                    CheckSignature(file, release);
                }
                using (File.OpenRead(part))
                {
                    AssemblyName assembly;
                    try { assembly = AssemblyName.GetAssemblyName(part); }
                    catch (BadImageFormatException) { throw new InvalidDataException(L.T("ファイルのアプリ名または版が一致しません。")); }
                    if (assembly.Name != "VrcStreamServer" || Version3(assembly.Version) != release.Version)
                        throw new InvalidDataException(L.T("ファイルのアプリ名または版が一致しません。"));
                }
                token.ThrowIfCancellationRequested();
                File.Move(part, staged);
            }
            finally { if (ownsPart) TryDelete(part); }
        }

        static void Receive(string url, Stream output, int max, Action<long, long> progress, CancellationToken token, bool signature)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "VrcStreamServer";
            request.AllowAutoRedirect = true;
            request.Timeout = request.ReadWriteTimeout = 30000;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(30000);
                try
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        var uri = response.ResponseUri;
                        bool transportOk = uri.Scheme == Uri.UriSchemeHttps;
#if UPDATE_TEST
                        transportOk = uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port == 18080;
#endif
                        if (!transportOk || response.StatusCode != HttpStatusCode.OK)
                            throw new IOException(L.T("更新ファイルを取得できませんでした。"));
                        long length = response.ContentLength, total = 0;
                        if (length > max) throw signature ? (Exception)new SignatureException() : new IOException(L.T("更新ファイルの大きさが正しくありません。"));
                        using (var input = response.GetResponseStream())
                        {
                            var buffer = new byte[81920];
                            int n;
                            progress?.Invoke(0, length);
                            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                deadline.Token.ThrowIfCancellationRequested();
                                deadline.CancelAfter(30000);   // 全体ではなく、30 秒まったく届かないときだけ中止する（遅い回線でも最後まで落とせるように）
                                total += n;
                                if (total > max) throw signature ? (Exception)new SignatureException() : new IOException(L.T("更新ファイルの大きさが正しくありません。"));
                                output.Write(buffer, 0, n);
                                progress?.Invoke(total, length);
                            }
                            if (length >= 0 && length != total)
                                throw new IOException(L.T("更新ファイルの大きさが正しくありません。"));
                        }
                    }
                }
                catch (WebException ex) { ex.Response?.Dispose(); throw; }
                finally
                {
                    token.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested) throw new TimeoutException(L.T("更新ファイルのダウンロードがタイムアウトしました。"));
                }
            }
        }

        static void CheckSignature(FileStream file, Release release)
        {
            file.Position = 0;
            using (var sha = SHA256.Create())
            {
                var hex = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                if (!SignatureOk(release.Version, hex, file.Length, release.Signature, release.Key)) throw new SignatureException();
            }
        }

        static bool SignatureShape(string s) => s != null && System.Text.RegularExpressions.Regex.IsMatch(s, @"\A[A-Za-z0-9_-]{40,200}\z");

        internal static bool SignatureOk(Version version, string hex, long size, string signature, string publicKey)
        {
            if (!SignatureShape(signature)) return false;
            try
            {
                var message = Encoding.UTF8.GetBytes("vrc-stream-server-update\n" + version.ToString(3) + "\n" + hex + "\n" + size.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using (var key = CngKey.Import(Base64Url(publicKey), CngKeyBlobFormat.EccPublicBlob))
                using (var signer = new ECDsaCng(key) { HashAlgorithm = CngAlgorithm.Sha256 })
                    return signer.VerifyData(message, Base64Url(signature));
            }
            catch (FormatException) { return false; }
            catch (CryptographicException) { return false; }
        }

        static byte[] Base64Url(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - s.Length % 4) % 4));

        internal static void Install(string exe, Release release)
        {
            Install(exe, release, path =>
            {
                using (var process = Process.Start(new ProcessStartInfo(path, "--restarted") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) }))
                    if (process == null) throw new IOException(L.T("新しい版を起動できませんでした。"));
            });
        }

        internal static void Install(string exe, Release release, Action<string> restart)
        {
            string staged = StagedPath(exe), backup = BackupPath(exe);
            if (!File.Exists(exe) || !File.Exists(staged)) throw new FileNotFoundException(L.T("入れ替える exe が見つかりません。"));
            File.Delete(backup);
            File.Move(exe, backup);
            bool installed = false;
            try
            {
                File.Move(staged, exe);
                installed = true;
                // 確かめてから起動するまでに差し替えられないよう、書き込みも削除もできない形で開いたまま、もう一度確かめて起動する
                using (var held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckSignature(held, release);
                    restart(exe);
                }
            }
            catch (Exception error)
            {
                try
                {
                    if (installed) MoveBack(exe, staged);
                    MoveBack(backup, exe);
                }
                catch (Exception restore)
                {
                    throw new IOException(L.F("元に戻せませんでした。控え：{0}", backup), new AggregateException(error, restore));
                }
                throw;
            }
        }

        // ウイルス対策などが一瞬つかんでいるだけなら、待てば戻せる
        static void MoveBack(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { File.Move(from, to); return; }
                catch (IOException) when (i < 10) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) when (i < 10) { Thread.Sleep(300); }
            }
        }

        internal static void DiscardStaged(string exe) => TryDelete(StagedPath(exe));

        internal static async System.Threading.Tasks.Task CleanUpAsync(string exe)
        {
            var staged = StagedPath(exe);
            for (int i = 0; i < 5; i++)
            {
                lock (CleanupGate)
                {
                    if (downloadStarted || !File.Exists(exe)) return;
                    if (TryDelete(BackupPath(exe)) & TryDelete(staged) & TryDelete(staged + ".part")) return;
                }
                await System.Threading.Tasks.Task.Delay(1000).ConfigureAwait(false);
            }
        }

        static bool TryDelete(string path)
        {
            try { File.Delete(path); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    // ---------------------------------------------------------------- MediaMTX
    public static class MediaMtx
    {
        public const string Version = "v1.23.0";
        public const string ZipSha256 = "4bd2a2d5347c9644faa1479aacfb6bd7d376870f4b27a60de829ac8d3c5a1534";
        public static string ZipUrl => $"https://github.com/bluenviron/mediamtx/releases/download/{Version}/mediamtx_{Version}_windows_amd64.zip";

        // exe に同梱した MediaMTX（vendor の zip を埋め込み）を展開する。同梱されていなければ false
        static string bundledExeSha;
        static string Sha(Stream st) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(st)).Replace("-", "").ToLowerInvariant(); }

        // 展開済みの mediamtx.exe が、exe に入っているものと同じか（差し替えられていないか、古い版のままでないか）
        public static bool IsIntact(string dir)
        {
            string exe = Path.Combine(dir, "mediamtx.exe");
            if (!File.Exists(exe)) return false;
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("mediamtx.zip"))
            {
                if (res == null) return true;   // 埋め込みのない開発用ビルド：ダウンロード時に SHA256 を確認済み
                if (bundledExeSha == null)
                    using (var z = new ZipArchive(res, ZipArchiveMode.Read))
                    using (var e = z.GetEntry("mediamtx.exe").Open()) bundledExeSha = Sha(e);
            }
            try { using (var f = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read)) return Sha(f) == bundledExeSha; }
            catch { return false; }
        }

        public static bool ExtractBundled(string dir, Action<string> progress)
        {
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("mediamtx.zip"))
            {
                if (res == null) return false;
                progress?.Invoke(L.T("MediaMTX を展開中..."));
                Directory.CreateDirectory(dir);
                var buf = new MemoryStream();
                res.CopyTo(buf);
                string hash;
                using (var sha = SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(buf.ToArray())).Replace("-", "").ToLowerInvariant();
                if (hash != ZipSha256) throw new Exception(L.F("SHA256 が一致しません（{0}）。中止しました。", hash));
                buf.Position = 0;
                using (var z = new ZipArchive(buf, ZipArchiveMode.Read))
                {
                    foreach (var e in z.Entries)
                    {
                        if (e.FullName != "mediamtx.exe" && e.FullName != "LICENSE") continue;
                        e.ExtractToFile(Path.Combine(dir, e.FullName), true);
                    }
                }
                return true;
            }
        }

        public static void Download(string dir, Action<string> progress)
        {
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(Path.GetTempPath(), $"mediamtx_{Version}_{Guid.NewGuid():N}.zip");
            try
            {
                progress?.Invoke(L.F("MediaMTX {0} をダウンロード中...", Version));
                using (var wc = new WebClient())
                {
                    wc.DownloadProgressChanged += (s, e) => progress?.Invoke(L.F("MediaMTX {0} をダウンロード中... {1}%", Version, e.ProgressPercentage));
                    wc.DownloadFileTaskAsync(ZipUrl, zip).GetAwaiter().GetResult();
                }
                string hash;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(zip))
                    hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                if (hash != ZipSha256) throw new Exception(L.F("SHA256 が一致しません（{0}）。中止しました。", hash));
                using (var z = ZipFile.OpenRead(zip))
                {
                    foreach (var e in z.Entries)
                    {
                        if (e.FullName != "mediamtx.exe" && e.FullName != "LICENSE") continue;
                        e.ExtractToFile(Path.Combine(dir, e.FullName), true);
                    }
                }
            }
            finally { try { File.Delete(zip); } catch { } }
        }

        public static string Template()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("mediamtx.template.yml"))
            using (var sr = new StreamReader(s, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static void WriteConfig(string path, Settings st)
        {
            string yml = Template()
                .Replace("__RTSP_PORT__", st.RtspPort.ToString())
                .Replace("__RTMP_ADDR__", "127.0.0.1:1935")
                .Replace("__PUB_PASS__", st.PublishPass)
                .Replace("__STREAM_PATH__", "live/" + st.StreamKey)
                .Replace("__API_PASS__", st.ApiPass)
                .Replace("__PUB_IPS__", "[\"127.0.0.1\", \"::1\"]");   // OBS は同じ PC からだけ配信できる
            if (!Settings.IsToken(st.StreamKey) || !Settings.IsToken(st.PublishPass) || !Settings.IsToken(st.ApiPass))
                throw new InvalidDataException("settings");
            File.WriteAllText(path, yml, new UTF8Encoding(false));
        }

        // 前回の異常終了などで残った、このフォルダの mediamtx.exe を止める
        public static void KillOrphans(string exePath)
        {
            foreach (var p in Process.GetProcessesByName("mediamtx"))
            {
                try
                {
                    if (string.Equals(p.MainModule.FileName, exePath, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
        }

        // MediaMTX が内部で使うポート（RTMP 127.0.0.1:1935、API 127.0.0.1:9997）。RTSP のポートにすると起動できない
        public static bool IsReservedPort(int port) => port == 1935 || port == 9997;

        public static bool PortInUse(int port)
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        }
    }

    // ---------------------------------------------------------------- MediaMTX の API
    // ---------------------------------------------------------------- 視聴者の IP から国・回線を調べる（ip-api.com、非商用は無料）
    // 同じ IP は一度だけ調べる。失敗したら 1 分待つ。プライベート IP やこの PC は調べない
    public class IpGeo { public string Country, Region, City, Isp; public bool Mobile, Proxy, Hosting; }

    public static class GeoLookup
    {
        static readonly Dictionary<string, IpGeo> cache = new Dictionary<string, IpGeo>();
        static readonly HashSet<string> pending = new HashSet<string>();
        static DateTime nextAllowed = DateTime.MinValue;

        public static IpGeo Get(string ip) { lock (cache) return cache.TryGetValue(ip, out var g) ? g : null; }
        public static void Clear() { lock (cache) cache.Clear(); }

        static string ApiLang() => L.Lang == "ja" ? "ja" : L.Lang == "zh" ? "zh-CN" : "en";

        public static void Request(IEnumerable<string> ips, Action done)
        {
            List<string> need;
            lock (cache)
            {
                if (DateTime.UtcNow < nextAllowed) return;
                need = ips.Distinct().Where(ip => !cache.ContainsKey(ip) && !pending.Contains(ip)
                    && IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork && !NetInfo.IsPrivate(a)).Take(100).ToList();
                if (need.Count == 0) return;
                foreach (var ip in need) pending.Add(ip);
            }
            string lang = ApiLang();
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("http://ip-api.com/batch?fields=status,country,regionName,city,isp,mobile,proxy,hosting,query&lang=" + lang);
                    req.Method = "POST"; req.ContentType = "application/json"; req.Timeout = 8000; req.UserAgent = "VrcStreamServer";
                    var body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(need));
                    using (var st = req.GetRequestStream()) st.Write(body, 0, body.Length);
                    string text;
                    using (var res = req.GetResponse()) using (var rd = new StreamReader(res.GetResponseStream(), Encoding.UTF8)) text = rd.ReadToEnd();
                    var arr = (object[])new JavaScriptSerializer().DeserializeObject(text);
                    lock (cache)
                    {
                        foreach (Dictionary<string, object> d in arr)
                        {
                            string ip = d.TryGetValue("query", out var q) ? q as string : null;
                            if (ip == null || !(d.TryGetValue("status", out var stt) && (stt as string) == "success")) { if (ip != null) cache[ip] = new IpGeo(); continue; }
                            string S(string k) => d.TryGetValue(k, out var v) ? v as string ?? "" : "";
                            bool B(string k) => d.TryGetValue(k, out var v) && v is bool b && b;
                            cache[ip] = new IpGeo { Country = S("country"), Region = S("regionName"), City = S("city"), Isp = S("isp"), Mobile = B("mobile"), Proxy = B("proxy"), Hosting = B("hosting") };
                        }
                    }
                }
                catch { lock (cache) nextAllowed = DateTime.UtcNow.AddMinutes(1); }
                finally { lock (cache) foreach (var ip in need) pending.Remove(ip); done?.Invoke(); }
            });
        }
    }

    public class StatusSnapshot
    {
        public bool Online;
        public string Codecs = "";
        public double InboundBytes;
        public List<(string Id, string Addr, double OutBytes)> Viewers = new List<(string, string, double)>();
        public Dictionary<string, double> Discarded = new Dictionary<string, double>();
    }

    public static class Api
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static string Password;   // MediaMTX の API のパスワード（settings.ApiPass）

        static object Get(string path)
        {
            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:9997/v3/" + path);
            req.Timeout = 1500;
            req.Proxy = null;
            if (Password != null) req.Headers[HttpRequestHeader.Authorization] = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("api:" + Password));
            using (var res = req.GetResponse())
            using (var sr = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                return Json.DeserializeObject(sr.ReadToEnd());
        }

        static double Num(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v != null ? Convert.ToDouble(v) : 0;

        public static StatusSnapshot Fetch()
        {
            var snap = new StatusSnapshot();
            var paths = (Dictionary<string, object>)Get("paths/list");
            foreach (Dictionary<string, object> p in (object[])paths["items"])
            {
                snap.Online = p.TryGetValue("online", out var o) && o is bool ob && ob;
                snap.InboundBytes = Convert.ToDouble(p["inboundBytes"]);
                if (p.TryGetValue("tracks2", out var t) && t is object[] tracks)
                    snap.Codecs = string.Join(", ", tracks.Cast<Dictionary<string, object>>().Select(x => x["codec"] as string));
            }
            // 視聴者は「見ている（state=read）」セッションだけ。つないだだけのスキャナーなどは数えない
            var sessions = (Dictionary<string, object>)Get("rtspsessions/list");
            foreach (Dictionary<string, object> c in (object[])sessions["items"])
            {
                if (!(c.TryGetValue("state", out var st) && (st as string) == "read")) continue;
                string id = c["id"] as string, addr = c["remoteAddr"] as string;
                if (id == null || addr == null) continue;
                snap.Viewers.Add((id, addr, Num(c, "outboundBytes")));
                snap.Discarded[id] = Num(c, "outboundRTPPacketsDiscarded");   // サーバーが送りきれずに捨てたパケット
            }
            return snap;
        }
    }
    // ---------------------------------------------------------------- 仮想アダプター（Microsoft KM-TEST Loopback Adapter）の追加
    // Windows に入っている netloop.inf（*MSLOOP）を、devcon と同じ手順（SetupAPI）で入れる。管理者で実行すること
    public static class LoopbackInstaller
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwnd);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid classGuid, string desc, IntPtr hwnd, int flags, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int property, byte[] buffer, int size);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiCallClassInstaller(int function, IntPtr set, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string infPath, int flags, out bool reboot);

        const int DICD_GENERATE_ID = 1, SPDRP_HARDWAREID = 1, DIF_REGISTERDEVICE = 0x19, DIF_REMOVE = 5, INSTALLFLAG_FORCE = 1;
        const string HwId = "*MSLOOP";

        // 0 = 成功。それ以外はどこで失敗したかのコード
        public static int Install()
        {
            if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess) return 11;
            string inf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "netloop.inf");
            if (!File.Exists(inf)) return 12;
            var netClass = new Guid("4d36e972-e325-11ce-bfc1-08002be10318");
            IntPtr set = SetupDiCreateDeviceInfoList(ref netClass, IntPtr.Zero);
            if (set == new IntPtr(-1)) return 13;
            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                if (!SetupDiCreateDeviceInfoW(set, "Net", ref netClass, null, IntPtr.Zero, DICD_GENERATE_ID, ref data)) return 14;
                byte[] id = Encoding.Unicode.GetBytes(HwId + "\0\0");
                if (!SetupDiSetDeviceRegistryPropertyW(set, ref data, SPDRP_HARDWAREID, id, id.Length)) return 15;
                if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, set, ref data)) return 16;
                if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, HwId, inf, INSTALLFLAG_FORCE, out _))
                {
                    SetupDiCallClassInstaller(DIF_REMOVE, set, ref data);   // 中途半端な機器を残さない
                    return 17;
                }
                return 0;
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}
