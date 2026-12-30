namespace PanasonicPtz
{
    /// <summary>Temps propres a chaque modele, en dur. A corriger apres mesure (tools/ptz_test.py).</summary>
    public sealed class CameraModel
    {
        /// <summary>
        /// AW-UE50. 40 ms entre commandes : specification Panasonic.
        /// 30 s d'allumage : maximum annonce par le manuel, a mesurer.
        /// </summary>
        public static readonly CameraModel AwUe50 = new CameraModel("AW-UE50", 40, 30);

        public string Name { get; private set; }

        /// <summary>Pause minimale entre deux commandes, en ms.</summary>
        public int CommandGap { get; private set; }

        /// <summary>Duree maximale d'allumage, en secondes. Un preset demande entre-temps est retente.</summary>
        public int PowerOnSeconds { get; private set; }

        public CameraModel(string name, int commandGap, int powerOnSeconds)
        {
            Name = name;
            CommandGap = commandGap;
            PowerOnSeconds = powerOnSeconds;
        }
    }
}
