using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.JournauxDuServeur;

namespace Astresang.Server.Comptes.Appareils
{
    /// <summary>
    /// L'empreinte tolérante du PC (étape DL-09) [S8.10, V.11, RF.11] :
    /// <list type="bullet">
    /// <item><see cref="Empreinte"/> : ce que la base garde d'un <c>appareil</c>. Pour l'empreinte matérielle du nouveau
    /// launcher, le PC est <b>reconnu</b> (même empreinte, donc pas de code « nouveau PC », même jeton, même ticket) dès
    /// que <c>appareils.seuil_elements</c> éléments sur 4 (3 au départ) sont ceux d'un appareil de confiance déjà vu, de
    /// n'importe quel compte : deux comptes sur le même PC ont la même empreinte (comptes liés, score des suspects).
    /// Toute autre chaîne reste opaque, comme avant (HMAC de la chaîne).</item>
    /// <item><see cref="ApresEntree"/> : une fois le compte entré, le matériel est posé sur sa ligne de
    /// <c>AppareilsConfiance</c> ; une note va sur la fiche (nouveau PC, pièce changée, machine virtuelle) et le staff
    /// est prévenu des cas à vérifier (compte qui change de PC très souvent, comptes qui se succèdent sur un PC).
    /// <b>Jamais de blocage</b>.</item>
    /// <item><see cref="VerifierVm"/> : une machine virtuelle est notée et signalée ; refusée seulement si
    /// <c>appareils.vm_refusee</c>.</item>
    /// </list>
    /// </summary>
    public sealed class ServiceAppareils
    {
        private const int TopeCache = 4096;
        private static readonly TimeSpan VieCache = TimeSpan.FromMinutes(30);

        private readonly MagasinAppareils _m;
        private readonly Func<string, string> _chiffrer;
        private readonly Func<ReglesAppareils> _regles;
        private readonly Func<DateTime> _maintenant;
        private readonly Action<long, DateTime, string, string> _noter;
        private readonly Action<string, long> _alerter;
        private readonly Action<string, long, object> _journal;

        /// <summary>Le matériel lu à la dernière résolution de chaque empreinte, le temps que le compte entre (code e-mail compris).</summary>
        private readonly ConcurrentDictionary<string, (EmpreinteMaterielle Lue, string[] Elements, DateTime Quand)> _vus = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, DateTime> _dejaDit = new(StringComparer.Ordinal);

        public MagasinAppareils Magasin => _m;

        /// <param name="chiffrer">Le HMAC du serveur (clé des comptes) : la base ne garde jamais ce que le launcher envoie.</param>
        /// <param name="noter">Une note sur la fiche du compte (compte, quand, auteur, texte). Null : celle du panel (<c>FichesComptes</c>).</param>
        /// <param name="alerter">Une alerte du staff (texte, compte). Null : <see cref="AlertesDuStaff"/>.</param>
        public ServiceAppareils(MagasinAppareils magasin, Func<string, string> chiffrer, Func<ReglesAppareils>? regles = null,
                                Func<DateTime>? horloge = null, Action<long, DateTime, string, string>? noter = null,
                                Action<string, long>? alerter = null, Action<string, long, object>? journal = null)
        {
            _m = magasin;
            _chiffrer = chiffrer;
            _regles = regles ?? ReglagesAppareils.Actuelles;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _noter = noter ?? NoterSurLaFiche;
            _alerter = alerter ?? ((texte, compte) => AlertesDuStaff.Alerter("empreinte", texte, compte));
            _journal = journal ?? ((quoi, compte, details) => ActivityJournal.Current.Write(quoi, compte, details: details));
        }

        private static void NoterSurLaFiche(long compte, DateTime quand, string auteur, string texte)
            => FichesComptes.Actuel?.Magasin.AjouterNote(compte, quand, 0, auteur, Tronquer(texte, FichesComptes.TopeNote));

        private static string Tronquer(string s, int n) => s.Length <= n ? s : s[..n];

