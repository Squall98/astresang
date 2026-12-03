using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.XpGuilde
{
    /// <summary>
    /// Le don d'XP à la guilde en combat (accroche <see cref="FightEvents.AlRepartir"/>) et la tête
    /// de la fenêtre de guilde avec sa barre d'XP (<c>jhh</c>).
    /// </summary>
    /// <remarks>
    /// Le gain arrive ici déjà calculé par le registre des taux (bonus, défis, groupe) : on prend la
    /// part donnée sur ce chiffre final, une seule fois, et ce qui reste au personnage est ce que
    /// l'écran de fin de combat affiche. Rien n'est compté deux fois.
    /// </remarks>
    internal static class ServiceXpGuilde
    {
        private static int _abonne;

        /// <summary>Une seule fois, même si les commandes sont redécouvertes (tests).</summary>
        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            FightEvents.AlRepartir += SurPartage;
        }

        /// <summary>Ce que le don a fait pendant le dernier partage (tests et journal).</summary>
        internal readonly record struct Resultat(long Donnee, MagasinXpGuilde.Don Don);

        /// <summary>FightEvents.AlRepartir : la part donnée sort du gain et va à la guilde.</summary>
        internal static void SurPartage(Reparto reparto)
        {
            if (!reparto.Gano || reparto.Experiencia <= 0) return;
            var regles = ReglagesXpGuilde.Actuelles();
            if (!regles.Actif) return;
            var guilde = GuildStore.GuildOf(reparto.Personaje);
            if (guilde == null) return;
            int niveau = NiveauDe(reparto);
            // Sur le gain du registre des taux, comme la part du familier (PartsXp, D1b-10) : jamais la part d'une part.
            var r = Donner(reparto.Personaje, guilde.Id, PartsXp.Base(reparto), niveau, regles, reparto.Experiencia,
                           d => Percepteurs.CollectePercepteurs.PrendreXp(reparto, d));   // D1b-221 : la part du percepteur
            if (r.Donnee <= 0) return;
            reparto.Experiencia -= r.Donnee;
            Console.WriteLine($"[XpGuilde] Combat #{reparto.Combate?.FightId} : le personnage {reparto.Personaje} donne {r.Donnee} XP " +
                              $"({MagasinXpGuilde.Pourcent(reparto.Personaje)} %), la guilde {guilde.Id} en reçoit {r.Don.Recu} " +
                              $"(XP {r.Don.XpGuilde}, niveau {r.Don.NiveauApres}).");
            if (r.Don.NiveauApres > r.Don.NiveauAvant)
                _ = AnnoncerNiveauAsync(r.Don.Guilde);
        }

        /// <summary>Le niveau du personnage : celui du combat, sinon celui de sa fiche, sinon 1.</summary>
        private static int NiveauDe(Reparto reparto)
        {
            int? enCombat = reparto.Combate?.Buscar(reparto.Personaje)?.Level;
            if (enCombat is > 0) return enCombat.Value;
            try { return Math.Max(1, DatabaseManager.GetCharacterById(reparto.Personaje)?.Level ?? 1); }
            catch { return 1; }
        }

        /// <summary>Le calcul et l'écriture d'un don, sans combat (testé seul).</summary>
        internal static Resultat Donner(long personnage, long guilde, long xpDeCombat, int niveauPersonnage, ReglesXpGuilde regles,
                                        long reste = long.MaxValue, Func<long, long>? prelever = null)
        {
            long donnee = Math.Min(regles.PartDonnee(xpDeCombat, MagasinXpGuilde.Pourcent(personnage)), Math.Max(0, reste));
            if (donnee <= 0) return new Resultat(0, default);
            // D1b-221 : le percepteur de la sous-zone prend sa part du don (Dofus 2.x : 5 %) ; la guilde reçoit le reste.
            long prise = prelever == null ? 0 : Math.Clamp(prelever(donnee), 0, donnee);
            if (donnee - prise <= 0) return new Resultat(donnee, default);
            var g = GuildStore.GuildOf(personnage);
            int niveauGuilde = g?.Level ?? 1;
            long recu = regles.PartRecue(donnee - prise, niveauPersonnage, niveauGuilde);
            var don = MagasinXpGuilde.Ajouter(guilde, personnage, recu, regles);
            return new Resultat(donnee, don);
        }

        /// <summary>
        /// La tête de la fenêtre de guilde (<c>jhh</c>) : celle de <see cref="GuildProtocol.BuildGuildInfo"/>
        /// plus la barre d'XP. Champs lus dans le client (étape D1b-122 ; <c>fft.wm</c> puis
        /// <c>GuildUI.OnGuildInformationGeneral</c>) : f5 le palier du niveau (<c>m_expLevelFloor</c>),
        /// f6 l'XP, f7 les kamas de guilde, <b>f9 le palier suivant</b> (<c>m_expNextLevelFloor</c>).
        /// Avant, le palier suivant partait dans f7 et le « maximum de membres » dans f9 : la barre
        /// allait jusqu'à 50. Une guilde sans XP laisse f5, f6 et f7 vides, comme la capture.
        /// </summary>
        internal static byte[] Entete(GuildStore.Guild guild, int nombreDeMembres)
        {
            var (plancher, suivant) = ReglagesXpGuilde.Actuelles().Bornes(guild.Level);
            var pb = Pb.New()
                .Str(1, guild.FoundedUtc)
                .Var(3, guild.Level);
            if (guild.Experience > 0 || guild.Level > 1)
                pb.VarIfNotZero(5, plancher).VarIfNotZero(6, guild.Experience);
            return pb
                .VarIfNotZero(7, guild.GuildKamas)
                .Var(9, suivant)
                .Var(10, nombreDeMembres)
                .Build();
        }

        /// <summary>La guilde a monté : un mot et la fenêtre à jour pour chaque membre en ligne.</summary>
        internal static async Task AnnoncerNiveauAsync(long guildeId)
        {
            try
            {
                GuildStore.Guild guilde = null;
                foreach (var g in GuildStore.AllGuilds()) if (g.Id == guildeId) { guilde = g; break; }
                if (guilde == null) return;
                var membres = GuildStore.Members(guilde.Id);
                byte[] tete = ConnectionProtocol.Push(Op.Jhh, Entete(guilde, membres.Count));
                foreach (var m in membres)
                {
                    var s = SessionRegistry.FindByCharacter(m.CharacterId);
                    if (s == null) continue;
                    byte[] mot = ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                        TextesXpGuilde.Get(s.State.Language, "niveau_gagne", guilde.Name, guilde.Level)));
                    await s.SendAsync(tete);
                    await s.SendAsync(mot);
                    // Le palier de pods a pu changer : le nouveau poids maximal tout de suite (D1b-86).
                    await s.SendAsync(PodsPersonnage.Iun(s));
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"[XpGuilde] Annonce du niveau de la guilde {guildeId} impossible : {e.Message}");
            }
        }

        /// <summary>La ligne que <c>.xpguilde</c> affiche.</summary>
        internal static string Etat(long personnage, string? langue = null)
        {
            var guilde = GuildStore.GuildOf(personnage);
            if (guilde == null) return TextesXpGuilde.Get(langue, "sans_guilde");
            var regles = ReglagesXpGuilde.Actuelles();
            var (_, suivant) = regles.Bornes(guilde.Level);
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            string niveau = suivant > guilde.Experience
                ? TextesXpGuilde.Get(langue, "etat_niveau", guilde.Level, guilde.Experience.ToString("N0", fr), suivant.ToString("N0", fr))
                : TextesXpGuilde.Get(langue, "etat_niveau_max", guilde.Level, guilde.Experience.ToString("N0", fr));
            string don = regles.Actif
                ? TextesXpGuilde.Get(langue, "etat_don", MagasinXpGuilde.Pourcent(personnage), regles.PourcentMax)
                : TextesXpGuilde.Get(langue, "don_coupe");
            return TextesXpGuilde.Get(langue, "etat", guilde.Name, niveau, don);
        }
    }

    /// <summary><c>.xpguilde [pourcentage]</c> : la part de son XP de combat donnée à sa guilde.</summary>
    internal sealed class CommandesXpGuilde : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            ServiceXpGuilde.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".xpguilde", ".xpguilde", [".guildxp"], CommandHandler.CategorieJoueurs, ".xpguilde [pourcentage]",
                    "La part de son XP de combat donnée à sa guilde (0 à 90 %), retirée de ce qu'on gagne ; sans nombre : la part choisie, le niveau et l'XP de la guilde.", false, ""),
                null, JoueurAsync);
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            long perso = c.Personnage;
            if (perso == 0) { await c.Repondre(TextesXpGuilde.Get(c.Langue, "en_jeu_seulement")); return; }
            string mot = (c.Arguments ?? "").Trim().TrimEnd('%').Trim();
            if (mot.Length == 0) { await c.Repondre(ServiceXpGuilde.Etat(perso, c.Langue)); return; }

            var regles = ReglagesXpGuilde.Actuelles();
            if (!regles.Actif) { await c.Repondre(TextesXpGuilde.Get(c.Langue, "don_coupe")); return; }
            if (GuildStore.GuildOf(perso) == null) { await c.Repondre(TextesXpGuilde.Get(c.Langue, "sans_guilde")); return; }
            if (!int.TryParse(mot, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pourcent) || pourcent < 0)
            {
                await c.Repondre(TextesXpGuilde.Get(c.Langue, "nombre_attendu", regles.PourcentMax));
                return;
            }
            int garde = regles.Borner(pourcent);
            MagasinXpGuilde.FixerPourcent(perso, garde);
            Console.WriteLine($"[XpGuilde] Le personnage {perso} donne maintenant {garde} % de son XP à sa guilde.");
            await c.Repondre(TextesXpGuilde.Get(c.Langue, garde == pourcent ? "don_fixe" : "don_borne", garde, regles.PourcentMax));
        }
    }
}
