using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emballage
{
    /// <summary>
    /// Emballer, ouvrir un cadeau, écrire une étiquette (étape D1b-306) : ce qui touche au sac et au jeu. Les règles sont
    /// dans <see cref="Emballage"/>, le contenu des cadeaux dans <see cref="MagasinCadeaux"/>.
    /// </summary>
    public static class ServiceEmballage
    {
        private static Task EnvoyerAsync(NetworkStream? stream, GameSession? session, byte[] trame)
            => stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame)
                              : session?.SendAsync(trame) ?? Task.CompletedTask;

        private static Task AnnoncerArriveeAsync(NetworkStream? stream, GameSession? session, Equipment.Item item)
            => EnvoyerAsync(stream, session, ConnectionProtocol.Push(Op.Iua, ConnectionProtocol.BuildItemArrived(3,
                new HavenBagStore.StoredItem
                {
                    Uid = item.Uid, Gid = item.Template, Quantity = item.Quantity, Effects = Forgemagic.Serialize(item.Effects),
                })));

        /// <summary>Retire <paramref name="n"/> exemplaires d'une pile précise du sac, et le dit au jeu.</summary>
        private static async Task<bool> RetirerAsync(NetworkStream stream, Equipment.Item item, int n)
        {
            long perso = SessionContext.State.CharacterId;
            bool entier = item.Quantity <= n;
            if (!DatabaseManager.DestroyCharacterItem(perso, item.Uid, n)) return false;
            Equipment.Remove(item.Uid, n);
            if (entier)
                await EnvoyerAsync(stream, null, ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(item.Uid)));
            else if (Equipment.ByUid(item.Uid) is { } reste)
                await EnvoyerAsync(stream, null, ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(item.Uid, reste.Quantity)));
            return true;
        }

        private static IReadOnlyList<Equipment.ItemEffect> EffetsModele(int gid)
            => DatabaseManager.TryGetItemTemplateEffects(gid, out string brut) ? Equipment.ParseEffects(brut) : Array.Empty<Equipment.ItemEffect>();

        private static Equipment.Item? PremierDuSac(int modele, int auMoins = 1)
            => Equipment.All.Where(i => i.Template == modele && i.Position == Equipment.Bag && i.Quantity >= auMoins)
                            .OrderBy(i => i.Uid).FirstOrDefault()
               ?? Equipment.All.Where(i => i.Template == modele && i.Position == Equipment.Bag).OrderByDescending(i => i.Quantity).FirstOrDefault();

        // ── Emballer ─────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Emballe <paramref name="quantite"/> exemplaires de l'objet <paramref name="modeleObjet"/> du sac dans le papier
        /// <paramref name="modelePapier"/> (et colle l'étiquette écrite 13014 si <paramref name="avecEtiquette"/>). Rend la
        /// phrase à dire au joueur.
        /// </summary>
        public static async Task<string> EmballerAsync(NetworkStream stream, string? langue, int modeleObjet, int modelePapier,
                                                       int quantite, bool avecEtiquette)
        {
            var moi = SessionContext.State;
            var papier = PremierDuSac(modelePapier);
            int cadeau = papier == null ? 0 : Emballage.CadeauDuPapier(EffetsModele(modelePapier));
            var objet = PremierDuSac(modeleObjet, quantite);
            var etiquette = avecEtiquette ? PremierDuSac(Emballage.EtiquetteEcrite) : null;
            string? pour = etiquette == null ? null : Emballage.NomSurEtiquette(etiquette.Effects);
            var effetsModele = EffetsModele(modeleObjet);
            int type = Forgemagic.TemplateOf(modeleObjet)?.Type ?? 0;
            int dispo = objet?.Quantity ?? 0;
            // Emballer un papier dans lui-même : il en faut un de plus.
            if (objet != null && papier != null && objet.Uid == papier.Uid) dispo--;

            var refus = Emballage.Verifier(cadeau, objet == null ? 0 : modeleObjet, type, effetsModele, quantite, dispo,
                                           avecEtiquette, avecEtiquette ? (etiquette == null ? null : pour) : null);
            if (refus != Emballage.Refus.Aucun)
            {
                Console.WriteLine($"[Emballage] {moi.CharacterName} : emballage de {modeleObjet} x{quantite} dans {modelePapier} refusé ({refus}).");
                return TextesObjets.Get(langue, TexteDuRefus(refus), modeleObjet, modelePapier);
            }

            string effetsContenu = Forgemagic.Serialize(objet!.Effects);
            long fiche = MagasinCadeaux.Noter(modeleObjet, quantite, effetsContenu, moi.CharacterName, pour, moi.CharacterId);
            // L'objet et le papier partent d'abord (l'étiquette aussi) : un second ordre ne les sert pas deux fois.
            if (!await RetirerAsync(stream, objet, quantite)) return TextesObjets.Get(langue, TextesObjets.EmballageRate);
            if (!await RetirerAsync(stream, Equipment.ByUid(papier!.Uid) ?? papier, 1))
                Console.WriteLine($"[Emballage] {moi.CharacterName} : le papier {modelePapier} n'a pas pu être retiré.");
            if (etiquette != null) await RetirerAsync(stream, etiquette, 1);

            var effets = Emballage.EffetsDuCadeau(moi.CharacterName, modeleObjet, quantite, fiche, pour);
            var neuf = Equipment.Create(cadeau, 1, effets);
            if (neuf == null)
            {
                Console.WriteLine($"[Emballage] {moi.CharacterName} : le cadeau {cadeau} n'a pas pu être créé (fiche {fiche} gardée).");
                return TextesObjets.Get(langue, TextesObjets.EmballageRate);
            }
            await AnnoncerArriveeAsync(stream, null, neuf);
            await EnvoyerAsync(stream, null, ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(moi))));
            DatabaseManager.SaveCurrentCharacter();
            await Succes.ServiceSucces.EmballeAsync(stream, cadeau);   // étape D1b-310 : « Glutin de Nowel » (EC>13007)
            Console.WriteLine($"[Emballage] {moi.CharacterName} emballe {modeleObjet} x{quantite} dans {modelePapier} : cadeau {cadeau} " +
                              $"(objet {neuf.Uid}, fiche {fiche}{(pour == null ? "" : ", pour " + pour)}).");
            return TextesObjets.Get(langue, TextesObjets.EmballageFait, quantite, modeleObjet, cadeau);
        }

        internal static string TexteDuRefus(Emballage.Refus r) => r switch
        {
            Emballage.Refus.PasDePapier => TextesObjets.EmballagePasDePapier,
            Emballage.Refus.PasDObjet => TextesObjets.EmballagePasDObjet,
            Emballage.Refus.Quantite => TextesObjets.EmballageQuantite,
            Emballage.Refus.ObjetLie => TextesObjets.EmballageLie,
            Emballage.Refus.DejaEmballe => TextesObjets.EmballageDeja,
            Emballage.Refus.EtiquetteVide => TextesObjets.EmballageSansEtiquette,
            _ => TextesObjets.EmballageRate,
        };

        // ── Ouvrir (effet 1082) ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le cadeau est déjà retiré du sac : son contenu arrive. Un cadeau sans contenu (donné tout fait, ou dont la
        /// fiche est perdue) part quand même, avec la phrase du jeu (texte 322616 : ce qui était emballé « a cessé
        /// d'exister »).
        /// </summary>
        public static async Task OuvrirAsync(ContexteUsage c)
        {
            var moi = SessionContext.State;
            string? langue = c.Session?.State.Language;
            long fiche = Emballage.FicheDuCadeau(c.Objet.Effects);
            var contenu = MagasinCadeaux.Lire(fiche);
            if (contenu == null || contenu.Ouvert || contenu.Modele <= 0 || contenu.Quantite <= 0
                || !MagasinCadeaux.MarquerOuvert(fiche, moi.CharacterId))
            {
                Console.WriteLine($"[Emballage] {moi.CharacterName} ouvre le cadeau {c.Objet.Template} : vide (fiche {fiche}).");
                c.Avis.Add(new AvisUsage($"cadeau-vide:{c.Objet.Uid}", 1, 0, 0, (_, _, _) => TextesObjets.Get(langue, TextesObjets.CadeauVide)));
                return;
            }

            var effets = Equipment.ParseEffects(contenu.Effets);
            var arrive = Equipment.Create(contenu.Modele, contenu.Quantite, effets);
            if (arrive == null)
            {
                MagasinCadeaux.Rouvrir(fiche);
                Console.WriteLine($"[Emballage] {moi.CharacterName} : le contenu {contenu.Modele} du cadeau (fiche {fiche}) n'a pas pu être donné.");
                return;
            }
            await AnnoncerArriveeAsync(c.Stream, c.Session, arrive);
            c.Messages.Add(MessageJeu.ObjetObtenu(contenu.Quantite, contenu.Modele));
            Console.WriteLine($"[Emballage] {moi.CharacterName} ouvre le cadeau {c.Objet.Template} de {contenu.Emballeur} : " +
                              $"{contenu.Modele} x{contenu.Quantite} (fiche {fiche}).");
        }

        // ── Écrire l'étiquette (effet 1087) ──────────────────────────────────────────────────────

        /// <summary>Le joueur collé à soi sur la carte (null : personne).</summary>
        public static string? Voisin()
        {
            var moi = SessionContext.State;
            var autour = SessionRegistry.OnMap(moi.MapId)
                .Select(s => (s.State.CharacterId, s.State.CharacterName, s.State.CellId));
            return Emballage.Destinataire(moi.CharacterId, moi.CellId, autour, Astresang.World.Maps.MapGeometry.Distance);
        }

        /// <summary>L'étiquette vierge est retirée : l'étiquette écrite au nom du voisin arrive.</summary>
        public static async Task EcrireEtiquetteAsync(ContexteUsage c, int modeleEcrit, string pour)
        {
            var moi = SessionContext.State;
            var neuf = Equipment.Create(modeleEcrit > 0 ? modeleEcrit : Emballage.EtiquetteEcrite, 1, Emballage.EffetsEtiquette(pour));
            if (neuf == null) return;
            await AnnoncerArriveeAsync(c.Stream, c.Session, neuf);
            string? langue = c.Session?.State.Language;
            c.Avis.Add(new AvisUsage($"etiquette:{neuf.Uid}", 1, 0, 0, (_, _, _) => TextesObjets.Get(langue, TextesObjets.EtiquetteEcrite, pour)));
            Console.WriteLine($"[Emballage] {moi.CharacterName} écrit une étiquette pour {pour} (objet {neuf.Uid}).");
        }
    }
}
