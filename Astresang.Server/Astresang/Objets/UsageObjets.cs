using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    // ─── Usage des objets consommables (étape D1b-11) ────────────────────────────────────────────
    //
    // Le client envoie iuu { f3: uid } au double clic (ou « Utiliser ») sur un objet du sac.
    // Chaque EFFET de l'objet a son traitement, inscrit au registre : le pain et les potions rendent
    // des PV (110), la potion de rappel ramène au point de sauvegarde (600), les parchemins donnent
    // des points additionnels (606 à 611), de l'expérience (605) ou de l'XP de métier (614).
    // Une étape qui ajoute un effet (D2-16, les potions d'Astresang) écrit sa classe
    // IDeclareEffetsUsage dans son propre fichier : rien d'autre à toucher.
    //
    // Ce fichier ne contient que la règle (pure, testée) ; Handlers\ItemUseHandler.cs fait le reste.

    /// <summary>Ce que la règle a besoin de savoir du personnage, sans la session.</summary>
    /// <param name="Parchemins">Points additionnels par caractéristique du jeu (10 force, 11 vitalité, 12 sagesse, 13 chance, 14 agilité, 15 intelligence).</param>
    /// <param name="Possede">Combien le personnage a d'un modèle d'objet (étape D1b-49 : un Touflage déjà sur soi). Null = rien.</param>
    /// <param name="Savoirs">Ce que le personnage sait ou possède déjà (attitudes, titres, sorts : étape D1b-61). Null = rien.</param>
    /// <param name="Modele">Le modèle de l'objet utilisé (relecture D1b-184 : une quête qui le redemande le garde). 0 = inconnu.</param>
    public sealed record EtatUsage(int Niveau, long VieManquante, IReadOnlyDictionary<int, int> Parchemins,
                                   int PlafondParchemins, Func<int, int>? Possede = null, SavoirsUsage? Savoirs = null,
                                   int Modele = 0)
    {
        public int? TypeServeur { get; init; }

        public int Quantite(int modele) => Possede?.Invoke(modele) ?? 0;
    }

    /// <summary>Où en est un sort pour le personnage (parchemin de sort, étape D1b-61).</summary>
    public enum EtatSort
    {
        /// <summary>Le jeu ne connaît pas ce sort (rien à apprendre).</summary>
        Inconnu,
        /// <summary>Le personnage peut l'apprendre.</summary>
        Apprenable,
        /// <summary>Déjà connu : appris, ou d'une paire que tout le monde a (Libération, Maîtrise des Invocations).</summary>
        Connu,
        /// <summary>Sort commun retiré d'Astresang (datos/sorts_communs_retires.json, choix D1a-38).</summary>
        Retire,
        /// <summary>Sort commun à gagner, mais le personnage n'a pas encore son niveau (étape D1b-244).</summary>
        TropBas,
    }

    /// <summary>
    /// Ce que le personnage a déjà (étape D1b-61) : un objet qui apprend une attitude, un titre, un
    /// ornement ou un sort déjà là reste dans le sac (« Vous ne remplissez pas les conditions »), comme
    /// le disent les critères des objets du jeu (PE!, Ot!, PT!). Chaque question est facultative.
    /// </summary>
    public sealed record SavoirsUsage(Func<int, bool>? Attitude = null, Func<int, bool>? Titre = null,
                                      Func<int, bool>? Ornement = null, Func<int, EtatSort>? Sort = null,
                                      Func<Equipment.ItemEffect, int>? SortDuParchemin = null)
    {
        /// <summary>L'objet donnerait-il ce que le personnage a déjà ?</summary>
        public bool DejaAcquis(Equipment.ItemEffect e) => e.Effect switch
        {
            EffetsApprentissage.AttitudeObjet => Attitude?.Invoke((int)e.DiceNum) ?? false,
            EffetsApprentissage.PotionAttitude => Attitude?.Invoke((int)e.Value) ?? false,
            EffetsApprentissage.DonneTitre => Titre?.Invoke((int)e.DiceNum) ?? false,
            EffetsApprentissage.DonneOrnement => Ornement?.Invoke((int)e.Value) ?? false,
            _ => false,
        };
    }

    /// <summary>Un message du jeu (lqn) : type 0 information, 1 avertissement ; l'identifiant de la table InfoMessages.</summary>
    public readonly record struct MessageJeu(int Type, int Id, string[] Parametres)
    {
        public MessageJeu(int type, int id) : this(type, id, Array.Empty<string>()) { }

        // Ceux dont l'usage a besoin (datos/mensajes_3.6.10.10.json).
        public static readonly MessageJeu PasLesConditions = new(1, 1);       // « Vous ne remplissez pas les conditions. »
        public static readonly MessageJeu PasLeNiveau = new(1, 3);            // « Vous n'avez pas le niveau requis. »
        public static readonly MessageJeu Caracteristiques = new(1, 19);      // « Vos caractéristiques ne vous le permettent pas. »
        public static readonly MessageJeu ImpossibleEnCombat = new(1, 91);    // « Action impossible en combat. »
        public static readonly MessageJeu VieDejaPleine = new(0, 225);        // « Vous avez déjà tous vos points de vie. »
        public static readonly MessageJeu EnergieDejaPleine = new(0, 253);    // « Vos points d'énergie sont déjà au maximum. »
        public static MessageJeu VieRendue(long pv) => new(0, 1, new[] { pv.ToString(CultureInfo.InvariantCulture) });
        public static MessageJeu XpGagnee(long xp) => new(0, 8, new[] { xp.ToString(CultureInfo.InvariantCulture) });
        public static MessageJeu PointsDeCaracteristique(long n) => new(0, 15, new[] { n.ToString(CultureInfo.InvariantCulture) });
        /// <summary>« Tu as obtenu N objet » (étape D1b-49 : sacs, boîtes, potions qui donnent un objet).</summary>
        public static MessageJeu ObjetObtenu(long n, int modele) => new(0, 21, new[] { n.ToString(CultureInfo.InvariantCulture), modele.ToString(CultureInfo.InvariantCulture) });
        public static MessageJeu XpMetier(long xp, int metier) => new(0, 17, new[] { xp.ToString(CultureInfo.InvariantCulture), metier.ToString(CultureInfo.InvariantCulture) });

        /// <summary>« Vous avez gagné N points de force… » : 9 sagesse, 10 force, 11 chance, 12 agilité, 13 vitalité, 14 intelligence.</summary>
        public static MessageJeu CaracteristiqueGagnee(int caracteristique, long n)
        {
            int id = caracteristique switch { 12 => 9, 10 => 10, 13 => 11, 14 => 12, 11 => 13, 15 => 14, _ => 15 };
            return new(0, id, new[] { n.ToString(CultureInfo.InvariantCulture) });
        }
    }

    /// <summary>
    /// Ce qu'un effet ferait : un montant (0 = rien à faire), et ce que dit le jeu quand il n'y a rien
    /// à faire et qu'aucun autre effet de l'objet ne sert.
    /// </summary>
    /// <param name="Garde">L'objet reste dans le sac : un livre qu'on relit (étape D1b-127).</param>
    public readonly record struct Prevision(long Montant, MessageJeu? SiRien = null, bool Garde = false)
    {
        public static Prevision Rien(MessageJeu? pourquoi = null) => new(0, pourquoi);
    }

    /// <summary>Tout ce qu'un effet peut toucher au moment de s'appliquer.</summary>
    public sealed class ContexteUsage
    {
        public ContexteUsage(GameSession? session, NetworkStream? stream, Equipment.Item objet)
        {
            Session = session; Stream = stream; Objet = objet;
        }

        public GameSession? Session { get; }
        public NetworkStream? Stream { get; }
        public Equipment.Item Objet { get; }

        /// <summary>Ce qu'il faut renvoyer au joueur une fois tout appliqué (dans l'ordre).</summary>
        public List<MessageJeu> Messages { get; } = new();

        /// <summary>
        /// Les avis en texte libre (notice du chat), après les messages ; en usage multiple, ceux de même clé
        /// n'en font qu'un (étape D1b-134, G170 : 20 croquettes donnaient 20 lignes « Ton familier gagne… »).
        /// </summary>
        public List<AvisUsage> Avis { get; } = new();

        /// <summary>La fiche (kub) est à renvoyer : PV, caractéristiques, expérience.</summary>
        public bool FicheChangee { get; set; }

        /// <summary>Une téléportation à faire en dernier, une fois l'objet retiré (carte, case).</summary>
        public (long Carte, int Case)? Teleportation { get; set; }

        /// <summary>Les documents déjà ouverts pendant cet usage (effets 30 et 620 du même objet : une fois, D1b-162).</summary>
        public HashSet<int> DocumentsOuverts { get; } = new();

        /// <summary>
        /// Relecture D1b-184, point 3 : le retrait que l'effet fait lui-même, dans la même transaction que son gain
        /// durable (<see cref="EffetUsage.RetireLuiMeme"/>). Null : l'objet est déjà retiré (ou reste).
        /// </summary>
        public (long Personnage, long Uid, int Quantite)? RetraitDiffere { get; set; }

        /// <summary>L'effet a retiré l'objet avec son gain (la transaction est validée).</summary>
        public bool Retire { get; set; }

        internal Astresang.World.Fights.FightInstance? CombatPrepare { get; set; }

        /// <summary>La transition qui suit les notifications du sac.</summary>
        internal Func<Task>? ApresUsage { get; set; }
    }

    /// <summary>
    /// Un avis en texte libre (étape D1b-134, G170) : regroupé avec ceux de même <paramref name="Cle"/>, le
    /// montant s'additionne, le début est celui du premier, la fin celle du dernier, puis le texte est écrit.
    /// </summary>
    public sealed record AvisUsage(string Cle, long Montant, long Debut, long Fin, Func<long, long, long, string> Texte)
    {
        public string Ecrire() => Texte(Montant, Debut, Fin);
    }

    /// <summary>
    /// Le traitement d'un effet d'objet : ce qu'il ferait (règle pure, pour décider avant de toucher à
    /// quoi que ce soit), puis l'application.
    /// </summary>
    /// <param name="Effet">L'identifiant de l'effet du jeu (110, 600…).</param>
    /// <param name="Role">En mots simples, pour le journal du serveur.</param>
    /// <param name="Prevoir">Le montant de l'effet pour ce personnage (le jet de dés est fait par <see cref="UsageObjets.Jet"/>).</param>
    /// <param name="Appliquer">Applique le montant prévu.</param>
    /// <param name="Ecrire">Ce qui s'écrit en base dans la même transaction que le retrait de l'objet
    /// (<see cref="RetraitAvecEcritures"/>, relecture D1b-189) ; null : rien, ou l'effet écrit lui-même.</param>
    public sealed record EffetUsage(int Effet, string Role,
                                    Func<Equipment.ItemEffect, EtatUsage, Func<long, long, long>, Prevision> Prevoir,
                                    Func<ContexteUsage, Equipment.ItemEffect, long, Task> Appliquer,
                                    EcritureUsage? Ecrire = null)
    {
        /// <summary>
        /// Relecture D1b-184, point 3 : seul effet d'un objet consommé, il retire l'objet lui-même dans la transaction
        /// de son gain durable (<see cref="ContexteUsage.RetraitDiffere"/>) : une coupure entre le retrait et la
        /// sauvegarde ne perd plus l'objet sans le gain. Faux : l'objet part avant (règle d'avant).
        /// </summary>
        public bool RetireLuiMeme { get; init; }

        /// <summary>
        /// Relecture D1b-185 (R1) : le modèle que l'effet donne (193, 209), pour qu'un objet gardé ne se redonne pas
        /// lui-même. Null : l'effet ne donne pas d'objet connu d'avance.
        /// </summary>
        public Func<Equipment.ItemEffect, int>? ModeleDonne { get; init; }

        /// <summary>Valide une action qui dépend du monde avant que l'objet puisse être consommé.</summary>
        internal Func<ContexteUsage, IReadOnlyList<Equipment.ItemEffect>, MessageJeu?>? Preparer { get; init; }
    }

    /// <summary>Ce qui déclare des effets d'usage : une classe avec un constructeur sans paramètre, trouvée toute seule.</summary>
    public interface IDeclareEffetsUsage
    {
        IEnumerable<EffetUsage> Effets();
    }

    /// <summary>La décision pour un objet : consommé ou non, ce que fait chaque effet, et le refus éventuel.</summary>
    public sealed class PlanUsage
    {
        public bool Consomme { get; set; }
        public MessageJeu? Refus { get; init; }
        public List<(EffetUsage Traitement, Equipment.ItemEffect Effet, long Montant)> Actions { get; } = new();
        /// <summary>Les effets de l'objet que personne ne traite (notés dans « ce que le jeu ne sait pas faire »).</summary>
        public List<int> Inconnus { get; } = new();
        /// <summary>Vrai si l'objet n'a aucun effet traité : rien n'est retiré, rien n'est dit (comme avant).</summary>
        public bool SansEffetConnu { get; init; }
    }

    public static class UsageObjets
    {
        /// <summary>
        /// Les effets qui ne font qu'informer (lié, échangeable, monture…) : ni un usage, ni un manque.
        /// </summary>
        /// <summary>« Se détruit à l'usage » (192, DiceNum = l'objet lui-même) : jamais gardé (D1b-162).</summary>
        public const int SeDetruitALUsage = 192;

        /// <summary>Étape D1b-258 : ce qui donne quelque chose (boîte 222, objet 193, sac 209, kamas 194).</summary>
        internal static readonly HashSet<int> DonsQuiConsomment = new() { 222, 193, 209, 194 };

        public static readonly HashSet<int> Descriptifs = new()
        {
            981, 982, 983, 984, 949, 2818, 811, 1175, 2892, 2893,
            // Étape D1b-304 : 4053 (sans texte) et 4063 « Valeur d'un objet » : les ressources du raid du Gigalodon
            // (Amazonite 32467, Lapiz 32469, Unité de Mureine 34334…) valent des points de score au coffre du raid,
            // elles ne s'utilisent pas depuis le sac (supposée (web)) ; 4053 suit aussi le Teint violacé 34341.
            4053, 4063,
        };

        /// <summary>Le registre des traitements, rempli une fois par les classes <see cref="IDeclareEffetsUsage"/>.</summary>
        private static readonly RegistreEffetsUsage Registre = new(Declares);

        /// <summary>Ajoute ou remplace le traitement d'un effet (une étape plus récente peut reprendre un effet).</summary>
        public static void Inscrire(EffetUsage e) => Registre.Inscrire(e);

        public static EffetUsage? Traitement(int effet) => Registre.Traitement(effet);

        public static IReadOnlyCollection<EffetUsage> Tous() => Registre.Tous();

        /// <summary>Lit une fois les classes <see cref="IDeclareEffetsUsage"/> du serveur (voir <see cref="RegistreEffetsUsage"/>).</summary>
        public static void Decouvrir() => Registre.Decouvrir();

        /// <summary>Ce que déclarent les classes <see cref="IDeclareEffetsUsage"/> du serveur.</summary>
        private static IEnumerable<EffetUsage> Declares()
        {
            var tous = new List<EffetUsage>();
            foreach (var t in typeof(UsageObjets).Assembly.GetTypes())
            {
                if (t.IsAbstract || t.IsInterface || !typeof(IDeclareEffetsUsage).IsAssignableFrom(t)) continue;
                if (t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) == null) continue;
                var d = (IDeclareEffetsUsage)Activator.CreateInstance(t, nonPublic: true)!;
                tous.AddRange(d.Effets());
            }
            return tous;
        }

        /// <summary>
        /// Le jet de dés d'un effet, comme le jeu l'écrit (« #1 à #2 ») : DiceNum seul = valeur fixe,
        /// DiceSide au-dessus = un tirage entre les deux. Sans dés, la valeur.
        /// </summary>
        public static long Jet(Equipment.ItemEffect e, Func<long, long, long> tirage)
        {
            long min = e.DiceNum, max = e.DiceSide;
            if (min <= 0 && max <= 0) return e.Value;
            if (max <= min) return min;
            return tirage(min, max);
        }

        /// <summary>
        /// Le critère SC (type de serveur) est-il à lire pour cet objet ? Avant (D1b-184), seulement pour les potions
        /// d'expérience (2865) ; ailleurs il laissait passer, et les objets réservés aux serveurs Temporis (SC=5 : Corne
        /// de ralliement 27228-27229, Potion de changement de couleurs illimitée 27277, boîtes de récobotin…) servaient
        /// sur ce serveur classique. Étape D1b-260 : dès que les critères de l'objet nomment SC.
        /// </summary>
        public static bool LitLeTypeDeServeur(IReadOnlyList<Equipment.ItemEffect> effets, string? criteres)
            => effets.Any(e => e.Effect == EffetPotionSurvoltee.PointsExperience)
               || (criteres != null && System.Text.RegularExpressions.Regex.IsMatch(criteres, @"(^|[&|(])\s*SC[=!<>]"));

        /// <summary>Un tirage entre min et max compris.</summary>
        public static long TirageAuHasard(long min, long max) => Random.Shared.NextInt64(min, max + 1);

        /// <summary>
        /// Décide pour un objet : conditions (critères du modèle), ce que fait chaque effet, et si
        /// l'objet part. Rien n'est touché ici.
        /// </summary>
        public static PlanUsage Planifier(IReadOnlyList<Equipment.ItemEffect> effets, string? criteres, EtatUsage etat,
                                          bool enCombat, Func<long, long, long>? tirage = null)
        {
            tirage ??= TirageAuHasard;

            var traites = new List<(EffetUsage T, Equipment.ItemEffect E)>();
            var inconnus = new List<int>();
            foreach (var e in effets)
            {
                var t = Traitement(e.Effect);
                if (t != null) traites.Add((t, e));
                else if (!Descriptifs.Contains(e.Effect) && e.Effect != Combat.AreneDAmes.EffetMonstre)
                    inconnus.Add(e.Effect);
            }

            if (traites.Count == 0)
            {
                var vide = new PlanUsage { SansEffetConnu = true };
                vide.Inconnus.AddRange(inconnus);
                return vide;
            }

            if (enCombat) return new PlanUsage { Refus = MessageJeu.ImpossibleEnCombat };

            var refus = Criteres.Refus(criteres, etat);
            if (refus != null) return new PlanUsage { Refus = refus };

            var plan = new PlanUsage { Consomme = true };
            plan.Inconnus.AddRange(inconnus);
            // Effet 192 (étape D1b-162) : l'objet se détruit à l'usage. Les « Lectures éphémères » (32427…) ont un
            // document (620) et 192, et le client dit « Cet opuscule disparaîtra dès que vous l'aurez lu » : il
            // part, même si un de ses effets garderait l'objet (document qui se relit, quête).
            bool seDetruit = effets.Any(e => e.Effect == SeDetruitALUsage);
            // Étape D1b-258 : un objet qui donne (boîte, sac, objet, kamas) ne reste pas pour son objectif de quête (30
            // hors liste, gardé par D1b-235) : le Coffre d'archéologue 32379 (222 + 30) se rouvrait sans fin.
            bool donne = traites.Any(x => DonsQuiConsomment.Contains(x.E.Effect));
            MessageJeu? premierRien = null;
            foreach (var (t, e) in traites)
            {
                // Déjà acquis (attitude, titre, ornement) : cet effet ne sert pas (étape D1b-61).
                if (etat.Savoirs?.DejaAcquis(e) == true)
                {
                    premierRien ??= MessageJeu.PasLesConditions;
                    continue;
                }
                var p = t.Prevoir(e, etat, tirage);
                if (p.Montant > 0)
                {
                    plan.Actions.Add((t, e, p.Montant));
                    if (p.Garde && !seDetruit && !(donne && t.Effet == EffetObjectifQuete.FermeObjectif)) plan.Consomme = false;
                }
                else premierRien ??= p.SiRien;
            }

            // Relecture D1b-185 (R1) : un objet gardé (document qui se relit) qui se donne lui-même (29172 : 620 et
            // 193 sur 29172) gagnait un exemplaire à chaque lecture. Gardé, il ne se redonne pas ; consommé, le don
            // le remplace comme avant (solde nul).
            if (!plan.Consomme && etat.Modele > 0)
                plan.Actions.RemoveAll(a => a.Traitement.ModeleDonne?.Invoke(a.Effet) == etat.Modele);

            // Rien ne sert (vie déjà pleine, parchemin au plafond) : l'objet reste dans le sac.
            if (plan.Actions.Count == 0)
                return new PlanUsage { Refus = premierRien ?? MessageJeu.PasLesConditions };
            // Un coffre au contenu inconnu ne part pas pour ses seuls kamas (étape D1b-134).
            if (EffetKamas.CoffreIncomplet(effets, plan) || EffetsSuite.BoiteIncomplete(effets, plan))
            {
                // Étape D1b-235 : la boîte au contenu inconnu reste entière (D1b-258), mais l'objectif de quête (30)
                // qu'elle ferme se ferme quand même et l'objet reste au sac : les sacs de l'Amakna 32382-32384
                // (222 groupe 463 + 30) bloquaient les quêtes 2539 à 2543.
                var objectif = plan.Actions.Where(a => a.Traitement.Effet == EffetObjectifQuete.FermeObjectif).ToList();
                if (objectif.Count == 0) return new PlanUsage { Refus = MessageJeu.PasLesConditions };
                var garde = new PlanUsage { Consomme = false };
                garde.Actions.AddRange(objectif);
                garde.Inconnus.AddRange(plan.Inconnus);
                return garde;
            }
            return plan;
        }
    }

    /// <summary>
    /// Le registre des traitements d'effets d'usage, rempli une seule fois à la première question.
    /// </summary>
    /// <remarks>
    /// Étape D1b-68 (course notée par D1b-63) : avant, le drapeau « découvert » se levait AVANT la
    /// lecture ; deux joueurs qui utilisaient leur premier objet en même temps au démarrage, et le second
    /// lisait un registre à moitié rempli (« aucun effet connu » : rien ne se passait, l'objet restait).
    /// Maintenant la lecture se fait sous verrou et le drapeau ne se lève qu'une fois tout inscrit : qui
    /// arrive pendant la lecture attend qu'elle finisse. Une lecture qui plante est notée et refaite au
    /// prochain appel. Un déclarant qui interroge le registre pendant sa propre lecture (même fil) a sa
    /// réponse tout de suite, sans boucler, comme avant.
    /// </remarks>
    internal sealed class RegistreEffetsUsage
    {
        private readonly Func<IEnumerable<EffetUsage>> _source;
        private readonly ConcurrentDictionary<int, EffetUsage> _registre = new();
        private readonly object _verrou = new();
        private volatile bool _decouvert;
        private System.Threading.Thread? _lecteur;

        internal RegistreEffetsUsage(Func<IEnumerable<EffetUsage>> source) => _source = source;

        internal void Inscrire(EffetUsage e) => _registre[e.Effet] = e;

        internal EffetUsage? Traitement(int effet)
        {
            Decouvrir();
            return _registre.TryGetValue(effet, out var e) ? e : null;
        }

        internal IReadOnlyCollection<EffetUsage> Tous()
        {
            Decouvrir();
            return _registre.Values.OrderBy(e => e.Effet).ToList();
        }

        internal void Decouvrir()
        {
            if (_decouvert) return;
            if (ReferenceEquals(_lecteur, System.Threading.Thread.CurrentThread)) return;   // question pendant la lecture
            lock (_verrou)
            {
                if (_decouvert) return;
                _lecteur = System.Threading.Thread.CurrentThread;
                try
                {
                    // Tout lire d'abord, inscrire ensuite : un traitement inscrit à la main (une étape plus
                    // récente) garde sa place.
                    foreach (var e in _source().ToList()) _registre.TryAdd(e.Effet, e);
                    _decouvert = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Objets] Lecture des effets d'usage ratée, refaite au prochain usage : {ex.Message}");
                }
                finally
                {
                    _lecteur = null;
                }
            }
        }
    }

    /// <summary>
    /// Les conditions d'usage d'un modèle (le champ <c>criterions</c>), pour ce que l'usage sait lire :
    /// points additionnels (cs, ci, ca, cw, cv, cc : « Petit Parchemin de Force » = cs&lt;25) et niveau
    /// (PL) ; attitude (PE), titre (Ot) et sort (PT) connus, étape D1b-61. Le reste (quêtes…) n'est pas encore lu : il laisse passer, et c'est noté au journal.
    /// « &amp; » = et, « | » = ou, sans parenthèses (aucun objet consommable n'en a).
    /// </summary>
    public static class Criteres
    {
        /// <summary>
        /// Étape D1b-287 : « HA=n » / « HA!n », le personnage a ou n'a pas l'altération n (les bonbons ne se reprennent
        /// pas pendant qu'ils agissent). Posé par le module des altérations ; null ou sans réponse : laisse passer.
        /// </summary>
        public static Func<int, bool?>? Alteration { get; set; }

        /// <summary>« ha!n » (minuscules) : le personnage n'a aucune altération de la catégorie n (éclats 30469… : « ha!52 »).</summary>
        public static Func<int, bool?>? CategorieAlteration { get; set; }

        /// <summary>Le message de refus, ou null si l'objet peut servir.</summary>
        public static MessageJeu? Refus(string? texte, EtatUsage etat)
        {
            if (string.IsNullOrWhiteSpace(texte)) return null;
            MessageJeu? premier = null;
            foreach (string ou in texte.Split('|'))
            {
                MessageJeu? echec = null;
                foreach (string et in ou.Split('&'))
                {
                    echec = Clause(et.Trim().Trim('(', ')'), etat);
                    if (echec != null) break;
                }
                if (echec == null) return null;   // une branche passe
                premier ??= echec;
            }
            return premier;
        }

        private static MessageJeu? Clause(string c, EtatUsage etat)
        {
            if (c.Length < 3) return null;
            string cle = c.Substring(0, 2);
            char op = c[2];

            // Ce que le personnage sait ou possède (étape D1b-61) : PE attitude, Ot titre, PT sort.
            // « PE!8 » = ne connaît pas l'attitude 8. Sans réponse possible : laisse passer.
            if (cle is "PE" or "Ot" or "PT" && (op == '!' || op == '='))
            {
                if (!int.TryParse(c.Substring(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) return null;
                var s = etat.Savoirs;
                bool? a = cle switch
                {
                    "PE" => s?.Attitude?.Invoke(id),
                    "Ot" => s?.Titre?.Invoke(id),
                    _ => s?.Sort == null ? null : s.Sort(id) == EtatSort.Connu,
                };
                if (a == null) return null;
                return (op == '=') == a.Value ? null : MessageJeu.PasLesConditions;
            }
            if (cle is "HA" or "ha" && (op == '!' || op == '='))
            {
                if (!int.TryParse(c.Substring(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int alt)) return null;
                bool? a = (cle == "HA" ? Alteration : CategorieAlteration)?.Invoke(alt);
                if (a == null) return null;
                return (op == '=') == a.Value ? null : MessageJeu.PasLesConditions;
            }
            if (!long.TryParse(c.Substring(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return null;

            long? actuel = cle switch
            {
                "cs" => Point(etat, 10),
                "cv" => Point(etat, 11),
                "cw" => Point(etat, 12),
                "cc" => Point(etat, 13),
                "ca" => Point(etat, 14),
                "ci" => Point(etat, 15),
                "PL" => etat.Niveau,
                "SC" => etat.TypeServeur,
                _ => null,
            };
            if (actuel == null) return null;   // inconnu : laisse passer

            bool ok = op switch
            {
                '<' => actuel < v,
                '>' => actuel > v,
                '=' => actuel == v,
                '!' => actuel != v,
                _ => true,
            };
            if (ok) return null;
            return cle == "PL" ? MessageJeu.PasLeNiveau : MessageJeu.Caracteristiques;
        }

        private static long Point(EtatUsage etat, int caracteristique)
            => etat.Parchemins.TryGetValue(caracteristique, out int n) ? n : 0;
    }
}
