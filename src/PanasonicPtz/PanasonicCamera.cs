using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PanasonicPtz
{
    public enum PowerState { Unknown, Standby, On, Transferring }

    public enum TrackingState { Off, Idle, Tracking, Lost }

    /// <summary>Preset : cadre fixe choisi par la camera parmi ses trois cadres enregistres.</summary>
    public enum FramingState { Off, Framing, Lost, Preset }

    public enum TrackingAngle { Off, FullBody, UpperBody }

    /// <summary>
    /// Camera PTZ Panasonic. Les commandes partent une par une sur un thread dedie ;
    /// aucune methode ne bloque l'appelant.
    /// </summary>
    public class PanasonicCamera : IDisposable
    {
        public const int MaxSpeed = 49;
        private const int PollInterval = 2000;
        private const int FailuresBeforeOffline = 2;
        private const int StopAttempts = 5;
        private const int NameLength = 15;
        private const int RetryDelay = 300, RetrySeconds = 5;

        private sealed class Command
        {
            public string Text;
            public bool IsCamera;
            public string Key;           // meme cle en attente : la derniere valeur remplace la precedente
            public int Attempts = 1;
            public bool IsPoll;
            public DateTime NotBefore, RetryUntil;    // nouvel essai si la camera est occupee
        }

        private readonly CameraModel _model;
        private readonly ICameraLink _link;
        private readonly Action<string> _log;
        private readonly LinkedList<Command> _queue = new LinkedList<Command>();
        private readonly object _lock = new object();
        private Thread _worker;
        private volatile bool _running;
        private IDisposable _updates;
        private int _updatePort;
        private volatile bool _subscribed;
        private int _failures;
        private int _pollIndex;
        private readonly Dictionary<int, string> _names = new Dictionary<int, string>();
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

        /// <summary>false si le modele ou son firmware ne connait pas le suivi.</summary>
        public bool TrackingSupported { get; private set; }

        /// <summary>Off : fonction coupee. Idle : prete. Lost : sujet perdu.</summary>
        public TrackingState Tracking { get; private set; }

        /// <summary>Cadrage automatique d'un groupe, AW-UE5 uniquement.</summary>
        public FramingState Framing { get; private set; }

        /// <summary>Nombre de personnes vues par le cadrage automatique.</summary>
        public int DetectedPeople { get; private set; }

        public string Model { get; private set; }
        public string Firmware { get; private set; }
        public string LastError { get; private set; }

        /// <summary>Un etat a change. Appele depuis un thread de la bibliotheque.</summary>
        public event Action StateChanged;

        /// <summary>La camera a atteint le preset (1 a 100). IP avec notifications uniquement.</summary>
        public event Action<int> PresetCompleted;

        /// <summary>
        /// Chaque message envoye par la camera d'elle-meme, tel quel : "p1", "q07", "OAF:1"...
        /// Sert aux reglages que cette classe ne suit pas (gain, iris, scene).
        /// </summary>
        public event Action<string> NotificationReceived;

        /// <summary>true si la camera a accepte d'envoyer ses changements (IP).</summary>
        public bool NotificationsActive { get { return _subscribed; } }

        public PanasonicCamera(CameraModel model, ICameraLink link, Action<string> log = null)
        {
            _model = model;
            _link = link;
            _log = log ?? (_ => { });
            TrackingSupported = model.HasTracking;
        }

        /// <param name="updatePort">
        /// Port TCP local pour les notifications (IP), commun a toutes les cameras. 0 : interrogation seule.
        /// </param>
        public void Start(int updatePort = 0)
        {
            if (_running) return;
            var ip = _link as IpLink;
            IPAddress address;
            if (updatePort > 0 && ip != null && IPAddress.TryParse(ip.Host, out address))
            {
                _updatePort = updatePort;
                try { _updates = UpdateListener.Add(updatePort, address, Notified); }
                catch (SocketException error) { _log("notifications indisponibles : " + error.Message); }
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
        public void Focus(int speed)
        {
            if (!Missing(!_model.IsElectronic, "focus")) Drive("F", Speed(speed), speed == 0);
        }

        /// <summary>Arrete pan, tilt, zoom et focus.</summary>
        public void Stop()
        {
            Move(0, 0);
            Zoom(0);
            if (!AutoFocus && !_model.IsElectronic) Focus(0);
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

        /// <summary>Enregistre la position et donne un nom au preset.</summary>
        public void SavePreset(int number, string name)
        {
            SavePreset(number);
            SetPresetName(number, name);
        }

        /// <summary>
        /// Nomme un preset. 15 caracteres maximum ; accents retires, autres symboles remplaces par "-".
        /// </summary>
        public void SetPresetName(int number, string name)
        {
            Check(number, 1, 100, "number");
            if (Missing(_model.HasPresetNames, "noms de presets")) return;
            string clean = Clean(name);
            if (clean.Length == 0)
            {
                ClearPresetName(number);
                return;
            }
            Send("OSJ:35:" + (number - 1).ToString("D2") + ":" + clean.PadRight(NameLength), true);
            LoadPresetName(number);        // confirme par relecture
        }

        public void ClearPresetName(int number)
        {
            Check(number, 1, 100, "number");
            if (Missing(_model.HasPresetNames, "noms de presets")) return;
            Send("OSJ:36:" + (number - 1).ToString("D2"), true);
            LoadPresetName(number);
        }

        /// <summary>Lit les noms des presets 1 a count. StateChanged suit chaque nom recu.</summary>
        public void LoadPresetNames(int count)
        {
            Check(count, 1, 100, "count");
            if (Missing(_model.HasPresetNames, "noms de presets")) return;
            for (int number = 1; number <= count; number++) LoadPresetName(number);
        }

        /// <summary>Nom deja lu, ou chaine vide.</summary>
        public string GetPresetName(int number)
        {
            string name;
            lock (_names) return _names.TryGetValue(number, out name) ? name : "";
        }

        private void LoadPresetName(int number) { Send("QSJ:35:" + (number - 1).ToString("D2"), true); }

        private static string Clean(string name)
        {
            var text = new StringBuilder();
            foreach (char c in (name ?? "").Trim().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                bool allowed = c < 128 && (char.IsLetterOrDigit(c) || c == ' ' || c == '_' || c == '.');
                text.Append(allowed ? c : '-');
            }
            return (text.Length > NameLength ? text.ToString(0, NameLength) : text.ToString()).Trim();
        }

        /// <summary>Active la fonction si besoin, puis commence a suivre la personne.</summary>
        public void StartTracking()
        {
            if (Missing(TrackingSupported, "suivi automatique")) return;
            if (Tracking == TrackingState.Off) Send("OSL:B6:1", true, "TrackingMode");
            Send("OSL:BC:1", true, "Tracking", 1, RetrySeconds);
        }

        /// <summary>Arrete de suivre. La fonction reste active.</summary>
        public void StopTracking()
        {
            if (!Missing(TrackingSupported, "suivi automatique")) Send("OSL:BC:0", true, "Tracking");
        }

        /// <summary>Active ou coupe la fonction de suivi.</summary>
        public void SetTrackingMode(bool on)
        {
            if (Missing(TrackingSupported, "suivi automatique")) return;
            if (!on) StopTracking();
            Send("OSL:B6:" + (on ? "1" : "0"), true, "TrackingMode");
        }

        /// <summary>Demarre le suivi de lui-meme des qu'une personne est detectee.</summary>
        public void SetTrackingAutoStart(bool on)
        {
            if (!Missing(TrackingSupported, "suivi automatique")) Send("OSL:BD:" + (on ? "1" : "0"), true);
        }

        /// <summary>Cadrage du suivi : en pied, buste, ou zoom libre.</summary>
        public void SetTrackingAngle(TrackingAngle angle)
        {
            if (!Missing(TrackingSupported, "suivi automatique")) Send("OSL:B7:" + (int)angle, true);
        }

        /// <summary>Active la fonction si besoin, puis cadre automatiquement les personnes presentes.</summary>
        public void StartFraming()
        {
            if (Missing(_model.HasFraming, "cadrage automatique")) return;
            Send("OSM:98:1", true, "FramingMode");
            Send("OSM:99:1", true, "Framing", 1, RetrySeconds);
        }

        public void StopFraming()
        {
            if (!Missing(_model.HasFraming, "cadrage automatique")) Send("OSM:99:0", true, "Framing");
        }

        /// <summary>Demarre le cadrage de lui-meme.</summary>
        public void SetFramingAutoStart(bool on)
        {
            if (!Missing(_model.HasFraming, "cadrage automatique")) Send("OSM:A2:" + (on ? "1" : "0"), true);
        }

        /// <summary>Signale une fonction que cette camera n'a pas, au lieu de lui envoyer la commande.</summary>
        private bool Missing(bool available, string feature)
        {
            if (available) return false;
            LastError = feature + " : absent de " + _model.Name + " ou de son firmware";
            _log(LastError);
            Notify();
            return true;
        }

        /// <summary>Vitesse des presets, valeur brute Panasonic de 250 (lent) a 999 (rapide).</summary>
        public void SetPresetSpeed(int value)
        {
            Check(value, 250, 999, "value");
            if (Missing(!_model.IsElectronic, "vitesse des presets")) return;
            Send("UPVS" + value.ToString("D3"));
        }

        public void SetAutoFocus(bool on)
        {
            if (!Missing(!_model.IsElectronic, "focus")) Send("OAF:" + (on ? "1" : "0"), true);
        }

        /// <summary>Mise au point unique, en focus manuel.</summary>
        public void PushAutoFocus()
        {
            if (!Missing(!_model.IsElectronic, "focus")) Send("OSE:69:1", true);
        }

        public void SetTally(bool on) { Send("DA" + (on ? "1" : "0")); }

        /// <summary>Toute autre commande de la specification, sans # ni STX/ETX.</summary>
        public void Send(string command, bool isCamera = false) { Send(command, isCamera, null); }

        private void Drive(string name, string speed, bool isStop)
        {
            if (name != "F")
                lock (_lock) _pendingPreset = 0;       // une commande manuelle annule le preset en attente
            Send(name + speed, false, name, isStop ? StopAttempts : 1);
        }

        private void Send(string text, bool isCamera, string key, int attempts = 1, int retrySeconds = 0)
        {
            var command = new Command
            {
                Text = text, IsCamera = isCamera, Key = key, Attempts = attempts,
                RetryUntil = retrySeconds > 0 ? DateTime.UtcNow.AddSeconds(retrySeconds) : DateTime.MinValue
            };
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
                    command = _queue.FirstOrDefault(waiting => waiting.NotBefore <= now);
                    if (command != null)
                    {
                        _queue.Remove(command);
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
                        foreach (Command waiting in _queue)
                            if (waiting.NotBefore < wake) wake = waiting.NotBefore;
                        Monitor.Wait(_lock, Math.Max(1, (int)(wake - now).TotalMilliseconds));
                        continue;
                    }
                }
                PowerState before = Power;
                Execute(command, isPreset);
                if (before != PowerState.On && Power == PowerState.On)
                {
                    _pollIndex = 1;                  // lire tout de suite le reste de l'etat
                    nextPoll = DateTime.UtcNow;
                }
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
            string[] queries = _model.HasFraming ? new[] { "O", "S", "APC", "AXZ", "@QSM:9A", "@QSM:9B" }
                : _model.IsElectronic ? new[] { "O", "S", "APC", "AXZ" }
                : TrackingSupported
                ? new[] { "O", "S", "APC", "GZ", "@QAF", "@QSL:B6", "@QSL:BB" }
                : new[] { "O", "S", "APC", "GZ", "@QAF" };
            if (_pollIndex >= queries.Length) _pollIndex = 0;
            string query = queries[_pollIndex];
            _pollIndex = (_pollIndex + 1) % queries.Length;
            if (!IsOnline || Power != PowerState.On) _pollIndex = 0;
            return new Command { Text = query.TrimStart('@'), IsCamera = query[0] == '@', IsPoll = true };
        }

        private void Execute(Command command, bool isPreset)
        {
            try
            {
                string response = _link.Exchange(command.Text, command.IsCamera);
                _failures = 0;
                if (!IsOnline) Connected();
                bool retry = DateTime.UtcNow < command.RetryUntil;
                bool refused = Apply(response, command.Text, isPreset || command.IsPoll || retry);
                if (isPreset) PresetAnswered(command.Text, refused);
                else if (refused && retry) Requeue(command);
                else if (refused && command.Text == "QSL:B6" && response.StartsWith("ER1")) TrackingSupported = false;
            }
            catch (IOException error)
            {
                Failed(command, isPreset, error);
            }
        }

        private void Requeue(Command command)
        {
            lock (_lock)
            {
                if (_queue.Any(other => other.Key == command.Key)) return;     // ordre plus recent
                command.NotBefore = DateTime.UtcNow.AddMilliseconds(RetryDelay);
                _queue.AddLast(command);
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
            TrackingSupported = _model.HasTracking;      // le firmware a pu changer
            Send("QID", true);
            Send("QSV", _model.IsElectronic);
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
            else if (message.StartsWith("axz")) ZoomPosition = Hex(message.Substring(3), ZoomPosition);
            else if (message.StartsWith("OAF:")) AutoFocus = message == "OAF:1";
            else if (message.StartsWith("OSL:B6:"))
            {
                if (message == "OSL:B6:0") Tracking = TrackingState.Off;
                else if (Tracking == TrackingState.Off) Tracking = TrackingState.Idle;
            }
            // L'etat n'a de sens que fonction active
            else if (message.StartsWith("OSL:BB:") && Tracking != TrackingState.Off)
                Tracking = message == "OSL:BB:1" ? TrackingState.Tracking
                    : message == "OSL:BB:2" ? TrackingState.Lost : TrackingState.Idle;
            else if (message.StartsWith("OSM:9A:") && int.TryParse(message.Substring(7), out value))
                Framing = value >= 3 ? FramingState.Preset : (FramingState)value;
            else if (message.StartsWith("OSM:9B:")) DetectedPeople = Hex(message.Substring(7), DetectedPeople);
            else if (message.StartsWith("OSJ:35:") && message.Length >= 9
                     && int.TryParse(message.Substring(7, 2), out value))
            {
                lock (_names) _names[value + 1] = message.Length > 10 ? message.Substring(10).Trim() : "";
            }
            else if (message.StartsWith("dA")) Tally = message == "dA1";
            else if (message.StartsWith("OID:")) Model = message.Substring(4);
            else if (message.StartsWith("qSV") && message.Length > 4) Firmware = message.Substring(4);
            else if (message.StartsWith("OSV:")) Firmware = message.Substring(4);
            else changed = false;

            if (changed) Notify();
            return false;
        }

        private void Notified(string message)
        {
            Apply(message, null);
            Action<string> handler = NotificationReceived;
            if (handler != null) handler(message);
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
