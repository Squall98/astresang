using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Astresang.Server.Reglages
{
    /// <summary>Ce qu'a donné une demande de changement.</summary>
    /// <param name="Avant">La valeur d'avant (null = valeur de départ).</param>
    /// <param name="Apres">La valeur mise (null = valeur de départ).</param>
    /// <param name="AuRedemarrage">Vrai si le changement attend le prochain démarrage.</param>
    public sealed record ResultatChangement(bool Ok, string Cle, string? Avant, string? Apres,
                                            long IdHistorique, bool AuRedemarrage, string Erreur)
    {
        public static ResultatChangement Refus(string cle, string erreur)
            => new(false, cle, null, null, 0, false, erreur);
    }

    /// <summary>
    /// Le serveur refuse de démarrer : un réglage est dangereux en production [S9.16].
    /// Le message dit lesquels et comment les remettre.
    /// </summary>
    public sealed class RefusDeDemarrage : Exception
    {
        public IReadOnlyList<string> Cles { get; }

        public RefusDeDemarrage(string message, IReadOnlyList<string> cles) : base(message) => Cles = cles;
    }

    /// <summary>
    /// Les réglages d'un serveur : le catalogue (ce qui existe), les valeurs (ce qui a été changé),
    /// l'historique et le retour arrière, et le profil qui dit ce qui est permis.
    ///
    /// Deux valeurs par réglage. L'<b>active</b>, celle que lit le jeu ; et l'<b>enregistrée</b>,
    /// celle qui sera active au prochain démarrage. Elles ne diffèrent que pour un réglage
    /// <see cref="PriseEffet.AuRedemarrage"/> changé depuis le démarrage : c'est la liste
    /// <see cref="EnAttenteDeRedemarrage"/>, que la fenêtre et le panel montrent [3.6].
    /// </summary>
    public sealed class ServiceReglages
    {
        private readonly object _verrou = new();
        private readonly Dictionary<string, Reglage> _catalogue;
        private readonly MagasinReglages? _magasin;
        private readonly Func<DateTime> _maintenant;
        private readonly Dictionary<string, string> _actives = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _enregistrees = new(StringComparer.Ordinal);

        public Profil Profil { get; }

        /// <summary>Les valeurs trouvées dans la base qui ne vont plus (réglage disparu ou valeur hors des clous) : ignorées.</summary>
        public IReadOnlyList<string> Ignorees { get; }

        /// <summary>Un réglage immédiat vient de changer : (réglage, nouvelle valeur).</summary>
        public event Action<Reglage, string>? Change;

        /// <param name="magasin">Null : seulement les valeurs de départ, rien n'est gardé (tests des autres modules).</param>
        public ServiceReglages(IEnumerable<Reglage> catalogue, MagasinReglages? magasin, Profil profil,
                               Func<DateTime>? horlogeUtc = null)
        {
            _catalogue = new Dictionary<string, Reglage>(StringComparer.Ordinal);
            foreach (var declare in catalogue)
            {
                if (declare.DefautEnProduction is string enProduction
                    && (!declare.Normaliser(enProduction, out string propreProd, out string erreurProd) || propreProd != enProduction))
                    throw new InvalidOperationException(
                        $"La valeur de départ en production de « {declare.Cle} » ne va pas ({enProduction}) : il faut {erreurProd}.");
                // Relecture D1b-184 : en production, la valeur de départ propre à la production prend la place de l'autre.
                var r = profil == Profil.Production && declare.DefautEnProduction is string p ? declare with { Defaut = p } : declare;
                if (!_catalogue.TryAdd(r.Cle, r))
                    throw new InvalidOperationException($"Le réglage « {r.Cle} » est déclaré deux fois.");
                if (!r.Normaliser(r.Defaut, out string defaut, out string erreur) || defaut != r.Defaut)
                    throw new InvalidOperationException(
                        $"La valeur de départ de « {r.Cle} » ne va pas ({r.Defaut}) : il faut {erreur}.");
            }

            _magasin = magasin;
            Profil = profil;
            _maintenant = horlogeUtc ?? (() => DateTime.UtcNow);

            var ignorees = new List<string>();
            if (_magasin != null)
            {
                foreach (var (cle, valeur) in _magasin.Valeurs())
                {
                    if (_catalogue.TryGetValue(cle, out var r) && r.Normaliser(valeur, out string propre, out _)
                        && propre == valeur)
                    {
                        _enregistrees[cle] = valeur;
                    }
                    else
                    {
                        ignorees.Add($"{cle} = {valeur}");
                    }
                }
            }
            Ignorees = ignorees;

            foreach (var r in _catalogue.Values)
                _actives[r.Cle] = _enregistrees.TryGetValue(r.Cle, out string? v) ? v : r.Defaut;
        }

        public IReadOnlyCollection<Reglage> Catalogue => _catalogue.Values;

        /// <summary>Si les changements sont gardés (une base) ou seulement en mémoire.</summary>
        public bool Garde => _magasin != null;

        public bool Existe(string cle) => _catalogue.ContainsKey(Cle(cle));

        public Reglage Definition(string cle)
            => _catalogue.TryGetValue(Cle(cle), out var r)
                ? r
                : throw new KeyNotFoundException($"Aucun réglage « {cle} » n'est déclaré.");

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        /// <summary>La valeur que le jeu applique maintenant.</summary>
        public string Valeur(string cle)
        {
            var r = Definition(cle);
            lock (_verrou) return _actives[r.Cle];
        }

        /// <summary>La valeur qui sera active au prochain démarrage.</summary>
        public string ValeurEnregistree(string cle)
        {
            var r = Definition(cle);
            lock (_verrou) return _enregistrees.TryGetValue(r.Cle, out string? v) ? v : r.Defaut;
        }

        public bool Booleen(string cle) => Valeur(cle) == "true";

        public long Entier(string cle) => long.Parse(Valeur(cle), CultureInfo.InvariantCulture);

        /// <summary>Si le réglage a été changé (sa valeur enregistrée n'est plus celle de départ).</summary>
        public bool EstChange(string cle)
        {
            var r = Definition(cle);
            lock (_verrou) return _enregistrees.ContainsKey(r.Cle);
        }

        /// <summary>Les réglages changés qui attendent un redémarrage pour prendre effet.</summary>
        public IReadOnlyList<Reglage> EnAttenteDeRedemarrage()
        {
            lock (_verrou)
            {
                return _catalogue.Values
                    .Where(r => r.PriseEffet == PriseEffet.AuRedemarrage)
                    .Where(r => _actives[r.Cle] != (_enregistrees.TryGetValue(r.Cle, out string? v) ? v : r.Defaut))
                    .OrderBy(r => r.Cle, StringComparer.Ordinal)
                    .ToList();
            }
        }

        // ─── Production ─────────────────────────────────────────────────────────────────────

        /// <summary>Les réglages dont la valeur enregistrée est dangereuse en production.</summary>
        public IReadOnlyList<(Reglage Reglage, string Valeur)> Dangereux()
        {
            lock (_verrou)
            {
                return _catalogue.Values
                    .Select(r => (r, _enregistrees.TryGetValue(r.Cle, out string? v) ? v : r.Defaut))
                    .Where(x => x.r.EstDangereux(x.Item2))
                    .OrderBy(x => x.r.Cle, StringComparer.Ordinal)
                    .Select(x => (x.r, x.Item2))
                    .ToList();
            }
        }

        /// <summary>
        /// En production, refuse de démarrer si un réglage est dangereux, en disant lequel [S9.16].
        /// En développement, ne refuse rien : les dangereux sont seulement listés au journal.
        /// </summary>
        public void VerifierAuDemarrage()
        {
            var dangereux = Dangereux();
            if (Profil != Profil.Production || dangereux.Count == 0) return;

            var lignes = dangereux.Select(d =>
                $"  - {d.Reglage.Cle} = {d.Valeur} : {d.Reglage.PourquoiDangereux}".TrimEnd(' ', ':'));
            // Relecture D1b-184 : le panel ne s'ouvre pas sur un serveur arrêté ; le message donne la commande qui
            // remet la valeur sûre (enregistrée avec son historique, voir ChargementReglages.AppliquerArguments).
            var commandes = dangereux
                .Select(d => (d.Reglage, Sure: ValeurSure(d.Reglage)))
                .Where(x => x.Sure != null)
                .Select(x => "  " + TextesReglages.Get(null, "refus.commande", ChargementReglages.NomDuServeur(),
                                                       ChargementReglages.Argument, x.Reglage.Cle, x.Sure!))
                .ToList();
            string nombre = dangereux.Count == 1
                ? TextesReglages.Get(null, "refus.un")
                : TextesReglages.Get(null, "refus.plusieurs", dangereux.Count);
            var message = new List<string> { TextesReglages.Get(null, "refus.titre", nombre) };
            message.AddRange(lignes);
            if (commandes.Count > 0)
            {
                message.Add(TextesReglages.Get(null, "refus.marche"));
                message.AddRange(commandes);
            }
            message.Add(TextesReglages.Get(null, "refus.autres", ProfilServeur.NomDuFichier));
            throw new RefusDeDemarrage(string.Join(Environment.NewLine, message), dangereux.Select(d => d.Reglage.Cle).ToList());
        }

        /// <summary>
        /// La valeur à remettre pour qu'un réglage ne soit plus dangereux : sa valeur de départ (celle de la
        /// production sur un serveur en production) si elle est sûre, sinon le oui/non qui ne l'est pas ;
        /// null si rien de sûr n'est connu (le staff choisit).
        /// </summary>
        internal static string? ValeurSure(Reglage r)
        {
            if (!r.EstDangereux(r.Defaut)) return r.Defaut;
            if (r.Type == TypeReglage.Booleen)
                foreach (string v in new[] { "false", "true" })
                    if (!r.EstDangereux(v)) return v;
            return null;
        }

        // ─── Changer ────────────────────────────────────────────────────────────────────────

        /// <summary>Met une valeur, avec son historique ; refusée si elle ne va pas ou si elle est dangereuse en production.</summary>
        public ResultatChangement Changer(string cle, string? valeur, string qui, string motif = "")
        {
            if (!_catalogue.TryGetValue(Cle(cle), out var r))
                return ResultatChangement.Refus(cle, $"aucun réglage « {cle} »");
            if (!r.Normaliser(valeur, out string propre, out string erreur))
                return ResultatChangement.Refus(r.Cle, $"« {valeur} » ne va pas : il faut {erreur}");
            // Un réglage dont la valeur de départ dépend du profil garde la valeur choisie telle quelle (relecture
            // D1b-184) : « oui » posé en développement reste « oui » si la copie passe en production, et le refus
            // de démarrer le dit, au lieu de retomber sans bruit sur la valeur de départ de la production.
            return Appliquer(r, propre == r.Defaut && r.DefautEnProduction == null ? null : propre, qui, motif);
        }

        /// <summary>Remet la valeur de départ.</summary>
        public ResultatChangement RemettreParDefaut(string cle, string qui, string motif = "")
        {
            if (!_catalogue.TryGetValue(Cle(cle), out var r))
                return ResultatChangement.Refus(cle, $"aucun réglage « {cle} »");
            return Appliquer(r, null, qui, motif);
        }

        /// <summary>
        /// Défait une ligne de l'historique : remet la valeur qu'il y avait avant elle. C'est une
        /// ligne de plus dans l'historique, qui dit laquelle elle annule.
        /// </summary>
        public ResultatChangement Annuler(long idLigne, string qui)
        {
            if (_magasin == null) return ResultatChangement.Refus("", "rien n'est gardé sur ce serveur");
            var ligne = _magasin.Ligne(idLigne);
            if (ligne == null) return ResultatChangement.Refus("", $"aucune ligne n°{idLigne} dans l'historique");
            if (!_catalogue.TryGetValue(ligne.Cle, out var r))
                return ResultatChangement.Refus(ligne.Cle, $"le réglage « {ligne.Cle} » n'existe plus");
            return Appliquer(r, ligne.Avant, qui, $"annule la ligne n°{idLigne}");
        }

        /// <summary>
        /// Remet tous les réglages comme ils étaient à un instant donné. Chaque réglage qui change
        /// a sa ligne d'historique ; ceux qui ne changent pas ne laissent rien.
        /// </summary>
        public List<ResultatChangement> RevenirA(DateTime instantUtc, string qui)
        {
            var resultats = new List<ResultatChangement>();
            if (_magasin == null)
            {
                resultats.Add(ResultatChangement.Refus("", "rien n'est gardé sur ce serveur"));
                return resultats;
            }

            // Pour chaque clé : la dernière valeur mise jusqu'à cet instant ; sinon, si elle n'a
            // changé qu'après, la valeur d'avant son premier changement.
            var alors = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var ligne in _magasin.ToutLHistorique())
            {
                if (ligne.QuandUtc <= instantUtc) alors[ligne.Cle] = ligne.Apres;
                else if (!alors.ContainsKey(ligne.Cle)) alors[ligne.Cle] = ligne.Avant;
            }

            string motif = $"retour à l'état du {instantUtc.ToLocalTime():dd/MM/yyyy HH:mm}";
            foreach (var (cle, valeur) in alors.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!_catalogue.TryGetValue(cle, out var r)) continue;
                string? maintenant;
                lock (_verrou) maintenant = _enregistrees.TryGetValue(cle, out string? v) ? v : null;
                if (maintenant == valeur) continue;
                resultats.Add(Appliquer(r, valeur, qui, motif));
            }
            return resultats;
        }

        /// <summary>L'historique, le plus récent d'abord.</summary>
        public List<LigneHistorique> Historique(int combien, string? cle = null)
            => _magasin == null ? new List<LigneHistorique>() : _magasin.Historique(combien, cle == null ? null : Cle(cle));

        /// <summary>Change la valeur enregistrée (null = départ) et, si elle est immédiate, l'active.</summary>
        private ResultatChangement Appliquer(Reglage r, string? nouvelle, string qui, string motif)
        {
            string effective = nouvelle ?? r.Defaut;
            if (Profil == Profil.Production && r.EstDangereux(effective))
            {
                return ResultatChangement.Refus(r.Cle,
                    $"« {effective} » est dangereux en production" +
                    (string.IsNullOrEmpty(r.PourquoiDangereux) ? "" : $" : {r.PourquoiDangereux}"));
            }

            string? avant;
            long id = 0;
            bool immediat = r.PriseEffet == PriseEffet.Immediate;
            lock (_verrou)
            {
                avant = _enregistrees.TryGetValue(r.Cle, out string? v) ? v : null;
                if (avant == nouvelle)
                    return new ResultatChangement(true, r.Cle, avant, nouvelle, 0, !immediat && _actives[r.Cle] != effective, "");

                if (_magasin != null)
                    id = _magasin.Ecrire(r.Cle, avant, nouvelle, string.IsNullOrWhiteSpace(qui) ? "?" : qui,
                                         motif ?? "", _maintenant());

                if (nouvelle == null) _enregistrees.Remove(r.Cle);
                else _enregistrees[r.Cle] = nouvelle;
                if (immediat) _actives[r.Cle] = effective;
            }

            if (immediat) Change?.Invoke(r, effective);
            return new ResultatChangement(true, r.Cle, avant, nouvelle, id, !immediat, "");
        }

        private static string Cle(string cle) => (cle ?? "").Trim().ToLowerInvariant();
    }
}
