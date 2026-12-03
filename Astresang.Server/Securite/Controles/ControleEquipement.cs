using System.Collections.Concurrent;
using Astresang.Server.Network;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Équiper. Le serveur ne contrôlait que le niveau : un chapeau entrait dans l'emplacement d'un
/// anneau, le même anneau se portait deux fois, les conditions de l'objet (« Force > 100 »…) étaient
/// ignorées, et l'on se changeait en plein combat. Les emplacements sont ceux mesurés dans
/// <c>EquipmentHandler</c> ; les types d'objet sont les <c>typeId</c> des plantillas (noms vérifiés
/// dans le client) ; la table emplacement → types est dans <c>ControleEquipement.Emplacements.cs</c>,
/// fabriquée depuis le client (étape D1b-136 : <c>possiblePositions</c> des super-types d'objet).
/// Un emplacement hors de 0-15 et le sac (63) ne sont pas jugés
/// sur le type : on ne refuse que ce qu'on sait faux.
/// </summary>
public static partial class ControleEquipement
{
    public const int Sac = 63;

    /// <summary>L'emplacement des compagnons (super-type 23 du client).</summary>
    public const int EmplacementCompagnon = 28;

    /// <summary>Emplacement → types d'objet qui y vont.</summary>
    private static readonly Dictionary<int, HashSet<int>> TypesParEmplacement = AvecLaPierreDAme(Construire());

    /// <summary>
    /// La table fabriquée s'arrête à 15 ; le client 3.6 met aussi les pierres d'âme (type 83) et les filets de capture
    /// (type 99), super-type 70, en position 31 (possiblePositions). Rien d'autre n'y va (étape D1b-233).
    /// </summary>
    private static Dictionary<int, HashSet<int>> AvecLaPierreDAme(Dictionary<int, HashSet<int>> table)
    {
        table[Managers.Equipment.SoulStoneSlot] = new() { 83, 99 };
        // Étape D1b-259 : les compagnons (type 169, super-type 23) vont en position 28 et nulle part ailleurs
        // (possiblePositions du client 3.6) ; avant, la position 28 n'était pas jugée.
        table[EmplacementCompagnon] = new() { 169 };
        return table;
    }

    private static bool Anneau(int p) => p == 2 || p == 4;
    private static bool Dofus(int p) => p >= 9 && p <= 14;

    public static Verdict Poser(int position, int typeObjet, int modele,
                                IEnumerable<(int Position, int Modele)> portes, bool enCombat)
    {
        if (enCombat) return Verdict.Non($"changement d'équipement (objet {modele}) pendant le combat");
        if (position == Sac) return Verdict.Oui;

        if (TypesParEmplacement.TryGetValue(position, out var types) && typeObjet > 0 && !types.Contains(typeObjet))
            return Verdict.Non($"objet {modele} de type {typeObjet} dans l'emplacement {position}");

        foreach (var (ou, quoi) in portes)
        {
            if (quoi != modele || ou == position) continue;
            if (Anneau(position) && Anneau(ou))
                return Verdict.Non($"deuxième anneau {modele} (déjà porté en {ou})");
            if (Dofus(position) && Dofus(ou))
                return Verdict.Non($"deuxième dofus ou trophée {modele} (déjà porté en {ou})");
        }
        return Verdict.Oui;
    }

    /// <summary>Refusé seulement si la condition est fausse ; ce que le serveur ne sait pas juger passe.</summary>
    public static Verdict Conditions(string? criteres, Criterion.Resolver resolveur)
        => Criterion.Evaluate(criteres ?? "", resolveur) == Answer.False
            ? Verdict.Non($"conditions de l'objet non remplies ({criteres})")
            : Verdict.Oui;

    // ─── Branchement ────────────────────────────────────────────────────────

    private static readonly ConcurrentDictionary<int, (int Type, string Criteres)> plantillas = new();

    /// <summary>Le contrôle branché dans <c>EquipmentHandler.MoveAsync</c>.</summary>
    public static bool Accepte(long uid, int position)
    {
        var objet = Managers.Equipment.ByUid(uid);
        if (objet == null) return false;   // pas à lui (D1b-134 : avant, accepté, et l'occupant partait au sac)

        var etat = SessionContext.State;
        var combat = Handlers.FightHandler.FightOf(etat.CharacterId);
        bool enCombat = combat != null && combat.State == World.Fights.FightState.Ongoing;

        var (type, criteres) = Plantilla(objet.Template);
        var portes = Managers.Equipment.All
            .Where(o => Managers.Equipment.IsWorn(o.Position) && o.Uid != uid)
            .Select(o => (o.Position, o.Template));

        string quoi = $"Équipement (objet {uid}, modèle {objet.Template})";
        if (!Triches.Juger(quoi, Poser(position, type, objet.Template, portes, enCombat))) return false;
        if (position == Sac || !Managers.Equipment.IsWorn(position)) return true;
        var autres = Managers.Equipment.All.Where(o => Managers.Equipment.IsWorn(o.Position) && o.Uid != uid)
            .Select(o => o.Template).ToList();
        return Triches.Juger(quoi, Conditions(criteres, Personnage(etat, Equipment.Bonuses(), null, autres, FaitsDeLaSession(etat))));
    }

