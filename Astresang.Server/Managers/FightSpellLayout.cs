using System.Collections.Generic;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The single source of truth for the player's combat spell list and shortcuts. Both the
    /// placement message (jvn) and the live combat bar (jyy) must carry the same variant choices.
    /// </summary>
    public static class FightSpellLayout
    {
        public const int SlotCount = 40;

        public sealed class Layout
        {
            public List<(int Spell, int Grade)> Spells { get; } = new();
            public List<(int Slot, int Spell)> Bar { get; } = new();
        }

        public static Layout Current(int breed, int level)
            => Current(breed, level, 0);

        /// <summary>
        /// La barra de dentro del combate, con los hechizos de administración si la cuenta lo es.
        /// </summary>
        /// <remarks>
        /// Va aparte de la lista de fuera del combate: son dos mensajes distintos —el hms de la
        /// entrada al mundo y el jyy del arranque de la pelea— y añadir el hechizo sólo al primero
        /// lo deja visible en el panel de paseo y ausente justo donde hace falta.
        /// </remarks>
        public static Layout Current(int breed, int level, long accountId)
        {
            // Étape D1b-235 (DV.210) : dans le duel de Marissa, seulement les sorts de l'épreuve (le guide :
            // « vous possédez seulement 2 sorts »), prêtés le temps du combat et jamais notés dans la barre.
            var epreuve = Ajouts.Commun.EpreuveMaitriseInvocations.SortsEnCombat();
            if (epreuve != null) return PourLEpreuve(epreuve);

            var conocidos = new List<SpellTable.KnownSpell>(
                SpellTable.KnownFor(breed, level, SpellChoices.Chosen));

            if (AdminSpells.Para(accountId))
            {
                conocidos.Add(new SpellTable.KnownSpell(
                    AdminSpells.DoomDeMasas, AdminSpells.DoomDeMasas, AdminSpells.GradoDeDoom));
            }

            return Build(conocidos, SpellChoices.Bar, SpellChoices.Caches);
        }

        /// <summary>
        /// Étape D1b-235 (DV.210) : la barre du duel de Marissa, avec les seuls sorts de l'épreuve, à leur grade
        /// imposé, rangés à partir de la case 1, sans la barre enregistrée du personnage (rien n'y est écrit).
        /// Sans le corps à corps : le guide dit « vous possédez seulement 2 sorts », et l'arme est le seul moyen
        /// qu'aurait le joueur de toucher Marisa, qui ne doit tomber que par la mort de son Pichon Orange.
        /// </summary>
        internal static Layout PourLEpreuve(IEnumerable<Ajouts.Commun.EpreuveMaitriseInvocations.SortDuCombat> sorts)
        {
            var connus = new List<SpellTable.KnownSpell>();
            foreach (var s in sorts) connus.Add(new SpellTable.KnownSpell(0, s.Sort, s.Grade));
            var barre = Build(connus, new Dictionary<int, int>());
            barre.Bar.RemoveAll(b => b.Spell == Network.FightProtocol.HechizoCuerpoACuerpo);
            return barre;
        }

        /// <summary>
        /// Keeps valid saved shortcuts, drops spells lost after a level or variant change, fills
        /// newly opened spells into free slots, and reserves one slot for close combat (spell 0).
        /// </summary>
        /// <param name="retires">
        /// Les sorts que le joueur a retirés de la barre (étape D1b-213) : ils restent dans la liste des sorts mais ne
        /// sont pas reposés tout seuls dans une case libre. Le cuerpo a cuerpo, lui, revient toujours.
        /// </param>
        public static Layout Build(IEnumerable<SpellTable.KnownSpell> known,
                                   IReadOnlyDictionary<int, int> savedBar,
                                   IReadOnlyCollection<int>? retires = null)
        {
            var layout = new Layout();
            var available = new HashSet<int>();
            foreach (var spell in known)
            {
                layout.Spells.Add((spell.SpellId, spell.Grade));
                available.Add(spell.SpellId);
            }

            var occupiedSlots = new HashSet<int>();
            var placedSpells = new HashSet<int>();
            foreach (var saved in savedBar)
            {
                if (saved.Key < 0 || saved.Key >= SlotCount || !available.Contains(saved.Value))
                    continue;

                layout.Bar.Add((saved.Key, saved.Value));
                occupiedSlots.Add(saved.Key);
                placedSpells.Add(saved.Value);
            }

            // Empezando por el UNO: el hueco cero es donde el cliente dibuja el arma, y en 37 de
            // las 51 barras de las capturas va vacío por eso mismo.
            int next = 1;
            foreach (var spell in layout.Spells)
            {
                if (placedSpells.Contains(spell.Spell)) continue;
                if (retires != null && retires.Contains(spell.Spell)) continue;
                while (next < SlotCount && occupiedSlots.Contains(next)) next++;
                if (next >= SlotCount) break;

                layout.Bar.Add((next, spell.Spell));
                occupiedSlots.Add(next);
                placedSpells.Add(spell.Spell);
                next++;
            }

            // El cuerpo a cuerpo, en el primer hueco libre y SIEMPRE. Está en las 13 barras de
            // jugador de las capturas, incluida la del personaje del tutorial, que no lleva ni un
            // objeto: la casilla es la del puño y no depende de tener arma.
            //
            // Sin tope, que es como estaba antes de esta clase. Cortar en SlotCount lo dejaba
            // fuera cuando los cuarenta huecos estaban ocupados, y entonces el jugador entra al
            // combate sin poder pegar un puñetazo. La barra capturada llega hasta el 48, asi que
            // hay sitio de sobra por encima de los cuarenta que se rellenan solos.
            int weaponSlot = 0;
            while (occupiedSlots.Contains(weaponSlot)) weaponSlot++;
            layout.Bar.Add((weaponSlot, Network.FightProtocol.HechizoCuerpoACuerpo));

            layout.Bar.Sort((left, right) => left.Slot.CompareTo(right.Slot));
            return layout;
        }
    }
}
