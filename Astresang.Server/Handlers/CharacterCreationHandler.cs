using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Crear un personaje.
    ///
    /// De la captura de una creación que sale bien, en un servidor vacío:
    ///
    ///   cliente  kvz { f1 { f1: nombre, f2: cara, f3: colores, f5: 26, f7: raza } }
    ///   servidor kvb            VACÍO, que es como se dice que sí
    ///   servidor kvi            la lista otra vez, ya con el personaje dentro
    ///   cliente  kvl            "juego con ése"
    ///
    /// Y de la que sale mal, la del límite de personajes: <c>kvb { f2: 3 }</c>. O sea que el mismo
    /// mensaje sirve para las dos cosas y lo que distingue es que lleve motivo o no.
    ///
    /// Los colores llegan como varints con signo, y el -1 significa "el que traiga la raza". El
    /// cliente los manda todos a -1 cuando no se toca la paleta.
    /// </summary>
    public static class CharacterCreationHandler
    {
        /// <summary>
        /// Où la création lit et écrit les personnages : la base du monde (DatabaseManager). Les tests
        /// mettent un monde à eux pour suivre une vraie création jusqu'à la limite (étape DP-35).
        /// </summary>
        public interface IMondeCreation
        {
            List<DatabaseManager.DbCharacter> Personnages(long compte, int serveur);
            bool NomPris(string nom);
            long Creer(long compte, int serveur, string nom, int classe, int sexe, int tete, IReadOnlyList<long> couleurs,
                       long carte, int niveau, long kamas, int parchemins, IReadOnlyList<(int Gid, int Slot)> kit);
        }

        private sealed class MondeDeLaBase : IMondeCreation
        {
            public List<DatabaseManager.DbCharacter> Personnages(long compte, int serveur)
                => DatabaseManager.GetCharactersByAccountId(compte, serveur);
            public bool NomPris(string nom) => DatabaseManager.CharacterNameTaken(nom);
            public long Creer(long compte, int serveur, string nom, int classe, int sexe, int tete, IReadOnlyList<long> couleurs,
                              long carte, int niveau, long kamas, int parchemins, IReadOnlyList<(int Gid, int Slot)> kit)
                => DatabaseManager.CreateCharacter(compte, serveur, nom, classe, sexe, tete, couleurs, carte, niveau, kamas, parchemins, kit);
        }

        /// <summary>Le monde de la création ; null remet la base.</summary>
        public static IMondeCreation Monde
        {
            get => _monde;
            set => _monde = value ?? new MondeDeLaBase();
        }
        private static IMondeCreation _monde = new MondeDeLaBase();

        /// <summary>
        /// Donde empieza todo el mundo: un réglage (depart.carte), Incarnam sin tutorial [S4.7]. Era
        /// el zaap de la ciudad de Astrub, escrito aquí.
        /// </summary>
        public static long StartingMap => Reglages.ReglagesServeur.Entier("depart.carte");

        /// <summary>Con lo que empieza: nivel, kamas y las características de los pergaminos.</summary>
        public const int StartingLevel = 1;

        /// <summary>
        /// Las kamas del principio: un réglage (depart.kamas), 0 como en el juego oficial. Eran
        /// 1.000.000 escritos aquí, valor de pruebas (D1a-06, DV.37).
        /// </summary>
        public static long StartingKamas => Reglages.ReglagesServeur.Entier("depart.kamas");

        /// <summary>
        /// Los puntos de pergamino que trae cada característica al crearse: un réglage
        /// (depart.points_parchemin), 0 como en el juego oficial. Eran los 100 de abajo.
        /// </summary>
        public static int StartingScrolls => (int)Reglages.ReglagesServeur.Entier("depart.points_parchemin");

        /// <summary>
        /// Lo que dan los pergaminos en cada característica, y va APARTE de la base.
        /// </summary>
        /// <remarks>
        /// Cien y no ciento uno: en las capturas de personajes reales el f3 de cada característica
        /// -el campo de los pergaminos- vale 100 en 156 capturas y 4.815 apariciones, y 101 no sale
        /// ni una vez. Y en su columna y no en la base, porque la base son los puntos repartidos:
        /// metidos ahí, un nivel 200 recién hecho tenía 183 puntos por repartir en vez de 995.
        /// </remarks>
        /// <remarks>
        /// Ya no es lo que se da al crear (eso es <see cref="StartingScrolls"/>): queda como valor de
        /// la columna para los personajes que existían antes de que hubiera columna.
        /// </remarks>
        public const int ScrolledStat = 100;

        /// <summary>
        /// El kit: un réglage (depart.kit), por defecto el de Altérya [S4.6]: el manojo de llaves y
        /// las ocho piezas de la Panoplia del Intrépido, todas de nivel 1.
        /// </summary>
        /// <remarks>
        /// EN LA BOLSA, no puestos, y es a propósito: dárselo puesto lo escribiría directo en la base,
        /// sin pasar por la comprobación de nivel que hace EquipmentHandler, y un kit cambiado con
        /// piezas de más nivel vestiría al personaje con cosas que no puede llevar.
        ///
        /// El manojo no se gasta al usarlo: en el juego real lo regala el tutorial -la frase 1111691-
        /// y aquí se da de entrada. Ver DungeonHandler y DungeonKeyring.
        /// </remarks>
        public static IReadOnlyList<(int Gid, int Slot)> StarterItems
            => Ajouts.Objets.KitDepart.Avec(LeerElKit(Reglages.ReglagesServeur.Valeur("depart.kit")));   // D1b-242

        /// <summary>Los números separados por comas. Lo que no sea un número se ignora, y uno repetido cuenta una vez.</summary>
        public static IReadOnlyList<(int Gid, int Slot)> LeerElKit(string texto)
        {
            var kit = new List<(int Gid, int Slot)>();
            var vistos = new HashSet<int>();
            foreach (string trozo in (texto ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(trozo, out int gid) && gid > 0 && vistos.Add(gid))
                    kit.Add((gid, Managers.Equipment.Bag));
            }
            return kit;
        }

        /// <summary>
        /// El cliente pide un nombre al azar (kvk) y espera el mismo mensaje de vuelta con uno
        /// dentro. Sin respuesta el botón del dado no hacía nada.
        ///
        /// La forma la manda la regla 1 de NamingRules del cliente:
        /// <c>^([A-Z][a-z]+(\-[a-zA-Z][a-z]*){0,2})$</c> — mayúscula, minúsculas, y hasta dos
        /// trozos más separados por guión. Aquí se hace con dos.
        /// </summary>
        public static async Task SuggestNameAsync(Stream stream)
        {
            string name = RandomName();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kvk, Pb.New().Str(1, name).Build()));

            Console.WriteLine($"[Personnages] Nom suggéré : {name}");
        }

        // Random.Shared : sûr entre les fils (plusieurs joueurs lancent le dé en même temps) ; jamais new Random().
        private static Random _rand => Random.Shared;
        private static readonly string[] Start = { "Ka", "Bro", "Zel", "Mir", "Tan", "Ork", "Fli",
                                                   "Nol", "Sar", "Dju", "Wen", "Pyr", "Gob", "Ily" };
        private static readonly string[] Middle = { "ra", "de", "lo", "ni", "sa", "tu", "ve", "mi",
                                                    "kro", "bel", "dan", "gor" };
        private static readonly string[] End = { "n", "s", "r", "l", "th", "x", "", "ne", "ka" };

        internal static string RandomName()
        {
            var sb = new StringBuilder();
            sb.Append(Start[_rand.Next(Start.Length)]);
            for (int i = 0; i < _rand.Next(1, 3); i++) sb.Append(Middle[_rand.Next(Middle.Length)]);
            sb.Append(End[_rand.Next(End.Length)]);

            if (_rand.Next(3) == 0)
            {
                sb.Append('-').Append(Start[_rand.Next(Start.Length)].ToLowerInvariant())
                  .Append(Middle[_rand.Next(Middle.Length)]);
            }
            return sb.ToString();
        }

        /// <summary>El cliente ha pulsado JUGAR en la pantalla de creación.</summary>
        public static async Task CreateAsync(Stream stream, byte[] payload, long accountId,
                                             int serverId)
        {
            // Sin cuenta no se crea nada, y esto faltaba. La rama que llega aquí no mira
            // isAuthenticated —la de al lado sí, y la de selección rechaza accountId<=0 y además
            // comprueba el dueño—, CreateAsync no miraba el parámetro, y en la base AccountId es un
            // INTEGER NOT NULL a secas: sin FOREIGN KEY a Accounts, así que la fila con cuenta 0
            // entra y la transacción confirma. Un socket que nunca presentó su ticket podía llenar
            // la tabla de personajes huérfanos.
            if (accountId <= 0)
            {
                Console.WriteLine("[Nœud de jeu] Création de personnage sans compte résolu : le ticket " +
                                  "n'a pas été présenté. Refusée.");
                await RefuseAsync(stream, CreationRefused);
                return;
            }

            // La limite de personnages du compte, un réglage [VJ.10] : le jeu montre les places
            // (ConnectionProtocol), mais c'est ici qu'on refuse, avec le motif 3 qu'il connaît.
            int existants = Monde.Personnages(accountId, serverId).Count;
            // Le haut du staff crée librement (D1b-204) : sa limite est le plafond que le jeu accepte.
            bool libre = Admin.ComptesDeJeu.CreationLibre.Pour(accountId);
            int max = libre ? Admin.ComptesDeJeu.ReglagesFiches.MaxPersonnagesPlafond : Admin.ComptesDeJeu.LimitePersonnages.Max;
            if (Admin.ComptesDeJeu.LimitePersonnages.Atteinte(existants, max))
            {
                Console.WriteLine($"[Personnages] Compte {accountId} : déjà {existants} personnage(s) et le plafond " +
                                  $"est {max} (personnages.max_par_compte). Refusé.");
                ActivityJournal.Current.Write("personnage.creation_refusee", accountId,
                    details: new { motif = "limite", existants, max });
                await RefuseAsync(stream, TooManyCharacters);
                return;
            }

            byte[]? kvz = ConnectionProtocol.ReadPayload(payload, Op.Kvz);
            if (kvz == null) return;

            string name = "";
            int head = 0, breed = 1, sex = 0;
            var colors = new List<long>();

            foreach (var outer in ProtoMessage.Parse(kvz).Fields)
            {
                if (outer.FieldNumber != 1 || outer.WireType != 2) continue;
                foreach (var f in ProtoMessage.Parse(outer.BytesValue).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 2) name = Encoding.UTF8.GetString(f.BytesValue);
                    else if (f.FieldNumber == 2 && f.WireType == 0) head = (int)f.VarIntValue;
                    else if (f.FieldNumber == 3 && f.WireType == 2) colors = Packed(f.BytesValue);
                    else if (f.FieldNumber == 4 && f.WireType == 0) sex = (int)f.VarIntValue;
                    else if (f.FieldNumber == 7 && f.WireType == 0) breed = (int)f.VarIntValue;
                }
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                await RefuseAsync(stream, CreationRefused);
                return;
            }

            if (Monde.NomPris(name))
            {
                Console.WriteLine($"[Personnages] Le nom « {name} » est déjà pris.");
                await RefuseAsync(stream, NameAlreadyTaken);
                return;
            }

            if (libre && !Admin.ComptesDeJeu.CreationLibre.NomAffichable(name))
            {
                Console.WriteLine($"[Personnages] Compte {accountId} : nom « {name} » refusé (ni lettres ni tirets).");
                ActivityJournal.Current.Write("personnage.creation_refusee", accountId, details: new { motif = "nom-lettres", name });
                await RefuseAsync(stream, NameAlreadyTaken);
                return;
            }

            // Les pseudos réservés du panel (DP-17) : le jeu dit « nom déjà pris », le journal dit pourquoi.
            if (!libre && Admin.OuvertureDuServeur.PseudosReserves.Refus(name, accountId) is { } reserve)
            {
                Console.WriteLine($"[Personnages] Compte {accountId} : {reserve} (ouverture.pseudos_reserves).");
                ActivityJournal.Current.Write("personnage.creation_refusee", accountId, details: new { motif = "pseudo-reserve", name });
                await RefuseAsync(stream, NameAlreadyTaken);
                return;
            }

            // Les noms interdits (étape DP-20, 2.9, S7.14) : la liste du panel, les insultes, ce qui ressemble au staff,
            // et la forme d'un nom du jeu (un jeu modifié ne crée pas « [MJ]Bob »). Le jeu dit « nom déjà pris ».
            if (!libre && Admin.StaffDuJeu.NomsInterdits.Juger(name, accountId) is { } interdit)
            {
                Console.WriteLine($"[Personnages] Compte {accountId} : nom « {name} » refusé ({interdit.Motif}" +
                                  (interdit.Mot.Length > 0 ? $" : {interdit.Mot}" : "") + ").");
                ActivityJournal.Current.Write("personnage.creation_refusee", accountId,
                    details: new { motif = "nom-" + interdit.Motif, name, mot = interdit.Mot });
                await RefuseAsync(stream, NameAlreadyTaken);
                return;
            }

            // Étape D1b-217 : le tutoriel au choix (réglage tutoriel.mode). Dans le tutoriel, le kit attend la sortie
            // (fini ou quitté) ; à Incarnam directement, il est donné ici. Une seule fois dans les deux cas.
            var depart = Ajouts.Tutoriel.Tutoriel.DepartActuel(MapaDeSalida());
            long id = Monde.Creer(accountId, serverId, name, breed, sex, head,
                                                      colors, depart.Carte, StartingLevel,
                                                      StartingKamas, StartingScrolls,
                                                      depart.KitTout ? StarterItems : Array.Empty<(int Gid, int Slot)>());
            if (id == 0)
            {
                await RefuseAsync(stream, CreationRefused);
                return;
            }

            // Seulement dans la vraie base : un monde de test ne laisse pas de ligne dans celle du serveur.
            if (Monde is MondeDeLaBase) Ajouts.Tutoriel.Tutoriel.Cree(id, depart);

            // Que sí: el kvb va vacío. Con motivo dentro es que no.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kvb));

            // La lista entera otra vez, y CON EL RECIÉN CREADO EL PRIMERO.
            //
            // Las dos mitades hacen falta y la segunda es la que faltaba. Mandar sólo el kvi
            // dejaba al cliente con la lista de ANTES de crear; eso ya se arregló. Pero seguía
            // entrando en el mundo el personaje viejo, y el registro lo enseña sin lugar a dudas:
            //
            //   00:16:05.798  Creado Tymaviejas (id 13825564)
            //   00:16:05.803  Selected character 13825558     <- cinco milisegundos después
            //
            // O sea que el cliente no elige: coge EL PRIMERO de la lista y manda su selección al
            // instante. Y nuestra lista sale de un ORDER BY Id, así que el recién creado, que
            // tiene el id más alto, iba el último.
            //
            // Que el nuevo va delante está medido en «crear personaje - borrar personaje»: el kvi
            // que sigue al kvb lleva a «Vos-Xx», el que se acaba de crear, por delante de «Berru»,
            // que ya estaba. Se reordena sólo aquí y no en GetCharactersByAccountId, porque el
            // orden de la pantalla de selección normal es otra cosa y no se ha medido.
            var characters = Monde.Personnages(accountId, serverId);
            var elNuevo = characters.Find(c => c.Id == id);
            if (elNuevo != null)
            {
                characters.Remove(elNuevo);
                characters.Insert(0, elNuevo);
            }

            foreach (byte[] frame in ConnectionProtocol.CharacterListFrames(characters))
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame);

            Console.WriteLine($"[Personnages] Créé {name} (id {id}), race {breed}, sur la carte " +
                              $"{depart.Carte}, avec {(depart.KitTout ? StarterItems.Count : 0)} objet(s) et {StartingKamas} kamas" +
                              (depart.EnTutoriel ? " (tutoriel : le kit viendra à la sortie)." : "."));
        }

        /// <summary>La carte d'Incarnam où arrive un personnage neuf sans tutoriel, ou en sortant du tutoriel (D1b-217).</summary>
        public static long CarteIncarnamDuDepart() => MapaDeSalida();

        /// <summary>El mapa del réglage, o Incarnam si el réglage nombra uno que no existe.</summary>
        private static long MapaDeSalida()
            => MapManager.GetMapInfo(StartingMap) != null ? StartingMap : Reglages.ReglagesDepart.CarteIncarnam;

        /// <summary>Los motivos que lleva el kvb cuando dice que no. El 3 es el del límite.</summary>
        private const int CreationRefused = 1;
        private const int NameAlreadyTaken = 2;
        private const int TooManyCharacters = Admin.ComptesDeJeu.LimitePersonnages.MotifTropDePersonnages;

        private static async Task RefuseAsync(Stream stream, int reason)
        {
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kvb, Pb.New().Var(2, reason).Build()));
        }

        /// <summary>Varints seguidos, que es como viajan los colores. El -1 es "el de la raza".</summary>
        private static List<long> Packed(byte[] bytes)
        {
            var values = new List<long>();
            long value = 0;
            int shift = 0;
            foreach (byte b in bytes)
            {
                value |= (long)(b & 0x7F) << shift;
                if ((b & 0x80) != 0) { shift += 7; continue; }
                values.Add(value);
                value = 0; shift = 0;
            }
            return values;
        }
    }
}
