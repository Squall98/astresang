// Étape D1b-289 : les compagnons entrent en combat.
//
// Le compagnon équipé (emplacement 28, objet de type 169 dont l'effet 1161 donne l'id du compagnon) entre dans un
// combat contre des monstres, du côté de son maître, avec les caractéristiques de son niveau (celui du maître) et
// ses sorts au grade de ce niveau, lus dans les tables companions, companioncharacteristics et companionspells du
// client 3.6.10.11 (DonneesCompagnons.Table.cs, fabriqué). Son tour est joué par son maître (barre de sorts jyy et
// « à toi » jyj, comme un monstre piloté) ; maître absent, l'IA des monstres le joue.
//
// Journal : « [Compagnons] Compagnon <id> (<combattant>) rejoint le combat #<n> avec <maître> … ».
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Compagnons;

/// <summary>Un sort du compagnon et ses grades : « grade,niveau;grade,niveau… » (ex. « 1,30;2,100;3,160 »).</summary>
internal sealed record SortDuCompagnon(int Sort, string GradeParNiveau);

/// <summary>
/// Une caractéristique et sa progression : chaque palier (niveau plafond, gain par niveau) ajoute son gain pour chaque
/// niveau jusqu'à son plafond. Le premier palier (1, x) donne x au niveau 1. Vérifié sur les nombres ronds du client :
/// PA 6 + 199 × 0,0302 = 12 au niveau 200, PM 3 + 179 × 0,0168 = 6 dès le 180, résistances 5 + 199 × 0,0754 = 20.
/// </summary>
internal sealed record CaracDuCompagnon(int Carac, (int Plafond, float Gain)[] Paliers);

internal sealed record CompagnonDuClient(int Id, int NomId, string Aspect, int Os, int SortDeDepart,
                                         SortDuCompagnon[] Sorts, CaracDuCompagnon[] Caracs);

public static class Compagnons
{
    /// <summary>L'emplacement des compagnons dans l'équipement.</summary>
    public const int Emplacement = 28;

    // Compteurs (critères de succès branchés plus tard, D1b-297).
    private static int _entres, _toursJoues;
    public static int Entres => _entres;
    public static int ToursJoues => _toursJoues;

    private static readonly Dictionary<int, CompagnonDuClient> ParId =
        DonneesCompagnons.Table.ToDictionary(c => c.Id);
    private static readonly Dictionary<int, int> ParObjet =
        DonneesCompagnons.Objets.ToDictionary(o => o.Objet, o => o.Compagnon);

    public static int Nombre => ParId.Count;
    public static bool Existe(int compagnon) => ParId.ContainsKey(compagnon);

    /// <summary>Le compagnon que donne un objet (effet 1161), ou 0.</summary>
    public static int DeLObjet(int objet) => ParObjet.TryGetValue(objet, out int c) ? c : 0;

    /// <summary>La valeur d'une caractéristique au niveau donné (arrondie vers le bas), 0 si le compagnon ne l'a pas.</summary>
    public static int Valeur(int compagnon, int carac, int niveau)
    {
        if (!ParId.TryGetValue(compagnon, out var c)) return 0;
        var ligne = c.Caracs.FirstOrDefault(x => x.Carac == carac);
        return ligne == null ? 0 : Calculer(ligne.Paliers, niveau);
    }

    internal static int Calculer((int Plafond, float Gain)[] paliers, int niveau)
    {
        double total = 0;
        int avant = 0;
        foreach (var (plafond, gain) in paliers)
        {
            int n = Math.Min(niveau, plafond) - avant;
            if (n > 0) total += n * (double)gain;
            avant = Math.Max(avant, plafond);
        }
        return (int)Math.Floor(total + 1e-4);
    }

