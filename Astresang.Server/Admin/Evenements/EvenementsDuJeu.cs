using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.ZonesQuetes;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Un événement du jeu (étape D1b-272) : Vulkania, les saisons d'Osavora… Lu dans <c>datos\evenements_du_jeu.json</c>.
    /// <paramref name="Statiques"/> : les critères <c>Sc</c> des quêtes qu'il ouvre ; <paramref name="WorldEvents"/> : les
    /// <c>WE</c> (table worldevents du client) ; <paramref name="Regions"/> et <paramref name="SousZones"/> : la zone fermée
    /// quand il l'est, d'où les joueurs repartent vers <paramref name="CarteRenvoi"/>.
    /// </summary>
    public sealed record EvenementJeu(string Cle, IReadOnlyDictionary<string, string> Noms, int CalendrierClient,
                                      int[] Statiques, int[] WorldEvents, int[] Regions, int[] SousZones,
                                      string Calendrier, long CarteRenvoi, int CelluleRenvoi)
    {
        public string Nom(string? langue)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            return Noms.TryGetValue(l, out var n) && n.Length > 0 ? n : Noms.TryGetValue("fr", out var fr) && fr.Length > 0 ? fr : Cle;
        }

        public bool AUneZone => Regions.Length > 0 || SousZones.Length > 0;

        /// <summary>Ce lieu est-il dans la zone de l'événement ?</summary>
        public bool Couvre(Lieu lieu)
            => (lieu.Region != 0 && Regions.Contains(lieu.Region)) || (lieu.SousZone != 0 && SousZones.Contains(lieu.SousZone));
    }

    /// <summary>L'état d'un événement du jeu à un instant : ouvert ou non, forcé par le staff ou suivant son calendrier.</summary>
    public readonly record struct EtatEvenementJeu(bool Ouvert, bool Force, string Calendrier);

    /// <summary>
    /// Le calendrier d'un événement du jeu (étape D1b-272), écrit en une ligne :
    /// <list type="bullet">
    /// <item>vide (ou « jamais ») : fermé, seul le staff l'ouvre ;</item>
    /// <item>« toujours » : ouvert ;</item>
    /// <item>« 07-01..08-31 » : chaque année, du 1er juillet au 31 août inclus ; plusieurs plages séparées par des virgules ;
    /// une plage peut passer le nouvel an (« 12-15..01-05 ») ;</item>
    /// <item>« rotation:7:1/3 » : ouvert sur la case 1 (0 = la première) d'un cycle de 3 cases de 7 jours, compté depuis le
    /// lundi 5 janvier 2026 (les saisons d'Osavora).</item>
    /// </list>
    /// Les jours sont ceux du fuseau du réglage <c>evenements.fuseau</c>.
    /// </summary>
    public static class CalendrierEvenement
    {
        public static readonly DateTime Origine = new(2026, 1, 5);

        /// <summary>Le calendrier écrit proprement, ou null s'il ne se lit pas.</summary>
        public static string? Normaliser(string? texte)
        {
            string t = (texte ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0 || t == "jamais") return "";
            if (t == "toujours") return t;
            if (t.StartsWith("rotation:", StringComparison.Ordinal))
                return LireRotation(t) is (int j, int r, int n) ? $"rotation:{j}:{r}/{n}" : null;
            var plages = LirePlages(t);
            return plages == null ? null : string.Join(",", plages.Select(p => $"{p.Debut / 100:00}-{p.Debut % 100:00}..{p.Fin / 100:00}-{p.Fin % 100:00}"));
        }

        /// <summary>Ouvert ce jour-là (heure locale) ? Null si le calendrier ne se lit pas.</summary>
        public static bool? Ouvert(string? calendrier, DateTime local)
        {
            string? t = Normaliser(calendrier);
            if (t == null) return null;
            if (t.Length == 0) return false;
            if (t == "toujours") return true;
            if (LireRotation(t) is (int jours, int rang, int nombre))
            {
                long ecoules = (long)Math.Floor((local.Date - Origine).TotalDays);
                long case_ = ecoules >= 0 ? ecoules / jours : -((-ecoules - 1) / jours) - 1;
                return (int)(((case_ % nombre) + nombre) % nombre) == rang;
            }
            int jour = local.Month * 100 + local.Day;
            return LirePlages(t)!.Any(p => p.Debut <= p.Fin ? jour >= p.Debut && jour <= p.Fin : jour >= p.Debut || jour <= p.Fin);
        }

        private static (int Jours, int Rang, int Nombre)? LireRotation(string t)
        {
            var morceaux = t.Substring("rotation:".Length).Split(':', '/');
            if (morceaux.Length != 3) return null;
            if (!int.TryParse(morceaux[0], NumberStyles.None, CultureInfo.InvariantCulture, out int j) || j < 1 || j > 366) return null;
            if (!int.TryParse(morceaux[1], NumberStyles.None, CultureInfo.InvariantCulture, out int r)) return null;
            if (!int.TryParse(morceaux[2], NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > 100 || r >= n) return null;
            return (j, r, n);
        }

        private static List<(int Debut, int Fin)>? LirePlages(string t)
        {
            var plages = new List<(int, int)>();
            foreach (var morceau in t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var bornes = morceau.Split("..", StringSplitOptions.TrimEntries);
                if (bornes.Length != 2 || LireJour(bornes[0]) is not int a || LireJour(bornes[1]) is not int b) return null;
                plages.Add((a, b));
            }
            return plages.Count == 0 ? null : plages;
        }

        private static int? LireJour(string s)
        {
            var mj = s.Split('-');
            if (mj.Length != 2 || !int.TryParse(mj[0], NumberStyles.None, CultureInfo.InvariantCulture, out int m)
                || !int.TryParse(mj[1], NumberStyles.None, CultureInfo.InvariantCulture, out int j)) return null;
            if (m < 1 || m > 12 || j < 1 || j > DateTime.DaysInMonth(2024, m)) return null;
            return m * 100 + j;
        }
    }

    /// <summary>
    /// Les réglages des événements du jeu (étape D1b-272), réglables dans le panel.
    /// </summary>
    internal sealed class ReglagesEvenementsJeu : IDeclareReglages
    {
        public const string Actif = "evenements.jeu.actif";
        public const string Forces = "evenements.jeu.forces";
        public const string Calendriers = "evenements.jeu.calendriers";
        public const string Annoncer = "evenements.jeu.annoncer";
        public const string Renvoyer = "evenements.jeu.renvoyer";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, ReglagesEvenements.Module,
                "Événements du jeu (Vulkania, saisons d'Osavora…) : juger les critères WE et Sc des quêtes et fermer leur zone hors dates. Non = comme avant (tout ouvert, WE et Sc laissés passer).", true);
            yield return Reglage.Texte(Forces, ReglagesEvenements.Module,
                "États forcés par le staff (.evenement ouvrir/fermer), par exemple « vulkania=ouvert;osavora_chasse=ferme ». Vide = chacun suit son calendrier.", "") with
            {
                Verifier = EvenementsDuJeu.NormaliserForces,
                Attendu = "des entrées « clé=ouvert » ou « clé=ferme » séparées par « ; »",
            };
            yield return Reglage.Texte(Calendriers, ReglagesEvenements.Module,
                "Calendrier d'un événement du jeu à la place de celui du fichier, par exemple « vulkania=07-01..08-31 ». Formes : MM-JJ..MM-JJ (plusieurs plages séparées par des virgules), toujours, jamais, rotation:<jours>:<rang>/<nombre>. Vide = le calendrier du fichier datos/evenements_du_jeu.json.", "") with
            {
                Verifier = EvenementsDuJeu.NormaliserCalendriers,
                Attendu = "des entrées « clé=calendrier » séparées par « ; » (ex. vulkania=07-01..08-31 ; osavora_chasse=rotation:7:1/3)",
            };
            yield return Reglage.OuiNon(Annoncer, ReglagesEvenements.Module, "Dire en jeu qu'un événement du jeu commence ou se termine.", true);
            yield return Reglage.OuiNon(Renvoyer, ReglagesEvenements.Module,
                "Ramener au port (hors combat) les joueurs restés dans la zone d'un événement du jeu fermé.", true);
        }
    }

    /// <summary>
    /// Les événements du jeu (étape D1b-272) : leur état ouvert ou fermé (calendrier, ou forcé par le staff avec
    /// <c>.evenement</c> ou par un événement du panel de modèle <see cref="ModeleEvenementJeu"/>), les critères <c>WE</c> et
    /// <c>Sc</c> jugés sur cet état (<see cref="WorldEvent"/>, <see cref="Statique"/>), la zone fermée hors dates
    /// (<see cref="Bloque"/>, appelé par <see cref="GardeZones"/>) et, à chaque tour du planificateur
    /// (<see cref="SurveillerAsync"/>), l'annonce du début et de la fin puis le renvoi des joueurs restés dans une zone fermée.
    /// </summary>
    public static class EvenementsDuJeu
    {
        public const string Fichier = "evenements_du_jeu.json";

        private static readonly object Verrou = new();
        private static IReadOnlyList<EvenementJeu>? _lus;
        private static string? _chemin;
        private static DateTime _date;
        private static IReadOnlyList<EvenementJeu>? _force;
        private static readonly Dictionary<string, bool> Derniers = new(StringComparer.Ordinal);
        private static int _surveille;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Dire une ligne à tous les joueurs (les tests la remplacent).</summary>
        internal static Func<Func<string, string>, Task<int>> Annoncer = AnnonceJoueurs.ATousAsync;

        /// <summary>Ramener les joueurs restés dans la zone fermée (les tests la remplacent).</summary>
        internal static Func<EvenementJeu, Task<int>> Renvoyer = RenvoyerAsync;

        /// <summary>Pour les tests : un catalogue donné, et la mémoire des états remise à zéro.</summary>
        internal static void PourLesTests(IReadOnlyList<EvenementJeu>? catalogue,
                                          Func<Func<string, string>, Task<int>>? annoncer = null,
                                          Func<EvenementJeu, Task<int>>? renvoyer = null)
        {
            _force = catalogue;
            Annoncer = annoncer ?? AnnonceJoueurs.ATousAsync;
            Renvoyer = renvoyer ?? RenvoyerAsync;
            lock (Derniers) Derniers.Clear();
        }

        // ─── Le catalogue ───────────────────────────────────────────────────────────────────

        public static IReadOnlyList<EvenementJeu> Catalogue => _force ?? Lire();

        public static EvenementJeu? Trouver(string? cle)
            => Catalogue.FirstOrDefault(e => string.Equals(e.Cle, (cle ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

        private static IReadOnlyList<EvenementJeu> Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!File.Exists(chemin)) return Array.Empty<EvenementJeu>();
                var date = File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = Analyser(File.ReadAllText(chemin));
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Événements] {Fichier} illisible ({ex.Message}) : aucun événement du jeu.");
                return Array.Empty<EvenementJeu>();
            }
        }

        /// <summary>Lit le fichier du catalogue (un événement abîmé est sauté, et dit).</summary>
        internal static IReadOnlyList<EvenementJeu> Analyser(string json)
        {
            var liste = new List<EvenementJeu>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("evenements", out var tableau) || tableau.ValueKind != JsonValueKind.Array) return liste;
            foreach (var e in tableau.EnumerateArray())
            {
                string cle = Texte(e, "cle").ToLowerInvariant();
                if (cle.Length == 0 || liste.Any(x => x.Cle == cle)) continue;
                var noms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (e.TryGetProperty("nom", out var n) && n.ValueKind == JsonValueKind.Object)
                    foreach (var p in n.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String) noms[p.Name] = p.Value.GetString()!;
                string calendrier = Texte(e, "calendrier");
                if (CalendrierEvenement.Normaliser(calendrier) is not string propre)
                {
                    Console.WriteLine($"[Événements] Calendrier de « {cle} » illisible ({calendrier}) : fermé, seul le staff l'ouvre.");
                    propre = "";
                }
                liste.Add(new EvenementJeu(cle, noms, (int)Nombre(e, "calendrierClient"), Nombres(e, "statiques"), Nombres(e, "worldEvents"),
                                           Nombres(e, "regions"), Nombres(e, "sousZones"), propre, Nombre(e, "carteRenvoi"), (int)Nombre(e, "celluleRenvoi")));
            }
            return liste;
        }

        private static string Texte(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

        private static long Nombre(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

        private static int[] Nombres(JsonElement e, string nom)
            => e.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray()
                : Array.Empty<int>();

        // ─── Les réglages ───────────────────────────────────────────────────────────────────

        private static string Valeur(string cle)
        {
            try { return ReglagesServeur.Valeur(cle) ?? ""; }
            catch (Exception) { return ""; }
        }

        private static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return repli; }
        }

        /// <summary>Les événements du jeu sont-ils jugés (sinon : comme avant, tout ouvert) ?</summary>
        public static bool Actif => Oui(ReglagesEvenementsJeu.Actif, true);

        private static Dictionary<string, string> LireListe(string texte)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var morceau in (texte ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int egal = morceau.IndexOf('=');
                if (egal <= 0) continue;
                d[morceau[..egal].Trim().ToLowerInvariant()] = morceau[(egal + 1)..].Trim();
            }
            return d;
        }

        private static bool CleValide(string cle) => cle.Length > 0 && cle.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

        /// <summary>« Vulkania = OUVERT ; x=ferme » → « vulkania=ouvert;x=ferme », ou null si un morceau ne va pas.</summary>
        internal static string? NormaliserForces(string texte)
        {
            var sortie = new List<string>();
            foreach (var morceau in (texte ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int egal = morceau.IndexOf('=');
                if (egal <= 0) return null;
                string cle = morceau[..egal].Trim().ToLowerInvariant(), etat = morceau[(egal + 1)..].Trim().ToLowerInvariant();
                etat = etat switch { "ouvert" or "ouvrir" or "open" => "ouvert", "ferme" or "fermé" or "fermer" or "close" or "closed" => "ferme", _ => "" };
                if (!CleValide(cle) || etat.Length == 0) return null;
                sortie.RemoveAll(s => s.StartsWith(cle + "=", StringComparison.Ordinal));
                sortie.Add(cle + "=" + etat);
            }
            return string.Join(";", sortie);
        }

        /// <summary>« vulkania = 07-01..08-31 » → « vulkania=07-01..08-31 », ou null si un calendrier ne se lit pas.</summary>
        internal static string? NormaliserCalendriers(string texte)
        {
            var sortie = new List<string>();
            foreach (var morceau in (texte ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int egal = morceau.IndexOf('=');
                if (egal <= 0) return null;
                string cle = morceau[..egal].Trim().ToLowerInvariant();
                string brut = morceau[(egal + 1)..].Trim();
                if (!CleValide(cle) || CalendrierEvenement.Normaliser(brut) is not string cal) return null;
                sortie.RemoveAll(s => s.StartsWith(cle + "=", StringComparison.Ordinal));
                sortie.Add(cle + "=" + (cal.Length == 0 ? "jamais" : cal));
            }
            return string.Join(";", sortie);
        }

        // ─── L'état ─────────────────────────────────────────────────────────────────────────

        /// <summary>Le calendrier en vigueur : celui du réglage s'il en donne un, sinon celui du fichier.</summary>
        public static string CalendrierDe(EvenementJeu e)
            => LireListe(Valeur(ReglagesEvenementsJeu.Calendriers)).TryGetValue(e.Cle, out var c) && CalendrierEvenement.Normaliser(c) is string propre
                ? propre : e.Calendrier;

        public static EtatEvenementJeu Etat(EvenementJeu e, DateTime utc)
        {
            string calendrier = CalendrierDe(e);
            if (LireListe(Valeur(ReglagesEvenementsJeu.Forces)).TryGetValue(e.Cle, out var force))
                return new EtatEvenementJeu(force == "ouvert", true, calendrier);
            return new EtatEvenementJeu(CalendrierEvenement.Ouvert(calendrier, ServiceEvenements.Local(utc)) == true, false, calendrier);
        }

        public static bool Ouvert(EvenementJeu e) => Etat(e, ServiceEvenements.Maintenant).Ouvert;

        /// <summary>Le critère <c>WE=id</c> : l'événement qui porte ce worldevent est-il ouvert ? Null : inconnu ou coupé (laissé passer).</summary>
        public static bool? WorldEvent(int id)
        {
            if (!Actif) return null;
            var e = Catalogue.FirstOrDefault(x => x.WorldEvents.Contains(id));
            return e == null ? null : Ouvert(e);
        }

        /// <summary>Le critère <c>Sc=id</c> : l'événement qui porte ce critère statique est-il ouvert ? Null : inconnu ou coupé.</summary>
        public static bool? Statique(int id)
        {
            if (!Actif) return null;
            var e = Catalogue.FirstOrDefault(x => x.Statiques.Contains(id));
            return e == null ? null : Ouvert(e);
        }

        /// <summary>Y a-t-il au moins une zone d'événement à garder ? (Évite de chercher le lieu de chaque pas.)</summary>
        public static bool GardeDesZones => Actif && Catalogue.Any(e => e.AUneZone);

        /// <summary>
        /// L'événement fermé dont la zone couvre <paramref name="vers"/> sans couvrir <paramref name="depuis"/> : on n'y entre pas.
        /// Qui est déjà dedans (combat au moment de la fermeture, connexion) peut s'y déplacer et en sortir.
        /// </summary>
        public static EvenementJeu? Bloque(Lieu depuis, Lieu vers)
        {
            if (!Actif) return null;
            DateTime maintenant = ServiceEvenements.Maintenant;
            return Catalogue.FirstOrDefault(e => e.AUneZone && e.Couvre(vers) && !e.Couvre(depuis) && !Etat(e, maintenant).Ouvert);
        }

        // ─── Les gestes du staff ────────────────────────────────────────────────────────────

        /// <summary>
        /// Force un événement ouvert (« ouvrir »), fermé (« fermer ») ou le rend à son calendrier (« auto »), puis fait tout de
        /// suite ce qui suit (annonce, renvoi). Rend le message de refus, ou vide.
        /// </summary>
        public static async Task<string> ChangerAsync(string? cle, string geste, string qui, string motif = "")
        {
            string erreur = Forcer(cle, geste, qui, motif);
            if (erreur.Length > 0) return erreur;
            await SurveillerAsync(ServiceEvenements.Maintenant);
            return "";
        }

        /// <summary>Le changement du réglage seul (le modèle du panel l'appelle depuis le planificateur).</summary>
        internal static string Forcer(string? cle, string geste, string qui, string motif = "")
        {
            var e = Trouver(cle);
            if (e == null)
                return TextesEvenements.Fr("evenement_jeu.inconnu", cle ?? "", string.Join(", ", Catalogue.Select(x => x.Cle)));
            string? etat = (geste ?? "").Trim().ToLowerInvariant() switch
            {
                "ouvrir" or "ouvert" or "open" => "ouvert",
                "fermer" or "ferme" or "fermé" or "close" => "ferme",
                "auto" or "calendrier" => null,
                _ => "?",
            };
            if (etat == "?") return TextesEvenements.Fr("evenement_jeu.cmd.aide");
            var forces = LireListe(Valeur(ReglagesEvenementsJeu.Forces));
            if (etat == null) forces.Remove(e.Cle);
            else forces[e.Cle] = etat;
            string nouveau = string.Join(";", forces.Select(p => p.Key + "=" + p.Value));
            try
            {
                var r = ReglagesServeur.Actuel;
                if (r.Valeur(ReglagesEvenementsJeu.Forces) == nouveau) return "";
                var res = r.Changer(ReglagesEvenementsJeu.Forces, nouveau, qui, motif.Length > 0 ? motif : $".evenement {geste} {e.Cle}");
                return res.Ok ? "" : res.Erreur;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        // ─── La surveillance (un tour du planificateur) ─────────────────────────────────────

        /// <summary>
        /// Regarde l'état de chaque événement du jeu : au premier tour il le note seulement ; ensuite, à chaque changement, il
        /// l'écrit (« [Événements] Vulkania commence ») et le dit en jeu. Puis il ramène au port les joueurs restés dans la zone
        /// d'un événement fermé (hors combat ; ceux en combat partent au tour suivant). Deux tours ne se chevauchent pas.
        /// </summary>
        public static async Task SurveillerAsync(DateTime utc)
        {
            if (!Actif) return;
            if (Interlocked.Exchange(ref _surveille, 1) != 0) return;
            try
            {
                foreach (var e in Catalogue)
                {
                    var etat = Etat(e, utc);
                    bool? avant;
                    lock (Derniers)
                    {
                        avant = Derniers.TryGetValue(e.Cle, out bool b) ? b : null;
                        Derniers[e.Cle] = etat.Ouvert;
                    }
                    string raison = etat.Force ? "forcé par le staff" : $"calendrier « {(etat.Calendrier.Length == 0 ? "jamais" : etat.Calendrier)} »";
                    if (avant == null)
                    {
                        Console.WriteLine($"[Événements] {e.Nom("fr")} : {(etat.Ouvert ? "ouvert" : "fermé")} au démarrage ({raison}).");
                    }
                    else if (avant != etat.Ouvert)
                    {
                        Console.WriteLine($"[Événements] {e.Nom("fr")} {(etat.Ouvert ? "commence" : "se termine")} ({raison}).");
                        if (Oui(ReglagesEvenementsJeu.Annoncer, true))
                        {
                            string cle = etat.Ouvert ? "evenement_jeu.ouvre" : "evenement_jeu.ferme";
                            try { await Annoncer(langue => TextesEvenements.Get(langue, cle, e.Nom(langue))); }
                            catch (Exception ex) { Console.WriteLine($"[Événements] {e.Nom("fr")} : pas dit en jeu ({ex.Message})."); }
                        }
                    }
                    if (!etat.Ouvert && e.AUneZone && e.CarteRenvoi > 0 && Oui(ReglagesEvenementsJeu.Renvoyer, true))
                    {
                        try { await Renvoyer(e); }
                        catch (Exception ex) { Console.WriteLine($"[Événements] {e.Nom("fr")} : renvoi impossible ({ex.Message})."); }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _surveille, 0);
            }
        }

        /// <summary>Ramène au port les joueurs (hors combat) restés dans la zone de cet événement fermé.</summary>
        private static async Task<int> RenvoyerAsync(EvenementJeu e)
        {
            int renvoyes = 0;
            foreach (var s in SessionRegistry.InWorld())
            {
                if (s.Stream == null || !s.IsInWorld || s.State.CharacterId <= 0 || s.State.IsInFight) continue;
                long carte = s.State.MapId;
                if (carte <= 0 || carte == e.CarteRenvoi || !e.Couvre(GardeZones.LieuDe(carte))) continue;
                if (!await s.UnoCadaVez.WaitAsync(TimeSpan.FromSeconds(2))) continue;
                try
                {
                    using (SessionContext.Push(s))
                    {
                        if (s.State.IsInFight || s.State.MapId != carte) continue;
                        int arrivee = await TeleportHandler.ToMapAsync(s.Stream, e.CarteRenvoi, e.CelluleRenvoi);
                        if (arrivee < 0) continue;
                        renvoyes++;
                        string phrase = TextesEvenements.Get(s.State.Language, "evenement_jeu.renvoi", e.Nom(s.State.Language));
                        await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(phrase)));
                        Console.WriteLine($"[Événements] {s.State.CharacterName} ramené(e) de {e.Nom("fr")} (fermé) : carte {carte} -> {e.CarteRenvoi}, case {arrivee}.");
                    }
                }
                finally
                {
                    s.UnoCadaVez.Release();
                }
            }
            return renvoyes;
        }
    }
}
