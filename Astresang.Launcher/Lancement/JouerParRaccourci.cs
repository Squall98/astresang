using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.UI.Compte;

namespace Astresang.Launcher.Lancement
{
    /// <summary>
    /// Étape D1b-207 : un raccourci du bureau démarre le launcher avec <c>--jouer &lt;identifiant&gt;</c> (nom de l'argument :
    /// réglage <c>raccourcis.argument_jouer</c>). Le launcher prend ce compte parmi les comptes gardés sur ce PC (sa clé
    /// « rester connecté », jamais un mot de passe) puis lance le jeu comme le bouton JOUER.
    /// Un launcher déjà ouvert reçoit la demande par un canal nommé local, réservé à la session Windows qui l'a ouvert.
    /// </summary>
    public static class JouerParRaccourci
    {
        /// <summary>
        /// L'identifiant demandé : null sans l'argument ; vide s'il est là sans valeur valable (trop long, autre argument,
        /// caractère de contrôle). Formes acceptées : <c>--jouer test</c> et <c>--jouer=test</c>.
        /// </summary>
        public static string? Lire(IReadOnlyList<string> args, string argument, int longueurMax)
        {
            if (string.IsNullOrWhiteSpace(argument)) return null;
            for (int i = 0; i < args.Count; i++)
            {
                string a = args[i] ?? "";
                string valeur;
                if (string.Equals(a, argument, StringComparison.OrdinalIgnoreCase)) valeur = i + 1 < args.Count ? args[i + 1] ?? "" : "";
                else if (a.StartsWith(argument + "=", StringComparison.OrdinalIgnoreCase)) valeur = a.Substring(argument.Length + 1);
                else continue;
                return Nettoyer(valeur, longueurMax);
            }
            return null;
        }

        /// <summary>Un identifiant tel qu'il peut servir : sans espaces autour, ni vide, ni trop long, ni un autre argument.</summary>
        public static string Nettoyer(string? valeur, int longueurMax)
        {
            string v = (valeur ?? "").Trim();
            if (v.Length == 0 || v.Length > longueurMax || v.StartsWith("--", StringComparison.Ordinal) || v.Any(char.IsControl)) return "";
            return v;
        }

        /// <summary>
        /// Le compte gardé qui répond à cet identifiant : son identifiant de connexion, puis son pseudo (sans tenir compte des
        /// majuscules), puis son numéro. Plusieurs à égalité : le dernier utilisé (la liste arrive dans cet ordre).
        /// </summary>
        public static CompteMemorise? Trouver(IEnumerable<CompteMemorise> comptes, string? identifiant)
        {
            string v = (identifiant ?? "").Trim();
            if (v.Length == 0) return null;
            var liste = comptes.ToList();
            return liste.FirstOrDefault(c => c.Login.Length > 0 && string.Equals(c.Login, v, StringComparison.OrdinalIgnoreCase))
                ?? liste.FirstOrDefault(c => c.Pseudo.Length > 0 && string.Equals(c.Pseudo, v, StringComparison.OrdinalIgnoreCase))
                ?? (long.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id) && id > 0
                    ? liste.FirstOrDefault(c => c.Id == id) : null);
        }

        // ─── Le canal vers le launcher déjà ouvert ───────────────────────────────────────

        /// <summary>Passe la demande au launcher déjà ouvert ; faux s'il ne l'a pas prise à temps.</summary>
        public static bool Relayer(string canal, string identifiant, TimeSpan delai)
        {
            try
            {
                using var tuyau = new NamedPipeClientStream(".", canal, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                tuyau.Connect((int)Math.Clamp(delai.TotalMilliseconds, 1, int.MaxValue));
                byte[] octets = Encoding.UTF8.GetBytes(identifiant + "\n");
                tuyau.Write(octets, 0, octets.Length);
                tuyau.Flush();
                return true;
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Écoute les demandes des démarrages suivants tant que le résultat n'est pas libéré. Chaque demande valable
        /// (<see cref="Nettoyer"/>) part dans <paramref name="recue"/>, hors du fil de l'interface.
        /// </summary>
        public static IDisposable Ecouter(string canal, int longueurMax, Action<string> recue, Action<string>? journal = null)
        {
            var arret = new CancellationTokenSource();
            _ = Task.Run(() => Boucle(canal, longueurMax, recue, journal, arret.Token));
            return new Fin(arret);
        }

        private static async Task Boucle(string canal, int longueurMax, Action<string> recue, Action<string>? journal, CancellationToken arret)
        {
            while (!arret.IsCancellationRequested)
            {
                try
                {
                    using var tuyau = new NamedPipeServerStream(canal, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                                                                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await tuyau.WaitForConnectionAsync(arret).ConfigureAwait(false);
                    string ligne = await LireLigne(tuyau, longueurMax, arret).ConfigureAwait(false);
                    string v = Nettoyer(ligne, longueurMax);
                    if (v.Length > 0) recue(v);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    journal?.Invoke(e.Message);
                    try { await Task.Delay(500, arret).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            }
        }

        /// <summary>Une ligne, au plus <paramref name="longueurMax"/> caractères (au-delà : vide, rien n'entre).</summary>
        private static async Task<string> LireLigne(Stream flux, int longueurMax, CancellationToken arret)
        {
            var octets = new List<byte>();
            var un = new byte[1];
            int max = longueurMax * 4 + 1; // UTF-8 : au plus 4 octets par caractère
            while (octets.Count <= max)
            {
                int lu = await flux.ReadAsync(un.AsMemory(0, 1), arret).ConfigureAwait(false);
                if (lu == 0 || un[0] == (byte)'\n') return Encoding.UTF8.GetString(octets.ToArray());
                octets.Add(un[0]);
            }
            return "";
        }

        private sealed class Fin : IDisposable
        {
            private readonly CancellationTokenSource _arret;
            public Fin(CancellationTokenSource arret) => _arret = arret;
            public void Dispose() { try { _arret.Cancel(); } catch (ObjectDisposedException) { } }
        }
    }
}
