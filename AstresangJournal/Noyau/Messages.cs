using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AstresangJournal.Noyau
{
    /// <summary>Un message réseau du jeu, tel que noté dans la file des derniers messages.</summary>
    public readonly struct MessageReseau
    {
        public readonly long Numero;
        public readonly DateTime Heure;
        /// <summary>« ← » reçu, « → » envoyé.</summary>
        public readonly string Sens;
        /// <summary>Les trois lettres du message (« kvi »), ou « ? » quand elles ne sont pas lisibles.</summary>
        public readonly string Nom;
        public readonly int Taille;
        /// <summary>La connexion (« jeu », « chat »…), ou null.</summary>
        public readonly string Connexion;

        public MessageReseau(long numero, DateTime heure, string sens, string nom, int taille, string connexion)
        {
            Numero = numero; Heure = heure; Sens = sens; Nom = nom; Taille = taille; Connexion = connexion;
        }

        public override string ToString() =>
            Heure.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + Sens + " " + Nom + " "
            + Taille.ToString(CultureInfo.InvariantCulture) + " o" + (Connexion == null ? "" : " (" + Connexion + ")");
    }

    /// <summary>
    /// Les 200 derniers messages réseau (cahier 11.3) : une file circulaire en mémoire, remplie par le
    /// fil du jeu et le fil lecteur d'Ankama, vidée dans le journal à chaque erreur et à chaque gel
    /// (seulement ce qui est arrivé depuis la dernière fois, pour ne pas recopier la même liste à
    /// chaque erreur d'une boucle).
    /// </summary>
    public sealed class DerniersMessages
    {
        public const int Taille = 200;
        public const string Recu = "←";
        public const string Envoye = "→";

        private readonly MessageReseau[] _file;
        private readonly object _verrou = new object();
        private long _numero;

        public DerniersMessages(int taille = Taille) { _file = new MessageReseau[Math.Max(1, taille)]; }

        public int Capacite => _file.Length;

        /// <summary>Nombre de messages notés depuis le début de la session.</summary>
        public long Total { get { lock (_verrou) return _numero; } }

        public void Noter(DateTime heure, string sens, string nom, int taille, string connexion)
        {
            lock (_verrou)
            {
                _numero++;
                _file[(int)((_numero - 1) % _file.Length)] = new MessageReseau(_numero, heure, sens, nom ?? "?", taille, connexion);
            }
        }

        /// <summary>
        /// Les messages notés après le numéro <paramref name="apres"/> (au plus la taille de la file),
        /// du plus ancien au plus récent, et au moins les <paramref name="auMoins"/> derniers.
        /// </summary>
        public List<MessageReseau> Depuis(long apres, int auMoins = 0)
        {
            var r = new List<MessageReseau>();
            lock (_verrou)
            {
                long premier = Math.Max(Math.Max(1, _numero - _file.Length + 1), Math.Min(apres + 1, _numero - auMoins + 1));
                for (long n = premier; n <= _numero; n++) r.Add(_file[(int)((n - 1) % _file.Length)]);
            }
            return r;
        }

        // ------------------------------------------------------------------ lecture d'une trame

        private static readonly byte[] PrefixeType = Encoding.ASCII.GetBytes("type.ankama.com/");

        /// <summary>Octets lus au plus au début d'une trame pour trouver son nom.</summary>
        public const int OctetsLus = 256;

        /// <summary>
        /// Les lettres du message d'une trame : ce qui suit le premier <c>type.ankama.com/</c>
        /// (l'enveloppe du message est en tête, voir <c>Astresang.Protocol.Wire.Envelope</c>).
        /// « ? » si on ne le trouve pas (trame compressée, battement de cœur, ping).
        /// </summary>
        public static string NomDuMessage(byte[] octets, int longueur)
        {
            if (octets == null) return "?";
            int n = Math.Min(longueur, octets.Length);
            for (int i = 0; i + PrefixeType.Length < n; i++)
            {
                int k = 0;
                while (k < PrefixeType.Length && octets[i + k] == PrefixeType[k]) k++;
                if (k < PrefixeType.Length) continue;
                int debut = i + k, fin = debut;
                while (fin < n && fin - debut < 12 && EstLettre(octets[fin])) fin++;
                return fin > debut ? Encoding.ASCII.GetString(octets, debut, fin - debut) : "?";
            }
            return "?";
        }

        private static bool EstLettre(byte b) =>
            (b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_' || b == (byte)'.';
    }
}
