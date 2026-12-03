using Astresang.Core.Securite;

namespace Astresang.Server.Network
{
    /// <summary>Masquage des corps HTTP et des param?tres Zaap avant leur journalisation.</summary>
    public static class Censura
    {
        public static string Cuerpo(string? json) => MasquageJournal.Json(json, requete: true);

        public static string Valor(string? secreto) => MasquageJournal.Valeur(secreto);
    }
}
