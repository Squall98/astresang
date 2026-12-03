using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>
    /// Ce que font les altérations (étape D1b-286) : les caractéristiques en combat, l'XP, le butin et l'XP des métiers.
    /// </summary>
    /// <remarks>
    /// <para><b>Caractéristiques</b> (étape D1b-287) : sur la fiche du personnage hors combat, avec celles de
    /// l'équipement (<c>StatsHandler.GetEquipBonus</c> et le kub), donc aussi sur le combattant que le combat
    /// fabrique ; au début d'un combat contre des joueurs (défi, Kolizéum, agression), elles lui sont reprises
    /// (<c>FightEvents.Empieza</c>). La caractéristique et le signe d'un effet viennent de la table Effects du
    /// client, comme pour l'équipement. (D1b-286 les posait au combattant au début d'un combat contre des
    /// monstres : sagesse, prospection, soins, pods… ne servaient pas.)</para>
    /// <para><b>Gains</b> : une source du registre des taux, couche « Personnel » (plafonnée avec les autres bonus) :
    /// 2867 « Expérience x#3% (#1 minutes) », 3797 « Butin x#3% (#1 minutes) », 2869 « XP du métier #2 x#3% ».
    /// La valeur (#3) est un multiplicateur en pour cent (étape D1b-287) : l'oracle de savoir (859, « x150 % ») donne
    /// +50 % d'XP sur l'officiel ; donc bonus = valeur − 100 (x200 % = +100 %). Sous 100 (la compensation 630 « x50 % »,
    /// les XP de métier 626) : pris comme +valeur % (supposé, une compensation n'est pas un malus). Pendant #1 minutes
    /// après la pose (0 : toute la durée). Un défi ne paie aucun gain : rien à couper.</para>
    /// </remarks>
    internal static class EffetsAlterations
    {
        internal const string NomSource = "alterations";
        internal const int EffetXp = 2867, EffetButin = 3797, EffetXpMetier = 2869;

        /// <summary>La caractéristique et le signe d'un effet (la table Effects) ; les tests en donnent une autre.</summary>
        internal static Func<int, (int Characteristic, int Sign)> Meta = DatabaseManager.EffectMeta;

        /// <summary>La source des taux : le bonus en pour cent de ce personnage pour ce gain.</summary>
        internal static SourceTaux Source() => new(NomSource, CoucheTaux.Personnel, (gain, c) => Bonus(gain, c.Personnage, c.Metier));

        internal static decimal Bonus(GainTaux gain, long personnage, int metier)
        {
            if (personnage <= 0) return 0m;
            int effet = gain switch { GainTaux.Xp => EffetXp, GainTaux.Butin => EffetButin, GainTaux.XpMetier => EffetXpMetier, _ => 0 };
            if (effet == 0) return 0m;
            long maintenant = ServiceAlterations.Maintenant;
            decimal total = 0m;
            foreach (var a in ServiceAlterations.AvecEffets(personnage))
            {
                var fiche = CatalogueAlterations.De(a.Alteration);
                if (fiche == null) continue;
                foreach (var e in fiche.Effets)
                {
                    if (e.Effet != effet) continue;
                    if (effet == EffetXpMetier && metier != 0 && e.Faces != 0 && e.Faces != metier) continue;
                    if (e.Des > 0 && maintenant > a.Debut + e.Des * 60_000L) continue;   // la part limitée dans le temps
                    total += BonusDeLaValeur(e.Valeur);
                }
            }
            return total;
        }

        /// <summary>« x150 % » = +50 % ; sous 100, +valeur % (supposé, voir la remarque de la classe).</summary>
        internal static decimal BonusDeLaValeur(int valeur) => valeur > 100 ? valeur - 100 : valeur == 100 ? 0 : valeur;

        /// <summary>
        /// Ce que les altérations du personnage ajoutent à une caractéristique de sa fiche (hors combat, et donc au
        /// combattant que le combat fabrique depuis la fiche). Rien pour le malus des sanctions ni si elles sont coupées.
        /// </summary>
        internal static int PourLaFiche(long personnage, int caracteristique)
        {
            if (personnage <= 0) return 0;
            try
            {
                return Caracteristiques(ServiceAlterations.AvecEffets(personnage)).GetValueOrDefault(caracteristique);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alterations] Fiche du personnage {personnage} : {ex.Message}");
                return 0;
            }
        }

        /// <summary>Si une altération touche à la fiche (une caractéristique) : il faut la renvoyer au joueur.</summary>
        internal static bool ToucheLaFiche(int alteration)
        {
            var fiche = CatalogueAlterations.De(alteration);
            if (fiche == null) return false;
            foreach (var e in fiche.Effets)
            {
                if (CatalogueAlterations.EstUneDuree(e.Effet)) continue;
                var (car, signe) = Meta(e.Effet);
                if (car > 0 && signe != 0) return true;
            }
            return false;
        }

        /// <summary>Le montant d'un effet de caractéristique : la valeur, sinon le premier dé (le client met 50 en dé).</summary>
        internal static int Montant(EffetAlteration e) => e.Valeur != 0 ? e.Valeur : e.Des != 0 ? e.Des : e.Faces;

        /// <summary>Ce que les altérations ajoutent à chaque caractéristique (id de caractéristique → somme signée).</summary>
        internal static Dictionary<int, int> Caracteristiques(IEnumerable<AlterationPosee> alterations)
        {
            var d = new Dictionary<int, int>();
            foreach (var a in alterations)
            {
                var fiche = CatalogueAlterations.De(a.Alteration);
                if (fiche == null) continue;
                foreach (var e in fiche.Effets)
                {
                    if (CatalogueAlterations.EstUneDuree(e.Effet)) continue;
                    var (car, signe) = Meta(e.Effet);
                    if (car <= 0 || signe == 0) continue;
                    d[car] = d.GetValueOrDefault(car) + Montant(e) * signe;
                }
            }
            return d;
        }

        /// <summary>Les caractéristiques que le combattant sait porter ; les autres (sagesse, prospection, soins, fuite…) non.</summary>
        internal static bool Appliquer(Fighter f, int caracteristique, int v)
        {
            switch (caracteristique)
            {
                case 1: f.MaxAP += v; f.CurrentAP += v; break;
                case 23: f.MaxMP += v; f.CurrentMP += v; break;
                case 19: f.Range += v; break;
                case 10: f.Strength += v; break;
                case 15: f.Intelligence += v; break;
                case 13: f.Chance += v; break;
                case 14: f.Agility += v; break;
                case 11: f.Vitality += v; f.MaxHP += v; f.CurrentHP = Math.Max(1, f.CurrentHP + v); break;
                case 25: f.Power += v; break;
                case 18: f.CriticalBonus += v; break;
                case 16: f.FlatDamage += v; break;
                case 86: f.CriticalDamage += v; break;
                case 88: f.EarthDamage += v; break;
                case 89: f.FireDamage += v; break;
                case 90: f.WaterDamage += v; break;
                case 91: f.AirDamage += v; break;
                case 92: f.NeutralDamage += v; break;
                case 33: f.EarthResPct += v; break;
                case 34: f.FireResPct += v; break;
                case 35: f.WaterResPct += v; break;
                case 36: f.AirResPct += v; break;
                case 37: f.NeutralResPct += v; break;
                case 44: f.Initiative += v; break;
                case 84: f.PushDamage += v; break;
                default: return false;
            }
            return true;
        }

        /// <summary>Les joueurs d'un combat (ni monstre, ni invocation, ni illusion).</summary>
        internal static IEnumerable<Fighter> Joueurs(FightInstance combat)
            => combat.Todos.Where(EstJoueur);

        /// <summary>Un combat contre des joueurs : défi, Kolizéum, ou des joueurs dans les deux camps (agression, percepteur défendu).</summary>
        internal static bool ContreDesJoueurs(FightInstance combat)
            => !combat.Reglas.EnfrenteHayMonstruos
               || (combat.Azul.Any(EstJoueur) && combat.Rojo.Any(EstJoueur));

        private static bool EstJoueur(Fighter f) => !f.IsMonster && !f.EsInvocado && !f.EsIlusion && f.Id > 0;

        /// <summary>
        /// Début d'un combat contre des joueurs : les caractéristiques des altérations sont reprises au combattant
        /// (il les a reçues de sa fiche). Contre des monstres, rien à faire : il les a déjà.
        /// </summary>
        internal static void AuDebut(FightInstance combat)
        {
            if (!ContreDesJoueurs(combat) || !ServiceAlterations.Actif) return;
            foreach (var f in Joueurs(combat).ToList())
            {
                var cars = Caracteristiques(ServiceAlterations.AvecEffets(f.Id));
                var reprises = new List<string>();
                foreach (var (car, v) in cars)
                {
                    if (v == 0 || !Appliquer(f, car, -v)) continue;
                    if (car is 10 or 13 or 14 or 15) f.Initiative -= v;   // la fiche les compte aussi dans l'initiative
                    reprises.Add($"{car}:{-v:+#;-#}");
                }
                if (reprises.Count > 0)
                    Console.WriteLine($"[Alterations] Combat {combat.FightId} contre des joueurs, personnage {f.Id} : caractéristiques reprises {string.Join(", ", reprises)}.");
            }
        }

        /// <summary>Fin d'un combat contre des monstres : le décompte des combats, victoires et défaites.</summary>
        internal static void AuFin(FightInstance combat, bool azulGana)
        {
            if (ContreDesJoueurs(combat)) return;
            foreach (var f in Joueurs(combat).ToList())
            {
                bool gagne = f.TeamId == FightInstance.Rojos ? !azulGana : azulGana;
                ServiceAlterations.FinDeCombat(f.Id, gagne);
            }
        }
    }
}
