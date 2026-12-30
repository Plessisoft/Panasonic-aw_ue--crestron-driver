using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Rs422Tunnel
{
    /// <summary>
    /// Relaie un client TCP vers un port serie. Une seule adresse IP est acceptee
    /// et un nouveau client remplace le precedent.
    /// </summary>
    public class TcpTunnel
    {
        private static readonly Encoding Bytes = Encoding.GetEncoding("ISO-8859-1");

        private readonly Action<string> _sendToSerial;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private TcpListener _listener;
        private TcpClient _client;
        private IPAddress _allowed;

        public TcpTunnel(Action<string> sendToSerial, Action<string> log)
        {
            _sendToSerial = sendToSerial;
            _log = log;
        }

        public void Open(int port, IPAddress allowed)
        {
            Close();
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            lock (_lock)
            {
                _allowed = allowed;
                _listener = listener;
            }
            new Thread(() => Accept(listener)) { IsBackground = true, Name = "TunnelAccept" }.Start();
            _log("ouvert sur le port " + port + " pour " + allowed);
        }

        public void Close()
        {
            lock (_lock)
            {
                if (_listener == null) return;
                _listener.Stop();
                _listener = null;
                if (_client != null) _client.Close();
                _client = null;
            }
            _log("ferme");
        }

        /// <summary>Donnees recues du port serie, a renvoyer au client TCP.</summary>
        public void FromSerial(string data)
        {
            TcpClient client;
            lock (_lock) client = _client;
            if (client == null) return;
            try
            {
                byte[] bytes = Bytes.GetBytes(data);
                client.GetStream().Write(bytes, 0, bytes.Length);
            }
            catch (Exception)
            {
                client.Close();
            }
        }

        private void Accept(TcpListener listener)
        {
            try
            {
                while (true)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    IPAddress remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                    lock (_lock)
                    {
                        if (_listener != listener || !remote.Equals(_allowed))
                        {
                            client.Close();
                            _log("connexion refusee : " + remote);
                            continue;
                        }
                        if (_client != null) _client.Close();
                        _client = client;
                    }
                    client.NoDelay = true;
                    new Thread(() => Relay(client)) { IsBackground = true, Name = "TunnelRelay" }.Start();
                }
            }
            catch (SocketException) { }           // Close() arrete l'ecoute
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void Relay(TcpClient client)
        {
            var buffer = new byte[1024];
            try
            {
                NetworkStream stream = client.GetStream();
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                    _sendToSerial(Bytes.GetString(buffer, 0, count));
            }
            catch (Exception) { }                 // client parti
            finally
            {
                lock (_lock)
                {
                    if (_client == client) _client = null;
                }
                client.Close();
            }
        }
    }
}
