// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic AW-UE160.
    /// Specification : https://eww.pass.panasonic.co.jp/pro-av/support/content/guide/DEF/UE160/AW-UE160_InterfaceSpecification_E.pdf
    /// </summary>
    public sealed class AwUe160Camera : PanasonicCamera
    {
        public const int CommandGapMs = 16;
        public const int PowerOnSeconds = 30;
        public const bool HasPresetNames = true;
        public const bool HasTracking = true;
        public const bool IsElectronic = false;
        public const bool HasFraming = false;

        public AwUe160Camera(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("AW-UE160", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
