using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Le fichier d'une session, plafonné (cahier 11.3) : 5 Mo au plus ; au-delà, on garde le début
    /// (3 Mo) et les 2 derniers Mo, avec une ligne qui dit combien de lignes ont sauté entre les deux.
    /// Ouvert en partage de lecture : les outils de lecture et le launcher le lisent pendant que le jeu tourne.
    /// </summary>
    /// <remarks>
    /// Tant que le plafond n'est pas atteint, on écrit à la suite. Ensuite, les nouvelles lignes vont
    /// dans une fenêtre en mémoire (les 2 derniers Mo) et chaque <see cref="Vider"/> réécrit la fin
    /// du fichier à partir de la fin du début gardé. Utilisé par un seul fil à la fois.
    /// </remarks>
    public sealed class FichierSession : IDisposable
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly byte[] FinDeLigne = { (byte)'\r', (byte)'\n' };

        private readonly long _plafondDebut;
        private readonly long _plafondFin;
        private FileStream _flux;
        private long _finDuDebut = -1;          // >= 0 : plafond atteint, le début s'arrête là
        private readonly LinkedList<byte[]> _fenetre = new LinkedList<byte[]>();
        private long _octetsFenetre;
        private long _lignesSautees;
        private bool _fenetreModifiee;

        public string Chemin { get; }
        public long LignesSautees => _lignesSautees;
        public bool Plafonne => _finDuDebut >= 0;

        public FichierSession(string chemin, long plafondTotal = 5L * 1024 * 1024, long plafondFin = 2L * 1024 * 1024)
        {
            if (plafondFin >= plafondTotal) throw new ArgumentException("la fin gardée doit être plus petite que le plafond");
            Chemin = chemin;
            _plafondFin = plafondFin;
            _plafondDebut = plafondTotal - plafondFin;
            // Pas FileMode.Append : il interdit de revenir en arrière, ce que fait le plafond.
            _flux = new FileStream(chemin, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _flux.Seek(0, SeekOrigin.End);
        }

        public long Taille => _flux?.Length ?? 0;

        public void Ecrire(string ligne)
        {
            if (_flux == null) return;
            byte[] o = Utf8.GetBytes(ligne ?? "");
            if (_finDuDebut < 0)
            {
                if (_flux.Position + o.Length + FinDeLigne.Length <= _plafondDebut)
                {
                    _flux.Write(o, 0, o.Length);
                    _flux.Write(FinDeLigne, 0, FinDeLigne.Length);
                    return;
                }
                _finDuDebut = _flux.Position;
            }

            _fenetre.AddLast(o);
            _octetsFenetre += o.Length + FinDeLigne.Length;
            while (_octetsFenetre > _plafondFin && _fenetre.Count > 1)
            {
                _octetsFenetre -= _fenetre.First.Value.Length + FinDeLigne.Length;
                _fenetre.RemoveFirst();
                _lignesSautees++;
            }
            _fenetreModifiee = true;
        }

        /// <summary>Envoie tout vers Windows ; <paramref name="disque"/> force aussi l'écriture sur le disque.</summary>
        public void Vider(bool disque)
        {
            if (_flux == null) return;
            if (_fenetreModifiee)
            {
                _flux.SetLength(_finDuDebut);
                _flux.Position = _finDuDebut;
                string marque = _lignesSautees > 0
                    ? $"# … {_lignesSautees} ligne(s) sautée(s) : journal plafonné ({_plafondDebut / 1048576.0:0.#} premiers Mo et {_plafondFin / 1048576.0:0.#} derniers Mo gardés) …"
                    : "# … plafond du journal atteint : la suite est la fin de la session …";
                byte[] m = Utf8.GetBytes(marque);
                _flux.Write(m, 0, m.Length);
                _flux.Write(FinDeLigne, 0, FinDeLigne.Length);
                foreach (byte[] l in _fenetre)
                {
                    _flux.Write(l, 0, l.Length);
                    _flux.Write(FinDeLigne, 0, FinDeLigne.Length);
                }
                _fenetreModifiee = false;
            }
            _flux.Flush(disque);
        }

        public void Dispose()
        {
            try { Vider(true); } catch { }
            try { _flux?.Dispose(); } catch { }
            _flux = null;
        }
    }
}
