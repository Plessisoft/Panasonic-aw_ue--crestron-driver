using System;
using System.IO;
using System.Net;
using System.Text;

namespace PanasonicPtz
{
    /// <summary>
    /// Commande par HTTP. Seule l'authentification Digest est acceptee :
    /// en Basic, le mot de passe circulerait lisible.
    /// </summary>
    public sealed class IpLink : ICameraLink
    {
        private const int Timeout = 2000;
        private readonly Uri _root;
        private readonly ICredentials _credentials;

        public string Host { get; private set; }

        public IpLink(string host, string user = null, string password = null, int port = 80)
        {
            Host = host;
            _root = new Uri("http://" + host + ":" + port + "/cgi-bin/");
            if (!string.IsNullOrEmpty(user))
            {
                var cache = new CredentialCache();
                cache.Add(_root, "Digest", new NetworkCredential(user, password));
                _credentials = cache;
            }
        }

        public string Exchange(string command, bool isCamera)
        {
            return Get(isCamera
                ? "aw_cam?cmd=" + Escape(command) + "&res=1"
                : "aw_ptz?cmd=%23" + Escape(command) + "&res=1");
        }

        /// <summary>Encode tout sauf ":", que la camera attend tel quel.</summary>
        private static string Escape(string command)
        {
            return Uri.EscapeDataString(command).Replace("%3A", ":");
        }

        /// <summary>Demande ou arrete l'envoi des changements d'etat vers un port TCP local.</summary>
        public void Subscribe(int port, bool enable)
        {
            Get("event?connect=" + (enable ? "start" : "stop") + "&my_port=" + port + "&uid=0");
        }

        public void Dispose() { }

        private string Get(string query)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(_root, query));
            request.KeepAlive = false;      // impose par la specification
            request.Timeout = Timeout;
            request.ReadWriteTimeout = Timeout;
            request.Proxy = null;
            request.Credentials = _credentials;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.ASCII))
                    return reader.ReadToEnd().Trim();
            }
            catch (WebException error)
            {
                var response = error.Response as HttpWebResponse;
                bool refused = response != null && response.StatusCode == HttpStatusCode.Unauthorized;
                if (response != null) response.Close();
                throw new IOException(refused ? "identifiants refuses par la camera" : error.Message, error);
            }
        }
    }
}
