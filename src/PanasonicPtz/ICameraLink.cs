using System;

namespace PanasonicPtz
{
    /// <summary>Liaison avec la camera. Echange une commande contre sa reponse.</summary>
    public interface ICameraLink : IDisposable
    {
        /// <param name="command">Commande sans prefixe : "O1", "PTS5050", "OAF:1"</param>
        /// <param name="isCamera">false : tourelle (#...), true : camera</param>
        /// <exception cref="System.IO.IOException">La camera n'a pas repondu</exception>
        string Exchange(string command, bool isCamera);
    }
}
