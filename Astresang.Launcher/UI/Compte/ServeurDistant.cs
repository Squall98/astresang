using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Compte
{
    /// <summary>
    /// L'adresse du serveur et, juste à côté, les empreintes de sa clé (étape DL-10, vu par D1a-28 en V32) : les deux
    /// valeurs du profil (<c>lanzador.cfg</c> : <c>servidor=</c>, <c>empreintesTls=</c>) que le relais lit au démarrage
    /// du launcher. Une empreinte = le SHA-256 de la clé publique du serveur, en base 64 (44 caractères) ; plusieurs
    /// séparées par des virgules (la clé de remplacement annoncée avant le changement). Rien d'écrit = rien d'accepté.
    /// </summary>
    public sealed class ServeurDistant
    {
        public const string CleServeur = "servidor";
        public const string CleEmpreintes = "empreintesTls";

        private readonly IMagasinPreferences _magasin;

        public ServeurDistant(IMagasinPreferences magasin) => _magasin = magasin;

        public string Adresse => _magasin.Lire(CleServeur).Trim();

        public string Empreintes => string.Join(", ", LienTls.LireListe(_magasin.Lire(CleEmpreintes)));

        /// <summary>Vide, <c>127.0.0.1</c> ou <c>localhost</c> : le serveur de ce PC (empreinte lue toute seule).</summary>
        public static bool EstLocale(string adresse)
        {
            string a = (adresse ?? "").Trim();
            return a.Length == 0 || a == Contract.LocalIp || a.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Une empreinte bien formée : base 64 de 32 octets.</summary>
        public static bool EmpreinteValide(string empreinte)
        {
            if (empreinte.Length != 44) return false;
            try { return Convert.FromBase64String(empreinte).Length == 32; }
            catch (FormatException) { return false; }
        }

        /// <summary>Résultat d'un enregistrement : la clé du texte à montrer (« options.* ») et s'il a réussi.</summary>
        public sealed record Resultat(bool Ok, string CleMessage, string Detail = "");

        /// <summary>Vérifie puis garde l'adresse et les empreintes (le relais les prend au prochain démarrage du launcher).</summary>
        public Resultat Enregistrer(string adresse, string empreintes)
        {
            string a = (adresse ?? "").Trim();
            if (a.Contains("://", StringComparison.Ordinal) || a.Contains('/') || a.Contains(' '))
                return new Resultat(false, "options.serveurAdresseInvalide");
            var liste = LienTls.LireListe(empreintes).Distinct(StringComparer.Ordinal).ToList();
            var fausses = liste.Where(e => !EmpreinteValide(e)).ToList();
            if (fausses.Count > 0) return new Resultat(false, "options.empreinteInvalide", fausses[0]);
            if (!EstLocale(a) && liste.Count == 0) return new Resultat(false, "options.empreinteManquante");

            _magasin.Ecrire(CleServeur, a);
            _magasin.Ecrire(CleEmpreintes, string.Join(",", liste));
            return new Resultat(true, "options.serveurEnregistre");
        }
    }
}
