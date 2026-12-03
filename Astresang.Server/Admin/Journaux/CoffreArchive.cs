using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Astresang.Server.Admin.JournauxDuServeur
{
    /// <summary>
    /// Un fichier compressé puis chiffré (AES-256-GCM), morceau par morceau : un mois de journal peut
    /// dépasser ce que la mémoire accepte d'un coup. Chaque morceau est lié à sa place et dit s'il est
    /// le dernier : en échanger deux, en retirer un ou couper la fin du fichier se voit à la lecture.
    /// </summary>
    public static class CoffreArchive
    {
        private static readonly byte[] Signature = Encoding.ASCII.GetBytes("ASTJ1");
        private const int TailleMorceau = 4 * 1024 * 1024;
        private const int TailleTag = 16;
        private const int TailleNonce = 12;

        /// <summary>La clé de 32 octets, tirée du secret, quelle que soit sa forme.</summary>
        public static byte[] Cle(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

        public static void Chiffrer(string source, string cible, byte[] cle)
        {
            string compresse = cible + ".gz.tmp";
            try
            {
                using (var entree = File.OpenRead(source))
                using (var sortie = File.Create(compresse))
                using (var gz = new GZipStream(sortie, CompressionLevel.Optimal))
                    entree.CopyTo(gz);

                using var aes = new AesGcm(cle, TailleTag);
                using var clair = File.OpenRead(compresse);
                using var chiffre = File.Create(cible);

                byte[] identite = RandomNumberGenerator.GetBytes(4);
                chiffre.Write(Signature);
                chiffre.Write(identite);

                byte[] morceau = new byte[TailleMorceau];
                byte[] taillePrefixe = new byte[4];
                long rang = 0;
                long reste = clair.Length;
                do
                {
                    int taille = (int)Math.Min(reste, TailleMorceau);
                    clair.ReadExactly(morceau, 0, taille);
                    reste -= taille;
                    bool dernier = reste == 0;

                    byte[] sortie = new byte[taille];
                    byte[] tag = new byte[TailleTag];
                    aes.Encrypt(Nonce(identite, rang), morceau.AsSpan(0, taille), sortie, tag, Lien(rang, dernier));

                    BinaryPrimitives.WriteInt32LittleEndian(taillePrefixe, taille);
                    chiffre.Write(taillePrefixe);
                    chiffre.WriteByte(dernier ? (byte)1 : (byte)0);
                    chiffre.Write(tag);
                    chiffre.Write(sortie);
                    rang++;
                }
                while (reste > 0);
            }
            finally
            {
                if (File.Exists(compresse)) File.Delete(compresse);
            }
        }

        /// <summary>Déchiffre ; lève une exception si le fichier a été touché, ou si la clé n'est pas la bonne.</summary>
        public static void Dechiffrer(string source, string cible, byte[] cle)
        {
            string compresse = cible + ".gz.tmp";
            try
            {
                using (var chiffre = File.OpenRead(source))
                using (var clair = File.Create(compresse))
                using (var aes = new AesGcm(cle, TailleTag))
                {
                    byte[] signature = new byte[Signature.Length];
                    chiffre.ReadExactly(signature);
                    if (!signature.AsSpan().SequenceEqual(Signature))
                        throw new InvalidDataException("Ce fichier n'est pas une archive de journaux.");
                    byte[] identite = new byte[4];
                    chiffre.ReadExactly(identite);

                    byte[] taillePrefixe = new byte[4];
                    long rang = 0;
                    bool dernier;
                    do
                    {
                        chiffre.ReadExactly(taillePrefixe);
                        int taille = BinaryPrimitives.ReadInt32LittleEndian(taillePrefixe);
                        if (taille < 0 || taille > TailleMorceau) throw new InvalidDataException("Archive abîmée.");
                        dernier = chiffre.ReadByte() == 1;
                        byte[] tag = new byte[TailleTag];
                        chiffre.ReadExactly(tag);
                        byte[] morceau = new byte[taille];
                        chiffre.ReadExactly(morceau);

                        byte[] sortie = new byte[taille];
                        aes.Decrypt(Nonce(identite, rang), morceau, tag, sortie, Lien(rang, dernier));
                        clair.Write(sortie);
                        rang++;
                    }
                    while (!dernier);
                }

                using var gzEntree = File.OpenRead(compresse);
                using var gz = new GZipStream(gzEntree, CompressionMode.Decompress);
                using var fin = File.Create(cible);
                gz.CopyTo(fin);
            }
            finally
            {
                if (File.Exists(compresse)) File.Delete(compresse);
            }
        }

        public static string Empreinte(string fichier)
        {
            using var flux = File.OpenRead(fichier);
            return Convert.ToHexString(SHA256.HashData(flux)).ToLowerInvariant();
        }

        private static byte[] Nonce(byte[] identite, long rang)
        {
            byte[] nonce = new byte[TailleNonce];
            identite.CopyTo(nonce, 0);
            BinaryPrimitives.WriteInt64LittleEndian(nonce.AsSpan(4), rang);
            return nonce;
        }

        private static byte[] Lien(long rang, bool dernier)
        {
            byte[] lien = new byte[9];
            BinaryPrimitives.WriteInt64LittleEndian(lien, rang);
            lien[8] = dernier ? (byte)1 : (byte)0;
            return lien;
        }
    }
}
