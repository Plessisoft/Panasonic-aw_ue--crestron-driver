// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE20.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE20/AW-UE20HE20_InterfaceSpecification_E.pdf
    /// </summary>
    public sealed class AwUe20Camera : PanasonicCamera
    {
        public const int CommandGapMs = 40;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = false;
        public const bool HasTracking = false;
        public const bool IsElectronic = false;
        public const bool HasFraming = false;

        public AwUe20Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE20", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