        // ─── Reconnaître le PC ──────────────────────────────────────────────────────────────

        /// <summary>L'empreinte que la base garde pour cet <c>appareil</c> (vide s'il est vide).</summary>
        public string Empreinte(string? appareil)
        {
            if (string.IsNullOrWhiteSpace(appareil)) return "";
            var lue = EmpreinteMaterielle.Lire(appareil);
            if (lue == null) return _chiffrer(appareil);

            string[] elements = Chiffrer(lue);
            string empreinte;
            try
            {
                var r = _regles();
                var meilleur = _m.Meilleur(elements, Math.Clamp(r.SeuilElements, 1, EmpreinteMaterielle.NombreElements));
                empreinte = meilleur?.Ligne.Empreinte ?? _chiffrer(EmpreinteMaterielle.Version + "|" + string.Join("|", elements));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Base illisible : le PC est pris tel quel (au pire, un code « nouveau PC » de trop), jamais une panne.
                Console.WriteLine($"[Appareils] Recherche du PC impossible : {ex.GetType().Name}");
                empreinte = _chiffrer(EmpreinteMaterielle.Version + "|" + string.Join("|", elements));
            }
            Retenir(empreinte, lue, elements);
            return empreinte;
        }

        /// <summary>Chaque élément re-chiffré par le serveur, avec sa place (un disque ne ressemble jamais à une carte mère).</summary>
        internal string[] Chiffrer(EmpreinteMaterielle lue)
            => lue.Elements.Select((e, i) => e.Length == 0 ? "" : _chiffrer("element|" + EmpreinteMaterielle.Noms[i] + "|" + e)).ToArray();

        private void Retenir(string empreinte, EmpreinteMaterielle lue, string[] elements)
        {
            DateTime maintenant = _maintenant();
            if (_vus.Count >= TopeCache)
            {
                foreach (var (cle, v) in _vus) if (maintenant - v.Quand > VieCache) _vus.TryRemove(cle, out _);
                if (_vus.Count >= TopeCache) _vus.Clear();
            }
            _vus[empreinte] = (lue, elements, maintenant);
        }

        // ─── Après l'entrée ─────────────────────────────────────────────────────────────────

        /// <summary>Ce qu'<see cref="ApresEntree"/> a fait (pour les tests et le journal).</summary>
        public sealed record Constat(bool Pose, bool NouveauPc, IReadOnlyList<string> Pieces, bool MachineVirtuelle, IReadOnlyList<string> Alertes);

        private static readonly Constat Rien = new(false, false, Array.Empty<string>(), false, Array.Empty<string>());

        /// <summary>
        /// Le compte vient d'entrer depuis <paramref name="empreinte"/> (la ligne de confiance est écrite) : le matériel y est
        /// posé, puis notes et alertes. Ne lève jamais : une note ratée ne gâche pas une connexion.
        /// </summary>
        public Constat ApresEntree(long compte, string empreinte)
        {
            if (compte <= 0 || string.IsNullOrEmpty(empreinte) || !_vus.TryGetValue(empreinte, out var vu)) return Rien;
            try
            {
                return Constater(compte, empreinte, vu.Lue, vu.Elements);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[Appareils] Matériel non posé pour le compte {compte} : {ex.GetType().Name}");
                return Rien;
            }
        }

