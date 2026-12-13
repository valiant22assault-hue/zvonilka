// Удалённая помощь, когда разговор идёт в браузере, а не в окне программы: страница звонилки в браузере этого же
// компьютера подключается сюда (127.0.0.1) и передаёт движения мыши и нажатия клавиш собеседника — только после
// «Разрешить» в звонке. Раньше это делал отдельный «Помощник Звонилки»; протокол тот же.
// В интернет отсюда ничего не открыто: слушаем только этот компьютер и пускаем только страницу звонилки.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

class LocalHelper
{
    const int Port = 47231;   // тот же номер — в index.html (HELPER_URL)
    readonly string[] origins;
    readonly Action<string> started;   // страница подключилась (имя собеседника придёт следом)
    readonly Action stopped;
    readonly object clientLock = new object();
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    TcpClient current;

    public LocalHelper(string[] origins, Action<string> started, Action stopped)
    {
        this.origins = origins;
        this.started = started;
        this.stopped = stopped;
        TcpListener listener;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, Port);
            listener.Start();
        }
        catch (SocketException e) { Program.Log("помощь для браузера не включена: " + e.Message); return; }   // запущен прежний «Помощник»
        Thread t = new Thread(() =>
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { return; }
                Thread h = new Thread(() => { try { Handle(client); } catch (Exception e) { Program.Log("браузер: " + e.Message); } });
                h.IsBackground = true;
                h.Start();
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // Человек нажал «Остановить»: рвём соединение, страница сама сообщит собеседнику.
    public void Stop()
    {
        lock (clientLock)
        {
            if (current != null) try { current.Close(); } catch { }
            current = null;
        }
    }

    void Handle(TcpClient client)
    {
        using (client)
        {
            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = 10000;
            string head = ReadHead(stream);
            if (head == null) return;
            string key = Header(head, "Sec-WebSocket-Key"), origin = Header(head, "Origin");
            // Чужой сайт, открытый в браузере, сюда не подключится.
            if (key == null || origin == null || Array.IndexOf(origins, origin.TrimEnd('/')) < 0)
            {
                Write(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                Program.Log("браузер: отказ " + (origin ?? "без Origin"));
                return;
            }
            string accept = Convert.ToBase64String(SHA1.Create().ComputeHash(
                Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            Write(stream, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                          "Sec-WebSocket-Accept: " + accept + "\r\n\r\n");
            stream.ReadTimeout = Timeout.Infinite;
            lock (clientLock)
            {
                if (current != null) try { current.Close(); } catch { }
                current = client;
            }
            Program.Log("браузер подключён: " + origin);
            try
            {
                started(null);
                SendFrame(stream, 0x81, Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"version\":2}"));
                Frames(stream, client);
            }
            catch (Exception e) { Program.Log("браузер отключён: " + e.Message); }
            finally
            {
                // Чем бы ни кончилось — плашка и управление не должны остаться; кроме случая, когда подключилась другая вкладка.
                bool last;
                lock (clientLock)
                {
                    last = current == client || current == null;
                    if (current == client) current = null;
                }
                if (last) stopped();
            }
        }
    }

    void OnText(string text)
    {
        object o;
        try { o = json.DeserializeObject(text); }
        catch { return; }
        object[] e = o as object[];
        if (e != null) { RemoteInput.Handle(e); return; }
        Dictionary<string, object> d = o as Dictionary<string, object>;
        object name;
        if (d != null && d.TryGetValue("name", out name) && name is string) started((string)name);
    }

    static string ReadHead(NetworkStream s)
    {
        List<byte> buf = new List<byte>();
        while (buf.Count < 8192)
        {
            int b = s.ReadByte();
            if (b < 0) return null;
            buf.Add((byte)b);
            int n = buf.Count;
            if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10)
                return Encoding.ASCII.GetString(buf.ToArray());
        }
        return null;
    }

    static string Header(string head, string name)
    {
        foreach (string line in head.Split(new[] { "\r\n" }, StringSplitOptions.None))
        {
            int i = line.IndexOf(':');
            if (i > 0 && string.Equals(line.Substring(0, i).Trim(), name, StringComparison.OrdinalIgnoreCase))
                return line.Substring(i + 1).Trim();
        }
        return null;
    }

    void Frames(NetworkStream s, TcpClient client)
    {
        while (true)
        {
            byte[] h = ReadN(s, 2);
            int op = h[0] & 15;
            bool masked = (h[1] & 128) != 0;
            long len = h[1] & 127;
            if (len == 126) { byte[] b = ReadN(s, 2); len = (b[0] << 8) | b[1]; }
            else if (len == 127) { byte[] b = ReadN(s, 8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | b[i]; }
            if (len < 0 || len > 65536) throw new IOException("слишком большое сообщение");
            byte[] mask = masked ? ReadN(s, 4) : null;
            byte[] data = ReadN(s, (int)len);
            if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
            if (op == 8) { try { s.Write(new byte[] { 0x88, 0 }, 0, 2); } catch { } return; }
            if (op == 9) { SendFrame(s, 0x8A, data); continue; }
            // Остановили или подключилась другая вкладка — то, что ещё в пути, уже не нажимаем.
            lock (clientLock) { if (current != client) return; }
            if (op == 1) OnText(Encoding.UTF8.GetString(data));
        }
    }

    static byte[] ReadN(Stream s, int n)
    {
        byte[] b = new byte[n];
        int o = 0;
        while (o < n)
        {
            int r = s.Read(b, o, n - o);
            if (r <= 0) throw new IOException("соединение закрыто");
            o += r;
        }
        return b;
    }

    static void Write(Stream s, string text)
    {
        byte[] b = Encoding.ASCII.GetBytes(text);
        s.Write(b, 0, b.Length);
    }

    static void SendFrame(Stream s, byte first, byte[] data)
    {
        byte[] head = data.Length < 126 ? new byte[] { first, (byte)data.Length }
                                        : new byte[] { first, 126, (byte)(data.Length >> 8), (byte)data.Length };
        lock (s)
        {
            s.Write(head, 0, head.Length);
            s.Write(data, 0, data.Length);
        }
    }
}
