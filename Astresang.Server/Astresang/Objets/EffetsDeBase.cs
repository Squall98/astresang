using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les effets d'usage du jeu de base (étape D1b-11) : soin, énergie, rappel, expérience,
    /// parchemins de caractéristique, points de caractéristique, XP de métier.
    /// </summary>
    internal sealed class EffetsDeBase : IDeclareEffetsUsage
    {
        public const int RendPv = 110;
        public const int RendEnergie = 139;
        public const int Rappel = 600;
        public const int Experience = 605;
        public const int PointsCaracteristique = 612;
        public const int XpMetier = 614;

        /// <summary>Effet de parchemin → caractéristique du jeu (606 sagesse, 607 force, 608 chance, 609 agilité, 610 vitalité, 611 intelligence).</summary>
        public static readonly IReadOnlyDictionary<int, int> Parchemins = new Dictionary<int, int>
        {
            [606] = 12, [607] = 10, [608] = 13, [609] = 14, [610] = 11, [611] = 15,
        };

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(RendPv, "rend des points de vie", PrevoirSoin, AppliquerSoin);

            // Le serveur n'a pas d'énergie qui baisse (toujours au maximum) : l'effet est connu, il ne
            // fait rien. Une bière seule reste dans le sac avec le message du jeu.
            yield return new EffetUsage(RendEnergie, "rend de l'énergie (toujours pleine ici)",
                (e, etat, t) => Prevision.Rien(MessageJeu.EnergieDejaPleine),
                (c, e, n) => Task.CompletedTask);

            yield return new EffetUsage(Rappel, "ramène au point de sauvegarde",
                (e, etat, t) => new Prevision(1), AppliquerRappel);

            yield return new EffetUsage(Experience, "donne de l'expérience",
                (e, etat, t) => new Prevision(Math.Max(0, UsageObjets.Jet(e, t))), AppliquerExperience);

            yield return new EffetUsage(PointsCaracteristique, "donne des points de caractéristique",
                (e, etat, t) => new Prevision(Math.Max(0, UsageObjets.Jet(e, t))), AppliquerPoints);

            yield return new EffetUsage(XpMetier, "donne de l'XP de métier",
                (e, etat, t) => e.DiceSide > 0 && e.Value > 0 ? new Prevision(e.Value) : Prevision.Rien(),
                AppliquerXpMetier);

            foreach (var (effet, carac) in Parchemins)
            {
                int c = carac;
                yield return new EffetUsage(effet, $"parchemin (caractéristique {c})",
                    (e, etat, t) => PrevoirParchemin(c, e, etat, t),
                    (ctx, e, n) => AppliquerParchemin(ctx, c, n));
            }
        }

        // ─── Soin ─────────────────────────────────────────────────────────────────────────────

        /// <summary>Le jet, jamais plus que ce qui manque ; vie pleine : rien, avec le message du jeu.</summary>
        internal static Prevision PrevoirSoin(Equipment.ItemEffect e, EtatUsage etat, Func<long, long, long> tirage)
        {
            if (etat.VieManquante <= 0) return Prevision.Rien(MessageJeu.VieDejaPleine);
            long jet = Math.Max(0, UsageObjets.Jet(e, tirage));
            return new Prevision(Math.Min(jet, etat.VieManquante));
        }

        private static Task AppliquerSoin(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            var moi = SessionContext.State;
            // Ce qui manque à cet instant (la remontée comprise), moins le soin ; la remontée repart d'ici.
            long manque = VieJoueur.Manquante();
            long rendu = Math.Min(n, manque);
            moi.VieManquante = manque - rendu;
            moi.RegenerationStartedUtc = DateTime.UtcNow;
            c.FicheChangee = true;
            if (rendu > 0) c.Messages.Add(MessageJeu.VieRendue(rendu));
            return Task.CompletedTask;
        }

        // ─── Rappel ───────────────────────────────────────────────────────────────────────────

        private static Task AppliquerRappel(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            var moi = SessionContext.State;
            var lieu = RetourDefaite.Choisir("sauvegarde", 0, moi.CarteSauvegarde, moi.CaseSauvegarde,
                                             Reglages.ReglagesServeur.Entier("depart.carte"));
            if (lieu.Carte == 0) return Task.CompletedTask;
            int cellule = lieu.Case;
            if (cellule <= 0)
            {
                var zaap = Interactives.ZaapOf(lieu.Carte);
                cellule = MapManager.GetNearestWalkableCell(lieu.Carte, zaap.Id != 0 ? zaap.Cell : TeleportHandler.MapCentre);
            }
            c.Teleportation = (lieu.Carte, cellule);
            return Task.CompletedTask;
        }

        // ─── Expérience et points ─────────────────────────────────────────────────────────────

        private static async Task AppliquerExperience(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Stream == null) return;
            long gagne = await Experiencia.GanarAsync(c.Stream, n);
            c.FicheChangee = true;
            if (gagne > 0) c.Messages.Add(MessageJeu.XpGagnee(gagne));
        }

        private static Task AppliquerPoints(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            GameState.CharacterRemainingPoints += (int)Math.Min(n, int.MaxValue);
            c.FicheChangee = true;
            c.Messages.Add(MessageJeu.PointsDeCaracteristique(n));
            return Task.CompletedTask;
        }

        private static async Task AppliquerXpMetier(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Stream == null) return;
            int metier = (int)e.DiceSide;
            await WorkshopHandler.GiveJobExperienceAsync(c.Stream, metier, n);
            c.Messages.Add(MessageJeu.XpMetier(n, metier));
        }

        // ─── Parchemins ───────────────────────────────────────────────────────────────────────

        /// <summary>Le jet, sans dépasser le plafond des points additionnels ; au plafond : rien.</summary>
        internal static Prevision PrevoirParchemin(int carac, Equipment.ItemEffect e, EtatUsage etat, Func<long, long, long> tirage)
        {
            int actuel = etat.Parchemins.TryGetValue(carac, out int a) ? a : 0;
            long place = etat.PlafondParchemins - actuel;
            if (place <= 0) return Prevision.Rien(MessageJeu.Caracteristiques);
            long jet = Math.Max(0, UsageObjets.Jet(e, tirage));
            return jet <= 0 ? Prevision.Rien(MessageJeu.Caracteristiques) : new Prevision(Math.Min(jet, place));
        }

        private static Task AppliquerParchemin(ContexteUsage c, int carac, long n)
        {
            var s = SessionContext.State;
            int plus = (int)n;
            switch (carac)
            {
                case 10: s.ScrolledStrength += plus; break;
                case 11: s.ScrolledVitality += plus; break;
                case 12: s.ScrolledWisdom += plus; break;
                case 13: s.ScrolledChance += plus; break;
                case 14: s.ScrolledAgility += plus; break;
                case 15: s.ScrolledIntelligence += plus; break;
                default: return Task.CompletedTask;
            }
            c.FicheChangee = true;
            c.Messages.Add(MessageJeu.CaracteristiqueGagnee(carac, n));
            return Task.CompletedTask;
        }

        /// <summary>Les points additionnels du personnage de la session, pour la règle.</summary>
        internal static IReadOnlyDictionary<int, int> ParcheminsDe(SessionState s) => new Dictionary<int, int>
        {
            [10] = s.ScrolledStrength, [11] = s.ScrolledVitality, [12] = s.ScrolledWisdom,
            [13] = s.ScrolledChance, [14] = s.ScrolledAgility, [15] = s.ScrolledIntelligence,
        };
    }
}
