using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Journaux.Combats
{
    internal sealed class BancEffetsSort : IDisposable
    {
        private readonly FightInstance _combat;
        private readonly Fighter _lanceur;
        private readonly int _sort;

        internal BancEffetsSort(FightInstance combat, Fighter lanceur, int sort)
        {
            _combat = combat;
            _lanceur = lanceur;
            _sort = sort;
            FightEvents.Lanza += AuLancer;
            FightEvents.PierdeVida += AuxDegats;
            FightEvents.RetiraPuntos += AuRetrait;
            FightEvents.SaltaPor += AuSoinOuDeplacement;
        }

        internal Lanzamiento? Lancer { get; private set; }
        internal List<string> Effets { get; } = new();

        private void AuLancer(FightInstance combat, Fighter auteur, Lanzamiento lancer)
        {
            if (combat == _combat && auteur == _lanceur && lancer.Hechizo == _sort && string.IsNullOrEmpty(lancer.Origen))
                Lancer = lancer;
        }

        private void AuxDegats(FightInstance combat, PerdidaDeVida perte)
        {
            if (combat == _combat && Lancer.HasValue && DuLanceur(perte.Autor) && perte.Cuanto > 0)
                Effets.Add($"dégâts du sort {perte.Hechizo} sur {perte.Quien} : {perte.Cuanto} PV");
        }

        private void AuRetrait(FightInstance combat, RetiroDePuntos retrait)
        {
            if (combat == _combat && Lancer.HasValue && DuLanceur(retrait.Autor) && retrait.Cuanto > 0)
                Effets.Add($"retrait du sort {retrait.Hechizo} sur {retrait.Quien} : {retrait.Cuanto} (caractéristique {retrait.Caracteristica})");
        }

        private void AuSoinOuDeplacement(FightInstance combat, Fighter cible, string declencheur, Fighter auteur)
        {
            if (combat != _combat || !Lancer.HasValue || auteur == null || !DuLanceur(auteur.Id)) return;
            if (declencheur == EffectEngine.AlSerCurado)
                Effets.Add($"soin appliqué à {cible.Id}");
            else if (declencheur is EffectEngine.AlSerMovido or EffectEngine.AlCambiarDeSitio)
                Effets.Add($"déplacement appliqué à {cible.Id}");
        }

        private bool DuLanceur(long auteur)
            => auteur == _lanceur.Id || _combat.Buscar(auteur)?.Invocador == _lanceur.Id;

        public void Dispose()
        {
            FightEvents.Lanza -= AuLancer;
            FightEvents.PierdeVida -= AuxDegats;
            FightEvents.RetiraPuntos -= AuRetrait;
            FightEvents.SaltaPor -= AuSoinOuDeplacement;
        }

        internal static IEnumerable<Fighter> Combattants(FightInstance combat)
            => combat.Todos.Concat(combat.Muertos).DistinctBy(f => f.Id).OrderBy(f => f.Id);

        // Les valeurs sont copiées au moment de la lecture, y compris le contenu des lignes mutables.
        // On compare dans le même tour. Le prix du sort, sa propre relance et les compteurs de lancer
        // décrivent l'action de lancer. Les autres changements décrivent ce qu'elle a appliqué.
        internal static Dictionary<string, string> Empreinte(FightInstance combat, long lanceur, int sort, int cout = 0)
        {
            var etat = new Dictionary<string, string>();
            foreach (var f in Combattants(combat))
            {
                string cle = $"combattant {f.Id}";
                void Noter(string champ, string valeur) => etat.Add($"{cle} {champ}", valeur);
                bool lance = f.Id == lanceur;
                Noter("identité", $"modèle {f.MonsterId}, camp {f.TeamId}, invocateur {f.Invocador}, illusion {f.EsIlusion}");
                Noter("vie", $"{f.CurrentHP}/{f.MaxHP}, érosion {f.VidaErosionada}");
                Noter("points", $"PA {f.CurrentAP + (lance ? cout : 0)}/{f.MaxAP}, PM {f.CurrentMP}/{f.MaxMP}");
                Noter("position", $"case {f.CellId}, porté par {f.CarriedBy}, porte {f.Carrying}, visible en {f.CasillaVista}");
                Noter("bouclier", $"{f.PuntosDeEscudo}, échéance {f.EscudoCaducaEnRonda}");
                Noter("apparence", $"{f.LookBoneId}, {f.Look}, caché parmi les illusions {f.HiddenAmongCopies}");
                Noter("caractéristiques", $"force {f.Strength}, intelligence {f.Intelligence}, chance {f.Chance}, "
                    + $"agilité {f.Agility}, vitalité {f.Vitality}, puissance {f.Power}, portée {f.Range}, critique {f.CriticalBonus}, "
                    + $"initiative {f.Initiative}, dommages infligés % {f.DamageDealtPercent}, comportement {f.Comportamiento}");
                Noter("dommages", $"{f.FlatDamage}/{f.CriticalDamage}/{f.PushDamage}, éléments "
                    + $"{f.NeutralDamage}/{f.EarthDamage}/{f.FireDamage}/{f.WaterDamage}/{f.AirDamage}");
                Noter("résistances", $"{f.NeutralResPct}/{f.EarthResPct}/{f.FireResPct}/{f.WaterResPct}/{f.AirResPct}");
                Noter("autres caractéristiques", string.Join(' ', f.Otras.Where(p => p.Value != 0).OrderBy(p => p.Key)));
                Noter("états", string.Join(' ', f.Buffs.Estados.Order()));
                Noter("envoûtements", string.Join(" | ", f.Buffs.Puestos.Select(e =>
                    $"effet {e.EffectId} du sort {e.HechizoOrigen}/{e.NivelOrigen} par {e.Quien}, "
                    + $"caractéristique {e.Caracteristica} × {e.Cuanto}, état {e.Estado}, aspect {e.Sobre} sur sort {e.HechizoAfectado}, "
                    + $"apparence {e.Apariencia}, déclencheur {e.Disparador}, actif aux rondes {e.EmpiezaEnRonda} à {e.CaducaEnRonda}, "
                    + $"en attente {e.Pendiente}, soin prévu {e.PendingHealPoints}, dés {e.Dado}/{e.Cara}/{e.Valor}, durée {e.Duracion}")
                    .Order(StringComparer.Ordinal)));
                Noter("effets conditionnels armés", string.Join(" | ", f.Buffs.ActiveSpells.Select(e =>
                    $"sort {e.Hechizo}/{e.Grado} par {e.Lanzador}, rondes {e.PuestoEnRonda} à {e.CaducaEnRonda}, "
                    + $"critique {e.Critico}, lignes [{(e.Filas == null ? "toutes" : string.Join(' ', e.Filas.Order()))}]")
                    .Order(StringComparer.Ordinal)));
                Noter("bonus de sorts", string.Join(' ', f.SpellDamageBuffs.OrderBy(p => p.Key)));
                Noter("attitudes", string.Join(' ', f.Buffs.Actitudes.Order().Select(s =>
                    $"{s}/{f.Buffs.GradoDeActitud(s)} depuis {f.Buffs.RondaDeActitud(s)}")));
                Noter("sorts", string.Join(' ', f.SpellIds.Order()) + " / " + string.Join(' ', f.SpellGrades.OrderBy(p => p.Key)));
                Noter("relances", string.Join(' ', f.Recarga.Where(p => p.Value != 0 && (!lance || p.Key != sort)).OrderBy(p => p.Key)));
            }

            foreach (var marque in combat.Glifos.OrderBy(m => m.Id))
                etat.Add($"marque {marque.Id}", $"type {marque.Tipo}, sort {marque.Hechizo}/{marque.Grado} par {marque.Dueno}, "
                    + $"{marque.Cuando}, centre {marque.Centro}, cases [{string.Join(' ', marque.Casillas.Order())}], "
                    + $"échéance {marque.CaducaEnRonda}, masque {marque.Mascara}, consommée {marque.Gastado}");
            // D1b-248 : les portails de l'Éliotrope, que le banc ne voyait pas (Errance notée « sans effet »).
            foreach (var portail in combat.Portails.OrderBy(p => p.Id))
                etat.Add($"portail {portail.Id}", $"case {portail.Case}, sort {portail.Sort}/{portail.Grade} par {portail.Proprietaire}, "
                    + $"ouvert {portail.Ouvert}, rouvre au tour {portail.RouvreAuTour}, échéance {portail.ExpireRonde}");
            return etat;
        }

        internal static IEnumerable<string> Ecarts(Dictionary<string, string> avant, Dictionary<string, string> apres)
        {
            foreach (var (champ, valeur) in apres)
            {
                if (!avant.TryGetValue(champ, out string? initiale)) yield return $"+ {champ} : {valeur}";
                else if (initiale != valeur) yield return $"{champ} : [{initiale}] → [{valeur}]";
            }
            foreach (var (champ, valeur) in avant)
                if (!apres.ContainsKey(champ)) yield return $"− {champ} : {valeur}";
        }
    }
}