    internal static bool EnsembleValide(SessionState etat, IReadOnlyDictionary<int, int>? points,
                                        IReadOnlyList<(Equipment.Item Objet, int Position)> ensemble)
    {
        var objets = ensemble.Select(x => x.Objet).ToArray();
        var faits = FaitsDeLaSession(etat);
        foreach (var (objet, position) in ensemble)
        {
            var (type, criteres) = Plantilla(objet.Template);
            var autres = ensemble.Where(x => x.Objet.Uid != objet.Uid).Select(x => (x.Position, x.Objet.Template));
            var final = Personnage(etat, Equipment.Bonuses(objets), points,
                ensemble.Where(x => x.Objet.Uid != objet.Uid).Select(x => x.Objet.Template).ToList(), faits);
            if (!Poser(position, type, objet.Template, autres, etat.IsInFight).Accepte
                || DatabaseManager.ItemLevelRequirement(objet.Template) > etat.CharacterLevel
                || !Conditions(criteres, final).Accepte) return false;
        }

        // Chaque nouvelle pièce doit pouvoir entrer avec les points de l'ensemble et les pièces déjà portées.
        // L'ordre des lignes sauvegardées n'impose pas l'ordre des dépendances.
        var dejaPortes = objets.Where(o => Equipment.IsWorn(o.Position)).ToList();
        var aPoser = objets.Where(o => !Equipment.IsWorn(o.Position)).ToList();
        while (aPoser.Count > 0)
        {
            var partiel = Personnage(etat, Equipment.Bonuses(dejaPortes), points,
                dejaPortes.Select(o => o.Template).ToList(), faits);
            int index = aPoser.FindIndex(o => Conditions(Plantilla(o.Template).Criteres, partiel).Accepte);
            if (index < 0) return false;
            dejaPortes.Add(aPoser[index]);
            aPoser.RemoveAt(index);
        }
        return true;
    }

    /// <summary>
    /// Ce que les conditions d'équipement demandent sur le personnage en dehors de ses caractéristiques
    /// (étape D1b-259). Séparé de la session pour les tests.
    /// </summary>
    internal sealed class Faits
    {
        public int Camp { get; init; }
        public int Sexe { get; init; }
        public string Nom { get; init; } = "";
        public long Kamas { get; init; }
        public long Carte { get; init; }
        public bool Staff { get; init; }
        public int PointsDeSucces { get; init; }
        public Func<int, int> NiveauMetier { get; init; } = _ => 0;
        public Func<int, int> Quantite { get; init; } = _ => 0;
        public Func<int, bool> QueteEnCours { get; init; } = _ => false;
        public Func<int, bool> QueteFinie { get; init; } = _ => false;
        public Func<int, bool> ObjectifFait { get; init; } = _ => false;
        public Func<int, bool> ObjectifOuvert { get; init; } = _ => false;
        public Func<int, bool> SuccesObtenu { get; init; } = _ => false;
    }

    /// <summary>Les mêmes faits, dans la langue des conditions de butin (quêtes, objets, métiers, succès, carte).</summary>
    private sealed class FaitsCommeButin : IFaitsDuButin
    {
        private readonly Faits _f;
        private readonly int _niveau;
        public FaitsCommeButin(Faits f, int niveau) { _f = f; _niveau = niveau; }
        public int Niveau => _niveau;
        public long Carte => _f.Carte;
        public int SousZone => 0;
        public bool MonstreBoss => false;
        public int Quantite(int objet) => _f.Quantite(objet);
        public bool QueteFinie(int quete) => _f.QueteFinie(quete);
        public bool QueteEnCours(int quete) => _f.QueteEnCours(quete);
        public bool ObjectifFait(int objectif) => _f.ObjectifFait(objectif);
        public bool ObjectifOuvert(int objectif) => _f.ObjectifOuvert(objectif);
        public bool SuccesObtenu(int succes) => _f.SuccesObtenu(succes);
        public int NiveauMetier(int metier) => _f.NiveauMetier(metier);
        public bool ArmeDeChasse => false;
    }

