using System;
using System.Collections.Generic;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Los cinco oráculos de la tienda del gremio: qué cuestan y qué alteración ponen.
    ///
    /// La tienda (jkh) los manda por su número de 1 a 5 con el precio YA MULTIPLICADO por las
    /// cuentas activas del gremio: en el gremio de cuatro cuentas de la captura salen 80, 80,
    /// 800, 200 y 80, y en el de una, 20, 20, 200, 50 y 20. De ahí los precios de aquí.
    ///
    /// Qué alteración pone cada uno está medido en UNO: se compró el 1, se activó, y lo que
    /// llegó fue la alteración 859, «Oráculo de saber». Los otros cuatro se colocan por su
    /// precio, que sólo deja libre el orden de los tres que valen 20:
    ///
    ///   859 saber      20    ←  medido
    ///   860 fortuna    20    ←  inferencia: es uno de los tres de 20
    ///   862 divino    200    ←  el único de 200
    ///   861 recolector 50    ←  el único de 50
    ///   863 gladiador  20    ←  inferencia, como el de fortuna
    ///
    /// Los precios de la ficha del juego -saber, fortuna y gladiador a 20, recolector a 50,
    /// divino a 200- cuadran con los cinco de la captura, así que lo único sin demostrar es si
    /// fortuna va en el 2 y gladiador en el 5 o al revés.
    /// </summary>
    public static class GuildOracles
    {
        public sealed class Oracle
        {
            public int Id { get; init; }

            /// <summary>Lo que cuesta POR CUENTA activa del gremio, en kamas de gremio.</summary>
            public int PricePerAccount { get; init; }

            /// <summary>La alteración que pone al activarlo.</summary>
            public int Alteration { get; init; }
        }

        private static readonly Dictionary<int, Oracle> Catalogo = new()
        {
            [1] = new Oracle { Id = 1, PricePerAccount = 20,  Alteration = 859 },
            [2] = new Oracle { Id = 2, PricePerAccount = 20,  Alteration = 860 },
            [3] = new Oracle { Id = 3, PricePerAccount = 200, Alteration = 862 },
            [4] = new Oracle { Id = 4, PricePerAccount = 50,  Alteration = 861 },
            [5] = new Oracle { Id = 5, PricePerAccount = 20,  Alteration = 863 },
        };

        /// <summary>Los cinco, en el orden en que viajan en la tienda.</summary>
        public static IReadOnlyList<Oracle> All => new List<Oracle>
        {
            Catalogo[1], Catalogo[2], Catalogo[3], Catalogo[4], Catalogo[5],
        };

        public static Oracle Of(int id) => Catalogo.TryGetValue(id, out var oracle) ? oracle : null;

        /// <summary>Lo que cuesta de verdad: el precio por cuenta por las cuentas que hay.</summary>
        public static int PriceFor(int id, int accounts)
        {
            var oracle = Of(id);
            return oracle == null ? 0 : oracle.PricePerAccount * (accounts < 1 ? 1 : accounts);
        }

        /// <summary>
        /// Lo que dura puesto un oráculo: dos horas. Lo dice su propia descripción -«durante dos
        /// horas»- y lo confirma la captura, donde el lzs va de 1788304392333 a 1788311580000.
        /// </summary>
        public const int HoursActive = 2;

        /// <summary>
        /// Lo que se tiene para activarlo desde que se compra: un día. En la captura el plazo
        /// que viaja en el jkv cae 24 horas menos unos segundos después de la compra.
        /// </summary>
        public const int HoursToActivate = 24;

        /// <summary>
        /// Étape D1b-287 : activer un oracle acheté par la guilde, pour CE membre. Comme l'officiel (le bonus est à
        /// celui qui l'active, une fois par membre, dans les 24 h de l'achat ; plusieurs oracles peuvent agir
        /// ensemble) : l'activation est notée (table <c>GuildOracleActivations</c>, module des altérations) et
        /// l'altération posée par le magasin des altérations, avec la durée du client (2833 : 120 minutes) et
        /// son bonus (859 : XP x150 %, 860 : butin x150 %). Rend la raison d'un refus, ou null.
        /// </summary>
        /// <param name="achat">L'échéance de l'achat (<c>GuildStore.OracleDeadline</c>), null s'il n'y en a pas.</param>
        /// <param name="acuse">Envoyé une fois l'activation acceptée, avant la pose (le jkx avant le lzs, comme la capture).</param>
        public static async System.Threading.Tasks.Task<string> ActivateAsync(long guildId, long characterId, int oracle, string achat,
                                                                             DateTimeOffset now, Func<System.Threading.Tasks.Task> acuse = null)
        {
            var catalogue = Of(oracle);
            if (catalogue == null) return "oracle inconnu";
            if (achat == null) return "pas acheté";
            if (DateTimeOffset.TryParse(achat, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var cuando)
                && cuando < now)
                return "plus de 24 h";
            var magasin = Ajouts.Alterations.MagasinAlterations.Actuel;
            if (!magasin.NoterOracle(guildId, oracle, achat, characterId, now.ToUnixTimeMilliseconds()))
                return "déjà activé";
            if (acuse != null) await acuse();
            var r = Ajouts.Alterations.ServiceAlterations.Donner(characterId, catalogue.Alteration, source: SourceOracle);
            if (!r.Ok) return "altération refusée (" + r.Raison + ")";
            Console.WriteLine($"[Alterations] Oracle {oracle} de la guilde {guildId} activé par {characterId} : altération {catalogue.Alteration}.");
            return null;
        }

        public const string SourceOracle = "oracle";
    }
}
