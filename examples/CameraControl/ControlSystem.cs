using System;
using System.IO;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using PanasonicPtz;
using PanasonicPtz.Drivers;

namespace CameraControl
{
    /// <summary>
    /// Exemple : une AW-UE50 pilotee en IP depuis la console de l'automate.
    /// Le fichier /user/camera.txt contient trois lignes : IP, utilisateur, mot de passe.
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        private const int UpdatePort = 31004;     // commun a toutes les cameras

        private const int PresetCount = 10;       // noms lus au demarrage

        private PanasonicCamera _camera;

        public override void InitializeSystem()
        {
            try
            {
                string[] settings = File.ReadAllLines("/user/camera.txt");
                var link = new IpLink(settings[0].Trim(), settings[1].Trim(), settings[2].Trim());

                // --- En RS-422, sur le port COM 1 de l'automate -----------------
                // Remplacer la ligne ci-dessus par ce bloc.
                //
                // ComPort com = ComPorts[1];
                // if (com.Register() != eDeviceRegistrationUnRegistrationResponse.Success)
                //     throw new InvalidOperationException("port COM 1 indisponible");
                // com.SetComPortSpec(
                //     ComPort.eComBaudRates.ComspecBaudRate9600,
                //     ComPort.eComDataBits.ComspecDataBits8,
                //     ComPort.eComParityType.ComspecParityNone,
                //     ComPort.eComStopBits.ComspecStopBits1,
                //     ComPort.eComProtocolType.ComspecProtocolRS422,
                //     ComPort.eComHardwareHandshakeType.ComspecHardwareHandshakeNone,
                //     ComPort.eComSoftwareHandshakeType.ComspecSoftwareHandshakeNone,
                //     false);
                // var link = new SerialLink(com.Send);
                // com.SerialDataReceived += (port, args) => link.Receive(args.SerialData);
                // -----------------------------------------------------------------

                _camera = new AwUe50Camera(link,
                    message => ErrorLog.Notice("Camera : {0}", message));
                _camera.StateChanged += () =>
                {
                    // Mettre a jour ici les retours de la dalle
                };
                _camera.PresetCompleted += number => CrestronConsole.PrintLine("Preset {0} atteint", number);
                _camera.LoadPresetNames(PresetCount);
                _camera.Start(UpdatePort);

                CrestronEnvironment.ProgramStatusEventHandler += type =>
                {
                    if (type == eProgramStatusEventType.Stopping) _camera.Dispose();
                };
                CrestronConsole.AddNewConsoleCommand(CameraCommand, "cam",
                    "cam on|off|move <pan> <tilt>|zoom <v>|stop|home|preset <n>|save <n>|name <n> <nom>|names|track on|track off|af on|af off|tally on|tally off|status",
                    ConsoleAccessLevelEnum.AccessOperator);
            }
            catch (Exception error)
            {
                ErrorLog.Error("Camera : {0}", error);
            }
        }

        private void CameraCommand(string arguments)
        {
            string[] words = (arguments ?? "").Trim().Split(new[] { ' ' }, 3);       // le nom garde ses espaces
            string[] w = words[0].ToLowerInvariant() == "name"
                ? new[] { "name", words.Length > 1 ? words[1] : "" }
                : (arguments ?? "").Trim().ToLowerInvariant().Split(' ');
            int a = 0, b = 0;
            bool one = w.Length > 1 && int.TryParse(w[1], out a);
            bool two = w.Length > 2 && int.TryParse(w[2], out b);
            bool on = w.Length > 1 && w[1] == "on";
            try
            {
                if (w[0] == "on") _camera.PowerOn();
                else if (w[0] == "off") _camera.PowerOff();
                else if (w[0] == "move" && one && two) _camera.Move(a, b);
                else if (w[0] == "zoom" && one) _camera.Zoom(a);
                else if (w[0] == "stop") _camera.Stop();
                else if (w[0] == "home") _camera.Home();
                else if (w[0] == "preset" && one) _camera.RecallPreset(a);
                else if (w[0] == "save" && one) _camera.SavePreset(a);
                else if (w[0] == "name" && one) _camera.SetPresetName(a, words.Length > 2 ? words[2] : "");
                else if (w[0] == "names")
                    for (int i = 1; i <= PresetCount; i++)
                        CrestronConsole.PrintLine("{0} : {1}", i, _camera.GetPresetName(i));
                else if (w[0] == "track" && on) _camera.StartTracking();
                else if (w[0] == "track") _camera.SetTrackingMode(false);
                else if (w[0] == "af") _camera.SetAutoFocus(on);
                else if (w[0] == "tally") _camera.SetTally(on);
                else
                    CrestronConsole.ConsoleCommandResponse(
                        "{0} {1}, en ligne : {2}, etat : {3}, preset : {4}, pan : {5:X4}, tilt : {6:X4}, zoom : {7:X3}, AF : {8}, suivi : {9}, erreur : {10}",
                        _camera.Model, _camera.Firmware, _camera.IsOnline, _camera.Power, _camera.LastPreset,
                        _camera.PanPosition, _camera.TiltPosition, _camera.ZoomPosition, _camera.AutoFocus, _camera.Tracking, _camera.LastError);
            }
            catch (ArgumentOutOfRangeException error)
            {
                CrestronConsole.ConsoleCommandResponse(error.Message);
            }
        }
    }
}
