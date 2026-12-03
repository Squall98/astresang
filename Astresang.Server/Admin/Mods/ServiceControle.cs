using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Reglages;
using Astresang.Server.Admin.JournauxDuServeur;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>Ce que le serveur a fait d'un envoi du launcher : combien de signaux notés, et si une note est partie.</summary>
    public sealed record ResultatSignal(bool Ok, string Motif, int Notes, bool NotePosee, bool Badge);

    /// <summary>
    /// La réception des signaux du launcher (étape DP-30) [B6, S8.13, S8.22] : « mod inconnu » (le jeu est refusé, une
    /// note va sur la fiche du compte), « outil détecté », « fichier interdit », « fichier modifié » (discrets : note et
    /// badge « suspect », visibles du staff seul). <b>Rien d'automatique</b> : ni gel, ni sanction, ni déconnexion ; le
    /// staff décide. Un même signal n'est noté qu'une fois par délai, et un compte n'en remplit pas la base.
    /// </summary>
    public static class ServiceControle
    {
        public const int TopeFichiersParEnvoi = 20;
        public const int TopeNom = 200;
        /// <summary>Au plus ce nombre de mods jugés par lancement (un dossier Mods normal en a 2).</summary>
        public const int TopeModsJuges = 100;

        private static MagasinSignaux? _magasin;
        private static Action<long, DateTime, string, string>? _noter;
        private static Func<DateTime> _maintenant = () => DateTime.UtcNow;
        private static Action<string, long> _alerter = (texte, compte) => AlertesDuStaff.Alerter("controle", texte, compte);

        public static MagasinSignaux? Magasin => _magasin;

        /// <summary>Le serveur qui démarre branche la table et les notes de la fiche (<see cref="MagasinFiches"/>).</summary>
        public static void Brancher(MagasinSignaux? magasin, MagasinFiches? fiches)
        {
            _magasin = magasin;
            _noter = fiches == null ? null : (compte, quand, auteur, texte) => fiches.AjouterNote(compte, quand, 0, auteur, texte);
            _maintenant = () => DateTime.UtcNow;
            _alerter = (texte, compte) => AlertesDuStaff.Alerter("controle", texte, compte);
        }

        internal static void PourLesTests(MagasinSignaux? magasin, Action<long, DateTime, string, string>? noter = null,
                                          Func<DateTime>? horloge = null, Action<string, long>? alerter = null)
        {
            _magasin = magasin;
            _noter = noter;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _alerter = alerter ?? ((_, _) => { });
        }

        /// <summary>
        /// Les mods que le launcher a trouvés dans <c>Mods\</c> et <c>Plugins\</c> : permis si tous sont dans la liste ;
        /// sinon le jeu est refusé (le launcher montre <paramref name="langue"/>) et le signal « mod inconnu » est noté.
        /// </summary>
        public static (VerdictMods Verdict, string Message) VerifierMods(long compte, IEnumerable<FichierVu> mods, string ip, string? langue = null)
        {
            var verdict = ListesControle.Actuelles().Juger(Nettoyer(mods, TopeModsJuges));
            if (verdict.Permis) return (verdict, "");
            Recevoir(compte, TypeSignal.ModInconnu, verdict.Inconnus, ip);
            string noms = string.Join(", ", verdict.Inconnus.Select(m => ListesControle.NomCourt(m.Nom) + ".dll").Distinct());
            return (verdict, TextesControle.Get(langue, TextesControle.JoueurModInconnu, noms));
        }

        /// <summary>
        /// Un signal du launcher pour ce compte : chaque fichier est noté (sauf doublon récent ou trop de signaux du jour),
        /// une note résume l'envoi sur la fiche, le journal et les alertes du staff le reçoivent. Rien d'automatique.
        /// </summary>
        public static ResultatSignal Recevoir(long compte, string type, IEnumerable<FichierVu> fichiers, string ip)
        {
            if (_magasin is not { } m) return new ResultatSignal(false, "service", 0, false, false);
            if (!TypeSignal.Connu(type)) return new ResultatSignal(false, "type", 0, false, false);
            var liste = Nettoyer(fichiers, TopeFichiersParEnvoi).ToList();
            if (liste.Count == 0) liste.Add(new FichierVu("", ""));   // un outil sans nom de fichier reste un signal

            DateTime maintenant = _maintenant();
            long minutes = ReglagesServeur.Entier(ReglagesMods.MinutesDoublon);
            long parJour = ReglagesServeur.Entier(ReglagesMods.SignauxParJour);
            int deja = m.Compter(compte, maintenant.AddDays(-1));

            var notes = new List<SignalControle>();
            foreach (var f in liste)
            {
                if (deja + notes.Count >= parJour) break;
                if (minutes > 0 && m.DejaVu(compte, type, f.Nom, maintenant.AddMinutes(-minutes))) continue;
                notes.Add(m.Ajouter(maintenant, compte, type, f.Nom, f.Empreinte, ip ?? ""));
            }
            if (notes.Count == 0) return new ResultatSignal(true, "", 0, false, m.ABadge(compte));

            string fichiersTexte = string.Join(", ", notes.Select(n => n.Fichier.Length > 0 ? n.Fichier : "?"));
            bool notee = false;
            try
            {
                if (_noter != null)
                {
                    _noter(compte, maintenant, TextesControle.Get(null, TextesControle.NoteAuteur),
                           Tronquer(TextesControle.Get(null, TextesControle.Note(type), fichiersTexte), FichesComptes.TopeNote));
                    notee = true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Controle] Note non posée sur le compte {compte} : {ex.GetType().Name}");
            }

            ActivityJournal.Current.Write("controle." + type, compte, details: new { fichiers = notes.Select(n => n.Fichier).ToList(), ip });
            if (ReglagesServeur.Booleen(ReglagesMods.Alertes))
                _alerter(TextesControle.Get(null, TextesControle.Alerte, compte, TextesControle.Get(null, TextesControle.NomType(type)), fichiersTexte), compte);
            return new ResultatSignal(true, "", notes.Count, notee, m.ABadge(compte));
        }

        /// <summary>Ce qu'on garde d'un fichier signalé : un nom court (sans dossier du PC), une empreinte hexadécimale.</summary>
        private static IEnumerable<FichierVu> Nettoyer(IEnumerable<FichierVu> fichiers, int tope)
        {
            foreach (var f in (fichiers ?? Array.Empty<FichierVu>()).Take(tope))
            {
                string nom = (f.Nom ?? "").Replace('\\', '/');
                nom = nom[(nom.LastIndexOf('/') + 1)..].Trim();
                nom = new string(nom.Where(ch => !char.IsControl(ch)).ToArray());
                string empreinte = new string((f.Empreinte ?? "").Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();
                if (nom.Length == 0 && empreinte.Length == 0) continue;
                yield return new FichierVu(Tronquer(nom, TopeNom), Tronquer(empreinte, 64));
            }
        }

        private static string Tronquer(string s, int n) => s.Length <= n ? s : s[..n];

        /// <summary>Un signal tel que le panel le montre.</summary>
        public static object Vue(SignalControle s, Func<long, string>? nomCompte = null) => new
        {
            s.Id,
            s.Quand,
            s.Compte,
            nomCompte = nomCompte?.Invoke(s.Compte) ?? "",
            s.Type,
            typeNom = TextesControle.Get(null, TextesControle.NomType(s.Type)),
            badge = TypeSignal.PoseBadge(s.Type),
            s.Fichier,
            s.Empreinte,
            s.Ip,
            s.Etat,
            s.ClassePar,
            s.ClasseLe,
        };
    }
}
