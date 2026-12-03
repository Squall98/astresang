"""Lectures sans UnityPy (étape DP-25) : le catalogue Addressables binaire des tuiles de la carte du monde,
la table de textes du client (I18n/<langue>.bin) et la disposition des tuiles d'un monde.

Catalogue binaire (Addressables 2.x, vu sur Content/Picto/Worldmaps/catalog_1.0.bin du client 3.6.10.11) :
  - une chaîne simple : uint32 longueur, puis les octets ; on la désigne par l'adresse de ses octets ;
  - une chaîne « en morceaux » (un chemin) : des maillons de 8 octets (uint32 morceau, uint32 maillon suivant ou
    0xFFFFFFFF), le premier maillon portant le DERNIER morceau ; on les joint par « / » à l'envers ;
  - chaque emplacement écrit sa clé (« worldmaps/<monde>/<échelle>/<n>.jpg ») juste avant son identifiant interne,
    le GUID de 32 caractères qui est aussi le chemin du bundle (m_Container). Le maillon de tête est donc
    les 8 octets qui précèdent la longueur (32) du GUID.
Décodé et vérifié : 1 216 GUID sur 1 216, toutes les clés de la forme attendue.
"""
import re
import struct

MOTIF_CLE = re.compile(r"worldmaps/(\d+)/([\d.]+)/(\d+)\.jpg")


def _chaine(b, adresse):
    n = struct.unpack_from("<I", b, adresse - 4)[0]
    if n > 4096 or adresse + n > len(b):
        raise ValueError("chaîne hors du fichier")
    return b[adresse:adresse + n].decode("ascii")


def _morceaux(b, maillon):
    parts = []
    for _ in range(32):
        part, suivant = struct.unpack_from("<II", b, maillon)
        parts.append(_chaine(b, part & 0x3FFFFFFF))
        if suivant == 0xFFFFFFFF:
            return "/".join(reversed(parts))
        maillon = suivant
    raise ValueError("chaîne en morceaux sans fin")


def cles_du_catalogue(b):
    """GUID -> (monde, échelle, numéro de tuile), et la liste des GUID dont la clé n'a pas pu être lue."""
    tuiles, rates = {}, []
    for m in re.finditer(rb"(?<=\x20\x00\x00\x00)[0-9a-f]{32}", b):
        guid = m.group().decode()
        try:
            cle = _morceaux(b, m.start() - 4 - 8)
        except (ValueError, struct.error, UnicodeDecodeError):
            rates.append(guid)
            continue
        c = MOTIF_CLE.fullmatch(cle)
        if c:
            tuiles[guid] = (int(c.group(1)), c.group(2), int(c.group(3)))
        else:
            rates.append(guid)
    return tuiles, rates


def texte_client(b, cle):
    """Le texte d'une clé dans I18n/<langue>.bin (format de Astresang.World/Client/ClientText.cs), ou ''."""
    if cle <= 0:
        return ""
    n = struct.unpack_from("<i", b, 3)[0]
    bas, haut = 0, n - 1
    while bas <= haut:
        mil = (bas + haut) // 2
        k, off = struct.unpack_from("<ii", b, 7 + mil * 8)
        if k == cle:
            longueur, decal = 0, 0
            while True:
                o = b[off]; off += 1
                longueur |= (o & 0x7F) << decal
                if not o & 0x80:
                    break
                decal += 7
                if decal > 28:
                    return ""
            return b[off:off + longueur].decode("utf-8", "replace")
        if k < cle:
            bas = mil + 1
        else:
            haut = mil - 1
    return ""


def disposition(largeur, hauteur, echelle, tuile=1024):
    """Colonnes et lignes des tuiles d'un monde à une échelle (numérotées 1, 2… ligne par ligne)."""
    import math
    lp, hp = round(largeur * float(echelle)), round(hauteur * float(echelle))
    return max(1, math.ceil(lp / tuile)), max(1, math.ceil(hp / tuile)), lp, hp


def taille_attendue(n, colonnes, lignes, lp, hp, tuile=1024):
    """La taille qu'une tuile n doit avoir si la numérotation est bien ligne par ligne (la dernière colonne et la
    dernière ligne sont rognées)."""
    col, lig = (n - 1) % colonnes, (n - 1) // colonnes
    if lig >= lignes:
        return None
    return (min(tuile, lp - col * tuile), min(tuile, hp - lig * tuile))


def taille_conforme(attendu, reel):
    """Les textures compressées sont arrondies à un multiple de 4 (au-dessus ou au-dessous) : une tuile rognée de
    415 px en fait 416, une de 452 en fait 448. Seules la dernière colonne et la dernière ligne sont rognées ; une
    numérotation fausse (colonne par colonne) donnerait des écarts de centaines de pixels."""
    if attendu is None:
        return False
    return all(abs(a - r) <= 4 for a, r in zip(attendu, reel))