    private static Faits FaitsDeLaSession(SessionState e)
    {
        var quetes = e.Quests;
        var succes = e.Achievements;
        Dictionary<int, int>? sac = null;
        long compte = 0;
        try { compte = SessionContext.Current.AccountId; } catch (Exception) { }
        return new Faits
        {
            Camp = e.Alignement?.Camp ?? 0,
            Sexe = e.Sex,
            Nom = e.CharacterName ?? "",
            Kamas = e.Kamas,
            Carte = e.MapId,
            Staff = compte > 0 && Admin.StaffDuJeu.StaffEnJeu.EstStaff(compte),
            PointsDeSucces = succes?.Points ?? 0,
            NiveauMetier = e.JobLevel,
            Quantite = objet =>
            {
                sac ??= e.GetInventoryCopy().GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
                return sac.TryGetValue(objet, out int n) ? n : 0;
            },
            QueteEnCours = q => quetes?.Active(q) ?? false,
            QueteFinie = q => quetes?.Finished(q) ?? false,
            ObjectifFait = o => quetes?.ObjectiveDone(o) ?? false,
            ObjectifOuvert = o => quetes?.ObjectiveOpen(o) ?? false,
            SuccesObtenu = s => succes?.Has(s) ?? false,
        };
    }

    /// <summary>
    /// Les lettres que le serveur sait lire sur le personnage : niveau, classe, caractéristiques de base
    /// (minuscules) et totales avec l'équipement (majuscules). Le reste reste « inconnu ».
    /// Étape D1b-259, en plus (codes du client 3.6, table des critères relevée par D1b-135) :
    /// <list type="bullet">
    /// <item><c>CP</c>, <c>CM</c> : PA et PM totaux (base de naissance, 7e PA au niveau 100, plus l'équipement porté),
    /// comme les caractéristiques en majuscules ; « PA &lt; 12 » des objets qui empêchent les panoplies 12 PA.</item>
    /// <item><c>Pk</c> (BonusSetCriterion) : bonus de panoplie actifs, (pièces − 1) par panoplie portée à 2 pièces
    /// ou plus, l'objet posé non compté ; « Pk&lt;3 » des trophées.</item>
    /// <item><c>OS</c> (OnlySetCriterion, objets Ankarton) : tout le reste de ce qui est porté vient de cette panoplie (supposé).</item>
    /// <item><c>PZ</c> : abonné ; pas d'abonnement ici, tout le monde l'est (comme le butin).</item>
    /// <item><c>PJ</c> (SkillCriterion) : « PJ&gt;2,40 » = métier 2 au-delà du niveau 40 ; <c>Qa</c>, <c>Qf</c>, <c>Qo</c>,
    /// <c>PO</c>, <c>Pm</c>, <c>OA</c>, <c>Pj</c> : comme les conditions de butin.</item>
    /// <item><c>Ps</c> camp, <c>PS</c> sexe, <c>PN</c> nom, <c>PK</c> kamas, <c>Oa</c> points de succès.</item>
    /// <item><c>PX</c> (droits du compte, objets « MJ ») : faux pour un joueur ; pour le staff, inconnu (laisse passer).</item>
    /// </list>
    /// Restent inconnus (laissent passer) : <c>BI</c> (déclencheur d'Ankama inconnu), <c>Pa</c> (niveau d'alignement :
    /// aucun module ne le fait monter), <c>Sc</c>, <c>SG</c>, <c>Sd</c> (dates d'évènement), <c>PE</c>, <c>Pn</c>.
    /// </summary>
    private static Criterion.Resolver Personnage(SessionState e, IReadOnlyDictionary<int, long> bonus,
                                                  IReadOnlyDictionary<int, int>? points,
                                                  IReadOnlyCollection<int>? autresPortes = null, Faits? faits = null)
    {
        long Base(int carac, int actuel, int parchemins) => points == null ? actuel : points.GetValueOrDefault(carac) + parchemins;
        long force = Base(Carac.Strength, e.TotalStrength, e.ScrolledStrength);
        long vitalite = Base(Carac.Vitality, e.TotalVitality, e.ScrolledVitality);
        long sagesse = Base(Carac.Wisdom, e.TotalWisdom, e.ScrolledWisdom);
        long chance = Base(Carac.Chance, e.TotalChance, e.ScrolledChance);
        long agilite = Base(Carac.Agility, e.TotalAgility, e.ScrolledAgility);
        long intelligence = Base(Carac.Intelligence, e.TotalIntelligence, e.ScrolledIntelligence);
        return Lettres(e.CharacterLevel, e.Breed, force, vitalite, sagesse, chance, agilite, intelligence,
                       bonus, autresPortes ?? Array.Empty<int>(), faits);
    }

