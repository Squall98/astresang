using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Admin.FichesPersonnages
{
    /// <summary>Un geste du panel sur un personnage : ce que dit la requête, déjà lue et vérifiée.</summary>
    public sealed record OrdrePersonnage(string Genre)
    {
        public int Gid { get; init; }
        public int Quantite { get; init; } = 1;
        public string Jets { get; init; } = "parfait";
        public int Niveau { get; init; }
        public long Montant { get; init; }
        public long Carte { get; init; }
        public int Cellule { get; init; } = TeleportHandler.MapCentre;
        public IReadOnlyDictionary<string, long> Caracteristiques { get; init; } = new Dictionary<string, long>();
        public long Uid { get; init; }
        public IReadOnlyDictionary<int, long> Effets { get; init; } = new Dictionary<int, long>();
        public bool Parfait { get; init; }
    }

    /// <summary>
    /// Le même geste sur un personnage <b>connecté</b> (étape DP-12) : dans sa session, à son tour (le verrou qui
    /// empêche un geste du panel de croiser un paquet du jeu), puis sauvegardé et montré tout de suite à l'écran
    /// du joueur, comme les commandes en jeu. Jamais pendant un combat.
    /// </summary>
    public static class EnJeu
    {
        /// <summary>Combien attendre son tour avant de rendre la main au panel.</summary>
        private static readonly TimeSpan Plazo = TimeSpan.FromSeconds(5);

        /// <summary>La session du personnage s'il est en jeu, sinon null. Les tests mettent la leur.</summary>
        internal static Func<long, GameSession?> Trouver = SessionRegistry.FindByCharacter;

        /// <summary>
        /// Faire le geste en jeu. Null : le personnage n'a pas de session, le geste se fait dans la base.
        /// Les tests remplacent le tout.
        /// </summary>
        internal static Func<long, OrdrePersonnage, Task<ResultatGeste?>> Faire = FaireAsync;

        /// <summary>Si ce personnage a une session ouverte (en jeu, ou en train d'y entrer).</summary>
        internal static Func<long, bool> Connecte = personnage => Trouver(personnage) != null;

        /// <summary>Si ce personnage est en combat (sa session le dit).</summary>
        internal static Func<long, bool> EnCombat = personnage => Trouver(personnage)?.State.IsInFight == true;

        private static async Task<ResultatGeste?> FaireAsync(long personnage, OrdrePersonnage o)
        {
            var s = Trouver(personnage);
            if (s == null) return null;
            if (!s.IsInWorld || s.Stream == null)
                return new ResultatGeste(false, "occupe", "Le joueur est en train d'entrer en jeu : réessaie dans quelques secondes.");

            if (!await s.UnoCadaVez.WaitAsync(Plazo))
                return new ResultatGeste(false, "occupe", "Le jeu de ce joueur est occupé : réessaie dans quelques secondes.");
            try
            {
                using (SessionContext.Push(s))
                {
                    if (s.State.IsInFight)
                        return new ResultatGeste(false, "en-combat", "Le personnage est en combat : attends la fin, ou gagne / annule le combat.");
                    return o.Genre switch
                    {
                        "objet" => await ObjetAsync(s, o),
                        "niveau" => await NiveauAsync(s, o.Niveau),
                        "experience" => await ExperienceAsync(s, o.Montant),
                        "kamas" => await KamasAsync(s, o.Montant),
                        "caracteristiques" => await CaracteristiquesAsync(s, o.Caracteristiques),
                        "deplacer" => await DeplacerAsync(s, o.Carte, o.Cellule),
                        "forge" => await ForgeAsync(s, o),
                        _ => new ResultatGeste(false, "geste", "Geste inconnu."),
                    };
                }
            }
            finally
            {
                s.UnoCadaVez.Release();
            }
        }

        private static Task Envoyer(GameSession s, string op, byte[] corps) => s.SendAsync(ConnectionProtocol.Push(op, corps));

        private static Task Pods(GameSession s) => Envoyer(s, Op.Iun, ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(s.State)));

        private static async Task<ResultatGeste> ObjetAsync(GameSession s, OrdrePersonnage o)
        {
            HavenBagStore.StoredItem? donne;
            if (o.Jets == "aleatoire")
            {
                var modele = Forgemagic.TemplateOf(o.Gid);
                if (modele == null) return new ResultatGeste(false, "objet-inconnu", $"L'objet {o.Gid} n'existe pas.");
                // Plusieurs familiers d'un coup : une ligne chacun, au niveau de départ (étape D1b-80, suite de D1b-75).
                int lignes = Astresang.Server.Ajouts.Familiers.EmpilageFamiliers.Lignes(o.Gid, o.Quantite);
                int parLigne = lignes > 1 ? 1 : o.Quantite;
                donne = null;
                for (int i = 0; i < lignes; i++)
                {
                    var effets = Forgemagic.Roll(modele, Random.Shared);
                    var cree = Equipment.Create(o.Gid, parLigne, effets);
                    if (cree == null) break;
                    // Les effets de l'objet créé (un familier neuf vient d'être mis au niveau de départ).
                    var arrive = new HavenBagStore.StoredItem { Uid = cree.Uid, Gid = o.Gid, Quantity = parLigne, Effects = Forgemagic.Serialize(cree.Effects) };
                    await Envoyer(s, Op.Iua, ConnectionProtocol.BuildItemArrived(3, arrive));
                    donne ??= arrive;
                }
                if (donne == null) return new ResultatGeste(false, "objet-non-donne", "L'objet n'a pas pu être créé.");
            }
            else
            {
                if (!DatabaseManager.TryGetItemTemplateEffects(o.Gid, out _))
                    return new ResultatGeste(false, "objet-inconnu", $"L'objet {o.Gid} n'existe pas.");
                donne = await CommandHandler.GrantItemAsync(s.Stream!, o.Gid, o.Quantite);
                if (donne == null) return new ResultatGeste(false, "objet-non-donne", "L'objet n'a pas pu être créé.");
            }
            await Pods(s);
            Console.WriteLine($"[Panel] Objet {o.Gid} × {o.Quantite} ({o.Jets}) donné à {s.State.CharacterName} (uid {donne.Uid}).");
            return new ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = true, uid = donne.Uid, gid = o.Gid, quantite = o.Quantite,
                effets = MagasinPersonnages.Lire(donne.Effects).Select(e => new { effet = e.Effect, valeur = e.Value, min = e.DiceNum, max = e.DiceSide }),
            });
        }

        private static async Task<ResultatGeste> NiveauAsync(GameSession s, int niveau)
        {
            var c = await CommandHandler.SetLevelAsync(s.Stream!, niveau);
            return new ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = true, niveauAvant = c.PreviousLevel, niveau = c.Level, experience = c.Experience, points = c.RemainingPoints,
            });
        }

        /// <summary>L'expérience en plus : le niveau monte (ou descend) avec elle, puis l'expérience reste celle demandée.</summary>
        private static async Task<ResultatGeste> ExperienceAsync(GameSession s, long ajout)
        {
            var e = s.State;
            int avant = e.CharacterLevel;
            long xp = Math.Max(0, ajout > 0 && e.Experience > long.MaxValue - ajout ? long.MaxValue : e.Experience + ajout);
            // D1b-211 (n° 12) : le niveau suit l'expérience jusqu'au niveau maximum, le seul (un niveau déjà au-dessus reste).
            int plafond = Math.Max(avant, Experiencia.NiveauMaximum);
            int niveau = ExperienceTable.IsLoaded ? Math.Min(ExperienceTable.LevelForXp(xp), plafond) : avant;
            if (niveau > 0 && niveau != avant) await CommandHandler.SetLevelAsync(s.Stream!, niveau);
            e.Experience = xp;
            DatabaseManager.SaveCurrentCharacter();
            await Envoyer(s, Op.Kub, ConnectionProtocol.BuildCharacteristics());
            return new ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = true, niveauAvant = avant, niveau = e.CharacterLevel, experience = e.Experience, points = e.CharacterRemainingPoints,
            });
        }

        private static async Task<ResultatGeste> KamasAsync(GameSession s, long montant)
        {
            var e = s.State;
            long avant = e.Kamas;
            e.Kamas = Math.Max(0, montant > 0 && avant > long.MaxValue - montant ? long.MaxValue : avant + montant);
            DatabaseManager.SaveCurrentCharacter();
            await Envoyer(s, Op.Ivf, ConnectionProtocol.BuildKamas(e.Kamas));
            return new ResultatGeste(true, Corps: new { bien = true, enLigne = true, kamasAvant = avant, kamas = e.Kamas });
        }

        private static async Task<ResultatGeste> CaracteristiquesAsync(GameSession s, IReadOnlyDictionary<string, long> v)
        {
            var e = s.State;
            int Borne(long x) => (int)Math.Clamp(x, 0, MagasinPersonnages.TopeCaracteristique);
            if (v.TryGetValue("vitalite", out long x1)) e.StatVitality = Borne(x1);
            if (v.TryGetValue("sagesse", out long x2)) e.StatWisdom = Borne(x2);
            if (v.TryGetValue("force", out long x3)) e.StatStrength = Borne(x3);
            if (v.TryGetValue("intelligence", out long x4)) e.StatIntelligence = Borne(x4);
            if (v.TryGetValue("chance", out long x5)) e.StatChance = Borne(x5);
            if (v.TryGetValue("agilite", out long x6)) e.StatAgility = Borne(x6);
            DatabaseManager.SaveCurrentCharacter();
            await Envoyer(s, Op.Kub, ConnectionProtocol.BuildCharacteristics());
            await Pods(s);
            return new ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = true,
                caracteristiques = new
                {
                    vitalite = e.StatVitality, sagesse = e.StatWisdom, force = e.StatStrength,
                    intelligence = e.StatIntelligence, chance = e.StatChance, agilite = e.StatAgility,
                },
            });
        }

        private static async Task<ResultatGeste> DeplacerAsync(GameSession s, long carte, int cellule)
        {
            long avant = s.State.MapId;
            int arrivee = await TeleportHandler.ToMapAsync(s.Stream!, carte, cellule);
            if (arrivee < 0) return new ResultatGeste(false, "carte-inconnue", $"La carte {carte} n'existe pas dans le monde.");
            Console.WriteLine($"[Panel] {s.State.CharacterName} téléporté : {avant} → {carte}, case {arrivee}.");
            return new ResultatGeste(true, Corps: new { bien = true, enLigne = true, carteAvant = avant, carte, cellule = arrivee });
        }

        /// <summary>
        /// La forge sur un objet du sac. Un objet porté se forge seulement déconnecté : ses bonus sont déjà comptés dans
        /// la fiche du joueur, et les recalculer en direct passe par le jeu (l'enlever, puis le remettre).
        /// </summary>
        private static async Task<ResultatGeste> ForgeAsync(GameSession s, OrdrePersonnage o)
        {
            if (!s.State.EquipmentItems.TryGetValue(o.Uid, out var objet))
                return new ResultatGeste(false, "objet-absent", "Ce personnage n'a pas cet objet.");
            if (Equipment.IsWorn(objet.Position))
                return new ResultatGeste(false, "objet-porte",
                    "L'objet est porté : le joueur doit l'enlever d'abord (ou forge-le quand il est déconnecté).");

            var avant = objet.Effects.ToList();
            var maxima = o.Parfait ? MondePersonnages.Reel.MaximaDuModele(objet.Template) : null;
            var apres = MagasinPersonnages.NouveauxEffets(avant, o.Effets, maxima);
            if (!Equipment.Rewrite(objet, objet.Quantity, apres))
                return new ResultatGeste(false, "objet-non-change", "L'objet n'a pas pu être réécrit.");

            // Le jeu n'a pas de message « objet changé » hors de l'atelier : l'objet part et revient, même numéro.
            await Envoyer(s, Op.Ium, ConnectionProtocol.BuildItemGone(objet.Uid));
            await Envoyer(s, Op.Iua, ConnectionProtocol.BuildItemArrived(3, new HavenBagStore.StoredItem
            {
                Uid = objet.Uid, Gid = objet.Template, Quantity = objet.Quantity, Effects = Forgemagic.Serialize(apres),
            }));
            return new ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = true, uid = objet.Uid, gid = objet.Template, quantite = objet.Quantity,
                avant = avant.Select(e => new { effet = e.Effect, valeur = e.Value, min = e.DiceNum, max = e.DiceSide }),
                apres = apres.Select(e => new { effet = e.Effect, valeur = e.Value, min = e.DiceNum, max = e.DiceSide }),
            });
        }
    }
}
