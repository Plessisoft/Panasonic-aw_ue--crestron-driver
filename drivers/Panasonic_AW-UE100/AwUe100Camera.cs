// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE100.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE100/AW-UE100_InterfaceSpecification_E.pdf
    /// </summary>
    public sealed class AwUe100Camera : PanasonicCamera
    {
        public const int CommandGapMs = 40;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = true;
        public const bool HasTracking = false;
        public const bool IsElectronic = false;
        public const bool HasFraming = false;

        public AwUe100Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE100", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