    /// <summary>Le grade d'un sort au niveau donné : le plus haut dont le niveau est atteint ; 1 en dessous du premier.</summary>
    public static int Grade(string gradeParNiveau, int niveau)
    {
        int grade = 1;
        foreach (var paire in (gradeParNiveau ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = paire.Split(',');
            if (p.Length == 2 && int.TryParse(p[0], out int g) && int.TryParse(p[1], out int n) && niveau >= n)
                grade = Math.Max(grade, g);
        }
        return grade;
    }

    /// <summary>Les sorts du compagnon à leur grade pour ce niveau.</summary>
    public static IReadOnlyList<(int Spell, int Grade)> Sorts(int compagnon, int niveau)
        => ParId.TryGetValue(compagnon, out var c)
            ? c.Sorts.Select(s => (s.Sort, Grade(s.GradeParNiveau, niveau))).ToList()
            : new List<(int, int)>();

    public static string Aspect(int compagnon) => ParId.TryGetValue(compagnon, out var c) ? c.Aspect : "";
    /// <summary>L'échelle d'un aspect « {os|||échelle} » (110 pour les compagnons), 0 si absente.</summary>
    public static int Echelle(string aspect)
    {
        var parts = (aspect ?? "").Trim('{', '}').Split('|');
        return parts.Length >= 4 && int.TryParse(parts[3].Split(',')[0], out int e) ? e : 0;
    }

    public static int SortDeDepart(int compagnon) => ParId.TryGetValue(compagnon, out var c) ? c.SortDeDepart : 0;
    public static int NomId(int compagnon) => ParId.TryGetValue(compagnon, out var c) ? c.NomId : 0;

    /// <summary>
    /// Le combattant du compagnon, sans réseau ni base (testé). Il joue du côté de son maître, au niveau de son maître ;
    /// c'est un « monstre » pour le moteur (IA si le maître n'est pas là), piloté par le maître.
    /// </summary>
    public static Fighter? Construire(int compagnon, Fighter maitre, long id)
    {
        if (!ParId.ContainsKey(compagnon) || maitre == null) return null;
        int niveau = Math.Clamp(maitre.Level, 1, 200);
        int V(int carac) => Valeur(compagnon, carac, niveau);

        var sorts = Sorts(compagnon, niveau);
        var f = new Fighter
        {
            Id = id,
            Name = $"Compagnon_{compagnon}",
            TeamId = maitre.TeamId,
            IsMonster = true,
            Level = niveau,
            MaxHP = Math.Max(1, V(0) + V(11)),
            Vitality = V(11),
            MaxAP = V(1),
            MaxMP = V(23),
            // Supposé : l'initiative de son maître (aucune caractéristique d'initiative dans la table) ; à égalité il
            // passe après lui.
            Initiative = maitre.Initiative,
            Strength = V(10),
            Chance = V(13),
            Agility = V(14),
            Intelligence = V(15),
            Power = V(25),
            FlatDamage = V(16),
            Range = V(19),
            EarthResPct = V(33),
            FireResPct = V(34),
            WaterResPct = V(35),
            AirResPct = V(36),
            NeutralResPct = V(37),
            MaitreCompagnon = maitre.Id,
            CompagnonId = compagnon,
            SpellIds = sorts.Select(s => s.Spell).ToList(),
            SpellGrades = sorts.ToDictionary(s => s.Spell, s => s.Grade),
            HechizosDeInvocado = sorts,
        };
        f.CurrentHP = f.MaxHP;
        f.CurrentAP = f.MaxAP;
        f.CurrentMP = f.MaxMP;
        f.Otras[Fighter.CaracteristicaDeErosion] = Fighter.ErosionBase;
        // Le reste de la fiche : esquives (27, 28), fuite et tacle (78, 79), retraits (82, 83), poussée (84),
        // invocations (26), prospection (48)… tel que la table le donne.
        foreach (var carac in ParId[compagnon].Caracs.Select(c => c.Carac))
        {
            if (carac is 0 or 1 or 23 or 10 or 11 or 13 or 14 or 15 or 16 or 19 or 25 or 33 or 34 or 35 or 36 or 37) continue;
            f.Otras[carac] = V(carac);
        }
        return f;
    }

    /// <summary>Le compagnon porté par ce personnage (emplacement 28), ou 0. Lit la base.</summary>
    public static int Porte(long personnage)
    {
        if (personnage <= 0) return 0;
        try
        {
            using var cnx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
            cnx.Open();
            var cmd = cnx.CreateCommand();
            cmd.CommandText = "SELECT Gid FROM CharacterItems WHERE CharacterId = $id AND Position = $p;";
            cmd.Parameters.AddWithValue("$id", personnage);
            cmd.Parameters.AddWithValue("$p", Emplacement);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int c = DeLObjet(r.GetInt32(0));
                if (c != 0) return c;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Compagnons] Impossible de lire le compagnon de {personnage} : {ex.Message}");
        }
        return 0;
    }

