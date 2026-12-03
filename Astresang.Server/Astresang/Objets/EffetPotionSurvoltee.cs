using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Effet d'usage 2865 « +#1 Point d'expérience » (étape D1b-162, G4 : potions d'XP).
    /// </summary>
    /// <remarks>
    /// Potions d'expérience survoltées (34347 à 34351) : (2865, 0, N, 0), et le client dit « Cette potion vous
    /// donnera l'expérience nécessaire pour passer du niveau 1 au niveau N ». Elles donnent donc l'expérience
    /// du niveau N de la table du client (character_xp.json), par le même chemin que l'effet 605 (plafond du
    /// niveau maximum compris).
    ///
    /// Tempotions : le modèle ne fournit aucun montant (2865, 0, 0, 0). Le réglage d'Astresang
    /// est à zéro par défaut, ce qui garde la potion dans le sac.
    /// </remarks>
    internal sealed class EffetPotionSurvoltee : IDeclareEffetsUsage
    {
        public const int PointsExperience = 2865;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(PointsExperience, "donne de l'expérience (survoltée ou tempotion)",
                (e, etat, t) => PrevoirPotion(e, ExperienceTable.IsLoaded ? ExperienceTable.LevelFloor : null,
                                              etat.Niveau, NiveauMaximum(), () => ReglagesServeur.Entier(ReglagesTempotions.Xp)),
                Appliquer) { RetireLuiMeme = true };
        }

        internal static Prevision PrevoirPotion(Equipment.ItemEffect effet, Func<int, long>? plancher,
                                                 int niveauPerso, int niveauMax, Func<long> xpTempotion)
        {
            if (effet.DiceNum != 0 || effet.DiceSide != 0 || effet.Value != 0)
                return Prevoir((int)effet.DiceSide, plancher, niveauPerso, niveauMax);

            if (plancher == null || niveauPerso >= niveauMax) return Prevision.Rien(MessageJeu.PasLesConditions);
            long xp = xpTempotion();
            return xp > 0 ? new Prevision(xp) : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        /// <summary>
        /// L'expérience du niveau 1 au niveau <paramref name="niveau"/> ; sans niveau ni table : rien. Un personnage
        /// déjà au niveau maximum n'en gagnerait aucune : la potion reste dans le sac (choix prudent D1b-162 :
        /// rien n'est perdu ; QUESTIONS.md).
        /// </summary>
        internal static Prevision Prevoir(int niveau, Func<int, long>? plancher, int niveauPerso = 1, int niveauMax = int.MaxValue)
        {
            if (niveau <= 1 || plancher == null) return Prevision.Rien(MessageJeu.PasLesConditions);
            if (niveauPerso >= niveauMax) return Prevision.Rien(MessageJeu.PasLesConditions);
            long xp = plancher(niveau) - plancher(1);
            return xp > 0 ? new Prevision(xp) : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        private static int NiveauMaximum()
        {
            try { return Experiencia.NiveauMaximum; }   // D1b-211 (n° 12)
            catch { return int.MaxValue; }
        }

        /// <summary>
        /// Relecture D1b-184, point 3 : le gain est calculé, puis la potion retirée et l'expérience écrites dans une
        /// seule transaction (<see cref="DatabaseManager.ConsommerPourExperience(long, long, int, long, int, int, long)"/>) ;
        /// la session et l'annonce du niveau suivent seulement une fois la transaction validée. Si elle échoue, la
        /// potion reste et rien n'est gagné.
        /// </summary>
        private static async Task Appliquer(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Stream == null) return;
            var etat = SessionContext.State;
            int avant = etat.CharacterLevel;
            var gain = Experiencia.Calculer(etat, n);
            if (c.RetraitDiffere is { } retrait)
            {
                long vie = gain.Niveau > avant ? 0 : VieJoueur.Manquante();
                if (!DatabaseManager.ConsommerPourExperience(retrait.Personnage, retrait.Uid, retrait.Quantite,
                                                             gain.Experience, gain.Niveau, gain.Points, vie))
                {
                    Console.WriteLine($"[Objets] Potion survoltée {c.Objet.Template} : retrait et expérience non écrits, la potion reste.");
                    return;
                }
                c.Retire = true;
            }
            Experiencia.Appliquer(etat, gain);
            if (gain.Niveau > avant) await Experiencia.AnnoncerNiveauAsync(c.Stream, gain.Niveau);
            long gagne = gain.Quantite;
            c.FicheChangee = true;
            if (gagne > 0) c.Messages.Add(MessageJeu.XpGagnee(gagne));
            Console.WriteLine($"[Objets] Potion d'expérience {c.Objet.Template} : {n} d'expérience prévue, {gagne} gagnée.");
        }
    }

    internal sealed class ReglagesTempotions : IDeclareReglages
    {
        internal const string Xp = "objets.tempotion_xp";
        internal const long XpParDefaut = 0;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Xp, ReglagesLecture.Module,
                "Expérience accordée par une tempotion dont le modèle ne donne aucun montant (valeur locale supposée, 0 garde la potion).",
                XpParDefaut, min: 0, max: int.MaxValue);
        }
    }
}
