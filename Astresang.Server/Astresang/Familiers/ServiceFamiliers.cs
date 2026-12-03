using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>La part choisie par chaque personnage (table <c>FamilierXpPart</c> de world.db, à elle).</summary>
    internal static class MagasinFamiliers
    {
        /// <summary>Les tests passent leur propre base.</summary>
        internal static string? ConnexionPourTests { get; set; }

        private static SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(ConnexionPourTests ?? DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = @"CREATE TABLE IF NOT EXISTS FamilierXpPart (
                                    Personnage INTEGER PRIMARY KEY,
                                    Pourcent INTEGER NOT NULL DEFAULT 0
                                );";
            cmd.ExecuteNonQuery();
            return c;
        }

        internal static int Pourcent(long personnage)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Pourcent FROM FamilierXpPart WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", personnage);
            return cmd.ExecuteScalar() is long l ? (int)l : 0;
        }

        internal static void FixerPourcent(long personnage, int pourcent)
        {
            using var c = Ouvrir();
            var cmd = c.CreateCommand();
            cmd.CommandText = @"INSERT INTO FamilierXpPart (Personnage, Pourcent) VALUES ($p, $v)
                                ON CONFLICT(Personnage) DO UPDATE SET Pourcent = $v;";
            cmd.Parameters.AddWithValue("$p", personnage);
            cmd.Parameters.AddWithValue("$v", pourcent);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// La part du familier en combat (accroche <see cref="FightEvents.AlRepartir"/>), et ce qui
    /// réécrit le familier porté quand il gagne de l'XP.
    /// </summary>
    /// <remarks>
    /// La part se calcule comme celle de la guilde (<see cref="PartsXp"/>) : sur le gain que le
    /// registre des taux a fait, une seule fois, jamais repassée dans le registre. Un familier
    /// complet (niveau 100, ou ancien familier sans niveau) ne prend rien.
    /// </remarks>
    internal static class ServiceFamiliers
    {
        private static int _abonne;

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            FightEvents.AlRepartir += SurPartage;
            Accroches.ObjetAjoute += NaissanceFamiliers.SurObjetAjoute;   // D1b-68 : familiers neufs au niveau de départ
        }

        /// <summary>Ce qu'un don fait au familier (calcul seul, testé sans combat).</summary>
        internal readonly record struct Don(long Donnee, long Recu, int NiveauAvant, int NiveauApres, long XpApres,
                                            List<Equipment.ItemEffect> Effets);

        /// <summary>
        /// Le don à un familier : la part prise sur <paramref name="baseXp"/> (bornée à
        /// <paramref name="reste"/>), jamais plus que ce qu'il faut pour finir le niveau 100.
        /// </summary>
        internal static Don? Calculer(int gid, IReadOnlyList<Equipment.ItemEffect> effets, long baseXp, long reste,
                                      int pourcent, ReglesFamiliers regles)
        {
            if (!regles.Actif) return null;
            var (niveau, xp, _) = ReglesFamiliers.Lire(effets);
            long besoin = ReglesFamiliers.XpMax - xp;
            if (besoin <= 0) return null;
            long donnee = PartsXp.Part(baseXp, reste, regles.Borner(pourcent));
            if (donnee <= 0) return null;
            long recu = regles.Recu(donnee);
            if (recu > besoin)
            {
                recu = besoin;
                // Ce qu'il fallait donner pour ce besoin, arrondi au-dessus : le reste reste au joueur.
                long ratio = Math.Max(1, regles.RatioPourcent);
                donnee = Math.Min(donnee, (besoin * 100 + ratio - 1) / ratio);
            }
            if (recu <= 0) return null;
            long apres = xp + recu;
            return new Don(donnee, recu, niveau, ReglesFamiliers.NiveauPour(apres), apres,
                           ReglesFamiliers.Effets(gid, effets, apres, regles.BonusNiveau0));
        }

        /// <summary>
        /// Une croquette (effet 2820, étape D1b-63) : <paramref name="xp"/> XP au familier, sans part ni
        /// ratio (c'est l'XP écrite sur l'objet), jamais plus que ce qu'il faut pour finir le niveau 100.
        /// Null : rien à donner (coupé, familier complet, rien dans l'objet) ; l'objet reste alors au joueur.
        /// </summary>
        internal static Don? Nourrir(int gid, IReadOnlyList<Equipment.ItemEffect> effets, long xp, ReglesFamiliers regles)
        {
            if (!regles.Nourriture || xp <= 0) return null;
            var (niveau, actuelle, _) = ReglesFamiliers.Lire(effets);
            long besoin = ReglesFamiliers.XpMax - actuelle;
            if (besoin <= 0) return null;
            long recu = Math.Min(xp, besoin);
            long apres = actuelle + recu;
            return new Don(xp, recu, niveau, ReglesFamiliers.NiveauPour(apres), apres,
                           ReglesFamiliers.Effets(gid, effets, apres, regles.BonusNiveau0));
        }

        /// <summary>Le familier porté (case 8) qui monte de niveau, s'il y en a un.</summary>
        internal static Equipment.Item? FamilierPorte()
        {
            foreach (var objet in Equipment.All)
            {
                if (objet.Position != Mounts.Slot) continue;
                var modele = Forgemagic.TemplateOf(objet.Template);
                if (modele != null && ReglesFamiliers.EstEvolutif(objet.Template, modele.Type)) return objet;
            }
            return null;
        }

        /// <summary>FightEvents.AlRepartir : la part donnée sort du gain et va au familier porté.</summary>
        internal static void SurPartage(Reparto reparto)
        {
            if (!reparto.Gano || reparto.Experiencia <= 0) return;
            var regles = ReglagesFamiliers.Actuelles();
            if (!regles.Actif) return;
            int pourcent = MagasinFamiliers.Pourcent(reparto.Personaje);
            if (pourcent <= 0) return;

            // L'inventaire en mémoire est celui de la session : on ne touche qu'à celle du joueur payé.
            var session = SessionContext.Actual;
            if (session == null || session.State.CharacterId != reparto.Personaje)
            {
                Console.WriteLine($"[Familiers] Combat #{reparto.Combate?.FightId} : pas la session du personnage {reparto.Personaje}, rien de pris.");
                return;
            }
            var familier = FamilierPorte();
            if (familier == null) return;

            var don = Calculer(familier.Template, familier.Effects.ToList(), PartsXp.Base(reparto), reparto.Experiencia,
                               pourcent, regles);
            if (don is not { } d) return;
            if (!Equipment.Rewrite(familier, familier.Quantity, d.Effets)) return;
            Equipment.RememberWorn(familier.Uid, familier.Position, d.Effets);
            reparto.Experiencia -= d.Donnee;

            Console.WriteLine($"[Familiers] Combat #{reparto.Combate?.FightId} : le personnage {reparto.Personaje} donne {d.Donnee} XP " +
                              $"({regles.Borner(pourcent)} % de {PartsXp.Base(reparto)}) à son familier {familier.Template} (objet {familier.Uid}) : " +
                              $"+{d.Recu} XP, {d.XpApres} XP, niveau {d.NiveauAvant} → {d.NiveauApres}.");
            _ = PrevenirAsync(session, familier, d);
        }

        /// <summary>L'objet à jour dans le client, et un mot dans le chat.</summary>
        private static async Task PrevenirAsync(GameSession session, Equipment.Item familier, Don d)
        {
            try
            {
                await session.SendAsync(ConnectionProtocol.Push(MessageObjetModifie, ObjetModifie(familier)));
                string texte = TexteGain(session.State.Language, d);
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Familiers] Mise à jour du familier {familier.Uid} dans le client impossible : {e.Message}");
            }
        }

        /// <summary>Le message « objet modifié » du client 3.6.10.11.</summary>
        internal const string MessageObjetModifie = "iuj";

        /// <summary>
        /// <c>iuj { f1 { f1 place, f5 objet } }</c> : l'objet changé, à sa place (étape D1b-134, cinq formes
        /// essayées avec le jeu). L'ancien <c>iua</c> champ 2 ne mettait rien à jour : l'infobulle gardait le
        /// niveau 0 et une fausse unité s'ajoutait dans le sac à chaque gain.
        /// </summary>
        internal static byte[] ObjetModifie(Equipment.Item objet)
            => Pb.New().Msg(1, Pb.New().Var(1, objet.Position)
                    .Msg(5, ConnectionProtocol.ItemBody(objet.Template, objet.Effects, objet.Quantity, objet.Uid)))
                .Build();

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>La phrase du chat après un gain (combat ou croquette).</summary>
        internal static string TexteGain(string? langue, Don d) => TexteGain(langue, d.Recu, d.NiveauAvant, d.NiveauApres);

        internal static string TexteGain(string? langue, long recu, int niveauAvant, int niveauApres)
            => TextesFamiliers.Get(langue, niveauApres > niveauAvant ? "gain.niveau" : "gain",
                                   recu.ToString("N0", Fr), niveauApres);

        internal static string Etat(long personnage, string? langue = null)
        {
            var regles = ReglagesFamiliers.Actuelles();
            if (!regles.Actif) return TextesFamiliers.Get(langue, "coupe");
            int p = MagasinFamiliers.Pourcent(personnage);
            var familier = FamilierPorte();
            string quoi = TextesFamiliers.Get(langue, "aucun");
            if (familier != null)
            {
                var (niveau, xp, _) = ReglesFamiliers.Lire(familier.Effects);
                quoi = niveau >= ReglesFamiliers.NiveauMax
                    ? TextesFamiliers.Get(langue, "etat.max", niveau)
                    : TextesFamiliers.Get(langue, "etat.niveau", niveau, xp.ToString("N0", Fr),
                                          DonneesFamiliers.XpParNiveau[niveau + 1].ToString("N0", Fr));
            }
            return TextesFamiliers.Get(langue, "etat.part", quoi, p, regles.PourcentMax);
        }

        /// <summary>Staff : met le familier porté à un niveau (essais, dépannage).</summary>
        internal static async Task<string> FixerNiveauAsync(GameSession session, int niveau)
        {
            string langue = session.State.Language;
            var familier = FamilierPorte();
            if (familier == null) return TextesFamiliers.Get(langue, "aucun");
            niveau = Math.Clamp(niveau, 0, ReglesFamiliers.NiveauMax);
            var effets = ReglesFamiliers.Effets(familier.Template, familier.Effects.ToList(), DonneesFamiliers.XpParNiveau[niveau],
                                                ReglagesFamiliers.Actuelles().BonusNiveau0);
            if (!Equipment.Rewrite(familier, familier.Quantity, effets)) return TextesFamiliers.Get(langue, "mj.echec");
            Equipment.RememberWorn(familier.Uid, familier.Position, effets);
            await session.SendAsync(ConnectionProtocol.Push(MessageObjetModifie, ObjetModifie(familier)));
            await session.SendAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));   // D1b-134 : ses bonus changent
            Console.WriteLine($"[Familiers] Staff : le familier {familier.Template} (objet {familier.Uid}) du personnage {session.State.CharacterId} mis au niveau {niveau}.");
            return TextesFamiliers.Get(langue, "mj.fait", niveau);
        }
    }

    /// <summary><c>.xpfamilier [pourcentage]</c> et, pour le staff, <c>.familiermj &lt;niveau&gt;</c>.</summary>
    internal sealed class CommandesFamiliers : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            ServiceFamiliers.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".xpfamilier", ".xpfamilier", [".petxp"], CommandHandler.CategorieJoueurs, ".xpfamilier [pourcentage]",
                    "La part de son XP de combat donnée au familier porté (0 à 90 %), retirée de ce qu'on gagne ; sans nombre : la part choisie, le niveau et l'XP du familier.", false, ""),
                null, JoueurAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".familiermj", ".familiermj", [], CommandHandler.CategorieEssais, ".familiermj <niveau>",
                    "Staff : met le familier porté au niveau donné (0 à 100), avec l'XP de ce niveau et ses bonus recalculés.", false, ""),
                "familiers.modifier", StaffAsync);
        }

        private static GameSession? Session(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            return s != null && s.CharacterId == c.Personnage ? s : null;
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            long perso = c.Personnage;
            var s = Session(c);
            string? langue = s?.State.Language;
            if (perso == 0 || s == null) { await c.Repondre(TextesFamiliers.Get(langue, "en.jeu")); return; }
            string mot = (c.Arguments ?? "").Trim().TrimEnd('%').Trim();
            if (mot.Length == 0) { await c.Repondre(ServiceFamiliers.Etat(perso, langue)); return; }

            var regles = ReglagesFamiliers.Actuelles();
            if (!regles.Actif) { await c.Repondre(TextesFamiliers.Get(langue, "coupe")); return; }
            if (!int.TryParse(mot, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pourcent) || pourcent < 0)
            {
                await c.Repondre(TextesFamiliers.Get(langue, "nombre", regles.PourcentMax));
                return;
            }
            int garde = regles.Borner(pourcent);
            MagasinFamiliers.FixerPourcent(perso, garde);
            Console.WriteLine($"[Familiers] Le personnage {perso} donne maintenant {garde} % de son XP à son familier.");
            await c.Repondre(garde == pourcent
                ? TextesFamiliers.Get(langue, "part.fixee", garde)
                : TextesFamiliers.Get(langue, "part.bornee", regles.PourcentMax, garde));
        }

        private static async Task StaffAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesFamiliers.Get(null, "en.jeu")); return; }
            if (!int.TryParse((c.Arguments ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int niveau))
            {
                await c.Repondre(TextesFamiliers.Get(s.State.Language, "mj.syntaxe"));
                return;
            }
            await c.Repondre(await ServiceFamiliers.FixerNiveauAsync(s, niveau));
        }
    }
}