    /// <summary>Le résolveur lui-même, sans session (tests).</summary>
    internal static Criterion.Resolver Lettres(int niveau, int classe, long force, long vitalite, long sagesse,
                                                long chance, long agilite, long intelligence,
                                                IReadOnlyDictionary<int, long> bonus, IReadOnlyCollection<int> autresPortes,
                                                Faits? faits)
    {
        long Total(long baseCarac, int carac) => baseCarac + (bonus.TryGetValue(carac, out long b) ? b : 0);
        long pa = Handlers.StatsHandler.PlayerBaseAp + (niveau >= Handlers.StatsHandler.LevelForSeventhAp ? 1 : 0);
        long pm = Handlers.StatsHandler.PlayerBaseMp;

        return c =>
        {
            long? valeur = c.Code switch
            {
                "PL" => niveau,
                "PG" => classe,
                "cs" => force, "cv" => vitalite, "cw" => sagesse,
                "cc" => chance, "ca" => agilite, "ci" => intelligence,
                "CS" => Total(force, Carac.Strength), "CV" => Total(vitalite, Carac.Vitality),
                "CW" => Total(sagesse, Carac.Wisdom), "CC" => Total(chance, Carac.Chance),
                "CA" => Total(agilite, Carac.Agility), "CI" => Total(intelligence, Carac.Intelligence),
                "CP" => Total(pa, Carac.ActionPoints), "CM" => Total(pm, Carac.MovementPoints),
                "Pk" => ItemSets.ActiveBonusCount(autresPortes),
                _ => null,
            };
            if (valeur.HasValue) return Criterion.Compare(c.Operator, valeur.Value, c.Value);
            if (c.Code == "OS")
            {
                if (c.Operator != '=' || c.Args.Count != 1 || !int.TryParse(c.Args[0], out int panoplie)) return Answer.Unknown;
                return autresPortes.All(t => ItemSets.InSet(panoplie, t)) ? Answer.True : Answer.False;
            }
            if (faits == null) return Answer.Unknown;
            switch (c.Code)
            {
                case "Ps": return Criterion.Compare(c.Operator, faits.Camp, c.Value);
                case "PS": return Criterion.Compare(c.Operator, faits.Sexe, c.Value);
                case "PK": return Criterion.Compare(c.Operator, faits.Kamas, c.Value);
                case "Oa": return Criterion.Compare(c.Operator, faits.PointsDeSucces, c.Value);
                case "PX": return faits.Staff ? Answer.Unknown : Answer.False;
                case "PN":
                {
                    if (c.Args.Count != 1) return Answer.Unknown;
                    bool meme = string.Equals(faits.Nom, c.Args[0], StringComparison.OrdinalIgnoreCase);
                    return c.Operator switch
                    {
                        '=' or '~' => meme ? Answer.True : Answer.False,
                        '!' => meme ? Answer.False : Answer.True,
                        _ => Answer.Unknown,
                    };
                }
                case "PJ" when c.Args.Count == 2:
                    return int.TryParse(c.Args[0], out int metier) && int.TryParse(c.Args[1], out int seuil)
                        ? Criterion.Compare(c.Operator, faits.NiveauMetier(metier), seuil)
                        : Answer.Unknown;
                case "PZ": case "PJ": case "Pj": case "PO": case "Pm":
                case "Qa": case "Qs": case "Qf": case "Qc": case "Qo": case "OA":
                    return ConditionsDuButin.Repondre(c, new FaitsCommeButin(faits, niveau));
                default: return Answer.Unknown;
            }
        };
    }

    private static (int Type, string Criteres) Plantilla(int modele)
    {
        if (plantillas.TryGetValue(modele, out var connue)) return connue;

        var lue = (Type: 0, Criteres: "");
        try
        {
            using var connexion = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            using var commande = connexion.CreateCommand();
            commande.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id;";
            commande.Parameters.AddWithValue("$id", modele);
            if (commande.ExecuteScalar() is string data && data.Length > 0)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(data);
                var racine = doc.RootElement;
                int type = racine.TryGetProperty("typeId", out var t) && t.TryGetInt32(out int ti) ? ti : 0;
                string cr = racine.TryGetProperty("criterions", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String
                    ? c.GetString() ?? "" : "";
                lue = (type, cr);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Triche] Modèle {modele} illisible : {ex.Message}");
        }

        plantillas[modele] = lue;
        return lue;
    }
}
