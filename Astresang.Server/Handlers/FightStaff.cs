using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les outils de combat du staff, en attendant le panel (cahier 5.4 : « combats : gagner,
    /// annuler, observer » [S2.2]) ; étape D1a-15.
    ///
    ///   .gagner [joueur | n°] [bleu | rouge]   le combat se gagne : ceux d'en face tombent, gains normaux
    ///   .annuler [joueur | n°]                 le combat s'annule : ni gagnant ni gain, chacun rentre
    ///   .observer &lt;joueur | n°&gt;               regarder un combat en cours, avec les yeux d'un joueur
    ///   .observer fin                          arrêter de regarder
    ///
    /// Sans joueur ni numéro, .gagner et .annuler visent le combat de son propre personnage. Le
    /// numéro est celui des journaux de combat (.combats) ; à défaut, l'identifiant du combat.
    ///
    /// Le spectateur reçoit le plateau comme quelqu'un qui revient dans un combat
    /// (<see cref="FightHandler.ResumeForOneAsync"/>), puis tout ce que reçoit le joueur qu'il
    /// regarde (<see cref="Reflejar"/>), sauf ce qui n'est qu'à ce joueur. Il ne joue pas : le
    /// serveur ne le compte pas dans le combat. À la fin du combat, il rentre sur sa carte, sans
    /// écran de résultat (le jyg ne lui part pas, D1b-233m).
    ///
    /// Ce que le jeu du spectateur fait de lui-même (étape D1a-74, lu dans le client 3.6.10.11) :
    ///   - son cœur de vie montre le combattant DONT C'EST LE TOUR, pas le joueur regardé
    ///     (CharacterInformation.GetPlayerId en spectateur : le combattant du dernier jzc) ; il
    ///     suit ce combattant tour après tour, d'où le jzc et les fiches qui doivent lui parvenir ;
    ///   - les monstres « en boules » sont le mode créature du jeu (option du compte,
    ///     creatureModeFight), pas l'apparence envoyée : le même jxg les dessine bien ailleurs.
    ///   Les jwz et jti que son jeu renvoie sont sans effet : il n'est dans aucun combat.
    ///
    /// Les réponses passent par les textes traduits (<see cref="Textes"/>, fr, es, en), dans la langue
    /// du membre du staff qui écrit (D1b-41) ; la console du panel parle français.
    /// </summary>
    public static class FightStaff
    {
        private static readonly HashSet<string> Mots = new(StringComparer.OrdinalIgnoreCase)
        {
            ".gagner", ".annuler", ".observer",
        };

        public static bool Connait(string commande) => Mots.Contains(commande);

        public static async Task TraiterAsync(NetworkStream stream, string commande, string reste, long personnage, string qui)
        {
            List<string> lignes;
            try
            {
                lignes = commande.ToLowerInvariant() switch
                {
                    ".gagner" => await GagnerAsync(reste, personnage, qui),
                    ".annuler" => await AnnulerAsync(reste, personnage, qui),
                    _ => await ObserverAsync(stream, reste, personnage, qui),
                };
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Staff] {commande} a échoué : {ex}");
                lignes = new List<string> { T("erreur", commande, ex.Message) };
            }

            foreach (string ligne in lignes) await Dire(stream, ligne);
        }

        /// <summary>
        /// .gagner ou .annuler depuis la console du panel (DP-13) : les mêmes lignes, rendues au lieu
        /// d'être dites dans un chat. Sans personnage à soi : la cible est dans <paramref name="reste"/>.
        /// .observer n'a pas de sens sans jeu ouvert.
        /// </summary>
        internal static async Task<List<string>> LignesAsync(string commande, string reste, string qui)
        {
            try
            {
                return commande.ToLowerInvariant() switch
                {
                    ".gagner" => await GagnerAsync(reste, 0, qui),
                    ".annuler" => await AnnulerAsync(reste, 0, qui),
                    _ => new List<string> { T("en_jeu", commande) },
                };
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Staff] {commande} (console) a échoué : {ex}");
                return new List<string> { T("erreur", commande, ex.Message) };
            }
        }

        private static Task Dire(Stream stream, string ligne)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                   ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(ligne)));

        // ─── Le combat visé ─────────────────────────────────────────────────────

        /// <summary>Ce que vise une commande : le combat, et le joueur nommé s'il y en a un.</summary>
        internal readonly record struct Cible(FightInstance? Combat, long Joueur, string? Erreur);

        /// <summary>Les mots de la commande, sans le camp (bleu, rouge), et le camp s'il est dit.</summary>
        internal static (string Vise, int? Camp) Lire(string reste)
        {
            int? camp = null;
            var autres = new List<string>();
            foreach (string mot in (reste ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string m = mot.ToLowerInvariant();
                if (m is "bleu" or "bleus") camp = FightInstance.Azules;
                else if (m is "rouge" or "rouges") camp = FightInstance.Rojos;
                else autres.Add(mot);
            }
            return (string.Join(" ", autres), camp);
        }

        /// <summary>Trouve le combat : le sien, celui d'un joueur connecté, ou par numéro.</summary>
        /// <param name="numeroDuJournal">Le combat en cours qui porte ce numéro dans les journaux.</param>
        internal static Cible Trouver(string vise, long personnage,
                                      Func<long, FightInstance?> combatDe,
                                      Func<string, long> joueurNomme,
                                      Func<long, FightInstance?> numeroDuJournal,
                                      Func<long, FightInstance?> parIdentifiant)
        {
            vise = (vise ?? "").Trim();
            if (vise.Length == 0)
            {
                var sien = combatDe(personnage);
                return sien != null
                    ? new Cible(sien, personnage, null)
                    : new Cible(null, 0, T("pas_en_combat"));
            }

            if (long.TryParse(vise.TrimStart('#', 'n', 'N', '°'), out long numero) && numero > 0)
            {
                var combat = numeroDuJournal(numero) ?? parIdentifiant(numero);
                return combat != null
                    ? new Cible(combat, 0, null)
                    : new Cible(null, 0, T("aucun_combat", numero));
            }

            long joueur = joueurNomme(vise);
            if (joueur == 0) return new Cible(null, 0, T("pas_connecte", vise));
            var lui = combatDe(joueur);
            return lui != null
                ? new Cible(lui, joueur, null)
                : new Cible(null, 0, T("lui_pas_en_combat", vise));
        }

        private static Cible Trouver(string vise, long personnage)
            => Trouver(vise, personnage,
                       FightHandler.FightOf,
                       nom => SessionRegistry.FindByName(nom)?.CharacterId ?? 0,
                       n => FightHandler.CombatesEnMarcha().FirstOrDefault(
                                f => Journaux.Combats.JournalCombats.NumeroDe(f) == n),
                       FightHandler.CombatePorId);

        /// <summary>Le camp qui gagne : celui qui est dit, sinon celui du joueur visé, sinon les bleus.</summary>
        internal static int CampGagnant(int? dit, FightInstance combat, long joueur)
        {
            if (dit.HasValue) return dit.Value;
            int sien = joueur != 0 ? combat.EquipoDe(joueur) : -1;
            return sien >= 0 ? sien : FightInstance.Azules;
        }

        /// <summary>Un combat tel qu'on le nomme au staff : son numéro de journal s'il en a un.</summary>
        private static string Nom(FightInstance f)
        {
            long n = Journaux.Combats.JournalCombats.NumeroDe(f);
            return n != 0 ? $"n°{n}" : $"#{f.FightId}";
        }

        private static string Camp(int camp) => T(camp == FightInstance.Rojos ? "camp.rouges" : "camp.bleus");

        // ─── .gagner, .annuler ──────────────────────────────────────────────────

        private static async Task<List<string>> GagnerAsync(string reste, long personnage, string qui)
        {
            var (vise, dit) = Lire(reste);
            var cible = Trouver(vise, personnage);
            if (cible.Combat == null) return new List<string> { cible.Erreur! };

            var combat = cible.Combat;
            int camp = CampGagnant(dit, combat, cible.Joueur);
            string? refus = await FightHandler.GanarPorElStaffAsync(combat, camp);
            if (refus != null) return new List<string> { T("gagne.refus", Nom(combat), refus) };

            Noter("staff.fight.won", personnage, qui, combat, new { camp = camp == FightInstance.Rojos ? "rouges" : "bleus" });
            return new List<string> { T("gagne", Nom(combat), Camp(camp)) };
        }

        private static async Task<List<string>> AnnulerAsync(string reste, long personnage, string qui)
        {
            var (vise, _) = Lire(reste);
            var cible = Trouver(vise, personnage);
            if (cible.Combat == null) return new List<string> { cible.Erreur! };

            var combat = cible.Combat;
            string nom = Nom(combat);
            var regardent = Miradas.Values.Where(m => m.FightId == combat.FightId).ToList();
            string? refus = await FightHandler.AnularPorElStaffAsync(combat);
            if (refus != null) return new List<string> { T("annule.refus", nom, refus) };

            // Ceux qui le regardaient n'ont plus rien à voir.
            foreach (var m in regardent) Terminar(m, "annule");

            Noter("staff.fight.cancelled", personnage, qui, combat, null);
            return new List<string> { T("annule", nom) };
        }

        /// <summary>Le geste du staff, au journal d'activité (cahier 5.4 : gestes des MJ à part).</summary>
        private static void Noter(string quoi, long personnage, string qui, FightInstance combat, object? plus)
        {
            Console.WriteLine($"[Staff] {qui} : {quoi} sur le combat {Nom(combat)}.");
            ActivityJournal.Current.Write(quoi, SessionContext.Current.AccountId, personnage, new
            {
                qui,
                combat = combat.FightId,
                journal = Journaux.Combats.JournalCombats.NumeroDe(combat),
                detail = plus,
            });
        }

        // ─── .observer ──────────────────────────────────────────────────────────

        /// <summary>Un membre du staff qui regarde un combat par les yeux d'un joueur.</summary>
        internal sealed class Mirada
        {
            public Mirada(GameSession espectador, GameSession mirado, long fightId)
            {
                Espectador = espectador;
                Mirado = mirado;
                FightId = fightId;
            }

            public GameSession Espectador { get; }
            public GameSession Mirado { get; }
            public long FightId { get; }

            /// <summary>Vrai une fois le plateau envoyé : à partir de là, il reçoit ce que voit le joueur.</summary>
            public volatile bool Activa;

            // Ce qui part vers le spectateur passe par une file, dans l'ordre : le combat ne doit
            // jamais attendre un client de spectateur lent ou figé.
            private readonly object _verrou = new();
            private Task _derniere = Task.CompletedTask;
            private int _enAttente;

            /// <summary>Ajoute un envoi ; faux si la file déborde (client qui ne lit plus).</summary>
            public bool Encolar(Func<Task> envoi)
            {
                lock (_verrou)
                {
                    if (_enAttente >= MaxEnAttente) return false;
                    _enAttente++;
                    _derniere = _derniere.ContinueWith(async _ =>
                    {
                        try { await envoi(); }
                        catch (Exception ex) { Program.LogDebug($"[Staff] Envoi au spectateur raté : {ex.Message}"); }
                        finally { Interlocked.Decrement(ref _enAttente); }
                    }, TaskScheduler.Default).Unwrap();
                    return true;
                }
            }

            /// <summary>Pour les tests : attendre que la file soit vide.</summary>
            internal Task Vider() { lock (_verrou) return _derniere; }
        }

        /// <summary>Au-delà, le spectateur est lâché : son client ne suit plus.</summary>
        private const int MaxEnAttente = 5000;

        /// <summary>Les spectateurs, par session du spectateur.</summary>
        private static readonly ConcurrentDictionary<Guid, Mirada> Miradas = new();

        /// <summary>
        /// Ce qui n'est qu'au joueur regardé et ne part pas au spectateur : sa barre de sorts
        /// (jyy), ses recharges (jxc), « à toi de jouer » (jyj), sa fiche (kub), ses objets (iua),
        /// ses statistiques (jxo), ses messages (lqn) et son retour sur la carte (kmp, ktz, jru,
        /// lqu, ixg). Le kml, qui ouvre ce retour, fait rentrer le spectateur chez lui.
        ///
        /// Ni le résultat du combat (jyg, D1b-233m) : le jeu bâtit l'écran « Combat terminé » pour
        /// SON personnage, qu'il cherche dans la liste ; le spectateur n'y est pas, et son jeu
        /// montrait alors « Victoire » à son nom avec les gains de son combat d'avant (D1a-15,
        /// D1a-74, vu encore le 29/11 : 245 kamas et 3 objets au lieu des 25 kamas et 2 objets du
        /// joueur regardé). Il reçoit le kuf (« se acabó », vide), comme un combattant qui sort
        /// seul sans écran de résultat (FightHandler.SalirSoloAsync), puis rentre chez lui.
        /// </summary>
        internal static readonly HashSet<string> NoSeReflejan = new(StringComparer.Ordinal)
        {
            Op.Jyy, Op.Jxc, Op.Jyj, Op.Kub, Op.Iua, Op.Jxo, Op.Lqn, Op.Kmp, Op.Ktz, Op.Jru, Op.Lqu, Op.Ixg,
            Op.Jyg,
        };

        /// <summary>La mirada de cette session, active ou pas encore, ou null.</summary>
        internal static Mirada? MiradaDe(GameSession sesion)
            => sesion != null && Miradas.TryGetValue(sesion.Id, out var m) ? m : null;

        /// <summary>
        /// Le combat dont cette session attend le plateau parce qu'elle va le regarder, ou null.
        /// Le demande <see cref="FightHandler.PendingResume"/>.
        /// </summary>
        internal static FightInstance? CombateQueVaAMirar(GameSession sesion)
        {
            var m = MiradaDe(sesion);
            return m == null || m.Activa ? null : FightHandler.CombatePorId(m.FightId);
        }

        /// <summary>Le plateau est parti : le spectateur reçoit désormais ce que voit le joueur.</summary>
        internal static void EmpezarAMirar(Mirada m) => m.Activa = true;

        /// <summary>
        /// Une trame que le combat écrit au joueur <paramref name="destino"/> : elle part aussi à
        /// ceux qui le regardent. Ne fait rien quand personne ne regarde.
        /// </summary>
        internal static void Reflejar(Stream destino, byte[] payload)
        {
            if (Miradas.IsEmpty || destino == null) return;

            string? op = null;
            foreach (var m in Miradas.Values)
            {
                if (!m.Activa || !ReferenceEquals(m.Mirado.Stream, destino)) continue;

                op ??= OpDe(payload);
                if (op == Op.Kml)
                {
                    Terminar(m, "fin");
                    continue;
                }
                if (op != null && NoSeReflejan.Contains(op)) continue;

                if (!m.Encolar(() => m.Espectador.SendAsync(payload)))
                {
                    Program.LogDebug($"[Staff] Le client de {m.Espectador.State.CharacterName} ne suit plus : " +
                                     "fin de l'observation.");
                    Miradas.TryRemove(m.Espectador.Id, out _);
                }
            }
        }

        /// <summary>
        /// Le code d'une trame du serveur (« kml »), ou null.
        /// </summary>
        /// <remarks>
        /// Une trame du serveur est { f1 ou f3 : { f1 ou f2 : Any { f1 : « type.ankama.com/kml » } } } :
        /// f1 pour ce qu'il pousse de lui-même (<see cref="ConnectionProtocol.Push"/>), f3 pour une
        /// réponse. <see cref="NetworkEnvelope.GetMessageTypeUrl"/> ne lit pas les poussées (il y
        /// cherche le f2 d'un message du client), d'où ce lecteur-ci.
        /// </remarks>
        internal static string? OpDe(byte[] payload)
        {
            try
            {
                var interieur = PremierBloc(payload, 0, payload.Length, champ => champ is 1 or 3);
                if (interieur == null) return null;
                var any = PremierBloc(payload, interieur.Value.Debut, interieur.Value.Fin, champ => champ is 1 or 2);
                if (any == null) return null;
                var url = PremierBloc(payload, any.Value.Debut, any.Value.Fin, champ => champ == 1);
                if (url == null) return null;

                string texte = System.Text.Encoding.UTF8.GetString(payload, url.Value.Debut, url.Value.Fin - url.Value.Debut);
                return texte.StartsWith(Op.Prefix, StringComparison.Ordinal) ? texte.Substring(Op.Prefix.Length) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Le premier champ « bloc » (type 2) voulu entre <paramref name="debut"/> et <paramref name="fin"/>.</summary>
        private static (int Debut, int Fin)? PremierBloc(byte[] b, int debut, int fin, Func<int, bool> voulu)
        {
            int pos = debut;
            while (pos < fin)
            {
                ulong cle = Varint(b, ref pos, fin);
                int champ = (int)(cle >> 3), type = (int)(cle & 7);
                switch (type)
                {
                    case 0: Varint(b, ref pos, fin); break;
                    case 1: pos += 8; break;
                    case 5: pos += 4; break;
                    case 2:
                        int longueur = (int)Varint(b, ref pos, fin);
                        if (longueur < 0 || pos + longueur > fin) return null;
                        if (voulu(champ)) return (pos, pos + longueur);
                        pos += longueur;
                        break;
                    default: return null;
                }
            }
            return null;
        }

        private static ulong Varint(byte[] b, ref int pos, int fin)
        {
            ulong valeur = 0;
            for (int decalage = 0; pos < fin && decalage < 64; decalage += 7)
            {
                byte octet = b[pos++];
                valeur |= (ulong)(octet & 0x7F) << decalage;
                if ((octet & 0x80) == 0) return valeur;
            }
            throw new FormatException("varint coupé");
        }

        /// <summary>Le spectateur arrête de regarder et rentre sur sa carte, après ce qui lui restait à voir.
        /// <paramref name="pourquoi"/> : « fin », « annule » ou « demande », dit dans la langue du spectateur.</summary>
        internal static void Terminar(Mirada m, string pourquoi)
        {
            if (!Miradas.TryRemove(m.Espectador.Id, out _)) return;
            m.Encolar(() => RentrerAsync(m.Espectador, pourquoi));
        }

        /// <summary>
        /// Le spectateur rentre : le même retour sur la carte qu'à la fin d'un combat (kml kmp ktz
        /// jru lqu), vers la carte où il était resté pour le serveur.
        /// </summary>
        private static async Task RentrerAsync(GameSession espectador, string pourquoi)
        {
            var stream = espectador.Stream;
            if (stream == null) return;
            var etat = espectador.State;
            etat.FightRejoinPending = false;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kml));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmp));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildRegenerationStarted(ConnectionProtocol.RegenerationRate));
            etat.RegenerationStartedUtc = DateTime.UtcNow;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.BuildLoadMap(etat.MapId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.BuildMapClock());

            // Sa fiche à lui (kub) : pendant l'observation, le jeu a pris la vie du joueur
            // regardé pour la sienne, et sans elle il rentrait à 0 point de vie à l'écran.
            using (SessionContext.Push(espectador))
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
            string langue = etat.Language;
            await Dire(stream, TL(langue, "obs.terminee", TL(langue, "pourquoi." + pourquoi)));

            Program.LogDebug($"[Staff] {etat.CharacterName} arrête de regarder ({pourquoi}), carte {etat.MapId}.");
        }

        private static async Task<List<string>> ObserverAsync(NetworkStream stream, string reste, long personnage, string qui)
        {
            var moi = SessionContext.Current;
            string vise = (reste ?? "").Trim();

            var deja = MiradaDe(moi);
            if (vise.Equals("fin", StringComparison.OrdinalIgnoreCase) || vise.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                if (deja == null) return new List<string> { T("obs.aucune") };
                Terminar(deja, "demande");
                return new List<string>();
            }

            if (vise.Length == 0) return new List<string> { T("obs.usage") };
            if (deja != null) return new List<string> { T("obs.deja") };
            if (moi.State.IsInFight || FightHandler.FightOf(personnage) != null)
                return new List<string> { T("obs.toi") };

            var cible = Trouver(vise, personnage);
            if (cible.Combat == null) return new List<string> { cible.Erreur! };
            var combat = cible.Combat;
            if (combat.State != FightState.Ongoing)
                return new List<string> { T("obs.placement", Nom(combat)) };

            var mirado = cible.Joueur != 0
                ? SessionRegistry.FindByCharacter(cible.Joueur)
                : FightHandler.QuienLlevaElCombate(combat, FightInstance.Azules);
            if (mirado?.Stream == null) return new List<string> { T("obs.personne", Nom(combat)) };

            var m = new Mirada(moi, mirado, combat.FightId);
            if (!Miradas.TryAdd(moi.Id, m)) return new List<string> { T("obs.deja") };

            // Le client demande le plateau (ijm, kmv) comme quelqu'un qui revient dans un combat :
            // c'est PendingResume, qui reconnaît la mirada, qui le lui donne.
            moi.State.FightRejoinPending = true;
            await Dire(stream, T("obs.debut", Nom(combat), mirado.State.CharacterName));
            await FightHandler.SendFightEntryAsync(stream, combat);

            Noter("staff.fight.watched", personnage, qui, combat, new { joueur = mirado.CharacterId });
            return new List<string>();
        }

        // ─── Les textes (D1b-41) ────────────────────────────────────────────────

        /// <summary>
        /// Les réponses des commandes de combat du staff, en trois langues. La langue est celle du
        /// membre du staff (sa session) ; sans session (console du panel, tests) : le français.
        /// </summary>
        internal static class Textes
        {
            internal static readonly Dictionary<string, Dictionary<string, string>> Par = new()
            {
                ["fr"] = new()
                {
                    ["erreur"] = "{0} : erreur ({1}).",
                    ["en_jeu"] = "{0} : en jeu seulement.",
                    ["pas_en_combat"] = "Tu n'es pas en combat : donne un joueur ou un numéro de combat.",
                    ["aucun_combat"] = "Aucun combat en cours n°{0}.",
                    ["pas_connecte"] = "« {0} » n'est pas connecté.",
                    ["lui_pas_en_combat"] = "« {0} » n'est pas en combat.",
                    ["camp.rouges"] = "rouges",
                    ["camp.bleus"] = "bleus",
                    ["gagne.refus"] = "Combat {0} : pas gagné, {1}.",
                    ["gagne"] = "Combat {0} gagné par les {1}, avec les gains normaux.",
                    ["annule.refus"] = "Combat {0} : pas annulé, {1}.",
                    ["annule"] = "Combat {0} annulé : ni gagnant ni gain, chacun est rentré sur sa carte.",
                    ["pourquoi.fin"] = "fin du combat",
                    ["pourquoi.annule"] = "combat annulé",
                    ["pourquoi.demande"] = "demandé",
                    ["obs.terminee"] = "Observation terminée ({0}).",
                    ["obs.aucune"] = "Tu n'observes aucun combat.",
                    ["obs.usage"] = "Écrire : .observer <joueur | n° de combat>, puis .observer fin",
                    ["obs.deja"] = "Tu observes déjà un combat : .observer fin d'abord.",
                    ["obs.toi"] = "Pas pendant un de tes combats.",
                    ["obs.placement"] = "Combat {0} : en placement, l'observation commence quand il démarre.",
                    ["obs.personne"] = "Combat {0} : personne de connecté à regarder.",
                    ["obs.debut"] = "Observation du combat {0} par les yeux de {1}. .observer fin pour arrêter.",
                },
                ["es"] = new()
                {
                    ["erreur"] = "{0}: error ({1}).",
                    ["en_jeu"] = "{0}: solo dentro del juego.",
                    ["pas_en_combat"] = "No estás en combate: indica un jugador o un número de combate.",
                    ["aucun_combat"] = "No hay ningún combate en curso n.º {0}.",
                    ["pas_connecte"] = "«{0}» no está conectado.",
                    ["lui_pas_en_combat"] = "«{0}» no está en combate.",
                    ["camp.rouges"] = "rojos",
                    ["camp.bleus"] = "azules",
                    ["gagne.refus"] = "Combate {0}: no ganado, {1}.",
                    ["gagne"] = "Combate {0} ganado por los {1}, con las ganancias normales.",
                    ["annule.refus"] = "Combate {0}: no anulado, {1}.",
                    ["annule"] = "Combate {0} anulado: sin ganador ni ganancias, cada uno ha vuelto a su mapa.",
                    ["pourquoi.fin"] = "fin del combate",
                    ["pourquoi.annule"] = "combate anulado",
                    ["pourquoi.demande"] = "a petición",
                    ["obs.terminee"] = "Observación terminada ({0}).",
                    ["obs.aucune"] = "No estás observando ningún combate.",
                    ["obs.usage"] = "Escribe: .observer <jugador | n.º de combate>, y luego .observer fin",
                    ["obs.deja"] = "Ya estás observando un combate: primero .observer fin.",
                    ["obs.toi"] = "No durante uno de tus combates.",
                    ["obs.placement"] = "Combate {0}: en colocación, la observación empieza cuando arranque.",
                    ["obs.personne"] = "Combate {0}: no hay nadie conectado a quien mirar.",
                    ["obs.debut"] = "Observando el combate {0} con los ojos de {1}. .observer fin para parar.",
                },
                ["en"] = new()
                {
                    ["erreur"] = "{0}: error ({1}).",
                    ["en_jeu"] = "{0}: in game only.",
                    ["pas_en_combat"] = "You are not in a fight: give a player or a fight number.",
                    ["aucun_combat"] = "No ongoing fight number {0}.",
                    ["pas_connecte"] = "\"{0}\" is not connected.",
                    ["lui_pas_en_combat"] = "\"{0}\" is not in a fight.",
                    ["camp.rouges"] = "red team",
                    ["camp.bleus"] = "blue team",
                    ["gagne.refus"] = "Fight {0}: not won, {1}.",
                    ["gagne"] = "Fight {0} won by the {1}, with the normal rewards.",
                    ["annule.refus"] = "Fight {0}: not cancelled, {1}.",
                    ["annule"] = "Fight {0} cancelled: no winner, no rewards, everyone is back on their map.",
                    ["pourquoi.fin"] = "end of the fight",
                    ["pourquoi.annule"] = "fight cancelled",
                    ["pourquoi.demande"] = "requested",
                    ["obs.terminee"] = "Observation over ({0}).",
                    ["obs.aucune"] = "You are not watching any fight.",
                    ["obs.usage"] = "Type: .observer <player | fight number>, then .observer fin",
                    ["obs.deja"] = "You are already watching a fight: .observer fin first.",
                    ["obs.toi"] = "Not during one of your own fights.",
                    ["obs.placement"] = "Fight {0}: still in placement, watching starts when it begins.",
                    ["obs.personne"] = "Fight {0}: nobody connected to watch.",
                    ["obs.debut"] = "Watching fight {0} through the eyes of {1}. .observer fin to stop.",
                },
            };
        }

        /// <summary>« fr », « es » ou « en » ; tout le reste parle français.</summary>
        internal static string Langue(string? langue)
        {
            string l = (langue ?? "").Trim().ToLowerInvariant();
            if (l.StartsWith("es", StringComparison.Ordinal)) return "es";
            if (l.StartsWith("en", StringComparison.Ordinal)) return "en";
            return "fr";
        }

        /// <summary>Un texte dans la langue donnée (le français s'il manque).</summary>
        internal static string TL(string? langue, string cle, params object?[] valeurs)
        {
            string modele = Textes.Par[Langue(langue)].TryGetValue(cle, out var m) ? m
                          : Textes.Par["fr"].TryGetValue(cle, out var f) ? f : cle;
            return valeurs.Length == 0 ? modele
                 : string.Format(System.Globalization.CultureInfo.InvariantCulture, modele, valeurs);
        }

        /// <summary>Un texte dans la langue de la session en cours (le français sans session).</summary>
        private static string T(string cle, params object?[] valeurs)
            => TL(SessionContext.Actual?.State.Language, cle, valeurs);

        /// <summary>Pour les tests : oublie tous les spectateurs.</summary>
        internal static void Oublier() => Miradas.Clear();

        /// <summary>Pour les tests : déclare une mirada déjà active.</summary>
        internal static Mirada Declarer(GameSession espectador, GameSession mirado, long fightId, bool activa)
        {
            var m = new Mirada(espectador, mirado, fightId) { Activa = activa };
            Miradas[espectador.Id] = m;
            return m;
        }
    }
}
