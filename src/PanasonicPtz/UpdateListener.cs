using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PanasonicPtz
{
    /// <summary>Recoit les changements d'etat que la camera envoie d'elle-meme (IP uniquement).</summary>
    public sealed class UpdateListener : IDisposable
    {
        private const int Prefix = 28, Suffix = 24, MaxInformation = 504;

        private readonly TcpListener _listener;
        private readonly IPAddress _camera;
        private readonly Action<string> _received;

        public UpdateListener(int port, IPAddress camera, Action<string> received)
        {
            _camera = camera;
            _received = received;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            new Thread(Accept) { IsBackground = true, Name = "PtzUpdates" }.Start();
        }

        public void Dispose() { _listener.Stop(); }

        /// <summary>
        /// Extrait les messages complets : 22 octets, taille sur 2 octets, 4 octets,
        /// information (taille - 8) entre deux CR LF, puis 24 octets.
        /// </summary>
        public static List<string> Take(List<byte> buffer)
        {
            var messages = new List<string>();
            while (buffer.Count >= Prefix)
            {
                int length = (buffer[22] << 8 | buffer[23]) - 8;
                if (length < 4 || length > MaxInformation)
                {
                    buffer.Clear();
                    break;
                }
                if (buffer.Count < Prefix + length) break;
                messages.Add(Encoding.ASCII.GetString(buffer.GetRange(Prefix, length).ToArray()).Trim());
                buffer.RemoveRange(0, Math.Min(buffer.Count, Prefix + length + Suffix));
            }
            return messages;
        }

        private void Accept()
        {
            try
            {
                while (true)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    if (((IPEndPoint)client.Client.RemoteEndPoint).Address.Equals(_camera))
                        ThreadPool.QueueUserWorkItem(_ => Read(client));
                    else
                        client.Close();
                }
            }
            catch (SocketException) { }          // Dispose arrete l'ecoute
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void Read(TcpClient client)
        {
            var pending = new List<byte>();
            var chunk = new byte[1024];
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 5000;
                    NetworkStream stream = client.GetStream();
                    int count;
                    while ((count = stream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        for (int i = 0; i < count; i++) pending.Add(chunk[i]);
                        foreach (string message in Take(pending)) _received(message);
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }
}
