using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Briques;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>Les deux emails que le staff fait partir en changeant l'adresse d'un compte.</summary>
    public static class TextesEmailsStaff
    {
        public const string AncienneAdresse = "adresse-changee-staff";
        public const string NouvelleAdresse = "adresse-mise-staff";

        private const string Signature = "\n\nL'équipe ne vous demandera jamais votre mot de passe, votre PIN ni un code.\nAstresang";

        private static string Quand(DateTime d)
            => d.ToUniversalTime().ToString("dd/MM/yyyy 'à' HH'h'mm 'UTC'", CultureInfo.InvariantCulture);

        /// <summary>L'adresse à moitié cachée : l'ancienne boîte apprend qu'il y a eu un changement, pas où.</summary>
        public static string Masquer(string adresse)
        {
            int a = adresse.IndexOf('@');
            if (a <= 0) return "***";
            return adresse[0] + new string('*', Math.Max(3, a - 1)) + adresse[a..];
        }

        public static (string Sujet, string Texte) PourAncienne(string nouvelle, DateTime quand)
            => ("L'adresse de votre compte a été changée par l'équipe",
                $"L'équipe a remplacé l'adresse de votre compte par {Masquer(nouvelle)} le {Quand(quand)}. " +
                "Vos connexions en cours ont été coupées.\n\n" +
                "Ce n'est pas vous qui l'avez demandé ? Contactez l'équipe : l'ancienne adresse peut être remise." + Signature);

        public static (string Sujet, string Texte) PourNouvelle(string pseudo, DateTime quand)
            => ("Cette adresse est maintenant celle de votre compte",
                $"L'équipe a placé cette adresse sur le compte « {pseudo} » le {Quand(quand)}. C'est elle qui recevra " +
                "désormais les codes de connexion et les liens pour changer de mot de passe.\n\n" +
                "Vous ne connaissez pas ce compte ? Prévenez l'équipe." + Signature);
    }

    /// <summary>
    /// La fiche du compte côté staff (cahier 5.5, étape DP-11) : la liste et la recherche des comptes,
    /// les notes, l'adresse changée par le staff (les deux adresses prévenues), la suppression à
    /// 30 jours qui garde ce qui maintient un bannissement [S7.16].
    /// Ce qui existait déjà (cases, foyer, gel, 2FA, historique) reste dans <see cref="ServiceComptes"/>.
    /// </summary>
    public sealed class FichesComptes
    {
        /// <summary>Celle du serveur, posée par le module. Null : l'API la fabrique depuis le service des comptes.</summary>
        public static FichesComptes? Actuel { get; set; }

        public const int TopeNote = 2000;

        private readonly MagasinFiches _f;
        private readonly MagasinComptes _m;
        private readonly Restrictions _restrictions;
        private readonly IPersonnagesComptes _personnages;
        private readonly IEnvoiEmails _emails;
        private readonly Func<DateTime> _maintenant;
        private readonly Func<NormalisationEmail> _normalisation;
        private readonly Action<long> _deconnecter;
        private readonly Func<int> _delaiSensibleHeures;
        private readonly Func<int> _joursSuppression;
        private readonly Action<string> _alerteStaff;
        private readonly Func<long, bool> _banni;
        private readonly Func<SanctionsDuJeu.MagasinBannissements?> _bannissements;

        public MagasinFiches Magasin => _f;
        public IPersonnagesComptes Personnages => _personnages;

        public FichesComptes(MagasinFiches fiches, MagasinComptes comptes, Restrictions restrictions, IPersonnagesComptes personnages,
                             IEnvoiEmails emails, Func<DateTime>? horloge = null, Func<NormalisationEmail>? normalisation = null,
                             Action<long>? deconnecter = null, Func<int>? delaiSensibleHeures = null, Func<int>? joursSuppression = null,
                             Action<string>? alerteStaff = null, Func<long, bool>? banni = null,
                             Func<SanctionsDuJeu.MagasinBannissements?>? bannissements = null)
        {
            _f = fiches;
            _m = comptes;
            _restrictions = restrictions;
            _personnages = personnages;
            _emails = emails;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _normalisation = normalisation ?? (() => new NormalisationEmail());
            _deconnecter = deconnecter ?? (_ => { });
            _delaiSensibleHeures = delaiSensibleHeures ?? (() => 24);
            _joursSuppression = joursSuppression ?? (() => 30);
            _alerteStaff = alerteStaff ?? (_ => { });
            _bannissements = bannissements ?? (() => null);
            _banni = banni ?? Banni;
        }

        /// <summary>Celle du vrai serveur, branchée sur le service des comptes : mêmes bases, même boîte de test.</summary>
        public static FichesComptes Depuis(ServiceComptes s) => new(
            new MagasinFiches(s.Magasin.Conexion), s.Magasin, s.Restrictions, new PersonnagesDuMonde(), new BoiteDeTest(s.Magasin),
            normalisation: NormalisationDuServeur,
            deconnecter: compte => s.DeconnecterPartout(compte),
            delaiSensibleHeures: () => ReglesDuServeur().DelaiSensibleHeures,
            joursSuppression: () => (int)ReglagesServeur.Entier(ReglagesFiches.JoursSuppression),
            alerteStaff: texte => JournauxDuServeur.AlertesDuStaff.Alerter("compte", texte),
            bannissements: () => s.Bannissements);

        private static ReglesComptes ReglesDuServeur() => ReglagesComptes.Actuelles();

        /// <summary>Les mêmes règles d'adresse que l'inscription : points et « + » selon les réglages [RF.12].</summary>
        private static NormalisationEmail NormalisationDuServeur() => new(new ReglagesEmail
        {
            RetirerSuffixePlus = ReglagesServeur.Booleen(ReglagesComptes.SansPlus),
            DomainesSansPoints = ReglagesServeur.Valeur(ReglagesComptes.SansPoints)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        });

        private static ResultatGeste Non(string motif, string message) => new(false, motif, message);
        private static readonly ResultatGeste Bien = new(true, Corps: new { bien = true });

        private void Noter(long compte, string evenement, string details)
        {
            _m.NoterEvenement(compte, _maintenant(), evenement, details, "");
            ActivityJournal.Current.Write("compte." + evenement, compte, details: new { details });
        }

        // ─── La liste ───────────────────────────────────────────────────────────────────────

        /// <summary>La liste, et la recherche globale du panel : numéro, nom de compte, pseudo, adresse ou nom d'un personnage.</summary>
        public object Liste(string recherche, string filtre, int combien, long avant)
        {
            recherche = (recherche ?? "").Trim();
            if (recherche.Length > 100) recherche = recherche[..100];
            var parPersonnage = recherche.Length >= 2 ? _personnages.ComptesDuNom(recherche) : Array.Empty<long>();
            var comptes = _f.Liste(recherche, filtre ?? "", combien, avant, parPersonnage.ToList());
            return new
            {
                comptes = comptes.Select(c => new
                {
                    c.Id, c.Login, c.Pseudo, c.Role, c.Email, c.Etat, badgeTest = c.Test, c.Multicompte, c.Vpn, c.CreeLe,
                    c.DerniereConnexion, c.SuppressionDemandee, personnages = _personnages.De(c.Id).Select(p => p.Nom).ToList(),
                }).ToList(),
                suivant = comptes.Count == Math.Clamp(combien, 1, 500) ? comptes[^1].Id : (long?)null,
                limitePersonnages = MaxPersonnages(),
            };
        }

        private static int MaxPersonnages()
        {
            try { return LimitePersonnages.Max; }
            catch (Exception) { return ReglagesFiches.MaxPersonnagesDepart; }
        }

        /// <summary>Ce que la fiche ajoute à celle du service des comptes.</summary>
        public object Complement(long compte)
        {
            var suppression = _f.Suppression(compte);
            return new
            {
                notes = _f.Notes(compte),
                personnages = _personnages.De(compte),
                limitePersonnages = MaxPersonnages(),
                suppression = suppression == null ? null : new
                {
                    suppression.Etat, suppression.DemandeeLe, suppression.Prevue, suppression.Par, suppression.Motif,
                    suppression.FinLe, suppression.FinPar,
                },
                emailEnAttente = _m.ParId(compte)?.EmailEnAttente,
            };
        }

        // ─── Les notes ──────────────────────────────────────────────────────────────────────

        public ResultatGeste AjouterNote(long compte, long auteur, string nomAuteur, string texte)
        {
            texte = (texte ?? "").Trim();
            if (texte.Length == 0) return Non("note", "La note est vide.");
            if (texte.Length > TopeNote) return Non("note", $"La note dépasse {TopeNote} caractères.");
            if (_m.ParId(compte) == null) return Non("compte", "Ce compte n'existe pas.");
            var note = _f.AjouterNote(compte, _maintenant(), auteur, nomAuteur, texte);
            return new ResultatGeste(true, Corps: new { bien = true, note });
        }

        // ─── L'adresse changée par le staff ─────────────────────────────────────────────────

        /// <summary>
        /// Le staff remplace l'adresse, après avoir vérifié le propriétaire (un ticket). L'ancienne et la
        /// nouvelle adresse sont prévenues ; les connexions sont coupées ; 24 h sans échange ni HDV [A11].
        /// La nouvelle compte comme vérifiée : c'est le staff qui s'en porte garant.
        /// </summary>
        public ResultatGeste ChangerEmail(long compte, string nouvelle, string qui)
        {
            var c = _m.ParId(compte);
            if (c == null) return Non("compte", "Ce compte n'existe pas.");
            var normalisation = _normalisation();
            var adresse = normalisation.Analyser(nouvelle ?? "");
            if (!adresse.Valide) return Non("email", "Cette adresse n'est pas valide.");
            if (string.Equals(adresse.Canonique, c.EmailCanonique, StringComparison.Ordinal) && string.IsNullOrEmpty(c.EmailEnAttente))
                return Non("email-meme", "C'est déjà l'adresse de ce compte.");
            if (!c.ExceptionEmail && _m.EmailPris(adresse.Canonique!, compte))
                return Non("email-pris", "Cette adresse est déjà celle d'un autre compte : une adresse, un seul compte.");

            DateTime maintenant = _maintenant();
            string date = Restrictions.Date(maintenant);
            if (!_m.Mettre(compte, ("Email", adresse.Affichage), ("EmailCanonique", adresse.Canonique),
                    ("EmailRessemblance", normalisation.CleRessemblance(adresse.Canonique!)), ("EmailVerifieLe", date),
                    ("EmailEnAttente", null), ("EmailChangeLe", date)))
                return Non("email-pris", "Cette adresse est déjà celle d'un autre compte : une adresse, un seul compte.");

            Noter(compte, "email_change_staff", qui);
            _deconnecter(compte);
            int heures = _delaiSensibleHeures();
            if (heures > 0)
                _restrictions.Poser(compte, GenreRestriction.DelaiSensible, TimeSpan.FromHours(heures), "Adresse email changée par le staff.", "staff");

            var prevenues = new List<string>();
            if (!string.IsNullOrWhiteSpace(c.Email))
            {
                var (sujet, texte) = TextesEmailsStaff.PourAncienne(adresse.Affichage!, maintenant);
                _emails.Envoyer(new EmailSortant(compte, TextesEmailsStaff.AncienneAdresse, c.Email, sujet, texte));
                prevenues.Add("ancienne");
            }
            {
                var (sujet, texte) = TextesEmailsStaff.PourNouvelle(c.Pseudo, maintenant);
                _emails.Envoyer(new EmailSortant(compte, TextesEmailsStaff.NouvelleAdresse, adresse.Affichage!, sujet, texte));
                prevenues.Add("nouvelle");
            }
            _alerteStaff($"✉️ Adresse du compte {compte} changée par {qui}.");
            return new ResultatGeste(true, Corps: new { bien = true, prevenues });
        }

        // ─── La suppression à 30 jours ──────────────────────────────────────────────────────

        public ResultatGeste DemanderSuppression(long compte, string motif, string qui)
        {
            if (_m.ParId(compte) is not { } c) return Non("compte", "Ce compte n'existe pas.");
            if (c.Login.StartsWith("supprime-", StringComparison.Ordinal) && c.Etat == EtatCompte.Verrouille && _f.Suppression(compte)?.Etat == EtatSuppression.Faite)
                return Non("deja-supprime", "Ce compte est déjà supprimé.");
            motif = (motif ?? "").Trim();
            if (motif.Length == 0) return Non("motif", "Le motif est obligatoire (le ticket du joueur, par exemple).");
            if (_f.Suppression(compte) is { Etat: EtatSuppression.EnAttente } deja)
                return Non("deja-demandee", $"Une suppression est déjà prévue le {deja.Prevue:dd/MM/yyyy}.");

            DateTime maintenant = _maintenant();
            int jours = Math.Max(1, _joursSuppression());
            var s = _f.DemanderSuppression(compte, maintenant, maintenant.AddDays(jours), qui, motif);
            Noter(compte, "suppression_demandee", $"{jours} jours");
            return new ResultatGeste(true, Corps: new { bien = true, prevue = s.Prevue, jours });
        }

        public ResultatGeste AnnulerSuppression(long compte, string qui)
        {
            if (!_f.Terminer(compte, EtatSuppression.Annulee, _maintenant(), qui))
                return Non("pas-de-suppression", "Aucune suppression n'est prévue pour ce compte.");
            Noter(compte, "suppression_annulee", qui);
            return Bien;
        }

        /// <summary>
        /// Banni : gelé, ou sous un bannissement qui court (le compte, ou une IP ou un PC bannis par sa faute) [S7.16].
        /// Une table illisible remonte : la purge laisse alors ce compte pour le tour suivant, plutôt que d'effacer un banni.
        /// </summary>
        private bool Banni(long compte)
        {
            if (_restrictions.Actives(compte).Any(r => r.Genre == GenreRestriction.CompteGele)) return true;
            DateTime maintenant = _maintenant();
            return _bannissements()?.DuCompte(compte).Any(b => b.Actif(maintenant)) == true;
        }

        /// <summary>
        /// Efface les comptes dont le délai est passé : leurs personnages, puis ce qui dit qui ils sont.
        /// Un compte banni garde ce qui maintient son bannissement (<see cref="MagasinFiches.Effacer"/>).
        /// </summary>
        public int Purger()
        {
            DateTime maintenant = _maintenant();
            int faits = 0;
            foreach (var s in _f.Echues(maintenant))
            {
                try
                {
                    bool banni = _banni(s.Compte);
                    int personnages = 0;
                    foreach (var p in _personnages.De(s.Compte))
                        if (_personnages.Supprimer(p.Id, s.Compte)) personnages++;
                    _deconnecter(s.Compte);
                    _f.Effacer(s.Compte, banni, maintenant);
                    _f.Terminer(s.Compte, EtatSuppression.Faite, maintenant, "serveur");
                    Noter(s.Compte, "suppression_faite", banni ? "banni : empreintes, IP et adresse gardées" : "");
                    _alerteStaff($"🗑️ Compte {s.Compte} supprimé au bout de son délai ({personnages} personnage(s)){(banni ? ", banni : de quoi tenir le bannissement est gardé" : "")}.");
                    faits++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Fiches des comptes] Suppression du compte {s.Compte} : {ex.Message}");
                }
            }
            return faits;
        }
    }
}
