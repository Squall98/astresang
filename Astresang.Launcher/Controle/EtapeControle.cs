using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.UI.Controle;

namespace Astresang.Launcher.Controle
{
    /// <summary>Le compte rendu d'un contrôle au lancement (gardé dans le contexte, écrit dans le journal du launcher).</summary>
    public sealed class RapportControle
    {
        public string Revision { get; set; } = "";
        public string SourceListes { get; set; } = "";
        public int Mods { get; set; }
        public IReadOnlyList<string> ModsInconnus { get; set; } = Array.Empty<string>();
        public bool ModsJugesParLeServeur { get; set; }
        public int Interdits { get; set; }
        public int Modifies { get; set; }
        public int Manquants { get; set; }
        public int Repares { get; set; }
        public int FichiersRegardes { get; set; }
        /// <summary>Les fichiers listés dont l'empreinte a été recalculée (bougés, ou toujours relus).</summary>
        public int FichiersRelus { get; set; }
        public string Fichiers { get; set; } = "";
        public int SignauxEnvoyes { get; set; }
        public long Millisecondes { get; set; }

        /// <summary>Les fichiers vraiment relus pour une empreinte (les autres viennent du cache : taille et date inchangées).</summary>
        public int EmpreintesRelues { get; set; }

        /// <summary>Le nombre de signaux discrets que ce lancement a demandés (zéro attendu sur un jeu propre).</summary>
        public int Alertes => Interdits + Modifies + ModsInconnus.Count;

        public override string ToString()
            => $"listes {SourceListes} {Revision}, {Mods} mod(s){(ModsInconnus.Count > 0 ? " dont inconnus : " + string.Join(", ", ModsInconnus) : "")}, "
             + $"{Interdits} interdit(s), fichiers {Fichiers} ({FichiersRegardes} regardés, {FichiersRelus} relus, {Modifies} modifié(s), {Manquants} manquant(s), {Repares} réparé(s)), "
             + $"{SignauxEnvoyes} signal(aux), {EmpreintesRelues} empreinte(s) calculée(s), {Millisecondes} ms";
    }

    /// <summary>
    /// L'étape « controle » du lancement (DL-12, cahier 11.7, décisions B6, S8.13, S8.22), branchée juste après « client »
    /// (le dossier du jeu est connu) et avant « ticket » (un refus ne prend pas de ticket, et le contrôle ne mange pas la
    /// minute du ticket). Dans l'ordre :
    /// <list type="number">
    /// <item>les listes du serveur (<c>v1/controle/listes</c>), gardées sur le PC ; serveur muet : les dernières reçues ;</item>
    /// <item>les fichiers interdits (noms du dossier du jeu, empreinte seulement si une ligne la demande) : signal discret ;</item>
    /// <item>les fichiers modifiés (contrôle rapide par la liste signée de DL-08) : signal discret et réparation ;</item>
    /// <item>les mods (<c>Mods\</c>, <c>Plugins\</c>) jugés par le serveur : un mod hors liste = jeu refusé, message clair
    /// avec le nom du fichier ; le serveur a déjà noté la fiche, rien d'automatique.</item>
    /// </list>
    /// Rien n'est dit au joueur pour les signaux discrets. Seul le nom d'un fichier part au serveur, jamais un dossier du PC.
    /// </summary>
    public sealed class EtapeControle : IEtapeLancement
    {
        public const string NomEtape = "controle";
        public const string MotifModInconnu = "mod-inconnu";
        public const string CleRapport = "controle";

        /// <summary>Les chemins listés par la liste signée (clés <see cref="CheminSur.Cle"/>), pour le relevé des modules.</summary>
        public const string CleListeDuJeu = "controle.liste-du-jeu";

        private readonly ClientControle _client;
        private readonly ReglagesControle _r;
        private readonly Func<IReferenceJeu?> _reference;
        private readonly Func<CacheEmpreintes> _cache;
        private readonly PhrasesControle _t;

        public EtapeControle(ClientControle client, ReglagesControle? reglages = null, Func<IReferenceJeu?>? reference = null,
            Func<CacheEmpreintes>? cache = null, PhrasesControle? textes = null)
        {
            _client = client;
            _r = reglages ?? ReglagesControle.Actuels;
            _reference = reference ?? (() => null);
            _cache = cache ?? (() => CacheEmpreintes.Charger(_r.DossierEtat));
            _t = textes ?? PhrasesControle.Actuels;
        }

        public string Nom => NomEtape;

        public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            if (!_r.Actif) return ResultatEtape.Suite();
            var montre = Stopwatch.StartNew();
            var rapport = new RapportControle();
            c.Extra[CleRapport] = rapport;
            string racine = Path.GetDirectoryName(c.CheminClient) ?? "";
            if (racine.Length == 0 || !Directory.Exists(racine)) return ResultatEtape.Suite();

            var listes = await Listes(c, rapport, annuler).ConfigureAwait(false);
            var cache = _cache();
            var inventaire = new InventaireJeu(_r, cache);

            // 1. Fichiers interdits : discret [B6].
            if (_r.InterditsActif && listes.FichiersInterdits.Count > 0)
            {
                var trouves = await Task.Run(() => inventaire.Interdits(racine, listes), annuler).ConfigureAwait(false);
                rapport.Interdits = trouves.Count;
                if (trouves.Count > 0)
                    rapport.SignauxEnvoyes += await _client.Signaler(c.Jeton, c.Appareil, SortesSignal.FichierInterdit,
                        trouves.Select(t => new FichierSignale(t.Fichier.Nom, t.Empreinte)).ToList(), annuler).ConfigureAwait(false);
            }

