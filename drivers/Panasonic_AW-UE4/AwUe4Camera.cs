// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE4.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE4/AW-UE4_InterfaceSpecification_E.pdf
    /// </summary>
    public sealed class AwUe4Camera : PanasonicCamera
    {
        public const int CommandGapMs = 130;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = false;
        public const bool HasTracking = false;
        public const bool IsElectronic = true;
        public const bool HasFraming = false;

        public AwUe4Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE4", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