    /// <summary>
    /// Fait entrer les compagnons des personnes du camp bleu (combat contre des monstres). Appelé une fois, après les
    /// monstres (les ids négatifs des monstres sont posés dans l'ordre : le compagnon prend l'id libre suivant).
    /// <paramref name="porte"/> et <paramref name="placer"/> sont donnés par le combat (tests sans base).
    /// Un combat où les compagnons sont interdits (D1b-290) : chacun est refusé et noté au journal.
    /// </summary>
    public static List<Fighter> FaireEntrer(FightInstance fight, Func<long, int> porte, Action<Fighter> placer)
    {
        var entres = new List<Fighter>();
        if (!Allume()) return entres;
        foreach (var maitre in fight.Azul.Where(f => !f.IsMonster && !f.EsInvocado).ToList())
        {
            var f = FaireEntrerUn(fight, maitre, porte, placer);
            if (f != null) entres.Add(f);
        }
        return entres;
    }

    /// <summary>
    /// D1b-290 : le compagnon d'une seule personne, qui entre dans un combat déjà en placement (épée sur la carte,
    /// RejoindreCombat) ou au début. Null s'il n'en a pas, s'il est déjà là, ou s'il est refusé (noté au journal).
    /// </summary>
    public static Fighter? FaireEntrerUn(FightInstance fight, Fighter maitre, Func<long, int> porte, Action<Fighter> placer)
    {
        if (!Allume() || maitre == null || maitre.IsMonster || maitre.TeamId != FightInstance.Azules) return null;
        int compagnon = porte(maitre.Id);
        if (compagnon == 0) return null;
        if (fight.Azul.Any(f => f.MaitreCompagnon == maitre.Id)) return null;
        string? raison = RaisonDuRefus(fight.Reglas, fight.RoleplayMapId);
        if (raison != null)
        {
            Refuser(fight, maitre, compagnon, raison);
            return null;
        }
        var f = Construire(compagnon, maitre, fight.SiguienteIdDeInvocado());
        if (f == null) return null;
        placer(f);
        Interlocked.Increment(ref _entres);
        Console.WriteLine($"[Compagnons] Compagnon {compagnon} ({f.Id}) rejoint le combat #{fight.FightId} avec " +
                          $"{maitre.Name} ({maitre.Id}) : niveau {f.Level}, {f.MaxHP} PV, {f.MaxAP} PA, {f.MaxMP} PM, " +
                          $"{f.SpellIds.Count} sorts, case {f.CellId}.");
        return f;
    }

    // ─── D1b-290 : interdits ─────────────────────────────────────────────────────────────────────────

    private static int _refuses, _tombes, _coups;
    public static int Refuses => _refuses;
    public static int Tombes => _tombes;
    public static int Coups => _coups;

    /// <summary>Remplace la liste des cartes interdites dans les tests ; null : le réglage.</summary>
    internal static Func<long, bool>? CartesInterditesPourTests { get; set; }

    /// <summary>
    /// Pourquoi un compagnon n'entre pas dans ce combat, ou null s'il y entre. Seulement contre des monstres (combat
    /// ordinaire, donjon, arène des âmes, kanojedo) : ni JcJ (défi, agression d'alignement), ni Kolizéum, ni attaque de
    /// percepteur, comme sur l'officiel ; ni sur une carte du réglage « compagnons.cartes_interdites ».
    /// </summary>
    public static string? RaisonDuRefus(FightRules regles, long carte)
    {
        if (regles == FightRules.Koliseo) return "Kolizéum";
        if (regles == FightRules.Percepteur) return "attaque de percepteur";
        if (regles != FightRules.ContraMonstruos && regles != FightRules.AreneDAmes && regles != FightRules.Entrenamiento)
            return $"combat entre joueurs ({regles?.Nombre ?? "?"})";
        return CarteInterdite(carte) ? $"carte {carte} interdite aux compagnons" : null;
    }

