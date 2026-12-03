using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Astresang.Server.Reglages;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers;

internal static class Portails
{
    internal const long CaseSansPortail = 2048;
    internal const long ProjectionInterdite = 4096;
    internal const string SortProjete = "PST";
    internal const string PortailTraverse = "PT";
    internal const string UnPortailEstTraverse = "CPT";

    internal sealed record Trajet(Portail[] Marques)
    {
        internal Portail Entree => Marques[0];
        internal Portail Sortie => Marques[^1];

        internal int Bonus
        {
            get
            {
                if (!ReglagesServeur.Booleen(ReglagesPortails.BonusParTroncon))
                    return Entree.BonusBase + Entree.BonusParCase * MapGeometry.Distance(Entree.Case, Sortie.Case);
                int bonus = 0;
                for (int i = 1; i < Marques.Length; i++)
                {
                    var origine = Marques[i - 1];
                    bonus += origine.BonusBase + origine.BonusParCase * MapGeometry.Distance(origine.Case, Marques[i].Case);
                }
                return bonus;
            }
        }
    }

    private sealed record Projection(FightInstance Combat, Fighter Lanceur, Trajet Trajet);
    private static readonly AsyncLocal<Projection> projection = new();

    internal static IDisposable DansLaProjection(FightInstance combat, Fighter lanceur, Trajet trajet)
    {
        var avant = projection.Value;
        projection.Value = trajet == null ? null : new Projection(combat, lanceur, trajet);
        return new RetourProjection(avant);
    }

    private sealed class RetourProjection(Projection avant) : IDisposable
    {
        public void Dispose() => projection.Value = avant;
    }

    internal static Trajet ProjectionDe(FightInstance combat, Fighter lanceur)
        => projection.Value is { } p && p.Combat == combat && p.Lanceur == lanceur ? p.Trajet : null;

    internal static bool EstProjete(FightInstance combat, Fighter lanceur) => ProjectionDe(combat, lanceur) != null;

    internal static int Origine(FightInstance combat, Fighter lanceur, int repli)
        => ProjectionDe(combat, lanceur)?.Sortie.Case ?? repli;

    private static int Reglage(string cle) => (int)ReglagesServeur.Entier(cle);
    private static readonly ConcurrentDictionary<int, int> sortsDePassage = new();

    private static int SortDuNiveau(int niveau)
    {
        if (niveau <= 0) return 0;
        return sortsDePassage.GetOrAdd(niveau, id =>
        {
            try
            {
                using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connexion.Open();
                using var commande = connexion.CreateCommand();
                commande.CommandText = "SELECT SpellId FROM SpellLevels WHERE Id = $id;";
                commande.Parameters.AddWithValue("$id", id);
                return Convert.ToInt32(commande.ExecuteScalar());
            }
            catch (SqliteException ex)
            {
                Program.LogDebug($"[Combat] Niveau de Téléportail {id} illisible : {ex.Message}");
                return 0;
            }
        });
    }

    internal static bool EstEliotrope(Fighter f)
        => f.Buffs.TieneEstado(Reglage(ReglagesPortails.EtatPortail))
        || f.Buffs.TieneEstado(Reglage(ReglagesPortails.EtatErrance));

    internal static bool EstEtatDeVariante(int etat)
        => etat == Reglage(ReglagesPortails.EtatPortail) || etat == Reglage(ReglagesPortails.EtatErrance);

    internal static int Amplifier(FightInstance combat, Fighter lanceur, int points)
    {
        var trajet = ProjectionDe(combat, lanceur);
        return points > 0 && trajet != null && trajet.Entree.Equipe == lanceur.TeamId && EstEliotrope(lanceur)
            ? Majorer(points, trajet.Bonus) : points;
    }

    internal static int Majorer(int points, int bonus)
        => (int)Math.Clamp((long)points * (100L + bonus) / 100, 0, int.MaxValue);

    // An armed row already passed the R/r check when it found its bearer.
    internal static SpellEffect SansConditionDeProjection(SpellEffect effet)
    {
        var masque = (effet.TargetMask ?? "").Split(',');
        if (!masque.Any(m => m.Trim() is "R" or "r")) return effet;
        var armee = effet.Copia();
        armee.TargetMask = string.Join(",", masque.Where(m => m.Trim() is not ("R" or "r")));
        return armee;
    }

    internal static bool EstLibre(FightInstance combat, int cellule, Fighter ignore = null)
        => !combat.Todos.Any(f => f.IsAlive && !f.EstaCargado && f != ignore && f.CellId == cellule);

    internal static bool EstPraticable(FightInstance combat, int cellule)
        => MapGeometry.IsValid(cellule)
        && (MapManager.GetFightWalkable(combat.ArenaMapId)?.Contains(cellule) ?? true);

    internal static bool PeutPoser(FightInstance combat, int cellule, bool sousCombattant)
        => EstPraticable(combat, cellule)
        && (sousCombattant || EstLibre(combat, cellule))
        && !combat.Portails.Any(p => p.Case == cellule)
        && !combat.Glifos.Any(g => g.SeGastaAlDispararse && !g.Gastado && g.Cubre(cellule));

