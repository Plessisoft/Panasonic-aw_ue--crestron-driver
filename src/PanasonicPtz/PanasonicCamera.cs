using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;

namespace PanasonicPtz
{
    public enum PowerState { Unknown, Standby, On, Transferring }

    /// <summary>
    /// Camera PTZ Panasonic. Les commandes partent une par une sur un thread dedie ;
    /// aucune methode ne bloque l'appelant.
    /// </summary>
    public sealed class PanasonicCamera : IDisposable
    {
        public const int MaxSpeed = 49;
        private const int PollInterval = 2000;
        private const int FailuresBeforeOffline = 2;
        private const int StopAttempts = 5;

        private sealed class Command
        {
            public string Text;
            public bool IsCamera;
            public string Key;           // meme cle en attente : la derniere valeur remplace la precedente
            public int Attempts = 1;
        }

        private readonly CameraModel _model;
        private readonly ICameraLink _link;
        private readonly Action<string> _log;
        private readonly LinkedList<Command> _queue = new LinkedList<Command>();
        private readonly object _lock = new object();
        private Thread _worker;
        private volatile bool _running;
        private UpdateListener _updates;
        private int _updatePort;
        private bool _subscribed;
        private int _failures;
        private int _pollIndex;
        private int _pendingPreset;      // 0 : aucun
        private DateTime _presetLimit, _presetRetry;

        public bool IsOnline { get; private set; }
        public PowerState Power { get; private set; }
        public bool AutoFocus { get; private set; }
        public bool Tally { get; private set; }

        /// <summary>Dernier preset rappele (1 a 100), 0 si inconnu.</summary>
        public int LastPreset { get; private set; }

        /// <summary>Positions brutes : 0x8000 = centre pour pan et tilt, zoom de 0x555 a 0xFFF.</summary>
        public int PanPosition { get; private set; }
        public int TiltPosition { get; private set; }
        public int ZoomPosition { get; private set; }

        public string Model { get; private set; }
        public string Firmware { get; private set; }
        public string LastError { get; private set; }

        /// <summary>Un etat a change. Appele depuis un thread de la bibliotheque.</summary>
        public event Action StateChanged;

        /// <summary>La camera a atteint le preset (1 a 100). IP avec notifications uniquement.</summary>
        public event Action<int> PresetCompleted;

        public PanasonicCamera(CameraModel model, ICameraLink link, Action<string> log = null)
        {
            _model = model;
            _link = link;
            _log = log ?? (_ => { });
        }

        /// <param name="updatePort">Port TCP local pour les notifications (IP). 0 : interrogation seule.</param>
        public void Start(int updatePort = 0)
        {
            if (_running) return;
            var ip = _link as IpLink;
            IPAddress address;
            if (updatePort > 0 && ip != null && IPAddress.TryParse(ip.Host, out address))
            {
                _updatePort = updatePort;
                _updates = new UpdateListener(updatePort, address, message => Apply(message, null));
            }
            _running = true;
            _worker = new Thread(Work) { IsBackground = true, Name = "PtzCamera" };
            _worker.Start();
        }

        public void Dispose()
        {
            if (!_running) return;
            _running = false;
            lock (_lock) Monitor.PulseAll(_lock);
            _worker.Join(5000);
            if (_updates != null) _updates.Dispose();
            _link.Dispose();
        }

        // --- Commandes -------------------------------------------------------

        public void PowerOn() { Send("O1"); }

        public void PowerOff()
        {
            lock (_lock) _pendingPreset = 0;
            Send("O0");
        }

        /// <summary>Vitesses de -49 a 49. Pan : + a droite. Tilt : + vers le haut. 0 : arret.</summary>
        public void Move(int pan, int tilt)
        {
            Drive("PTS", Speed(pan) + Speed(tilt), pan == 0 && tilt == 0);
        }

        /// <summary>Vitesse de -49 (grand angle) a 49 (tele). 0 : arret.</summary>
        public void Zoom(int speed) { Drive("Z", Speed(speed), speed == 0); }

        /// <summary>Vitesse de -49 (pres) a 49 (loin). 0 : arret. Refuse en autofocus.</summary>
        public void Focus(int speed) { Drive("F", Speed(speed), speed == 0); }

        /// <summary>Arrete pan, tilt, zoom et focus.</summary>
        public void Stop()
        {
            Move(0, 0);
            Zoom(0);
            if (!AutoFocus) Focus(0);
        }

        /// <summary>Position centrale.</summary>
        public void Home() { MoveTo(0x8000, 0x8000); }

        public void MoveTo(int pan, int tilt)
        {
            Check(pan, 0, 0xFFFF, "pan");
            Check(tilt, 0, 0xFFFF, "tilt");
            Send("APC" + pan.ToString("X4") + tilt.ToString("X4"), false, "APC");
        }

