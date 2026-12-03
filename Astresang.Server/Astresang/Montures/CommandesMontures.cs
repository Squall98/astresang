using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Le module « Montures » au démarrage (après la base : il crée ses tables).</summary>
    internal sealed class ModuleMontures : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Montures",
                "les montures de l'élevage : étable (table Rides), certificats convertis, monter/descendre, XP de monture, bonus selon le niveau",
                ServiceMontures.Demarrer) { Apres = new[] { "Database" } };
        }
    }

    /// <summary>
    /// <c>.monture [monter | descendre]</c>, <c>.xpmonture [pourcentage]</c>, <c>.etable [deposer &lt;uid&gt; | retirer &lt;n°&gt;]</c>
    /// et, pour le staff, <c>.monturemj &lt;niveau&gt;</c> (étape D1b-291, en attendant les messages Ride du client).
    /// </summary>
    internal sealed class CommandesMontures : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".monture", ".monture", [".mount"], CommandHandler.CategorieJoueurs, ".monture [monter | descendre]",
                    "Sa monture : niveau, XP, monté ou à pied, part d'XP ; monter ou descendre (comme le Sifflet, effet 949).", false, ""),
                null, MontureAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".xpmonture", ".xpmonture", [".mountxp"], CommandHandler.CategorieJoueurs, ".xpmonture [pourcentage]",
                    "La part de son XP de combat donnée à la monture portée (0 à 90 %), retirée de ce qu'on gagne.", false, ""),
                null, XpAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".etable", ".etable", [".stable"], CommandHandler.CategorieJoueurs, ".etable [deposer <uid> | retirer <n°>]",
                    "L'étable : la liste ; déposer un certificat ou une monture du sac ; retirer une monture en objet.", false, ""),
                null, EtableAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".enclos", ".enclos", [".paddock"], CommandHandler.CategorieJoueurs, ".enclos [n°]",
                    "Un enclos (1 à 6) : ses jauges (baffeur, caresseur, foudroyeur, abreuvoir, dragofesse, mangeoire), les actives, ses montures.", false, ""),
                null, EnclosAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".accoupler", ".accoupler", [".reproduire"], CommandHandler.CategorieJoueurs, ".accoupler [simuler] <n°> <n°> [g<génération> | m<modèle>]",
                    "Accoupler deux montures de l'élevage (mâle et femelle féconds, même famille) : les petits naissent à l'étable ; simuler : les chances ; sans rien : ses compteurs de naissances.", false, ""),
                null, AccouplerAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".monturemj", ".monturemj", [], CommandHandler.CategorieEssais, ".monturemj <niveau>",
                    "Staff : met la monture portée au niveau donné (1 à 200), bonus recalculés.", false, ""),
                "familiers.modifier", StaffAsync);
        }

        private static GameSession? Session(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            return s != null && c.Personnage != 0 && s.CharacterId == c.Personnage ? s : null;
        }

        private static async Task MontureAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            if (mot.Length == 0) { await c.Repondre(ServiceMontures.Etat(c.Personnage, c.Langue)); return; }
            bool? monter = mot switch { "monter" or "ride" or "montar" => true, "descendre" or "down" or "bajar" => false, _ => null };
            if (monter == null) { await c.Repondre(TextesMontures.Get(c.Langue, "monture.syntaxe")); return; }
            await c.Repondre(await ServiceMontures.BasculerAsync(s, monter));
        }

        private static async Task XpAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            string mot = (c.Arguments ?? "").Trim().TrimEnd('%').Trim();
            if (mot.Length == 0) { await c.Repondre(ServiceMontures.Etat(c.Personnage, c.Langue)); return; }
            var regles = ReglagesMontures.Actuelles();
            if (!regles.XpCombat) { await c.Repondre(TextesMontures.Get(c.Langue, "xp.coupee")); return; }
            if (!int.TryParse(mot, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pourcent) || pourcent < 0)
            {
                await c.Repondre(TextesMontures.Get(c.Langue, "nombre", regles.PourcentMax));
                return;
            }
            int garde = regles.Borner(pourcent);
            MagasinMontures.FixerPourcent(c.Personnage, garde);
            System.Console.WriteLine($"[Montures] Le personnage {c.Personnage} donne maintenant {garde} % de son XP à sa monture.");
            await c.Repondre(TextesMontures.Get(c.Langue, "part.fixee", garde));
        }

        private static async Task EtableAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            var mots = (c.Arguments ?? "").Trim().Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (mots.Length == 0) { await c.Repondre(ServiceMontures.Etable(c.Personnage, c.Langue)); return; }
            long n = 0;
            bool nombre = mots.Length >= 2 && long.TryParse(mots[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            switch (mots[0].ToLowerInvariant())
            {
                case "deposer" or "déposer" or "depositar" or "store" when nombre:
                    await c.Repondre(await ServiceMontures.DeposerAsync(s, n));
                    return;
                case "retirer" or "sacar" or "take" when nombre:
                    await c.Repondre(await ServiceMontures.RetirerAsync(s, n));
                    return;
                default:
                    await c.Repondre(TextesMontures.Get(c.Langue, "etable.syntaxe"));
                    return;
            }
        }

        private static async Task EnclosAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            string mot = (c.Arguments ?? "").Trim();
            int numero = ServiceEnclos.Ouvert(c.Personnage);
            if (mot.Length > 0 && !int.TryParse(mot, NumberStyles.Integer, CultureInfo.InvariantCulture, out numero))
            {
                await c.Repondre(TextesMontures.Get(c.Langue, "enclos.syntaxe"));
                return;
            }
            await c.Repondre(ServiceEnclos.Texte(c.Personnage, c.Langue, numero));
        }

        private static async Task AccouplerAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            var mots = new System.Collections.Generic.List<string>((c.Arguments ?? "").Trim().Split(' ', System.StringSplitOptions.RemoveEmptyEntries));
            if (mots.Count == 0)
            {
                var t = CompteursMontures.Tous(c.Personnage);
                await c.Repondre(TextesMontures.Get(c.Langue, "accouplement.compteurs", t.GetValueOrDefault(CompteursMontures.Accouplements),
                    t.GetValueOrDefault(CompteursMontures.Naissances), CompteursMontures.GenerationMax(c.Personnage)));
                return;
            }
            bool simuler = mots[0].ToLowerInvariant() is "simuler" or "simular" or "simulate";
            if (simuler) mots.RemoveAt(0);
            if (mots.Count < 2 || !long.TryParse(mots[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long a)
                               || !long.TryParse(mots[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long b))
            {
                await c.Repondre(TextesMontures.Get(c.Langue, "accouplement.syntaxe"));
                return;
            }
            var cible = mots.Count >= 3 ? Cible.Lire(mots[2]) : null;
            if (simuler) { await c.Repondre(ServiceReproduction.Simuler(c.Personnage, c.Langue, a, b, cible).Message); return; }
            if (s.State.FightId != 0) { await c.Repondre(TextesMontures.Get(c.Langue, "combat")); return; }
            await c.Repondre(ServiceReproduction.Accoupler(c.Personnage, c.Langue, a, b, cible).Message);
        }

        private static async Task StaffAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(TextesMontures.Get(c.Langue, "en.jeu")); return; }
            if (!int.TryParse((c.Arguments ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int niveau))
            {
                await c.Repondre(TextesMontures.Get(c.Langue, "mj.syntaxe"));
                return;
            }
            await c.Repondre(await ServiceMontures.FixerNiveauAsync(s, niveau));
        }
    }
}