            // 2. Fichiers modifiés : discret, puis réparés [S8.13].
            if (_r.FichiersActif) await Fichiers(c, racine, rapport, annuler).ConfigureAwait(false);

            // 3. Mods : jugés par le serveur ; hors liste = jeu refusé [S8.22].
            var mods = await Task.Run(() => inventaire.Mods(racine), annuler).ConfigureAwait(false);
            cache.Sauver();
            rapport.EmpreintesRelues = cache.Relus;
            rapport.Mods = mods.Count;
            var inconnus = await JugerMods(c, listes, mods, rapport, annuler).ConfigureAwait(false);

            rapport.Millisecondes = montre.ElapsedMilliseconds;
            Console.WriteLine($"[Launcher] Contrôle du jeu : {rapport}");
            if (inconnus.Count == 0) return ResultatEtape.Suite();

            MessageRefus.Poser(c, _t.ModsRefuses(inconnus, _r.DossiersMods));
            return ResultatEtape.Refus(MotifModInconnu);
        }

        private async Task<ListesRecues> Listes(ContexteLancement c, RapportControle rapport, CancellationToken annuler)
        {
            var recues = await _client.Listes(c.Jeton, c.Appareil, annuler).ConfigureAwait(false);
            if (recues != null)
            {
                var avant = ListesRecues.Charger(_r.DossierEtat);
                if (avant.Revision != recues.Revision) recues.Sauver(_r.DossierEtat);
                rapport.SourceListes = "serveur";
                rapport.Revision = recues.Revision;
                return recues;
            }
            var gardees = ListesRecues.Charger(_r.DossierEtat);
            rapport.SourceListes = gardees.Connue ? "gardees" : "aucune";
            rapport.Revision = gardees.Revision;
            return gardees;
        }

        private async Task Fichiers(ContexteLancement c, string racine, RapportControle rapport, CancellationToken annuler)
        {
            IReferenceJeu? reference;
            try { reference = _reference(); }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Contrôle : référence des fichiers illisible : {ex.Message}"); reference = null; }
            if (reference == null) { rapport.Fichiers = "sans-liste-signee"; return; }

            var listes = await reference.ListesAsync(annuler).ConfigureAwait(false);
            if (listes == null) { rapport.Fichiers = "liste-injoignable"; return; }
            if (_r.PaquetsRequis.All(p => listes.Any(l => l.Paquet == p)))
                c.Extra[CleListeDuJeu] = new HashSet<string>(listes.SelectMany(l => l.Fichiers).Select(f => CheminSur.Cle(f.Chemin)), StringComparer.Ordinal);

            var etat = reference.Etat(racine);
            var constat = await Task.Run(() => ControleFichiers.Constater(racine, listes, etat, _r.ARelireToujours(), _r.FilsDeLecture), annuler).ConfigureAwait(false);
            rapport.FichiersRegardes = constat.Regardes;
            rapport.FichiersRelus = constat.Relus;
            rapport.Modifies = constat.Modifies.Count;
            rapport.Manquants = constat.Manquants.Count;
            rapport.Fichiers = "verifies";

            if (constat.Modifies.Count > 0)
                rapport.SignauxEnvoyes += await _client.Signaler(c.Jeton, c.Appareil, SortesSignal.FichierModifie,
                    constat.Modifies.Select(m => new FichierSignale(Path.GetFileName(m.Entree.Chemin), m.Lue)).ToList(), annuler).ConfigureAwait(false);

            var aReparer = constat.Modifies.Select(m => m.Entree).Concat(constat.Manquants).ToList();
            if (aReparer.Count > 0 && _r.Reparer)
            {
                if (reference.JeuOuvert(racine))
                    Console.WriteLine("[Launcher] Contrôle : un jeu est ouvert depuis ce dossier, réparation remise au prochain lancement.");
                else
                {
                    try
                    {
                        await reference.ReparerAsync(racine, aReparer, annuler).ConfigureAwait(false);
                        rapport.Repares = ControleFichiers.NoterRepares(racine, aReparer, etat);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Console.WriteLine($"[Launcher] Contrôle : réparation impossible ({ex.Message}) ; le jeu se lance quand même.");
                    }
                }
            }
            if (constat.ANoter || rapport.Repares > 0) reference.Sauver(etat);
        }

        private async Task<IReadOnlyList<string>> JugerMods(ContexteLancement c, ListesRecues listes,
            List<(FichierDuJeu Fichier, string Empreinte)> mods, RapportControle rapport, CancellationToken annuler)
        {
            var envoyes = mods.Select(m => new FichierSignale(m.Fichier.Nom, m.Empreinte)).ToList();
            var avis = await _client.Mods(c.Jeton, c.Appareil, envoyes, c.Idioma, annuler).ConfigureAwait(false);
            IReadOnlyList<string> inconnus;
            if (avis.Arrive && avis.Motif.Length == 0)
            {
                rapport.ModsJugesParLeServeur = true;
                inconnus = avis.Permis ? Array.Empty<string>() : (avis.Inconnus.Count > 0 ? avis.Inconnus : envoyes.Select(e => e.Nom).ToList());
            }
            else if (avis.SansControle || !listes.Connue)
            {
                // Pas de contrôle sur ce serveur, ou aucune liste jamais reçue : on ne refuse pas sans savoir.
                inconnus = Array.Empty<string>();
            }
            else
            {
                // Serveur muet : les dernières listes reçues jugent (le serveur, lui, n'a rien noté).
                inconnus = mods.Where(m => !listes.ModAutorise(m.Fichier.Nom, m.Empreinte, _r.ExtensionMods)).Select(m => m.Fichier.Nom).ToList();
            }
            rapport.ModsInconnus = inconnus;
            return inconnus;
        }
    }
}
