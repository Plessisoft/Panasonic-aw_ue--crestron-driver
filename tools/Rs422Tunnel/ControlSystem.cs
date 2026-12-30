using System;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;

namespace Rs422Tunnel
{
    /// <summary>
    /// Outil de test : tunnel TCP vers le port COM 1 de l'automate.
    /// Ferme au demarrage. Console :
    ///   tunnel on 192.168.1.20    ouvre pour ce PC uniquement, pendant 2 heures
    ///   tunnel off
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        private const int TcpPort = 50422;
        private const long AutoClose = 2 * 60 * 60 * 1000;

        private ComPort _com;
        private TcpTunnel _tunnel;
        private CTimer _autoClose;

        public override void InitializeSystem()
        {
            try
            {
                _com = ComPorts[1];
                if (_com.Register() != eDeviceRegistrationUnRegistrationResponse.Success)
                {
                    ErrorLog.Error("Tunnel : port COM 1 indisponible ({0})", _com.DeviceRegistrationFailureReason);
                    return;
                }
                Configure();

                _tunnel = new TcpTunnel(_com.Send, message => ErrorLog.Notice("Tunnel : {0}", message));
                _com.SerialDataReceived += (port, args) => _tunnel.FromSerial(args.SerialData);

                CrestronConsole.AddNewConsoleCommand(TunnelCommand, "tunnel",
                    "tunnel on <IP du PC> | tunnel off", ConsoleAccessLevelEnum.AccessAdministrator);
            }
            catch (Exception error)
            {
                ErrorLog.Error("Tunnel : {0}", error);
            }
        }

        /// <summary>Panasonic : RS-422, 9600 bauds, 8 bits, sans parite, 1 stop.</summary>
        private void Configure()
        {
            _com.SetComPortSpec(
                ComPort.eComBaudRates.ComspecBaudRate9600,
                ComPort.eComDataBits.ComspecDataBits8,
                ComPort.eComParityType.ComspecParityNone,
                ComPort.eComStopBits.ComspecStopBits1,
                ComPort.eComProtocolType.ComspecProtocolRS422,
                ComPort.eComHardwareHandshakeType.ComspecHardwareHandshakeNone,
                ComPort.eComSoftwareHandshakeType.ComspecSoftwareHandshakeNone,
                false);
        }

        private void TunnelCommand(string arguments)
        {
            string[] words = (arguments ?? "").Trim().Split(' ');
            System.Net.IPAddress allowed;

            if (_autoClose != null)
            {
                _autoClose.Stop();
                _autoClose = null;
            }

            if (words[0] == "on" && words.Length == 2 && System.Net.IPAddress.TryParse(words[1], out allowed))
            {
                try
                {
                    _tunnel.Open(TcpPort, allowed);
                    _autoClose = new CTimer(o => _tunnel.Close(), AutoClose);
                    CrestronConsole.ConsoleCommandResponse("Tunnel ouvert, port {0}", TcpPort);
                }
                catch (Exception error)
                {
                    CrestronConsole.ConsoleCommandResponse("Echec : {0}", error.Message);
                }
            }
            else
            {
                _tunnel.Close();
                CrestronConsole.ConsoleCommandResponse("Tunnel ferme. Ouvrir : tunnel on <IP du PC>");
            }
        }
    }
}
