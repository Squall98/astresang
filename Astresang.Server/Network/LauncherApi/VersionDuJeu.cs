using System;
using Astresang.Launcher;
using Astresang.Server.Reglages;

namespace Astresang.Server.Network
{
    /// <summary>
    /// La version du jeu que le serveur annonce (étape D1b-224, L2) : à la vitrine et à l'état du launcher, et au
    /// panel. C'est celle du client réellement installé à côté du serveur (<see cref="Paths.ClientDir"/>, 3.6.10.11),
    /// lue dans son fichier <c>version</c> ; le réglage <c>vitrine.version_jeu</c> la remplace s'il est posé.
    /// <see cref="Contract.Version"/> reste la version du protocole : seulement le dernier repli.
    /// </summary>
    public static class VersionDuJeu
    {
        /// <summary>Pour les tests : le dossier du client (null = le vrai, <see cref="Paths.ClientDir"/>).</summary>
        internal static Func<string?>? DossierEssai;

        private static string? _lue;
        private static string? _luePour;

        public static string Annoncee
        {
            get
            {
                string reglee = "";
                try { reglee = ReglagesServeur.Valeur(ReglagesVitrine.VersionJeu).Trim(); } catch (Exception) { }
                if (reglee.Length > 0) return reglee;
                return DuClient() ?? Contract.Version;
            }
        }

        /// <summary>Celle du client installé, lue une fois par dossier (le fichier ne change qu'avec le client).</summary>
        public static string? DuClient()
        {
            string? dossier;
            try { dossier = DossierEssai != null ? DossierEssai() : Paths.ClientDir; } catch (Exception) { return null; }
            if (dossier == null) return null;
            if (_luePour == dossier && _lue != null) return _lue;
            string? v = VersionDuClient.Lire(dossier);
            _luePour = dossier;
            _lue = v;
            return v;
        }
    }
}
