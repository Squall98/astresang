using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>
    /// L'ancre quotidienne : une fois par jour, s'il y a du nouveau, l'empreinte de la dernière ligne
    /// part hors du serveur. Ce qui est parti ne se rattrape pas : refaire la chaîne après coup
    /// ne colle plus avec les ancres déjà envoyées.
    ///
    /// Un envoi raté ne perd rien : on réessaie au tour suivant. Un journal sans ligne nouvelle
    /// n'envoie rien (un serveur éteint trois jours n'a rien à dire).
    /// </summary>
    public sealed class AncrageStaff
    {
        private readonly MagasinJournalStaff _magasin;
        private readonly Func<string, Task<bool>> _envoyer;
        private readonly Func<DateTime> _maintenant;
        private readonly Func<bool> _permis;
        private int _enCours;
        private long _casseeSignalee = -1;

        /// <param name="envoyer">Envoie un texte ; rend vrai s'il est bien parti.</param>
        /// <param name="permis">Faux : on ne contacte rien (réglage coupé, copie d'essai).</param>
        public AncrageStaff(MagasinJournalStaff magasin, Func<string, Task<bool>> envoyer,
                            Func<DateTime>? horlogeUtc = null, Func<bool>? permis = null)
        {
            _magasin = magasin;
            _envoyer = envoyer;
            _maintenant = horlogeUtc ?? (() => DateTime.UtcNow);
            _permis = permis ?? (() => true);
        }

        /// <summary>Le texte d'une ancre. Ni pseudo ni compte : une date, un numéro et une empreinte.</summary>
        public static string TexteAncre(string jour, long n, string empreinte)
            => $"🔗 Ancre du journal du staff · {jour} · ligne {n} · empreinte `{empreinte}`";

        public static string TexteChaineCassee(ControleChaine c)
            => $"🚨 Journal du staff : la chaîne est cassée (ligne {c.PremiereFausse} : {c.Raison}).";

        /// <summary>Un tour : envoie l'ancre du jour s'il le faut. Rend vrai si une ancre vient de partir.</summary>
        public async Task<bool> TicAsync()
        {
            if (Interlocked.Exchange(ref _enCours, 1) != 0) return false;
            try
            {
                if (!_permis()) return false;

                string jour = _maintenant().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var derniere = _magasin.DerniereAncre();
                if (derniere?.Jour == jour) return false;

                var controle = _magasin.Controler();
                if (!controle.Ok)
                {
                    // Une chaîne cassée ne s'ancre pas : ce serait valider le faux. On le dit, une fois par casse.
                    Console.WriteLine("[Journal du staff] " + TexteChaineCassee(controle));
                    if (Interlocked.Exchange(ref _casseeSignalee, controle.PremiereFausse) != controle.PremiereFausse)
                        await _envoyer(TexteChaineCassee(controle));
                    return false;
                }
                if (controle.Lignes == 0 || derniere?.N == controle.Lignes) return false;

                if (!await _envoyer(TexteAncre(jour, controle.Lignes, controle.Empreinte))) return false;

                _magasin.AjouterAncre(jour, controle.Lignes, controle.Empreinte, _maintenant());
                Console.WriteLine($"[Journal du staff] Ancre du {jour} envoyée (ligne {controle.Lignes}).");
                return true;
            }
            finally
            {
                Interlocked.Exchange(ref _enCours, 0);
            }
        }
    }
}