    /// <summary>
    /// Why a portal cannot be put on this cell, in words for the log; null when it can. The same tests
    /// as <see cref="PeutPoser"/>, one by one (D1b-233 : Errance refusée sous un combattant, sans un mot).
    /// </summary>
    internal static string PourquoiPasDePortail(FightInstance combat, int cellule, bool sousCombattant)
    {
        if (!EstPraticable(combat, cellule)) return "n'est pas praticable";
        if (!sousCombattant && !EstLibre(combat, cellule)) return "est occupée par un combattant";
        if (combat.Portails.Any(p => p.Case == cellule)) return "porte déjà un portail";
        if (combat.Glifos.Any(g => g.SeGastaAlDispararse && !g.Gastado && g.Cubre(cellule))) return "est sous un piège";
        return null;
    }

    internal static (Portail Pose, Portail Retire) Poser(FightInstance combat, Fighter lanceur,
                                                        int sort, int grade, SpellEffect effet, int cellule,
                                                        bool sousCombattant)
    {
        if (!PeutPoser(combat, cellule, sousCombattant)) return (null, null);
        var equipiers = combat.Portails.Where(p => p.Equipe == lanceur.TeamId).ToList();
        var retire = equipiers.Count >= Reglage(ReglagesPortails.Limite) ? equipiers[0] : null;
        if (retire != null) combat.Portails.Remove(retire);
        var pose = new Portail
        {
            Id = combat.NumeroDeMarque(), Proprietaire = lanceur.Id, Equipe = lanceur.TeamId,
            Case = cellule, Sort = sort, Grade = grade, SortDePassage = SortDuNiveau(effet.DiceSide),
            BonusBase = Math.Clamp(effet.Value, 0, 100),
            BonusParCase = Math.Clamp(effet.DiceNum, 0, 100),
            ExpireRonde = effet.Duration > 0 ? combat.RoundNumber + effet.Duration : 0,
        };
        combat.Portails.Add(pose);
        return (pose, retire);
    }

    internal static IReadOnlyList<Portail> Neutraliser(FightInstance combat, IEnumerable<int> cases, int duree)
    {
        var fermees = new List<Portail>();
        foreach (var portail in combat.Portails.Where(p => cases.Contains(p.Case)))
        {
            bool etaitOuvert = portail.Ouvert;
            portail.ToursDuProprietaireAvantReouverture =
                Math.Max(portail.ToursDuProprietaireAvantReouverture, duree < 0 ? int.MaxValue : Math.Max(1, duree));
            if (etaitOuvert) fermees.Add(portail);
        }
        return fermees;
    }

    internal static Trajet Chercher(FightInstance combat, Fighter usager, int cellule, bool verifierSortie = true)
    {
        if (combat.Portails.Count < 2) return null;
        var entree = combat.Portails.FirstOrDefault(p => p.Ouvert && p.Case == cellule);
        if (entree == null || combat.RoundNumber <= 1 && entree.Equipe != usager.TeamId && !usager.EsInvocado)
            return null;

        var reste = combat.Portails.Where(p => p.Ouvert && p.Equipe == entree.Equipe && p != entree).ToList();
        if (reste.Count == 0) return null;
        var marques = new List<Portail> { entree };
        while (reste.Count > 0)
        {
            int origine = marques[^1].Case;
            var proche = reste.OrderBy(p => MapGeometry.Distance(origine, p.Case))
                .ThenBy(p => AngleHoraire(origine, p.Case)).ThenBy(p => p.Id).First();
            marques.Add(proche);
            reste.Remove(proche);
        }
        var sortie = marques[^1];
        return !verifierSortie || SortieLibre(combat, sortie) ? new Trajet(marques.ToArray()) : null;
    }

    internal static bool SortieLibre(FightInstance combat, Portail sortie)
        => EstPraticable(combat, sortie.Case) && EstLibre(combat, sortie.Case);

    private static double AngleHoraire(int origine, int destination)
    {
        var (x, y) = MapGeometry.CellToPoint(origine);
        var (a, b) = MapGeometry.CellToPoint(destination);
        int dx = a - x, dy = b - y;
        double angle = Math.Atan2(dx + dy, dy - dx) * 180 / Math.PI;
        return (angle + 720 - Reglage(ReglagesPortails.Horaire)) % 360;
    }

    internal static int Projeter(int origine, Trajet trajet)
    {
        var (x, y) = MapGeometry.CellToPoint(origine);
        var (a, b) = MapGeometry.CellToPoint(trajet.Entree.Case);
        var (c, d) = MapGeometry.CellToPoint(trajet.Sortie.Case);
        return MapGeometry.PointToCell(c + a - x, d + b - y);
    }

    internal static void FermerApresPassage(FightInstance combat, Trajet trajet)
    {
        trajet.Entree.RouvreAuTour = combat.TurnSequence + 1;
        trajet.Sortie.RouvreAuTour = combat.TurnSequence + 1;
    }

    internal static int TronquerMarche(FightInstance combat, Fighter marcheur, List<int> chemin)
    {
        for (int i = 1; i < chemin.Count; i++)
        {
            if (Chercher(combat, marcheur, chemin[i]) != null)
            {
                chemin.RemoveRange(i + 1, chemin.Count - i - 1);
                break;
            }
        }
        return chemin.Count - 1;
    }
}
