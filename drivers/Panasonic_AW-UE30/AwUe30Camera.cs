// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE30.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE80/AW-UE80UE50UE40_InterfaceSpecification_E.pdf
    /// </summary>
    public sealed class AwUe30Camera : PanasonicCamera
    {
        public const int CommandGapMs = 40;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = true;
        public const bool HasTracking = true;
        public const bool IsElectronic = false;
        public const bool HasFraming = false;

        public AwUe30Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE30", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
