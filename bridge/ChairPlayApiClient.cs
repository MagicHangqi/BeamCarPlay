using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace BeamCarPlayBridge
{
    public static class ChairPlayApiClient
    {
        public static string FindChairPlayExe(string baseDir)
        {
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "vendor", "ChairPlay", "ChairPlay", "ChairPlay.exe"),
                Path.Combine(baseDir, "..", "vendor", "ChairPlay", "ChairPlay", "ChairPlay.exe"),
                Path.Combine(baseDir, "ChairPlay", "ChairPlay.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ChairPlay", "ChairPlay.exe")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                string full = Path.GetFullPath(candidates[i]);
                if (File.Exists(full)) return full;
            }
            return null;
        }

        public static bool LaunchChairPlay(string baseDir, bool minimized, out string message)
        {
            string exe = FindChairPlayExe(baseDir);
            if (string.IsNullOrEmpty(exe))
            {
                message = "ChairPlay.exe not found in vendor\\ChairPlay\\ChairPlay\\";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = true;
                psi.WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal;
                Process.Start(psi);
                message = "Launched " + exe;
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to launch ChairPlay: " + ex.Message;
                return false;
            }
        }

        public static bool ConfigureIntegrations(uint uiPort, bool enableGpsSpoof, out string responseText)
        {
            if (uiPort == 0)
            {
                responseText = "ChairPlay uiPort is 0 (ChairPlay not running yet)";
                return false;
            }

            // Note: car.label cannot be changed via /api/settings (ChairPlay returns 400 and discards the whole batch)
            string json = enableGpsSpoof
                ? "{\"changes\":{\"bridge.picture\":\"true\",\"bridge.telemetry\":\"true\",\"gps.enabled\":\"true\"}}"
                : "{\"changes\":{\"bridge.picture\":\"true\",\"bridge.telemetry\":\"true\"}}";

            return PostApi(uiPort, "settings", json, out responseText);
        }

        public static bool PostApi(uint uiPort, string endpoint, string jsonBody, out string responseText)
        {
            responseText = "";
            if (uiPort == 0)
            {
                responseText = "ChairPlay uiPort is 0";
                return false;
            }

            string url = string.Format("http://127.0.0.1:{0}/api/{1}", uiPort, endpoint.TrimStart('/'));
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Host = string.Format("127.0.0.1:{0}", uiPort);
                req.ContentType = "application/json";
                req.Timeout = 2500;
                req.ReadWriteTimeout = 2500;
                req.Proxy = null;

                byte[] payload = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
                req.ContentLength = payload.Length;
                using (Stream rs = req.GetRequestStream())
                {
                    rs.Write(payload, 0, payload.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    responseText = sr.ReadToEnd();
                    return ((int)resp.StatusCode) >= 200 && ((int)resp.StatusCode) < 300;
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null)
                {
                    using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        responseText = sr.ReadToEnd();
                }
                else
                {
                    responseText = wex.Message;
                }
                return false;
            }
            catch (Exception ex)
            {
                responseText = ex.Message;
                return false;
            }
        }
    }
}