    internal static bool CarteInterdite(long carte)
    {
        if (CartesInterditesPourTests != null) return CartesInterditesPourTests(carte);
        string liste;
        try { liste = Reglages.ReglagesServeur.Valeur(ReglagesCompagnons.CartesInterdites) ?? ""; }
        catch (Exception) { return false; }
        foreach (var morceau in liste.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (long.TryParse(morceau, out long id) && id == carte) return true;
        return false;
    }

    /// <summary>
    /// D1b-290 : un combat où les compagnons n'entrent jamais (JcJ, Kolizéum, percepteur) : chaque personne qui en porte
    /// un est notée « refusé ». Rend le nombre de refus.
    /// </summary>
    public static int RefuserDansLeCombat(FightInstance fight, Func<long, int> porte)
    {
        if (!Allume()) return 0;
        string? raison = RaisonDuRefus(fight.Reglas, fight.RoleplayMapId);
        if (raison == null) return 0;
        int n = 0;
        foreach (var personne in fight.Azul.Concat(fight.Rojo).Where(f => !f.IsMonster && !f.EsInvocado).ToList())
        {
            int compagnon = porte(personne.Id);
            if (compagnon == 0) continue;
            Refuser(fight, personne, compagnon, raison);
            n++;
        }
        return n;
    }

    private static void Refuser(FightInstance fight, Fighter maitre, int compagnon, string raison)
    {
        Interlocked.Increment(ref _refuses);
        Console.WriteLine($"[Compagnons] Compagnon {compagnon} de {maitre.Name} ({maitre.Id}) refusé dans le combat " +
                          $"#{fight.FightId} : {raison} ; il reste hors du combat.");
    }

    // ─── D1b-290 : mort et récompenses ───────────────────────────────────────────────────────────────

    /// <summary>Ce compagnon tombe avec ce combattant (son maître), qui meurt ou abandonne.</summary>
    public static bool TombeAvec(Fighter compagnon, Fighter maitre)
    {
        if (compagnon == null || maitre == null || !compagnon.EsCompagnon || compagnon.MaitreCompagnon != maitre.Id) return false;
        try { return Reglages.ReglagesServeur.Booleen(ReglagesCompagnons.MeurtAvecSonMaitre); }
        catch (Exception) { return true; }
    }

    public static void Tombe(FightInstance fight, Fighter compagnon, Fighter maitre)
    {
        Interlocked.Increment(ref _tombes);
        Console.WriteLine($"[Compagnons] Compagnon {compagnon.CompagnonId} ({compagnon.Id}) tombe avec son maître " +
                          $"{maitre.Name} ({maitre.Id}) : combat #{fight.FightId}.");
    }

    /// <summary>Un coup porté par un compagnon (journal et compteur ; le maître le voit dans son combat).</summary>
    public static void Coup(FightInstance fight, Fighter compagnon, Fighter? victime, int cuanto, int hechizo)
    {
        Interlocked.Increment(ref _coups);
        Console.WriteLine($"[Compagnons] Compagnon {compagnon.CompagnonId} ({compagnon.Id}) inflige {cuanto} dommages " +
                          $"à {victime?.Name ?? "?"} ({victime?.Id}) avec le sort {hechizo} : combat #{fight.FightId}.");
    }

    /// <summary>
    /// Le gain d'une personne qui avait un compagnon : il est tout à elle (le compagnon n'est pas une personne : ni XP, ni
    /// kamas, ni butin, et il ne compte pas dans le partage de l'XP du groupe, FightHandler.ParteDeXp).
    /// </summary>
    public static void GainDuMaitre(FightInstance fight, long personnage, long experiencia, long kamas)
    {
        var compagnon = fight.Azul.FirstOrDefault(f => f.MaitreCompagnon == personnage && f.EsCompagnon);
        if (compagnon == null) return;
        Console.WriteLine($"[Compagnons] Fin du combat #{fight.FightId} : {experiencia} XP et {kamas} kamas pour " +
                          $"{personnage} seul ; son compagnon {compagnon.CompagnonId} ({compagnon.Id}) ne reçoit rien.");
    }

    /// <summary>Note qu'un compagnon commence son tour, joué par son maître (ou l'IA).</summary>
    public static void TourCommence(FightInstance fight, Fighter compagnon, bool parLeMaitre)
    {
        Interlocked.Increment(ref _toursJoues);
        Console.WriteLine($"[Compagnons] Compagnon {compagnon.CompagnonId} ({compagnon.Id}) joue son tour " +
                          $"(combat #{fight.FightId}, {(parLeMaitre ? $"piloté par {compagnon.MaitreCompagnon}" : "par l'IA, maître absent")}).");
    }

    /// <summary>Interrupteur « compagnons.combat » (oui par défaut).</summary>
    private static bool Allume()
    {
        try { return Reglages.ReglagesServeur.Booleen(ReglagesCompagnons.Combat); }
        catch (Exception) { return true; }
    }
}