        public void ZoomTo(int position)
        {
            Check(position, 0x555, 0xFFF, "position");
            Send("AXZ" + position.ToString("X3"), false, "AXZ");
        }

        /// <summary>
        /// Rappelle un preset (1 a 100). En veille, allume la camera d'abord ;
        /// la demande est retentee tant que la camera demarre.
        /// </summary>
        public void RecallPreset(int number)
        {
            Check(number, 1, 100, "number");
            if (Power == PowerState.Standby) PowerOn();
            lock (_lock)
            {
                _pendingPreset = number;
                _presetRetry = DateTime.UtcNow;
                _presetLimit = _presetRetry.AddSeconds(_model.PowerOnSeconds);
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>Enregistre la position actuelle, en ecrasant le preset (1 a 100).</summary>
        public void SavePreset(int number)
        {
            Check(number, 1, 100, "number");
            Send("M" + (number - 1).ToString("D2"));
        }

        /// <summary>Vitesse des presets, valeur brute Panasonic de 1 (lent) a 999 (rapide).</summary>
        public void SetPresetSpeed(int value)
        {
            Check(value, 1, 999, "value");
            Send("UPVS" + value.ToString("D3"));
        }

        public void SetAutoFocus(bool on) { Send("OAF:" + (on ? "1" : "0"), true); }

        /// <summary>Mise au point unique, en focus manuel.</summary>
        public void PushAutoFocus() { Send("OSE:69:1", true); }

        public void SetTally(bool on) { Send("DA" + (on ? "1" : "0")); }

        /// <summary>Toute autre commande de la specification, sans # ni STX/ETX.</summary>
        public void Send(string command, bool isCamera = false) { Send(command, isCamera, null); }

        private void Drive(string name, string speed, bool isStop)
        {
            if (name != "F")
                lock (_lock) _pendingPreset = 0;       // une commande manuelle annule le preset en attente
            Send(name + speed, false, name, isStop ? StopAttempts : 1);
        }

        private void Send(string text, bool isCamera, string key, int attempts = 1)
        {
            var command = new Command { Text = text, IsCamera = isCamera, Key = key, Attempts = attempts };
            lock (_lock)
            {
                if (key != null)
                {
                    for (LinkedListNode<Command> node = _queue.First; node != null; node = node.Next)
                    {
                        if (node.Value.Key != key) continue;
                        node.Value = command;
                        return;
                    }
                }
                _queue.AddLast(command);
                Monitor.PulseAll(_lock);
            }
        }

        private static string Speed(int value)
        {
            return (50 + Math.Max(-MaxSpeed, Math.Min(MaxSpeed, value))).ToString("D2");
        }

        private static void Check(int value, int min, int max, string name)
        {
            if (value < min || value > max)
                throw new ArgumentOutOfRangeException(name, value, "attendu : " + min + " a " + max);
        }

        // --- Thread d'envoi --------------------------------------------------

        private void Work()
        {
            DateTime nextPoll = DateTime.UtcNow;
            while (_running)
            {
                Command command = null;
                bool isPreset = false;
                lock (_lock)
                {
                    DateTime now = DateTime.UtcNow;
                    if (_queue.Count > 0)
                    {
                        command = _queue.First.Value;
                        _queue.RemoveFirst();
                    }
                    else if (_pendingPreset > 0 && now >= _presetRetry)
                    {
                        command = new Command { Text = "R" + (_pendingPreset - 1).ToString("D2") };
                        isPreset = true;
                    }
                    else if (now >= nextPoll)
                    {
                        command = NextPoll();
                        nextPoll = now.AddMilliseconds(_pollIndex == 0 ? PollInterval : 0);
                    }
                    else
                    {
                        DateTime wake = _pendingPreset > 0 && _presetRetry < nextPoll ? _presetRetry : nextPoll;
                        Monitor.Wait(_lock, Math.Max(1, (int)(wake - now).TotalMilliseconds));
                        continue;
                    }
                }
                Execute(command, isPreset);
                Thread.Sleep(_model.CommandGap);
            }
            if (_subscribed)
            {
                try { ((IpLink)_link).Subscribe(_updatePort, false); }
                catch (IOException) { }
            }
        }

        /// <summary>Un cycle : alimentation, puis le reste si la camera est allumee.</summary>
        private Command NextPoll()
        {
            string[] queries = { "O", "S", "APC", "GZ", "@QAF" };
            string query = queries[_pollIndex];
            _pollIndex = (_pollIndex + 1) % queries.Length;
            if (!IsOnline || Power != PowerState.On) _pollIndex = 0;
            return new Command { Text = query.TrimStart('@'), IsCamera = query[0] == '@' };
        }

        private void Execute(Command command, bool isPreset)
        {
            try
            {
                string response = _link.Exchange(command.Text, command.IsCamera);
                _failures = 0;
                if (!IsOnline) Connected();
                bool refused = Apply(response, command.Text, isPreset);
                if (isPreset) PresetAnswered(command.Text, refused);
            }
            catch (IOException error)
            {
                Failed(command, isPreset, error);
            }
        }

        private void PresetAnswered(string text, bool refused)
        {
            lock (_lock)
            {
                if (text != "R" + (_pendingPreset - 1).ToString("D2")) return;    // demande remplacee
                if (refused && DateTime.UtcNow < _presetLimit)
                {
                    _presetRetry = DateTime.UtcNow.AddMilliseconds(500);
                    return;
                }
                if (refused) _log("preset " + _pendingPreset + " abandonne : " + LastError);
                _pendingPreset = 0;
            }
        }

        private void Failed(Command command, bool isPreset, IOException error)
        {
            // Un arret perdu laisserait la camera tourner : on le renvoie
            if (command.Attempts > 1)
            {
                command.Attempts--;
                lock (_lock)
                {
                    bool replaced = false;
                    foreach (Command other in _queue) replaced |= other.Key == command.Key;
                    if (!replaced) _queue.AddFirst(command);
                }
            }
            if (isPreset) PresetAnswered(command.Text, true);

            if (++_failures < FailuresBeforeOffline || !IsOnline && _failures > FailuresBeforeOffline) return;
            LastError = error.Message;
            _log("hors ligne : " + error.Message);
            lock (_lock)
            {
                // Ne pas rejouer d'anciens mouvements au retour de la camera
                for (LinkedListNode<Command> node = _queue.First, next; node != null; node = next)
                {
                    next = node.Next;
                    if (node.Value.Attempts == 1) _queue.Remove(node);
                }
            }
            IsOnline = false;
            _subscribed = false;
            Power = PowerState.Unknown;
            _pollIndex = 0;
            Notify();
        }

        private void Connected()
        {
            IsOnline = true;
            _log("en ligne");
            Send("QID", true);
            Send("QSV", false);
            if (_updates != null)
            {
                try
                {
                    ((IpLink)_link).Subscribe(_updatePort, true);
                    _subscribed = true;
                }
                catch (IOException error) { _log("notifications indisponibles : " + error.Message); }
            }
            Notify();
        }

        // --- Reponses --------------------------------------------------------

        /// <summary>Met l'etat a jour. Renvoie true si la camera a refuse la commande.</summary>
        private bool Apply(string message, string command, bool quiet = false)
        {
            string upper = message.ToUpperInvariant();
            if (upper.StartsWith("ER1:") || upper.StartsWith("ER2:") || upper.StartsWith("ER3:"))
            {
                string[] reasons = { "commande inconnue", "camera occupee ou en veille", "valeur hors limites" };
                LastError = message + " (" + reasons[message[2] - '1'] + ")";
                if (quiet) return true;
                _log(LastError);
                Notify();
                return true;
            }

            int value;
            bool changed = true;
            if (message == "p0") Power = PowerState.Standby;
            else if (message == "p1") Power = PowerState.On;
            else if (message == "p3") Power = PowerState.Transferring;
            else if (message.StartsWith("q") && int.TryParse(message.Substring(1), out value))
            {
                LastPreset = value + 1;
                Action<int> completed = PresetCompleted;
                if (completed != null) completed(LastPreset);
            }
            // "s" repond aussi a l'enregistrement et a l'effacement
            else if (message.StartsWith("s") && command != null && (command == "S" || command[0] == 'R')
                     && int.TryParse(message.Substring(1), out value)) LastPreset = value + 1;
            else if (message.StartsWith("aPC") && message.Length == 11)
            {
                PanPosition = Hex(message.Substring(3, 4), PanPosition);
                TiltPosition = Hex(message.Substring(7, 4), TiltPosition);
            }
            else if (message.StartsWith("gz")) ZoomPosition = Hex(message.Substring(2), ZoomPosition);
            else if (message.StartsWith("OAF:")) AutoFocus = message == "OAF:1";
            else if (message.StartsWith("dA")) Tally = message == "dA1";
            else if (message.StartsWith("OID:")) Model = message.Substring(4);
            else if (message.StartsWith("qSV") && message.Length > 4) Firmware = message.Substring(4);
            else changed = false;

            if (changed) Notify();
            return false;
        }

        private static int Hex(string text, int fallback)
        {
            int value;
            return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private void Notify()
        {
            Action handler = StateChanged;
            if (handler != null) handler();
        }
    }
}
