using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Admin.Droits
{
    public static class EtatDemande
    {
        public const string EnAttente = "en_attente";

        /// <summary>Validée, à retaper en jeu : une commande ne se rejoue pas toute seule, elle a besoin de son joueur.</summary>
        public const string Validee = "validee";

        public const string Faite = "faite";
        public const string Echec = "echec";
        public const string Refusee = "refusee";
        public const string Annulee = "annulee";
        public const string Expiree = "expiree";
    }

    /// <summary>Une demande : ce qu'on veut faire, qui le demande, et ce qu'il en est.</summary>
    public sealed record DemandeValidation(long Id, string Droit, string Action, string Cible, string Resume, long Demandeur, string NomDemandeur,
                                           string Origine, DateTime CreeLe, DateTime ExpireLe, string Etat, long Valideur, string NomValideur,
                                           DateTime? TraiteeLe, string Motif);

    /// <summary>Ce que dit le moteur d'une commande du jeu : elle passe, ou elle attend.</summary>
    /// <param name="Demande">Le numéro de la demande, en attente ou qu'on vient de consommer.</param>
    /// <param name="NomValideur">Rempli quand elle passe parce qu'un deuxième membre l'a validée.</param>
    public sealed record ReponseValidation(bool Passe, long Demande = 0, string NomValideur = "", long Valideur = 0);

    /// <summary>
    /// La double validation [D4, S2.16] : les droits cochés sur la page du panel demandent toujours un
    /// deuxième membre du staff. Tout passe par ici, depuis le panel comme depuis le jeu ; les lignes du
    /// journal, c'est l'appelant qui les écrit.
    /// </summary>
    public sealed class DoubleValidation
    {
        public static DoubleValidation? Actuelle { get; set; }

        private readonly MagasinDroits _m;
        private readonly Func<DateTime> _maintenant;
        private readonly Func<int> _heures;
        private readonly Func<int> _minutesCommande;

        public DoubleValidation(MagasinDroits magasin, Func<DateTime>? maintenant = null, Func<int>? heures = null, Func<int>? minutesCommande = null)
        {
            _m = magasin;
            _maintenant = maintenant ?? (() => DateTime.UtcNow);
            _heures = heures ?? (() => 24);
            _minutesCommande = minutesCommande ?? (() => 10);
        }

        public bool Exigee(string droit) => _m.Regle(droit)?.Double == true;
        public bool TresGrave(string droit) => _m.Regle(droit)?.TresGrave == true;

        /// <summary>Une demande, ou celle qui attend déjà pour exactement le même geste : on ne double pas la file.</summary>
        public DemandeValidation Demander(string droit, string action, string cible, string resume, long compte, string nom, string origine)
        {
            Balayer();
            var deja = _m.Demandes(EtatDemande.EnAttente)
                .FirstOrDefault(x => x.Demandeur == compte && x.Droit == droit && x.Action == action && x.Cible == cible && x.Resume == resume);
            if (deja != null) return deja;

            DateTime maintenant = _maintenant();
            long id = _m.CreerDemande(droit, action, cible, resume, compte, nom, origine, maintenant, maintenant.AddHours(_heures()));
            return _m.Demande(id)!;
        }

        /// <summary>
        /// Une commande du jeu. La demande validée dans les minutes qui suivent passe, et ne resservira pas ;
        /// sinon elle attend un deuxième membre du staff.
        /// </summary>
        public ReponseValidation PourCommande(string droit, long compte, string nom, string commande, string resume)
        {
            DateTime maintenant = _maintenant();
            var validee = _m.Demandes(EtatDemande.Validee).FirstOrDefault(x => x.Demandeur == compte && x.Droit == droit && x.Action == commande && x.Resume == resume
                && x.TraiteeLe is DateTime quand && maintenant - quand <= TimeSpan.FromMinutes(_minutesCommande()));
            if (validee != null && _m.Avancer(validee.Id, EtatDemande.Validee, EtatDemande.Faite))
                return new ReponseValidation(true, validee.Id, validee.NomValideur, validee.Valideur);

            return new ReponseValidation(false, Demander(droit, commande, "", resume, compte, nom, "jeu").Id);
        }

        /// <summary>Vide : une demande en attente, valide, que ce membre du staff peut prendre. Sinon, le code du refus.</summary>
        public string PourquoiNon(DemandeValidation? d, long valideur, Func<long, string, bool> a, Func<long, long, bool> lies)
        {
            if (d == null) return "demande";
            if (d.Etat != EtatDemande.EnAttente) return "deja-traitee";
            if (_maintenant() >= d.ExpireLe) return "expiree";
            if (d.Demandeur == valideur) return "soi-meme";
            if (lies(d.Demandeur, valideur)) return "compte-lie";
            if (!a(valideur, d.Droit)) return "droit";
            return "";
        }

        /// <summary>Prend la demande : vrai pour un seul membre du staff, même si deux cliquent en même temps.</summary>
        public bool Prendre(DemandeValidation d, long valideur, string nom, string vers)
            => _m.ChangerEtat(d.Id, EtatDemande.EnAttente, vers, valideur, nom, _maintenant(), "");

        public bool Finir(long id, bool bien) => _m.Avancer(id, EtatDemande.Validee, bien ? EtatDemande.Faite : EtatDemande.Echec);

        public bool Refuser(long id, long qui, string nom, string motif)
            => _m.ChangerEtat(id, EtatDemande.EnAttente, EtatDemande.Refusee, qui, nom, _maintenant(), motif);

        public bool Annuler(long id, long qui, string nom)
            => _m.ChangerEtat(id, EtatDemande.EnAttente, EtatDemande.Annulee, qui, nom, _maintenant(), "");

        public DemandeValidation? Demande(long id) => _m.Demande(id);

        public List<DemandeValidation> EnAttente()
        {
            Balayer();
            return _m.Demandes(EtatDemande.EnAttente);
        }

        public List<DemandeValidation> Recentes(int combien) => _m.DemandesRecentes(combien);

        /// <summary>Retire les demandes d'un membre du staff qui part.</summary>
        public int AnnulerCellesDe(long compte, long qui, string nom)
        {
            int annulees = 0;
            foreach (var d in _m.Demandes(EtatDemande.EnAttente).Where(x => x.Demandeur == compte))
                if (Annuler(d.Id, qui, nom)) annulees++;
            return annulees;
        }

        /// <summary>Celles dont le délai est passé.</summary>
        private void Balayer()
        {
            DateTime maintenant = _maintenant();
            foreach (var d in _m.Demandes(EtatDemande.EnAttente).Where(x => maintenant >= x.ExpireLe))
                _m.ChangerEtat(d.Id, EtatDemande.EnAttente, EtatDemande.Expiree, 0, "", maintenant, "délai dépassé");
        }

        /// <summary>
        /// Au démarrage : les gestes du panel attendus avant l'arrêt sont perdus, car leur requête (qui peut
        /// porter un mot de passe) n'est gardée qu'en mémoire. Ils sont à redemander.
        /// </summary>
        public int ExpirerAuDemarrage()
        {
            int expirees = 0;
            foreach (var d in _m.Demandes(EtatDemande.EnAttente).Where(x => x.Origine != "jeu"))
                if (_m.ChangerEtat(d.Id, EtatDemande.EnAttente, EtatDemande.Expiree, 0, "", _maintenant(), "serveur redémarré")) expirees++;
            return expirees;
        }
    }
}
