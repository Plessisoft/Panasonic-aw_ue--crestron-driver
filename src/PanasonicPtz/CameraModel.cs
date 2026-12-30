namespace PanasonicPtz
{
    /// <summary>
    /// Ce qui change d'un modele a l'autre. Les valeurs viennent de models.json et sont
    /// ecrites en dur dans chaque driver par tools/build_drivers.py.
    /// </summary>
    public sealed class CameraModel
    {
        public string Name { get; private set; }

        /// <summary>Pause minimale entre deux commandes, en ms.</summary>
        public int CommandGap { get; private set; }

        /// <summary>Duree maximale d'allumage, en secondes. Un preset demande entre-temps est retente.</summary>
        public int PowerOnSeconds { get; private set; }

        public bool HasPresetNames { get; private set; }
        public bool HasTracking { get; private set; }

        public CameraModel(string name, int commandGap, int powerOnSeconds, bool hasPresetNames, bool hasTracking)
        {
            Name = name;
            CommandGap = commandGap;
            PowerOnSeconds = powerOnSeconds;
            HasPresetNames = hasPresetNames;
            HasTracking = hasTracking;
        }
    }
}
