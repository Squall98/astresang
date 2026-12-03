namespace Astresang.Server.Admin.Socle
{
    /// <summary>Ce que l'API fait dire aux joueurs : pour l'instant, la ligne avant une expulsion.</summary>
    public static class TextesAdmin
    {
        /// <param name="motif">Le motif donné par le staff, tel quel ; vide : pas de motif affiché.</param>
        public static string Expulsion(string? langue, string? motif)
        {
            bool avecMotif = !string.IsNullOrWhiteSpace(motif);
            switch (langue)
            {
                case "es":
                    return avecMotif
                        ? $"Un miembro del equipo te ha desconectado del servidor. Motivo: {motif}"
                        : "Un miembro del equipo te ha desconectado del servidor.";
                case "en":
                    return avecMotif
                        ? $"A staff member has disconnected you from the server. Reason: {motif}"
                        : "A staff member has disconnected you from the server.";
                default:
                    return avecMotif
                        ? $"Un membre de l'équipe vous a déconnecté du serveur. Motif : {motif}"
                        : "Un membre de l'équipe vous a déconnecté du serveur.";
            }
        }
    }
}
