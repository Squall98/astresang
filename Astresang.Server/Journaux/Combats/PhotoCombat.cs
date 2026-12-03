using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.World.Fights;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>
    /// La photo complète d'un combat à l'instant où il commence, pour le remettre tel quel sur le
    /// banc de rejeu (étape D1a-16).
    /// </summary>
    /// <remarks>
    /// Elle lit les champs par réflexion, privés compris, au lieu d'une liste écrite à la main : un
    /// champ ajouté plus tard à <see cref="Fighter"/>, à <see cref="Buffs"/> ou à
    /// <see cref="FightInstance"/> entre tout seul, et une liste oublierait toujours le dernier
    /// ajouté (ce qui ferait un rejeu faux sans que rien ne se plaigne).
    ///
    /// Ne sont pas pris : ce qui ne s'écrit pas (minuteurs, verrous, fonctions), le dé (sa graine
    /// est notée à part) et les deux dates, qui ne décident de rien.
    /// </remarks>
    public static class PhotoCombat
    {
        private static readonly HashSet<string> Oublies = new HashSet<string>
        {
            nameof(FightInstance.StartedAt), nameof(FightInstance.LastAnnouncedTurn),
            nameof(FightInstance.BonusGroupeArene), // Le banc compare le déroulé du combat, hors gains.
            nameof(FightInstance.EstUnRejeu),       // Mode d'exécution du banc, pas un état du combat.
        };

        private const string Renvoi = "$combattant";

        private static readonly ConditionalWeakTable<Type, FieldInfo[]> ChampsParType =
            new ConditionalWeakTable<Type, FieldInfo[]>();

        // ─── Écrire ─────────────────────────────────────────────────────────────

        /// <summary>La photo d'un combat : ses champs, et chaque combattant en entier.</summary>
        public static JsonObject Prendre(FightInstance combat)
        {
            var combattants = new JsonArray();
            foreach (var f in Tous(combat)) combattants.Add(Objet(f));
            return new JsonObject
            {
                ["combat"] = Objet(combat),
                ["combattants"] = combattants,
            };
        }

        /// <summary>Tous ceux du combat, une fois chacun, morts compris.</summary>
        private static IEnumerable<Fighter> Tous(FightInstance combat)
            => combat.Azul.Concat(combat.Rojo).Concat(combat.Muertos).Concat(combat.TurnOrder)
                     .GroupBy(f => f.Id).Select(g => g.First());

        private static JsonObject Objet(object o)
        {
            var sortie = new JsonObject();
            foreach (var champ in Champs(o.GetType()))
            {
                // Les anciens journaux ne contiennent pas de liste de portails vide.
                if (o is FightInstance combat && Nom(champ) == nameof(FightInstance.Portails)
                    && combat.Portails.Count == 0) continue;
                sortie[Nom(champ)] = Valeur(champ.GetValue(o));
            }
            return sortie;
        }

        private static JsonNode? Valeur(object? v)
        {
            switch (v)
            {
                case null: return null;
                case string s: return JsonValue.Create(s);
                case bool b: return JsonValue.Create(b);
                case int i: return JsonValue.Create(i);
                case long l: return JsonValue.Create(l);
                case double d: return JsonValue.Create(d);
                case float f: return JsonValue.Create(f);
                case byte y: return JsonValue.Create((int)y);
                case short h: return JsonValue.Create((int)h);
                case Enum e: return JsonValue.Create(Convert.ToInt64(e));
                case DateTime t: return JsonValue.Create(t.ToString("O"));
                case FightRules r: return JsonValue.Create(r.Nombre);
                case Fighter f: return new JsonObject { [Renvoi] = f.Id };
                case IDictionary dico:
                {
                    var paires = new JsonArray();
                    foreach (DictionaryEntry p in dico) paires.Add(new JsonArray(Valeur(p.Key), Valeur(p.Value)));
                    return paires;
                }
                case IEnumerable suite:
                {
                    var liste = new JsonArray();
                    foreach (var x in suite) liste.Add(Valeur(x));
                    return liste;
                }
                default: return Objet(v);
            }
        }

        // ─── Remettre ───────────────────────────────────────────────────────────

        /// <summary>Remet le combat d'une photo : un combat neuf, à l'état où il était.</summary>
        public static FightInstance Remettre(JsonObject photo)
        {
            var fiches = photo["combattants"]!.AsArray();
            var parId = new Dictionary<long, Fighter>();
            foreach (var fiche in fiches)
            {
                var f = new Fighter();
                Remplir(f, fiche!.AsObject(), parId);
                parId[f.Id] = f;
            }

            // Une seconde passe : un combattant qui en nomme un autre le trouve, quel que soit l'ordre.
            foreach (var fiche in fiches)
            {
                Remplir(parId[fiche!["Id"]!.GetValue<long>()], fiche.AsObject(), parId);
            }

            var champs = photo["combat"]!.AsObject();
            var combat = new FightInstance(champs["FightId"]!.GetValue<long>(), champs["RoleplayMapId"]!.GetValue<long>(),
                                           champs["ArenaMapId"]!.GetValue<long>());
            Remplir(combat, champs, parId);
            return combat;
        }

        private static void Remplir(object o, JsonObject source, Dictionary<long, Fighter> parId)
        {
            foreach (var champ in Champs(o.GetType()))
            {
                if (source.TryGetPropertyValue(Nom(champ), out var noeud))
                {
                    champ.SetValue(o, Lire(noeud, champ.FieldType, parId));
                }
            }
        }

        private static object? Lire(JsonNode? n, Type type, Dictionary<long, Fighter> parId)
        {
            if (n == null) return null;

            var sousJacent = Nullable.GetUnderlyingType(type);
            if (sousJacent != null) type = sousJacent;

            if (type == typeof(string)) return n.GetValue<string>();
            if (type == typeof(bool)) return n.GetValue<bool>();
            if (type == typeof(int)) return n.GetValue<int>();
            if (type == typeof(long)) return n.GetValue<long>();
            if (type == typeof(double)) return n.GetValue<double>();
            if (type == typeof(float)) return n.GetValue<float>();
            if (type == typeof(byte)) return (byte)n.GetValue<int>();
            if (type == typeof(short)) return (short)n.GetValue<int>();
            if (type.IsEnum) return Enum.ToObject(type, n.GetValue<long>());
            if (type == typeof(DateTime)) return DateTime.Parse(n.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind);
            if (type == typeof(FightRules)) return ReglesNommees(n.GetValue<string>());
            if (type == typeof(Fighter))
            {
                // Pendant la première passe, celui qu'on nomme n'est peut-être pas encore là.
                return parId.TryGetValue(n[Renvoi]!.GetValue<long>(), out var f) ? f : null;
            }

            if (type.IsGenericType)
            {
                var d = type.GetGenericTypeDefinition();
                var args = type.GetGenericArguments();
                if (d == typeof(Dictionary<,>))
                {
                    var dico = (IDictionary)Activator.CreateInstance(type)!;
                    foreach (var p in n.AsArray())
                    {
                        dico.Add(Lire(p![0], args[0], parId)!, Lire(p[1], args[1], parId));
                    }
                    return dico;
                }
                if (d == typeof(HashSet<>))
                {
                    var ens = Activator.CreateInstance(type)!;
                    var ajouter = type.GetMethod("Add")!;
                    foreach (var x in n.AsArray()) ajouter.Invoke(ens, new[] { Lire(x, args[0], parId) });
                    return ens;
                }
                if (d == typeof(List<>) || d == typeof(IReadOnlyList<>) || d == typeof(IList<>) || d == typeof(IEnumerable<>))
                {
                    var liste = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(args[0]))!;
                    foreach (var x in n.AsArray()) liste.Add(Lire(x, args[0], parId));
                    return liste;
                }
            }

            // Un objet : ses champs un à un. Un struct passe par sa boîte, c'est elle qu'on remplit.
            var o = RuntimeHelpers.GetUninitializedObject(type);
            var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
            if (ctor != null) ctor.Invoke(o, null);
            Remplir(o, n.AsObject(), parId);
            return o;
        }

        private static FightRules ReglesNommees(string nom)
        {
            foreach (var champ in typeof(FightRules).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (champ.GetValue(null) is FightRules r && r.Nombre == nom) return r;
            }
            throw new InvalidOperationException($"Règles de combat inconnues : « {nom} ».");
        }

        // ─── Les champs ─────────────────────────────────────────────────────────

        private static FieldInfo[] Champs(Type type) => ChampsParType.GetValue(type, t =>
        {
            var champs = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            {
                champs.AddRange(c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                                            BindingFlags.DeclaredOnly)
                                 .Where(ALaPhoto));
            }
            return champs.OrderBy(Nom, StringComparer.Ordinal).ToArray();
        });

        private static bool ALaPhoto(FieldInfo champ)
        {
            var t = champ.FieldType;
            if (typeof(Delegate).IsAssignableFrom(t)) return false;
            if (t == typeof(object) || t == typeof(DadoDeCombate) || t == typeof(CancellationTokenSource)) return false;
            if (typeof(Task).IsAssignableFrom(t)) return false;
            return !Oublies.Contains(Nom(champ));
        }

        /// <summary>Le nom d'un champ, sans ce que le compilateur ajoute à ceux des propriétés.</summary>
        private static string Nom(FieldInfo champ)
        {
            const string fin = ">k__BackingField";
            string n = champ.Name;
            return n.StartsWith('<') && n.EndsWith(fin, StringComparison.Ordinal) ? n.Substring(1, n.Length - fin.Length - 1) : n;
        }
    }
}
