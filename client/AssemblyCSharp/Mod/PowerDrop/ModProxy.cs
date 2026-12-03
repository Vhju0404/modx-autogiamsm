using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AutoGiamSM.ClientMod
{
    public static class ModProxy
    {
        public const int ConnectTimeoutMs = 4500;

        private enum ProxyKind
        {
            None = 0,
            Http = 1,
            Socks5 = 2
        }

        private static volatile string _lastErrorText = string.Empty;

        public static string LastErrorText
        {
            get { return _lastErrorText; }
        }

        public static void ClearError()
        {
            _lastErrorText = string.Empty;
        }

        public static TcpClient Connect(string targetHost, int targetPort)
        {
            _lastErrorText = string.Empty;
            string rawProxy = ModConfig.ProxyRaw;
            if (string.IsNullOrEmpty(rawProxy) || rawProxy.Trim().Length == 0)
            {
                return ConnectDirect(targetHost, targetPort, ConnectTimeoutMs);
            }

            ProxyKind kind;
            string proxyHost;
            int proxyPort;
            string user;
            string pass;
            if (!TryParseProxy(rawProxy, out kind, out proxyHost, out proxyPort, out user, out pass))
            {
                _lastErrorText = "Lỗi kết nối Proxy: định dạng proxy không hợp lệ";
                ModBridge.SendLog("ERROR", _lastErrorText);
                throw new IOException(_lastErrorText);
            }

            TcpClient tcp = null;
            try
            {
                tcp = ConnectDirect(proxyHost, proxyPort, ConnectTimeoutMs);
                tcp.ReceiveTimeout = ConnectTimeoutMs;
                tcp.SendTimeout = ConnectTimeoutMs;
                NetworkStream stream = tcp.GetStream();

                if (kind == ProxyKind.Http)
                {
                    PerformHttpConnect(stream, targetHost, targetPort, user, pass);
                }
                else
                {
                    PerformSocks5Connect(stream, targetHost, targetPort, user, pass);
                }

                tcp.ReceiveTimeout = 0;
                tcp.SendTimeout = 0;
                return tcp;
            }
            catch (Exception ex)
            {
                if (tcp != null)
                {
                    try { tcp.Close(); } catch { }
                }
                string msg = ex.Message ?? "Không rõ lỗi";
                _lastErrorText = msg.StartsWith("Lỗi kết nối Proxy:", StringComparison.Ordinal)
                    ? msg
                    : ("Lỗi kết nối Proxy: " + msg);
                ModBridge.SendLog("ERROR", _lastErrorText);
                throw new IOException(_lastErrorText, ex);
            }
        }

        private static TcpClient ConnectDirect(string host, int port, int timeoutMs)
        {
            TcpClient tcp = new TcpClient();
            tcp.NoDelay = true;
            IAsyncResult ar = null;
            WaitHandle waitHandle = null;
            try
            {
                ar = tcp.BeginConnect(host, port, null, null);
                waitHandle = ar.AsyncWaitHandle;
                if (!waitHandle.WaitOne(timeoutMs, false))
                {
                    try { tcp.Close(); } catch { }
                    throw new TimeoutException("Hết thời gian kết nối máy chủ");
                }
                tcp.EndConnect(ar);
                return tcp;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
            finally
            {
                if (waitHandle != null)
                {
                    try { waitHandle.Close(); } catch { }
                }
            }
        }

        private static bool TryParseProxy(
            string raw,
            out ProxyKind kind,
            out string host,
            out int port,
            out string user,
            out string pass)
        {
            kind = ProxyKind.Http;
            host = string.Empty;
            port = 0;
            user = string.Empty;
            pass = string.Empty;

            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }

            string s = raw.Trim();
            if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase))
            {
                kind = ProxyKind.Socks5;
                s = s.Substring(9);
            }
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                kind = ProxyKind.Http;
                s = s.Substring(8);
            }
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                kind = ProxyKind.Http;
                s = s.Substring(7);
            }

            int slashIdx = s.IndexOf('/');
            if (slashIdx >= 0)
            {
                s = s.Substring(0, slashIdx);
            }

            int atIdx = s.LastIndexOf('@');
            if (atIdx >= 0)
            {
                string authPart = s.Substring(0, atIdx);
                string hostPart = s.Substring(atIdx + 1);
                int authColon = authPart.IndexOf(':');
                if (authColon >= 0)
                {
                    user = authPart.Substring(0, authColon);
                    pass = authPart.Substring(authColon + 1);
                }
                else
                {
                    user = authPart;
                }
                return TryParseHostPort(hostPart, out host, out port);
            }

            string[] colonParts = s.Split(':');
            if (colonParts.Length == 2)
            {
                return TryParseHostPort(s, out host, out port);
            }
            if (colonParts.Length == 4)
            {
                host = colonParts[0].Trim();
                user = colonParts[2];
                pass = colonParts[3];
                return host.Length > 0 && int.TryParse(colonParts[1].Trim(), out port) && port > 0 && port <= 65535;
            }
            return false;
        }

        private static bool TryParseHostPort(string hostPort, out string host, out int port)
        {
            host = string.Empty;
            port = 0;
            if (string.IsNullOrEmpty(hostPort)) return false;
            int colon = hostPort.LastIndexOf(':');
            if (colon <= 0 || colon >= hostPort.Length - 1) return false;
            host = hostPort.Substring(0, colon).Trim();
            string portStr = hostPort.Substring(colon + 1).Trim();
            return host.Length > 0 && int.TryParse(portStr, out port) && port > 0 && port <= 65535;
        }

        private static void PerformHttpConnect(NetworkStream stream, string targetHost, int targetPort, string user, string pass)
        {
            StringBuilder req = new StringBuilder();
            req.Append("CONNECT ").Append(targetHost).Append(':').Append(targetPort).Append(" HTTP/1.1\r\n");
            req.Append("Host: ").Append(targetHost).Append(':').Append(targetPort).Append("\r\n");
            if (!string.IsNullOrEmpty(user))
            {
                string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + (pass ?? string.Empty)));
                req.Append("Proxy-Authorization: Basic ").Append(token).Append("\r\n");
            }
            req.Append("Proxy-Connection: Keep-Alive\r\n\r\n");

            byte[] reqBytes = Encoding.ASCII.GetBytes(req.ToString());
            stream.Write(reqBytes, 0, reqBytes.Length);
            stream.Flush();

            string statusLine = ReadAsciiLine(stream);
            if (!IsHttpOkStatus(statusLine))
            {
                throw new IOException("HTTP CONNECT bị từ chối (" + (string.IsNullOrEmpty(statusLine) ? "EOF" : statusLine) + ")");
            }

            while (true)
            {
                string line = ReadAsciiLine(stream);
                if (string.IsNullOrEmpty(line))
                {
                    break;
                }
            }
        }

        private static void PerformSocks5Connect(NetworkStream stream, string targetHost, int targetPort, string user, string pass)
        {
            bool hasAuth = !string.IsNullOrEmpty(user);
            byte[] greeting = hasAuth
                ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                : new byte[] { 0x05, 0x01, 0x00 };
            stream.Write(greeting, 0, greeting.Length);
            stream.Flush();

            byte[] choice = ReadExact(stream, 2);
            if (choice[0] != 0x05 || choice[1] == 0xFF)
            {
                throw new IOException("SOCKS5 không hỗ trợ phương thức xác thực");
            }

            if (choice[1] == 0x02)
            {
                byte[] uBytes = Encoding.UTF8.GetBytes(user ?? string.Empty);
                byte[] pBytes = Encoding.UTF8.GetBytes(pass ?? string.Empty);
                if (uBytes.Length > 255 || pBytes.Length > 255)
                {
                    throw new IOException("Tài khoản proxy SOCKS5 quá dài");
                }
                byte[] authReq = new byte[3 + uBytes.Length + pBytes.Length];
                authReq[0] = 0x01;
                authReq[1] = (byte)uBytes.Length;
                Buffer.BlockCopy(uBytes, 0, authReq, 2, uBytes.Length);
                authReq[2 + uBytes.Length] = (byte)pBytes.Length;
                Buffer.BlockCopy(pBytes, 0, authReq, 3 + uBytes.Length, pBytes.Length);
                stream.Write(authReq, 0, authReq.Length);
                stream.Flush();

                byte[] authResp = ReadExact(stream, 2);
                if (authResp[1] != 0x00)
                {
                    throw new IOException("Sai tài khoản hoặc mật khẩu proxy SOCKS5");
                }
            }

            byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
            if (hostBytes.Length > 255)
            {
                throw new IOException("Tên máy chủ đích quá dài");
            }

            byte[] req = new byte[7 + hostBytes.Length];
            req[0] = 0x05;
            req[1] = 0x01;
            req[2] = 0x00;
            req[3] = 0x03;
            req[4] = (byte)hostBytes.Length;
            Buffer.BlockCopy(hostBytes, 0, req, 5, hostBytes.Length);
            req[5 + hostBytes.Length] = (byte)((targetPort >> 8) & 0xFF);
            req[6 + hostBytes.Length] = (byte)(targetPort & 0xFF);
            stream.Write(req, 0, req.Length);
            stream.Flush();

            byte[] head = ReadExact(stream, 4);
            if (head[0] != 0x05 || head[1] != 0x00)
            {
                throw new IOException("SOCKS5 kết nối thất bại (mã " + head[1] + ")");
            }

            int addrLen;
            if (head[3] == 0x01) addrLen = 4;
            else if (head[3] == 0x04) addrLen = 16;
            else if (head[3] == 0x03) addrLen = ReadExact(stream, 1)[0];
            else throw new IOException("SOCKS5 ATYP không hợp lệ");

            ReadExact(stream, addrLen + 2);
        }

        private static bool IsHttpOkStatus(string statusLine)
        {
            if (string.IsNullOrEmpty(statusLine))
            {
                return false;
            }
            string[] parts = statusLine.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return false;
            }
            if (!parts[0].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return string.Equals(parts[1], "200", StringComparison.Ordinal);
        }

        private static string ReadAsciiLine(NetworkStream stream)
        {
            StringBuilder sb = new StringBuilder();
            int prev = -1;
            while (sb.Length < 4096)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    break;
                }
                if (b == '\n')
                {
                    if (prev == '\r' && sb.Length > 0)
                    {
                        sb.Length -= 1;
                    }
                    break;
                }
                sb.Append((char)b);
                prev = b;
            }
            return sb.ToString();
        }

        private static byte[] ReadExact(NetworkStream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int got = stream.Read(buf, offset, count - offset);
                if (got <= 0)
                {
                    throw new IOException("Proxy đóng kết nối đột ngột");
                }
                offset += got;
            }
            return buf;
        }
    }
}
