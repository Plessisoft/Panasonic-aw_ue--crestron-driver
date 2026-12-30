using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace PanasonicPtz
{
    /// <summary>Commande par RS-422 : 9600 bauds, 8N1. Le port est ouvert et regle par l'application.</summary>
    public sealed class SerialLink : ICameraLink
    {
        private const char Stx = '\u0002', Etx = '\u0003', Cr = '\r';
        private const int Timeout = 1000;

        private readonly Action<string> _send;
        private readonly StringBuilder _buffer = new StringBuilder();
        private readonly Queue<string> _messages = new Queue<string>();
        private readonly object _lock = new object();

        public SerialLink(Action<string> send) { _send = send; }

        /// <summary>A appeler avec chaque donnee recue du port serie.</summary>
        public void Receive(string data)
        {
            lock (_lock)
            {
                foreach (char c in data)
                {
                    if (c == Stx) _buffer.Clear();
                    else if (c == Cr || c == Etx)
                    {
                        if (_buffer.Length > 0) _messages.Enqueue(_buffer.ToString());
                        _buffer.Clear();
                    }
                    else if (c != '\n') _buffer.Append(c);
                }
                Monitor.PulseAll(_lock);
            }
        }

        public string Exchange(string command, bool isCamera)
        {
            lock (_lock)
            {
                _buffer.Clear();
                _messages.Clear();
            }
            _send(isCamera ? Stx + command + Etx : "#" + command + Cr);

            DateTime limit = DateTime.UtcNow.AddMilliseconds(Timeout);
            lock (_lock)
            {
                while (_messages.Count == 0)
                {
                    var remaining = (int)(limit - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining <= 0 || !Monitor.Wait(_lock, remaining) && _messages.Count == 0)
                        throw new IOException("pas de reponse sur la liaison serie");
                }
                return _messages.Dequeue();
            }
        }

        public void Dispose() { }
    }
}
