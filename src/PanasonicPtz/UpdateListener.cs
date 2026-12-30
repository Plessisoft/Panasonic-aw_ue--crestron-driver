using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PanasonicPtz
{
    /// <summary>
    /// Recoit les changements d'etat que les cameras envoient d'elles-memes (IP uniquement).
    /// Toutes les cameras partagent le meme port : l'adresse d'origine dit laquelle parle.
    /// </summary>
    public sealed class UpdateListener : IDisposable
    {
        private const int Prefix = 28, Suffix = 24, MaxInformation = 504;

        private static readonly Dictionary<int, UpdateListener> Shared = new Dictionary<int, UpdateListener>();

        private readonly int _port;
        private readonly TcpListener _listener;
        private readonly Dictionary<IPAddress, Action<string>> _cameras = new Dictionary<IPAddress, Action<string>>();

        /// <summary>Ajoute une camera. Disposer le resultat pour la retirer.</summary>
        /// <exception cref="SocketException">Port deja pris par un autre programme</exception>
        public static IDisposable Add(int port, IPAddress camera, Action<string> received)
        {
            lock (Shared)
            {
                UpdateListener listener;
                if (!Shared.TryGetValue(port, out listener))
                {
                    listener = new UpdateListener(port);
                    Shared[port] = listener;
                }
                if (listener._cameras.ContainsKey(camera))
                    throw new InvalidOperationException("camera " + camera + " deja declaree");
                listener._cameras[camera] = received;
                return new Registration(listener, camera);
            }
        }

        private UpdateListener(int port)
        {
            _port = port;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            new Thread(Accept) { IsBackground = true, Name = "PtzUpdates" }.Start();
        }

        public void Dispose() { _listener.Stop(); }

        private sealed class Registration : IDisposable
        {
            private readonly UpdateListener _owner;
            private readonly IPAddress _camera;

            public Registration(UpdateListener owner, IPAddress camera)
            {
                _owner = owner;
                _camera = camera;
            }

            public void Dispose()
            {
                lock (Shared)
                {
                    if (!_owner._cameras.Remove(_camera) || _owner._cameras.Count > 0) return;
                    Shared.Remove(_owner._port);
                    _owner.Dispose();         // derniere camera : on libere le port
                }
            }
        }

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
                    Action<string> received;
                    lock (Shared)
                        _cameras.TryGetValue(((IPEndPoint)client.Client.RemoteEndPoint).Address, out received);
                    if (received != null) ThreadPool.QueueUserWorkItem(_ => Read(client, received));
                    else client.Close();
                }
            }
            catch (SocketException) { }          // Dispose arrete l'ecoute
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private static void Read(TcpClient client, Action<string> received)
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
                        foreach (string message in Take(pending)) received(message);
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }
}
