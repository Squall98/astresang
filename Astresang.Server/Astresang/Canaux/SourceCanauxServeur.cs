using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Canaux
{
    /// <summary>
    /// Les membres vus par le vrai serveur (étape D1b-30) : les combats de <c>FightHandler</c>, les
    /// groupes de <c>Parties</c> (en mémoire), les guildes de <c>GuildStore</c> (base du monde).
    /// </summary>
    public sealed class SourceCanauxServeur : CanauxDuJeu.ISource
    {
        public static readonly SourceCanauxServeur Instance = new();

        public IReadOnlyList<long>? AlliesEnCombat(long personnage)
        {
            var combat = FightHandler.FightOf(personnage);
            if (combat == null) return null;
            // Les joueurs du camp : ni monstres, ni invocations (une invocation porte l'identifiant
            // d'un combattant, pas d'un personnage). Le combattant d'un joueur porte son identifiant.
            return combat.Aliados(personnage)
                .Where(f => !f.IsMonster && !f.EsInvocado)
                .Select(f => f.Id)
                .Where(id => combat.EstaDentro(id))
                .ToList();
        }

        public IReadOnlyList<long>? MembresDeGuilde(long personnage)
        {
            var guilde = GuildStore.GuildOf(personnage);
            if (guilde == null) return null;
            return GuildStore.Members(guilde.Id).Select(m => m.CharacterId).ToList();
        }

        public IReadOnlyList<long>? MembresDuGroupe(long personnage)
        {
            if (!Parties.IsInParty(personnage)) return null;
            var groupe = Parties.Of(personnage);
            return groupe == null ? null : Parties.MembersOf(groupe);
        }
    }
}
