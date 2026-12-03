using System;
using System.Collections.Generic;
using System.Globalization;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Les connexions TCP du jeu (cahier 11.3) : le préfixe sur <c>TcpConnectionLayer.ConnectAsync</c>
    /// en ouvre une, puis le fil du jeu relit son état (<c>m_status</c>) à chaque image et donne ici
    /// ce qu'il lit. On en tire les lignes « connectée en N ms », « fermée après N s ».
    /// </summary>
    /// <remarks>Utilisé par le fil du jeu seulement (les préfixes passent par une file).</remarks>
    public sealed class SuiviConnexions
    {
        public const string Deconnecte = "Disconnected", Connexion = "Connecting", Connecte = "Connected", Libere = "Disposed";

        private sealed class Suivi
        {
            public string Nom, Hote, Statut;
            public int Port;
            public DateTime Ouverture, Changement;
        }

        private readonly Dictionary<long, Suivi> _suivis = new Dictionary<long, Suivi>();

        public int Ouvertes => _suivis.Count;

        public IEnumerable<long> Identifiants => new List<long>(_suivis.Keys);

        /// <summary>« chat:TcpConnectionLayer#2585223712 » → « chat ».</summary>
        public static string NomCourt(string logTag)
        {
            if (string.IsNullOrEmpty(logTag)) return "?";
            int i = logTag.IndexOf(':');
            if (i > 0) return logTag.Substring(0, i);
            int d = logTag.IndexOf('#');
            return d > 0 ? logTag.Substring(0, d) : logTag;
        }

        /// <summary>Une tentative de connexion commence. Renvoie la ligne à écrire.</summary>
        public string Ouvrir(long id, string logTag, string hote, int port, bool ssl, DateTime t)
        {
            var s = new Suivi { Nom = NomCourt(logTag), Hote = hote, Port = port, Statut = Connexion, Ouverture = t, Changement = t };
            _suivis[id] = s;
            return $"connexion « {s.Nom} » vers {hote}:{port.ToString(CultureInfo.InvariantCulture)}{(ssl ? " (chiffrée)" : "")}";
        }

        public string Nom(long id) => _suivis.TryGetValue(id, out Suivi s) ? s.Nom : null;

        /// <summary>
        /// L'état lu à cette image. Renvoie la ligne à écrire si l'état a changé (sinon null) ; une
        /// connexion fermée ou libérée n'est plus suivie. <paramref name="echec"/> passe à vrai quand
        /// la tentative n'a jamais abouti.
        /// </summary>
        public string Lire(long id, string statut, DateTime t, out bool echec)
        {
            echec = false;
            if (!_suivis.TryGetValue(id, out Suivi s) || statut == null || statut == s.Statut) return null;
            string avant = s.Statut;
            double ms = (t - s.Changement).TotalMilliseconds;
            s.Statut = statut;
            s.Changement = t;

            if (statut == Connecte)
                return $"« {s.Nom} » connectée à {s.Hote}:{s.Port.ToString(CultureInfo.InvariantCulture)} en {Ms(ms)}";

            _suivis.Remove(id);
            if (avant == Connexion)
            {
                echec = true;
                return $"« {s.Nom} » : connexion à {s.Hote}:{s.Port.ToString(CultureInfo.InvariantCulture)} ratée après {Ms(ms)} ({Lisible(statut)})";
            }
            return $"« {s.Nom} » fermée ({Lisible(statut)}) après {Duree((t - s.Ouverture).TotalSeconds)} de connexion";
        }

        /// <summary>Le jeu demande la déconnexion (préfixe sur <c>Disconnect</c>).</summary>
        public static string Deconnexion(string logTag, string statut) =>
            $"« {NomCourt(logTag)} » : le jeu ferme la connexion (état {Lisible(statut)})";

        public static string Lisible(string statut) => statut switch
        {
            Deconnecte => "déconnectée",
            Connexion => "en cours de connexion",
            Connecte => "connectée",
            Libere => "libérée",
            null => "?",
            _ => statut,
        };

        public static string Ms(double ms) => ms < 1000
            ? Math.Round(ms).ToString(CultureInfo.InvariantCulture) + " ms"
            : (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s";

        public static string Duree(double s) => s < 120
            ? s.ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : (s / 60).ToString("0.0", CultureInfo.InvariantCulture) + " min";
    }
}
