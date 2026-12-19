// Обновление программы со своего сервера. Раз в несколько часов читаем pc.json: { version, sha256, sig }; новее — скачиваем
// и ставим, когда окно спрятано и нет звонка, или при следующем запуске. Подпись (RSA) ставится на компьютере
// разработчика: даже тот, кто доберётся до сервера, подсунуть свою программу не сможет.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

static class AutoUpdate
{
    public static string Base = "https://94-159-96-240.sslip.io/app/";   // меняется только при проверке
    const string PublicKey = "<RSAKeyValue><Modulus>qEzp/s+jKeywD7GK9DyBOM+nA1LysjIyWF3pqB679i54SK2H6JcByIXDwX4JidTXvOoPbLS0afgGDW7X++duV7oDCuusV6ISUE7HEgkt94m38JOL9pyxbWO7gSa+bCSsSlqC7uEt7fqcQsAzyE9fKkiWCfuOqMh3phzPHOz91KBTrmSTWzmspE0B3FtZV0Zn2b54tKXjauZljoDpRww9qrOcZ1YNDoeplrp0YH4GqBHskaO501O+ysXIIPxTmphsLbuWsJeMe9ujrLcExqnwopccd76/b6mke1lsI34vBc8Gx8kU5O3Uj/n3r/5qH3sQVTWQ/2ji5H5cVPLs2lhKL5UVwf0g6jhLBH2RzNY2m/uU39/W6XwL+/SgoPKs0mftfHPhiLAJCIt/ditYsIHMAHmO9u2MlEGVNEFA7i44Gd4emR7XwSW53MQwOvfvy/jhRen/oC4+tbDndWIh/vYrz9WaBFcW94j8cTY3j2hQxvh7s/6A8qAkjIpcPA6TAt/X</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    static string Dir { get { return Path.Combine(Program.AppDir, "update"); } }
    static string InfoFile { get { return Path.Combine(Dir, "pc.json"); } }
    static string ExeFile { get { return Path.Combine(Dir, "ZvonilkaUpdate.exe"); } }

    // Проверить и скачать. true — новая версия лежит на диске и ждёт удобного момента. Вызывать не из главного потока.
    public static bool Fetch()
    {
        try
        {
            string json;
            using (WebClient w = new WebClient())
            {
                w.Encoding = Encoding.UTF8;
                json = w.DownloadString(Base + "pc.json?" + DateTime.UtcNow.Ticks);
            }
            string sha = Newer(json);
            if (sha == null) return false;
            if (Ready()) return true;
            Directory.CreateDirectory(Dir);
            string tmp = ExeFile + ".part";
            using (WebClient w = new WebClient()) w.DownloadFile(Base + "zvonilka-pc.exe?" + sha.Substring(0, 8), tmp);
            if (Hash(tmp) != sha) { File.Delete(tmp); Program.Log("обновление: файл повреждён"); return false; }
            File.Delete(ExeFile);
            File.Move(tmp, ExeFile);
            File.WriteAllText(InfoFile, json, Encoding.UTF8);
            Program.Log("обновление скачано");
            return true;
        }
        catch (Exception e) { Program.Log("обновление: " + e.Message); return false; }
    }

    // Скачанное на диске годится: новее нас, подпись и содержимое верны.
    public static bool Ready()
    {
        try
        {
            if (!File.Exists(InfoFile) || !File.Exists(ExeFile)) return false;
            string sha = Newer(File.ReadAllText(InfoFile, Encoding.UTF8));
            if (sha != null && Hash(ExeFile) == sha) return true;
            Directory.Delete(Dir, true);   // уже стоит или испорчено
        }
        catch { }
        return false;
    }

    // Запускает скачанную программу: она попросит эту закрыться, заменит файл и откроет Звонилку снова.
    public static bool Apply(bool tray)
    {
        try
        {
            int n;
            int.TryParse(Program.Setting("updateTries") ?? "", out n);
            string v = Field(File.ReadAllText(InfoFile, Encoding.UTF8), "version");
            if (Program.Setting("updateVersion") != v) n = 0;
            if (n >= 3) return false;   // не встаёт — не мучаем человека перезапусками
            Program.SetSetting("updateVersion", v);
            Program.SetSetting("updateTries", (n + 1).ToString());
            Program.Log("ставим обновление " + v);
            Process.Start(new ProcessStartInfo(ExeFile, "--update" + (tray ? " --tray" : "") + Program.PassArgs) { UseShellExecute = false });
            return true;
        }
        catch (Exception e) { Program.Log("обновление не запустилось: " + e.Message); return false; }
    }

    static string Field(string json, string name)
    {
        Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        object v;
        return d != null && d.TryGetValue(name, out v) && v is string ? (string)v : "";
    }

    // Контрольная сумма новой версии или null: версия не новее или подпись не наша.
    static string Newer(string json)
    {
        string v = Field(json, "version"), sha = Field(json, "sha256");
        Version theirs;
        if (!Version.TryParse(v, out theirs) || theirs <= new Version(Program.Version)) return null;
        using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
        {
            rsa.PersistKeyInCsp = false;
            rsa.FromXmlString(PublicKey);
            if (rsa.VerifyData(Encoding.ASCII.GetBytes("zvonilka-pc|" + v + "|" + sha), "SHA256", Convert.FromBase64String(Field(json, "sig")))) return sha;
        }
        Program.Log("обновление: чужая подпись");
        return null;
    }

    static string Hash(string file)
    {
        using (FileStream f = File.OpenRead(file))
        using (SHA256 h = SHA256.Create())
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
}
