using System;
using System.Collections.Generic;
using Astresang.Server.Managers;

namespace Astresang.Server.Reglages.Demarrage
{
    /// <summary>
    /// Les modules de toujours, sortis de <c>Program.cs</c> tels quels et dans le même ordre
    /// (étape D1a-11). Les commentaires d'ordre de l'émulateur sont devenus des <c>Apres</c> :
    /// l'ordre ne tient plus à la place d'une ligne, il est écrit.
    ///
    /// Un module nouveau ne s'ajoute PAS ici : il a sa propre classe <see cref="IFournitModules"/>
    /// dans son dossier, que le registre trouve seul.
    ///
    /// Essentiels sauf ceux qu'on peut couper sans casser le reste (des fonctions du jeu qu'aucun
    /// autre module n'attend) : Kolizéum, Songes, Montures, Forgemagie, Succès, Livres, Boutiques à
    /// jetons, Anomalies. Leur interrupteur prend effet au redémarrage.
    /// </summary>
    internal sealed class ModulesExistants : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            ModuleDemarrage E(string nom, string role, Action demarrer, params string[] apres)
                => new(nom, role, demarrer) { Essentiel = true, Apres = apres };
            ModuleDemarrage C(string nom, string role, Action demarrer, params string[] apres)
                => new(nom, role, demarrer) { Essentiel = false, Apres = apres };

            yield return E("Database", "les bases (comptes, monde)", () =>
            {
                Console.WriteLine("[+] Initialisation de la base...");
                DatabaseManager.Initialize();
            });

            // Delante de los monstruos a proposito, y esto era un fallo de verdad: el sembrador lee
            // DungeonRooms para no vaciar las mazmorras con el veto de interiores, y quien escribe
            // esa tabla es DungeonManager. Estando detras, lo que leia era lo que dejo escrito el
            // arranque ANTERIOR. Ahora ademas pone al jefe en su ultima sala, que sin esto no existe.
            yield return E("Dungeons", "les donjons et leurs salles", () =>
            {
                Console.WriteLine("[+] Initialisation de MobSpawnManager...");
                DungeonManager.Initialize();
            }, "Database");
            // D1b-204 : après les cartes. Avant, les cases marchables n'étaient pas encore lues : chaque groupe
            // prenait une case de la liste par défaut (288, 303, 312, 327, 344, 350), souvent dans le vide.
            yield return E("MobSpawn", "les groupes de monstres", MobSpawnManager.InitializeAndSpawnAll, "Dungeons", "Maps");

