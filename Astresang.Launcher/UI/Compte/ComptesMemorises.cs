using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Compte
{
    /// <summary>Un compte gardé sur ce PC : son jeton de 30 jours (jamais le mot de passe), pour entrer d'un clic.</summary>
    public sealed record CompteMemorise(long Id, string Pseudo, string Jeton, DateTimeOffset DernierUsage, string Login = "");

    /// <summary>
    /// Les comptes mémorisés du launcher (étape DL-10, cahier 2.10 et 11.6) : la liste « Comptes sur ce PC » de
    /// l'écran de connexion. Chaque compte n'est que son jeton du nouveau lien, déjà lié à ce PC par le serveur
    /// (empreinte <c>appareil</c>, DL-09) ; la liste entière est chiffrée par Windows pour la session de ce joueur
    /// (DPAPI, <see cref="Security.SecretStore"/>) : copiée sur un autre PC ou un autre compte Windows, elle ne sert à rien.
    /// Jamais de mot de passe, jamais de compte du staff (le serveur dit <c>memoriser: false</c>).
    /// </summary>
    public sealed class ComptesMemorises
    {
        /// <summary>La clé du fichier de préférences du profil (valeur chiffrée).</summary>
        public const string Cle = "comptesMemorises";

        private readonly IMagasinPreferences _magasin;
        private readonly ReglagesLanceur _r;
        private readonly Func<DateTimeOffset> _maintenant;
        private readonly object _verrou = new();

        public ComptesMemorises(IMagasinPreferences magasin, ReglagesLanceur? reglages = null, Func<DateTimeOffset>? maintenant = null)
        {
            _magasin = magasin;
            _r = reglages ?? ReglagesLanceur.Actuels;
            _maintenant = maintenant ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>Combien de comptes au plus (réglage <c>comptes.max_memorises</c>) ; le plus ancien part le premier.</summary>
        public int Maximum => Math.Max(1, _r.Entier("comptes.max_memorises", 8));

        /// <summary>Les comptes, le dernier utilisé en tête.</summary>
        public IReadOnlyList<CompteMemorise> Liste
        {
            get { lock (_verrou) return Lire().OrderByDescending(c => c.DernierUsage).ToList(); }
        }

        /// <summary>Ajoute ou met à jour le compte (même id : le nouveau jeton remplace l'ancien) et le met en tête.</summary>
        public void Garder(long id, string pseudo, string jeton, string login = "")
        {
            if (jeton.Length == 0) return;
            lock (_verrou)
            {
                var liste = Lire().Where(c => !Meme(c, id, jeton)).ToList();
                liste.Insert(0, new CompteMemorise(id, pseudo, jeton, _maintenant(), login)); // en tête : gagne une égalité d'heure
                Ecrire(liste.OrderByDescending(c => c.DernierUsage).Take(Maximum).ToList());
            }
        }

        /// <summary>Retire le compte de ce jeton (refusé par le serveur, « Oublier », « Se déconnecter »).</summary>
        public void Retirer(string jeton)
        {
            if (jeton.Length == 0) return;
            lock (_verrou)
            {
                var liste = Lire();
                if (liste.RemoveAll(c => c.Jeton == jeton) > 0) Ecrire(liste);
            }
        }

        public CompteMemorise? ParId(long id)
        {
            lock (_verrou) return Lire().FirstOrDefault(c => c.Id == id && id > 0);
        }

        private static bool Meme(CompteMemorise c, long id, string jeton) => c.Jeton == jeton || (id > 0 && c.Id == id);

        // Login : étape D1b-207 (« --jouer <identifiant> ») ; absent des listes gardées avant elle.
        private sealed record Ligne(long Id, string Pseudo, string Jeton, long Usage, string? Login = null);

        private List<CompteMemorise> Lire()
        {
            string clair = Security.SecretStore.Unprotect(_magasin.Lire(Cle));
            if (clair.Length == 0) return new List<CompteMemorise>();
            try
            {
                var lignes = JsonSerializer.Deserialize<List<Ligne>>(clair) ?? new List<Ligne>();
                return lignes.Where(l => !string.IsNullOrEmpty(l.Jeton))
                             .Select(l => new CompteMemorise(l.Id, l.Pseudo ?? "", l.Jeton, DateTimeOffset.FromUnixTimeMilliseconds(l.Usage), l.Login ?? ""))
                             .ToList();
            }
            catch (JsonException)
            {
                // Illisible (abîmé à la main) : on repart d'une liste vide, le joueur se reconnecte une fois.
                return new List<CompteMemorise>();
            }
        }

        private void Ecrire(List<CompteMemorise> liste)
        {
            if (liste.Count == 0) { _magasin.Ecrire(Cle, ""); return; }
            string json = JsonSerializer.Serialize(liste.Select(c => new Ligne(c.Id, c.Pseudo, c.Jeton, c.DernierUsage.ToUnixTimeMilliseconds(), c.Login)));
            _magasin.Ecrire(Cle, Security.SecretStore.Protect(json));
        }
    }
}