        private Constat Constater(long compte, string empreinte, EmpreinteMaterielle lue, string[] elements)
        {
            var r = _regles();
            DateTime maintenant = _maintenant();
            var ligne = _m.Ligne(compte, empreinte);
            if (ligne == null) return Rien;

            bool avaitMateriel = ligne.Elements.Any(e => e.Length > 0);
            bool autresPc = _m.DuCompte(compte).Any(l => l.Id != ligne.Id && l.Elements.Any(e => e.Length > 0));
            bool nouveauPc = !avaitMateriel && autresPc;
            var pieces = new List<string>();
            for (int i = 0; i < elements.Length; i++)
                if (ligne.Elements[i].Length > 0 && ligne.Elements[i] != elements[i]) pieces.Add(EmpreinteMaterielle.Noms[i]);
            bool vmNouvelle = lue.MachineVirtuelle && !ligne.MachineVirtuelle;

            _m.Poser(compte, empreinte, elements, lue.Code, lue.Systeme, lue.MachineVirtuelle, lue.IndiceVm, maintenant);

            string nom = ligne.Nom.Length > 0 ? ligne.Nom : lue.Code;
            if (r.NotesFiche)
            {
                string auteur = TextesAppareils.Get(null, TextesAppareils.NoteAuteur);
                if (nouveauPc) _noter(compte, maintenant, auteur, TextesAppareils.Get(null, TextesAppareils.NoteNouveauPc, nom, lue.Code));
                if (pieces.Count > 0)
                    _noter(compte, maintenant, auteur, TextesAppareils.Get(null, TextesAppareils.NotePiece, nom,
                        string.Join(", ", pieces.Select(p => TextesAppareils.Get(null, TextesAppareils.Element(p)))), lue.Code));
                if (vmNouvelle) _noter(compte, maintenant, auteur, TextesAppareils.Get(null, TextesAppareils.NoteVm, lue.IndiceVm, lue.Code));
            }

            var alertes = new List<string>();
            if (r.Alertes)
            {
                int pc = _m.PcDuCompteDepuis(compte, maintenant.AddMinutes(-r.ChangementsMinutes));
                if (pc >= r.ChangementsMax && PremiereFois("compte:" + compte, maintenant, r))
                    alertes.Add(TextesAppareils.Get(null, TextesAppareils.AlerteChangements, compte, pc, r.ChangementsMinutes));
                var comptes = _m.ComptesDuPcDepuis(empreinte, maintenant.AddHours(-r.SuccessionHeures));
                if (comptes.Count >= r.SuccessionComptes && PremiereFois("pc:" + empreinte, maintenant, r))
                    alertes.Add(TextesAppareils.Get(null, TextesAppareils.AlerteSuccession, comptes.Count, r.SuccessionHeures, string.Join(", ", comptes)));
                foreach (string a in alertes) _alerter(a, compte);
            }

            _journal("appareil.entree", compte, new { code = lue.Code, systeme = lue.Systeme, nouveauPc, pieces, vm = lue.MachineVirtuelle, alertes = alertes.Count });
            return new Constat(true, nouveauPc, pieces, lue.MachineVirtuelle, alertes);
        }

        /// <summary>Vrai si cette alerte n'a pas été dite depuis le délai de répétition.</summary>
        private bool PremiereFois(string cle, DateTime maintenant, ReglesAppareils r)
        {
            if (_dejaDit.TryGetValue(cle, out var dit) && maintenant - dit < TimeSpan.FromMinutes(r.AlerteRepetitionMinutes)) return false;
            _dejaDit[cle] = maintenant;
            if (_dejaDit.Count > TopeCache) _dejaDit.Clear();
            return true;
        }

        // ─── Machine virtuelle ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Une machine virtuelle annoncée par le launcher : journal et alerte du staff (une fois par délai et par code
        /// d'appareil). <c>Refusee</c> : le réglage <c>appareils.vm_refusee</c> est allumé, le launcher doit être refusé.
        /// </summary>
        public (bool Vm, bool Refusee, string Indice) VerifierVm(string? appareil, string ip)
        {
            var lue = EmpreinteMaterielle.Lire(appareil);
            if (lue == null || !lue.MachineVirtuelle) return (false, false, "");
            var r = _regles();
            DateTime maintenant = _maintenant();
            if (PremiereFois("vm:" + lue.Code, maintenant, r))
            {
                _journal("appareil.vm", 0, new { indice = lue.IndiceVm, code = lue.Code, ip, refusee = r.VmRefusee });
                if (r.Alertes) _alerter(TextesAppareils.Get(null, TextesAppareils.AlerteVm, lue.IndiceVm, ip), 0);
            }
            return (true, r.VmRefusee, lue.IndiceVm);
        }
    }
}
