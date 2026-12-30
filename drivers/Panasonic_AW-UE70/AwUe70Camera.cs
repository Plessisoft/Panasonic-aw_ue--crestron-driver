// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE70.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/HE50_120_IP/HDIntegratedCamera_InterfaceSpecifications-E.pdf
    /// </summary>
    public sealed class AwUe70Camera : PanasonicCamera
    {
        public const int CommandGapMs = 130;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = false;
        public const bool HasTracking = false;
        public const bool IsElectronic = false;
        public const bool HasFraming = false;

        public AwUe70Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE70", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