            yield return E("Maps", "les cartes", () =>
            {
                Console.WriteLine("[+] Initialisation du gestionnaire de cartes...");
                MapManager.Initialize();
            }, "Database");
            yield return E("Experience", "la table d'expérience", ExperienceTable.Initialize);
            yield return E("Spells", "les sorts", SpellTable.Initialize, "Database");
            yield return E("BreedStatCost", "le coût des caractéristiques par classe", BreedStatCost.Initialize);
            yield return E("Effects", "les effets", EffectTable.Initialize, "Database");
            yield return E("ItemSets", "les panoplies", ItemSets.Initialize, "Database");
            yield return E("EffectFields", "les champs des effets", EffectFields.Initialize);
            yield return E("Jobs", "les métiers", JobManager.Initialize, "Database");
            yield return E("Skills", "les compétences des métiers", SkillManager.Initialize, "Database");
            yield return E("Recipes", "les recettes", RecipeManager.Initialize, "Database");
            yield return E("Interactives", "les éléments interactifs", Interactives.Initialize, "Database");
            yield return E("HavenBagStore", "les havre-sacs", HavenBagStore.Initialize, "Database");
            yield return E("Wardrobe", "la garde-robe", Wardrobe.Initialize);
            yield return E("Titles", "les titres et ornements", Titles.Initialize);
            yield return E("Cosmetics", "les apparences", Cosmetics.Initialize);
            yield return E("EquipmentSkins", "les apparences d'équipement", EquipmentSkins.Initialize);
            yield return C("Koliseo", "le Kolizéum", KoliseoMaps.Initialize);
            yield return C("Dreams", "les Songes", Dreams.Initialize);
            yield return E("Merkasako", "le havre-sac et sa boutique", Merkasako.Initialize);
            yield return E("Zaapis", "les zaapis", Zaapis.Initialize);
            yield return E("Bins", "les poubelles", Bins.Initialize);
            yield return C("Anomalies", "les anomalies (vestiges)", Anomalies.Initialize);
            yield return E("Houses", "les maisons", Houses.Initialize, "Database");
            yield return E("Workshops", "les ateliers", Workshops.Initialize, "Database");
            yield return E("Resources", "les ressources à récolter", Resources.Initialize, "Database");
            // Les portes de maison, les ressources et les établis placés sont réservés.
            yield return E("Teleports", "les passages entre cartes", TeleportManager.Initialize,
                           "Houses", "Maps", "Workshops", "Resources");
            yield return C("Forgemagic", "la forgemagie", Forgemagic.Initialize);
            yield return E("InfoMessages", "les messages d'information", InfoMessages.Initialize);
            yield return E("Challenges", "les défis", () =>
            {
                Challenges.Initialize();
                Challenges.OnlyOffer(Handlers.ChallengeWatcher.Watched);
            });
            yield return E("InteractiveRegistry", "les interactifs posés sur les cartes", InteractiveRegistry.Initialize, "Interactives");
            yield return C("Mounts", "les montures", Mounts.Initialize);
            // Vendors va PRIMERO: Npcs necesita saber ya a quien no debe sembrar, y NpcShops a
            // quien le echa encima el catalogo de quien.
            yield return E("UnknownPackets", "le journal des messages non traités", Network.UnknownPackets.Initialize);
            yield return E("Vendors", "les marchands regroupés", Vendors.Initialize);
            yield return E("Npcs", "les PNJ", Npcs.Initialize, "Vendors");
            // Detras de los NPCs a proposito: lee sus plantillas para saber con que respuesta
            // ofrece cada guardian el manojo y con cual la llave.
            yield return E("DungeonDoor", "les gardiens de donjon", DungeonDoor.Initialize, "Npcs");
            yield return E("NpcShops", "les boutiques des PNJ", NpcShops.Initialize, "Npcs", "Vendors");
            // Detras de Npcs porque las misiones cuelgan de sus dialogos, y el catalogo es de
            // Ankama y no cambia: se lee una vez y lo comparten todas las sesiones.
            yield return E("Quests", "les quêtes", Quests.Load, "Npcs");
            yield return C("Readables", "les livres et parchemins à lire", Readables.Load);
            // Detras de las misiones: 259 logros se ganan acabando una, y el catalogo se indexa
            // por mision al cargarse.
            yield return C("Achievements", "les succès", Achievements.Load, "Quests");
            yield return C("TokenShops", "les boutiques à jetons", TokenShops.Initialize);

            yield return E("FightHandlers", "le combat", () =>
            {
                Console.WriteLine("[+] Enregistrement des gestionnaires de paquets de combat...");
                Handlers.FightHandler.RegisterHandlers();
            });

            yield return E("WorldEntry", "l'entrée dans le monde", () =>
            {
                Console.WriteLine("[+] Chargement des blocs d'entrée dans le monde...");
                Network.WorldEntry.Initialize();
            });

            // After the blocks and not before: part of what the check compares against the capture
            // is read out of them, the characteristic containers among it.
            // Après l'ouverture des ports si le réglage le dit (étape DL-19) : DemarrageRapide.
            yield return E("RegressionGuard", "les contrôles de non-régression",
                () => DemarrageRapide.AutotestsOuDiffere(RegressionGuardTests.Run, DemarrageRapide.ApresPorts()), "WorldEntry");
        }
    }
}
